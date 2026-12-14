using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Drives the simulation from one place, step by step, against the company clock
/// (<see cref="GameClock"/>): orbits, scene frame and floating origin, scripts that act
/// before physics, the PhysX step, then the clock's events. See docs/yol-haritasi.md,
/// stage 1.2.
///
/// Physics runs in <see cref="SimulationMode.Script"/>. Every step has the same length; the
/// vehicle physics never takes a longer step. At 1× an accumulator of unscaled frame time
/// runs zero or more steps per frame. In fast-forward the loop runs as many whole steps as
/// the frame budget and <see cref="GameClock.FastForwardRate"/> allow and stops on the step
/// an event fires. When no rigidbody in the scene needs physics (no <see cref="GravityBody"/>),
/// fast-forward steps only the orbits and runs the full step once, at the end of the frame.
///
/// Scripts that used FixedUpdate for forces or controls subscribe to
/// <see cref="BeforePhysicsStep"/> while <see cref="Driving"/> is true; Unity still calls
/// FixedUpdate on its own timer, unrelated to these steps.
///
/// Rigidbody interpolation does not work in Script mode: bodies move at the step rate. An
/// <see cref="InterpolatedBody"/> draws its body between the last two steps at
/// <see cref="InterpolationAlpha"/>.
///
/// Step gates (<see cref="IStepGate"/>) hold physics steps until something they need is
/// ready, such as the terrain tiles under a vehicle (<see cref="TerrainChunkStreamer"/>);
/// the held time is dropped.
/// </summary>
[DefaultExecutionOrder(-100)]
public class SimulationLoop : MonoBehaviour
{
    [Tooltip("Physics step in seconds, the same at every clock speed.")]
    [SerializeField] float physicsStep = 0.02f;
    [Tooltip("Wall-clock time fast-forward may spend per frame, milliseconds.")]
    [SerializeField] float frameBudgetMs = 12f;
    [Tooltip("At 1×, real time a slow frame may catch up, seconds; the rest is dropped.")]
    [SerializeField] float maxCatchUp = 0.1f;
    [SerializeField] NBodySimulation nBody;
    [SerializeField] FloatingOriginController floatingOrigin;
    [SerializeField] bool logEvents = true;

    public static SimulationLoop Instance { get; private set; }

    /// <summary>
    /// Something a physics step must wait for, such as the ground under a vehicle. While any
    /// gate is closed the loop runs no physics steps and tries again next frame.
    /// </summary>
    public interface IStepGate
    {
        bool ReadyForStep();
    }

    static readonly System.Collections.Generic.List<IStepGate> gates = new();

    public static void AddGate(IStepGate gate)
    {
        if (!gates.Contains(gate))
            gates.Add(gate);
    }

    public static void RemoveGate(IStepGate gate) => gates.Remove(gate);

    /// <summary>Ask every step gate whether the next step may run (tests that step by hand use it).</summary>
    public static bool GatesOpen()
    {
        bool open = true;
        // Ask every gate, so each starts the work that will open it.
        foreach (IStepGate gate in gates)
            open &= gate.ReadyForStep();
        return open;
    }

    /// <summary>True if a step gate held back steps in the last frame.</summary>
    public bool HeldLastFrame { get; private set; }

    /// <summary>True while a loop steps the scene; FixedUpdate-based fallbacks stand down.</summary>
    public static bool Driving => Instance != null && Instance.isActiveAndEnabled;

    public GameClock Clock { get; private set; }

    /// <summary>The simulation's random numbers; saved with the game.</summary>
    public SimRandom Random { get; private set; }

    [Tooltip("Seed of the simulation's random numbers in a new game.")]
    [SerializeField] ulong randomSeed = 1;

    /// <summary>True inside a step: a save must wait for the step boundary.</summary>
    public bool Stepping { get; private set; }

    /// <summary>Raised before each PhysX step with its length: forces, controls, motors.</summary>
    public event Action<float> BeforePhysicsStep;

