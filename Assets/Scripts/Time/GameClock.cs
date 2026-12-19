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
    readonly Dictionary<string, (bool held, long sequence)> loadedMonitors = new();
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
    public void AddMonitor(string name, Func<bool> condition, int priority = 0)
    {
        // After a load the owner registers its monitor again; it keeps the saved edge state,
        // so a warning that held when saved does not fire again, and its saved place in the
        // report order.
        Monitor m;
        if (loadedMonitors.TryGetValue(name, out (bool held, long sequence) saved))
        {
            m = new Monitor(name, priority, condition, saved.sequence) { held = saved.held };
            loadedMonitors.Remove(name);
        }
        else
            m = new Monitor(name, priority, condition, sequence++);
        monitors.Add(m);
    }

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

    /// <summary>
    /// Whether a scheduled time has come: the rule scheduled events fire by, for work that ends
    /// with its event. A time on a step boundary is due on that step even if the tick sum rounds
    /// just below it.
    /// </summary>
    public bool IsDue(double time) => time <= Time + step * 1e-6;

    /// <summary>Pending scheduled events, in the order they were added.</summary>
    public IEnumerable<ClockEvent> Scheduled
    {
        get
        {
            foreach (ClockEvent e in scheduled)
                if (!e.cancelled)
                    yield return e;
        }
    }

    /// <summary>
    /// Time, mode, pending events and each monitor's edge state. Monitors are code: their
    /// owners add them again after a load, by the same name.
    /// </summary>
    public void Write(SaveWriter w)
    {
        w.Write(epoch);
        w.Write(ticks);
        w.Write(step);
        w.Write((int)Mode);
        w.Write(FastForwardRate);
        w.Write(sequence);
        var pending = new List<ClockEvent>(Scheduled);
        pending.Sort((a, b) => a.sequence.CompareTo(b.sequence));
        w.Write(pending.Count);
        foreach (ClockEvent e in pending)
        {
            w.Write(e.Name);
            w.Write(e.Time);
            w.Write(e.Priority);
            w.Write(e.sequence);
        }
        w.Write(monitors.Count);
        foreach (Monitor m in monitors)
        {
            w.Write(m.name);
            w.Write(m.held);
            w.Write(m.sequence);
        }
    }

    /// <summary>
    /// Replace the clock's state with a saved one. Scheduled events become new objects (find
    /// them in <see cref="Scheduled"/>); monitors already added keep their conditions and take
    /// the saved edge state; the rest take it when they are added again. Raises
    /// <see cref="ModeChanged"/> if the mode differs.
    /// </summary>
    public void Read(SaveReader r)
    {
        epoch = r.ReadDouble();
        ticks = r.ReadLong();
        step = r.ReadDouble();
        var mode = (ClockMode)r.ReadInt();
        FastForwardRate = r.ReadDouble();
        sequence = r.ReadLong();
        scheduled.Clear();
        fired.Clear();
        int count = r.ReadInt();
        for (int i = 0; i < count; i++)
        {
            string name = r.ReadString();
            double time = r.ReadDouble();
            int priority = r.ReadInt();
            long seq = r.ReadLong();
            scheduled.Add(new ClockEvent(name, time, priority, seq));
        }
        loadedMonitors.Clear();
        int monitorCount = r.ReadInt();
        for (int i = 0; i < monitorCount; i++)
        {
            string name = r.ReadString();
            bool held = r.ReadBool();
            loadedMonitors[name] = (held, r.ReadLong());
        }
        // Monitors already added are rebuilt with their saved edge state and order; one the
        // save does not know starts clear.
        for (int i = 0; i < monitors.Count; i++)
        {
            Monitor m = monitors[i];
            if (loadedMonitors.TryGetValue(m.name, out (bool held, long sequence) saved))
            {
                monitors[i] = new Monitor(m.name, m.priority, m.condition, saved.sequence) { held = saved.held };
                loadedMonitors.Remove(m.name);
            }
            else
                m.held = false;
        }
        SetMode(mode);
    }

    bool CheckEvents()
    {
        fired.Clear();
        double now = Time;
        for (int i = scheduled.Count - 1; i >= 0; i--)
        {
            ClockEvent e = scheduled[i];
            if (e.cancelled)
            {
                scheduled.RemoveAt(i);
                continue;
            }
            if (IsDue(e.Time))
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
