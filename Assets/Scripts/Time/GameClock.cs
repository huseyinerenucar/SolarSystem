using System;
using System.Collections.Generic;

/// <summary>How the company clock advances.</summary>
public enum ClockMode
{
    /// <summary>Nothing advances.</summary>
    Paused,
    /// <summary>One simulated second per real second; the mode while the player drives.</summary>
    RealTime,
    /// <summary>
    /// As many unmodified physics steps as the frame budget allows, up to
    /// <see cref="GameClock.FastForwardRate"/>, until an event stops it.
    /// </summary>
    FastForward,
}

/// <summary>Something that stopped the clock: a scheduled time or a monitored condition.</summary>
public sealed class ClockEvent
{
    public string Name { get; }
    /// <summary>Time the event was due; for a monitor, the step at which its condition held.</summary>
    public double Time { get; internal set; }
    /// <summary>Among events on the same step, the lower value is reported first.</summary>
    public int Priority { get; }
    internal readonly long sequence;
    internal bool cancelled;

    internal ClockEvent(string name, double time, int priority, long sequence)
    {
        Name = name;
        Time = time;
        Priority = priority;
        this.sequence = sequence;
    }

    public override string ToString() => $"{Name} at {NBodySimulation.FormatTime(Time)}";
}

/// <summary>
/// The company clock: simulated seconds since the start, the clock mode, and the events that
/// stop fast-forward. Time advances only in whole physics steps of <see cref="Step"/> seconds
/// (see <see cref="SimulationLoop"/>), counted as an integer so a long run does not drift.
///
/// A scheduled event fires at the first step boundary at or after its time; a monitor is a
/// condition tested after every step, firing when it becomes true. When several fire on one step, all are reported, ordered
/// by time, then priority, then the order they were added; the clock leaves fast-forward on
/// the first. Pure C#: tested in EditMode.
/// </summary>
public sealed class GameClock
{
    sealed class Monitor
    {
        public readonly string name;
        public readonly int priority;
        public readonly Func<bool> condition;
        public readonly long sequence;
        public bool held;
        public Monitor(string name, int priority, Func<bool> condition, long sequence)
        {
            this.name = name;
            this.priority = priority;
            this.condition = condition;
            this.sequence = sequence;
        }
    }

    readonly List<ClockEvent> scheduled = new();
    readonly List<Monitor> monitors = new();
    readonly List<ClockEvent> fired = new();
    long sequence;

    double epoch;
    long ticks;
    double step;

    public GameClock(double step, double startTime = 0)
    {
        if (!(step > 0))
            throw new ArgumentOutOfRangeException(nameof(step));
        this.step = step;
        epoch = startTime;
    }

    /// <summary>Simulated seconds.</summary>
    public double Time => epoch + ticks * step;

    /// <summary>Physics step, seconds. Changing it starts a new tick count at the current time.</summary>
    public double Step
    {
        get => step;
        set
        {
            if (!(value > 0))
                throw new ArgumentOutOfRangeException(nameof(value));
            epoch = Time;
            ticks = 0;
            step = value;
        }
    }

    public ClockMode Mode { get; private set; } = ClockMode.RealTime;

    /// <summary>Fast-forward ceiling, simulated seconds per real second.</summary>
    public double FastForwardRate { get; set; } = 1000;

    /// <summary>Events of the last step that fired, in report order. Empty if none.</summary>
    public IReadOnlyList<ClockEvent> LastFired => fired;

    /// <summary>Raised when the mode changes (old, new).</summary>
    public event Action<ClockMode, ClockMode> ModeChanged;

    /// <summary>Raised once per step on which events fired, with them in report order.</summary>
    public event Action<IReadOnlyList<ClockEvent>> EventsFired;

    public void SetMode(ClockMode mode)
    {
        if (mode == Mode)
            return;
        ClockMode old = Mode;
        Mode = mode;
        ModeChanged?.Invoke(old, mode);
    }

    public void Pause() => SetMode(ClockMode.Paused);

    /// <summary>The player took control of a vehicle: real time, whatever the mode was.</summary>
    public void TakeControl() => SetMode(ClockMode.RealTime);

    public ClockEvent Schedule(string name, double time, int priority = 0)
    {
        var e = new ClockEvent(name, time, priority, sequence++);
        scheduled.Add(e);
        return e;
    }

    public void Cancel(ClockEvent e)
    {
        if (e != null)
            e.cancelled = true;
    }

    /// <summary>
    /// A condition tested after every step. It fires on the step it becomes true, so a
    /// warning that is still active does not stop the clock again when fast-forward resumes.
    /// A condition already true when added fires on the next step.
    /// </summary>
    public void AddMonitor(string name, Func<bool> condition, int priority = 0) =>
        monitors.Add(new Monitor(name, priority, condition, sequence++));

    public void RemoveMonitor(string name) => monitors.RemoveAll(m => m.name == name);

    /// <summary>Time of the earliest pending scheduled event, or +infinity.</summary>
    public double NextScheduledTime
    {
        get
        {
            double next = double.PositiveInfinity;
            foreach (ClockEvent e in scheduled)
                if (!e.cancelled && e.Time < next)
                    next = e.Time;
            return next;
        }
    }

    /// <summary>
    /// Count one step as done and test the events. Returns true if any fired; fast-forward
    /// then stops (the clock pauses). The caller has already advanced the simulation by
    /// <see cref="Step"/>.
    /// </summary>
    public bool Tick()
    {
        ticks++;
        return CheckEvents();
    }

    /// <summary>
    /// Count several steps at once, when nothing in the scene needs physics (orbit-only
    /// fast-forward). The caller keeps the batch short of <see cref="NextScheduledTime"/>.
    /// Returns true if an event fired.
    /// </summary>
    public bool TickMany(long steps)
    {
        ticks += steps;
        return CheckEvents();
    }

    /// <summary>
    /// Test the events without counting a step: one already due when fast-forward starts
    /// stops it before another step. Returns true if any fired.
    /// </summary>
    public bool CheckDue() => CheckEvents();

    bool CheckEvents()
    {
        fired.Clear();
        double now = Time;
        // A scheduled time on a step boundary fires on that step even if the tick sum
        // rounds just below it.
        double due = now + step * 1e-6;
        for (int i = scheduled.Count - 1; i >= 0; i--)
        {
            ClockEvent e = scheduled[i];
            if (e.cancelled)
            {
                scheduled.RemoveAt(i);
                continue;
            }
            if (e.Time <= due)
            {
                fired.Add(e);
                scheduled.RemoveAt(i);
            }
        }
        foreach (Monitor m in monitors)
        {
            bool holds = m.condition();
            if (holds && !m.held)
                fired.Add(new ClockEvent(m.name, now, m.priority, m.sequence));
            m.held = holds;
        }

        if (fired.Count == 0)
            return false;

        fired.Sort((a, b) =>
        {
            int c = a.Time.CompareTo(b.Time);
            if (c != 0)
                return c;
            c = a.Priority.CompareTo(b.Priority);
            return c != 0 ? c : a.sequence.CompareTo(b.sequence);
        });
        if (Mode == ClockMode.FastForward)
            SetMode(ClockMode.Paused);
        EventsFired?.Invoke(fired);
        return true;
    }
}