    /// <summary>Raised after each PhysX step, before the clock tests its events.</summary>
    public event Action<float> AfterPhysicsStep;

    /// <summary>
    /// After the N-body step of every step, full or orbit-only, before the origin and PhysX:
    /// the step length in seconds and whether the step is full (the scene frame has followed
    /// its body and PhysX will run).
    /// </summary>
    public event Action<double, bool> OrbitStepped;

    /// <summary>Steps run in the last frame, and their wall-clock time in milliseconds.</summary>
    public int StepsLastFrame { get; private set; }
    public double MillisecondsLastFrame { get; private set; }

    /// <summary>
    /// Simulated seconds per real second, averaged over about half a second. Below the
    /// requested fast-forward rate when the frame budget cuts steps.
    /// </summary>
    public double ActualRate { get; private set; }

    /// <summary>Physics step, seconds. Set it before the first step (tests set their own).</summary>
    public float PhysicsStep
    {
        get => physicsStep;
        set
        {
            physicsStep = value;
            Clock.Step = ExactStep(value);
            if (isActiveAndEnabled)
                Time.fixedDeltaTime = value;
        }
    }

    double accumulator;
    SimulationMode previousMode;
    float previousFixedDeltaTime;
    readonly Stopwatch watch = new();

    /// <summary>
    /// The decimal step the float stands for (0.02f is 0.0199999995): the clock and the orbits
    /// count in it, so a whole number of steps lands on round times. PhysX gets the float.
    /// </summary>
    static double ExactStep(float step) => (double)(decimal)step;

    public NBodySimulation NBody { get => nBody; set => nBody = value; }
    public FloatingOriginController FloatingOrigin { get => floatingOrigin; set => floatingOrigin = value; }

    void Awake()
    {
        Clock = new GameClock(ExactStep(physicsStep));
        Clock.EventsFired += OnEventsFired;
        Random = new SimRandom(randomSeed);
    }

    void OnEnable()
    {
        Instance = this;
        if (nBody == null)
            nBody = GetComponent<NBodySimulation>() ?? FindAnyObjectByType<NBodySimulation>();
        if (floatingOrigin == null)
            floatingOrigin = FindAnyObjectByType<FloatingOriginController>();
        previousMode = Physics.simulationMode;
        previousFixedDeltaTime = Time.fixedDeltaTime;
        Physics.simulationMode = SimulationMode.Script;
        // Unity internals and scripts that read fixedDeltaTime see the real step.
        Time.fixedDeltaTime = physicsStep;
    }

    void OnDisable()
    {
        if (Instance == this)
            Instance = null;
        Physics.simulationMode = previousMode;
        Time.fixedDeltaTime = previousFixedDeltaTime;
    }

    /// <summary>
    /// The UI's time speed: 1 or less runs at real time, more fast-forwards at up to that
    /// many simulated seconds per real second.
    /// </summary>
    public void SetSpeed(float speed)
    {
        if (speed <= 1f)
        {
            Clock.SetMode(ClockMode.RealTime);
            return;
        }
        Clock.FastForwardRate = speed;
        Clock.SetMode(ClockMode.FastForward);
    }

    /// <summary>Does anything in the scene need PhysX steps, or only the orbits?</summary>
    public static bool PhysicsActive => GravityBody.ActiveCount > 0;

    /// <summary>
    /// Advance once per Unity frame from Update (default). Tests that call <see cref="Advance"/>
    /// themselves turn it off; disabling the loop instead would hand physics back to FixedUpdate.
    /// </summary>
    public bool AdvanceInUpdate { get; set; } = true;

    void Update()
    {
        if (AdvanceInUpdate)
            Advance(Time.unscaledDeltaTime);
    }

    /// <summary>
    /// Where rendering stands between the last two physics steps, 0 (previous step) to 1
    /// (latest step): the real-time accumulator over the step. 1 in fast-forward, where the
    /// latest step is shown; unchanged while paused, so a paused scene does not jump.
    /// </summary>
    public float InterpolationAlpha { get; private set; } = 1f;

    /// <summary>
    /// One frame of <paramref name="realDeltaTime"/> real seconds: the steps the clock's mode
    /// asks for, then <see cref="InterpolationAlpha"/>. Called from Update; tests call it to
    /// run frames of a chosen length within one Unity frame.
    /// </summary>
    public int Advance(double realDeltaTime)
    {
        watch.Restart();
        HeldLastFrame = false;
        int steps = 0;
        switch (Clock.Mode)
        {
            case ClockMode.Paused:
                // The part step stays, so the drawn pose holds and resumes from where it was.
                break;

            case ClockMode.RealTime:
                accumulator += Math.Min(realDeltaTime, maxCatchUp);
                while (accumulator >= physicsStep && Clock.Mode == ClockMode.RealTime)
                {
                    if (!GatesOpen())
                    {
                        // Held time is not owed: the scene waits, then goes on at 1×.
                        HeldLastFrame = true;
                        accumulator = physicsStep;
                        break;
                    }
                    accumulator -= physicsStep;
                    Step(true);
                    steps++;
                }
                if (Clock.Mode == ClockMode.RealTime)
                    InterpolationAlpha = (float)Math.Clamp(accumulator / physicsStep, 0, 1);
                break;

            case ClockMode.FastForward:
                steps = FastForward(realDeltaTime);
                InterpolationAlpha = 1f;
                break;
        }
        StepsLastFrame = steps;
        MillisecondsLastFrame = watch.Elapsed.TotalMilliseconds;
        if (realDeltaTime > 0)
        {
            double rate = steps * Clock.Step / realDeltaTime;
            ActualRate += (rate - ActualRate) * (1 - Math.Exp(-realDeltaTime / 0.5));
        }
        return steps;
    }

    /// <summary>
    /// Run one frame of fast-forward: whole steps until the rate's share of this frame is done,
    /// the budget is spent, or an event stops the clock. Returns the steps run.
    /// </summary>
    int FastForward(double realDeltaTime)
    {
        // An event already due stops the clock before another step.
        if (Clock.CheckDue())
            return 0;

        accumulator += Clock.FastForwardRate * Math.Min(realDeltaTime, maxCatchUp);
        long wanted = (long)Math.Floor(accumulator / physicsStep);
        accumulator -= wanted * physicsStep;
        if (wanted <= 0)
            return 0;

        bool physics = PhysicsActive;
        int steps = 0;
        while (steps < wanted && Clock.Mode == ClockMode.FastForward)
        {
            bool last = steps == wanted - 1 || watch.Elapsed.TotalMilliseconds > frameBudgetMs;
            if ((physics || last) && !GatesOpen())
            {
                HeldLastFrame = true;
                break;
            }
            // Only the last step of the frame is drawn: the poses between need no capture.
            StepCore(physics || last, last);
            steps++;
            if (last)
                break;
        }
        // Simulated time the budget did not reach is dropped, not owed.
        if (steps < wanted)
            accumulator = 0;
        return steps;
    }

    /// <summary>
    /// One step of <see cref="PhysicsStep"/> seconds. A full step publishes the orbits to the
    /// scene, keeps the origin, and runs PhysX; an orbit-only step advances the orbits alone.
    /// </summary>
    public void Step(bool full) => StepCore(full, true);

    /// <summary>
    /// Wall-clock time spent in each part of the full steps since <see cref="ResetTimings"/>,
    /// in <see cref="Stopwatch"/> ticks.
    /// </summary>
    public struct StepTimes
    {
        public long steps;
        public long orbit, origin, gravity, before, physics, islands, after;

        public readonly long Total => orbit + origin + gravity + before + physics + islands + after;

        /// <summary>Microseconds per step of a part given in ticks.</summary>
        public readonly double PerStep(long ticks) => steps > 0 ? ticks * 1e6 / Stopwatch.Frequency / steps : 0;

        public override readonly string ToString() =>
            $"{steps} steps, µs/step: orbit {PerStep(orbit):F1}, origin {PerStep(origin):F1}, gravity {PerStep(gravity):F1}, " +
            $"before {PerStep(before):F1}, PhysX {PerStep(physics):F1}, islands {PerStep(islands):F1}, after {PerStep(after):F1}, " +
            $"total {PerStep(Total):F1}";
    }

    /// <summary>
    /// Skip the PhysX step of a scene whose gravity bodies all sleep (main scene or island).
    /// Other bodies there (kinematic movers, triggers) do not move in such a step.
    /// </summary>
    public bool SkipIdlePhysics { get; set; } = true;

    /// <summary>Full steps in which the main PhysX scene was skipped as idle.</summary>
    public long IdleSteps { get; private set; }

    StepTimes timings;
    public StepTimes Timings => timings;
    public void ResetTimings() => timings = default;

    /// <summary>
    /// After a load: forget the part step and the rate average, so the loaded state is the
    /// next step's start and is drawn as it is.
    /// </summary>
    public void ResetAfterLoad()
    {
        accumulator = 0;
        InterpolationAlpha = 1f;
        ActualRate = 0;
        physicsStep = (float)Clock.Step;
        Time.fixedDeltaTime = physicsStep;
    }

    void StepCore(bool full, bool capture)
    {
        Stepping = true;
        try
        {
            float dt = physicsStep;
            long t0 = Stopwatch.GetTimestamp();
            // Frame switches happen while the frame and the scene are at the same time.
            if (full && floatingOrigin != null)
                floatingOrigin.UpdateFrame();
            if (nBody != null)
                nBody.Step(Clock.Step, full);
            // Craft on rails (OrbitRails) advance with the orbits, also in orbit-only steps.
            OrbitStepped?.Invoke(Clock.Step, full);
            if (full)
            {
                long t1 = Stopwatch.GetTimestamp();
                if (floatingOrigin != null)
                    floatingOrigin.Tick();
                IReadOnlyList<PhysicsIsland> islands = PhysicsIsland.All;
                for (int i = 0; i < islands.Count; i++)
                    islands[i].Tick();
                long t2 = Stopwatch.GetTimestamp();
                GravityBody.ApplyAll();
                long t3 = Stopwatch.GetTimestamp();
                BeforePhysicsStep?.Invoke(dt);
                long t4 = Stopwatch.GetTimestamp();
                // A PhysX scene whose gravity bodies all sleep has nothing to move: skip it.
                // The step callbacks still run, so a driver can wake its vehicle.
                bool mainAwake = !SkipIdlePhysics || GravityBody.MarkAwakeScenes(islands);
                if (mainAwake)
                    Physics.Simulate(dt);
                else
                    IdleSteps++;
                long t5 = Stopwatch.GetTimestamp();
                for (int i = 0; i < islands.Count; i++)
                    if (!SkipIdlePhysics || islands[i].Awake)
                        islands[i].Simulate(dt);
                long t6 = Stopwatch.GetTimestamp();
                if (capture)
                    InterpolatedBody.CaptureAll();
                AfterPhysicsStep?.Invoke(dt);
                long t7 = Stopwatch.GetTimestamp();
                timings.steps++;
                timings.orbit += t1 - t0;
                timings.origin += t2 - t1;
                timings.gravity += t3 - t2;
                timings.before += t4 - t3;
                timings.physics += t5 - t4;
                timings.islands += t6 - t5;
                timings.after += t7 - t6;
            }
            Clock.Tick();
        }
        finally
        {
            Stepping = false;
        }
    }

    void OnEventsFired(System.Collections.Generic.IReadOnlyList<ClockEvent> events)
    {
        if (!logEvents)
            return;
        foreach (ClockEvent e in events)
            Debug.Log($"Clock event: {e}");
    }
}
