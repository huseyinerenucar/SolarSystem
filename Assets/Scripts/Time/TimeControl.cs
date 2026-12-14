using System;
using System.Collections.Generic;
using System.Globalization;

/// <summary>The player's speed buttons: real time, two fixed fast-forward ceilings and a custom one.</summary>
public enum TimeSpeed
{
    RealTime,
    Two,
    Five,
    Custom,
}

/// <summary>
/// The player's time controls over a <see cref="GameClock"/>. Each speed button selects a
/// speed: 1× is real time, the others fast-forward with that ceiling until an event stops
/// it. Pressing the selected button again pauses the clock, and again resumes it. Also
/// builds the status line the UI shows (clock, mode, the rate actually reached, and the
/// events that last fired). Pure C# so EditMode tests can drive it;
/// <see cref="TimeControlView"/> connects it to the UI.
/// </summary>
public sealed class TimeControl : IDisposable
{
    /// <summary>Ceilings the custom button steps through, simulated s per real s.</summary>
    public static readonly double[] CustomRates =
        { 7.5, 10, 20, 30, 40, 50, 75, 100, 200, 300, 400, 500, 750, 1000, 2000, 5000, 10000 };

    /// <summary>Fast-forward counts as budget-limited below this share of the ceiling.</summary>
    public const double LimitedFraction = 0.9;

    /// <summary>
    /// Real seconds after a mode or rate change before a shortfall counts: the measured rate
    /// is smoothed over about half a second and needs this long to catch up.
    /// </summary>
    public const double SettleSeconds = 1.5;

    readonly GameClock clock;
    readonly List<ClockEvent> lastEvents = new();
    int customIndex;
    bool userChange;
    bool stoppedByEvents;
    string notice;
    double sinceChange;

    public TimeControl(GameClock clock, double customRate = 10)
    {
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        customIndex = NearestCustomRate(customRate);
        clock.ModeChanged += OnModeChanged;
        clock.EventsFired += OnEventsFired;
        if (clock.Mode == ClockMode.FastForward)
            SelectFromRate(clock.FastForwardRate);
    }

    public void Dispose()
    {
        clock.ModeChanged -= OnModeChanged;
        clock.EventsFired -= OnEventsFired;
    }

    public GameClock Clock => clock;
    public ClockMode Mode => clock.Mode;
    public bool Paused => clock.Mode == ClockMode.Paused;

    /// <summary>The speed button that is selected; paused, it is the one that resumes.</summary>
    public TimeSpeed Selected { get; private set; } = TimeSpeed.RealTime;

    public int CustomIndex => customIndex;
    public double CustomRate => CustomRates[customIndex];

    /// <summary>The rate a speed button stands for: 1 for real time, else its ceiling.</summary>
    public double RateOf(TimeSpeed speed) => speed switch
    {
        TimeSpeed.RealTime => 1,
        TimeSpeed.Two => 2,
        TimeSpeed.Five => 5,
        _ => CustomRate,
    };

    /// <summary>The selected speed's rate.</summary>
    public double Rate => RateOf(Selected);

    /// <summary>What the clock runs at as the player asked for it: 0 paused, else the selected rate.</summary>
    public double RequestedRate => Paused ? 0 : Rate;

    /// <summary>The events of the last step on which any fired, until the player acts.</summary>
    public IReadOnlyList<ClockEvent> LastEvents => lastEvents;

    /// <summary>Did the last events stop fast-forward (rather than fire in real time)?</summary>
    public bool StoppedByEvents => stoppedByEvents;

    /// <summary>Is fast-forward running short of its ceiling because the frame budget ran out?</summary>
    public bool Limited { get; private set; }

    /// <summary>Did a step gate (terrain still baking) hold the last frame?</summary>
    public bool Held { get; private set; }

    /// <summary>The measured rate from the last <see cref="Update"/>.</summary>
    public double ActualRate { get; private set; }

    /// <summary>
    /// A speed button: selects and runs that speed, or on the selected button pauses and
    /// resumes.
    /// </summary>
    public void Press(TimeSpeed speed)
    {
        if (speed == Selected)
        {
            TogglePause();
            return;
        }
        Selected = speed;
        Run();
    }

    /// <summary>Pause, or resume the selected speed.</summary>
    public void TogglePause()
    {
        if (Paused)
            Run();
        else
            Apply(ClockMode.Paused);
    }

    public void Pause() => Apply(ClockMode.Paused);

    /// <summary>Next custom ceiling up; a running custom fast-forward takes it at once.</summary>
    public void Faster() => SetCustomIndex(customIndex + 1);

    /// <summary>Next custom ceiling down; a running custom fast-forward takes it at once.</summary>
    public void Slower() => SetCustomIndex(customIndex - 1);

    public void SetCustomIndex(int index)
    {
        index = Math.Clamp(index, 0, CustomRates.Length - 1);
        if (index == customIndex)
            return;
        customIndex = index;
        if (Selected == TimeSpeed.Custom)
        {
            clock.FastForwardRate = CustomRate;
            sinceChange = 0;
            Limited = false;
        }
    }

    /// <summary>
    /// Once per frame, after the simulation advanced: the rate it reached and whether a gate
    /// held it.
    /// </summary>
    public void Update(double realDeltaTime, double actualRate, bool held)
    {
        ActualRate = actualRate;
        Held = held;
        sinceChange += Math.Max(0, realDeltaTime);
        Limited = clock.Mode == ClockMode.FastForward && sinceChange >= SettleSeconds &&
                  actualRate < LimitedFraction * Rate;
    }

    /// <summary>Text of a speed button: "1x", "2x", "5x", the custom ceiling.</summary>
    public string LabelOf(TimeSpeed speed) => FormatButtonRate(RateOf(speed));

    /// <summary>One line: game time, then the mode with the reached rate if it falls short.</summary>
    public string StatusLine
    {
        get
        {
            string mode = clock.Mode switch
            {
                ClockMode.Paused => "Paused",
                ClockMode.RealTime => "1×",
                _ => Limited
                    ? $"{FormatRate(Rate)} (reached {FormatRate(ActualRate)}, frame budget)"
                    : FormatRate(Rate),
            };
            if (Held && clock.Mode != ClockMode.Paused)
                mode += " · waiting for terrain";
            return $"{FormatClock(clock.Time)} · {mode}";
        }
    }

    /// <summary>The last events, or empty: "Stopped: a, b" after fast-forward, else "Event: a".</summary>
    public string EventLine
    {
        get
        {
            if (lastEvents.Count == 0)
                return notice ?? "";
            var names = new List<string>(lastEvents.Count);
            foreach (ClockEvent e in lastEvents)
                names.Add(e.Name);
            return $"{(stoppedByEvents ? "Stopped" : "Event")}: {string.Join(", ", names)} at {FormatClock(lastEvents[0].Time)}";
        }
    }

    /// <summary>"Day 3 14:05:09": whole days since the clock's zero, then the time of day.</summary>
    public static string FormatClock(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds))
            return "—";
        long whole = (long)Math.Floor(Math.Max(0, seconds));
        long days = whole / 86400;
        long rest = whole % 86400;
        return string.Format(CultureInfo.InvariantCulture, "Day {0} {1:00}:{2:00}:{3:00}",
            days, rest / 3600, rest / 60 % 60, rest % 60);
    }

    /// <summary>"1000×", "7.5×", "0×": whole numbers without decimals.</summary>
    public static string FormatRate(double rate) => RateNumber(rate) + "×";

    /// <summary>The speed buttons' style: "10x".</summary>
    public static string FormatButtonRate(double rate) => RateNumber(rate) + "x";

    static string RateNumber(double rate)
    {
        rate = Math.Max(0, rate);
        return rate >= 100 || Math.Abs(rate - Math.Round(rate)) < 0.05
            ? Math.Round(rate).ToString("0", CultureInfo.InvariantCulture)
            : rate.ToString("0.#", CultureInfo.InvariantCulture);
    }

    static int NearestCustomRate(double rate)
    {
        rate = Math.Max(rate, 1e-9);
        int best = 0;
        for (int i = 1; i < CustomRates.Length; i++)
            if (Math.Abs(Math.Log(CustomRates[i] / rate)) < Math.Abs(Math.Log(CustomRates[best] / rate)))
                best = i;
        return best;
    }

    /// <summary>A fast-forward the player did not start (a load): the button that matches it.</summary>
    void SelectFromRate(double rate)
    {
        if (rate == 2)
            Selected = TimeSpeed.Two;
        else if (rate == 5)
            Selected = TimeSpeed.Five;
        else
        {
            Selected = TimeSpeed.Custom;
            customIndex = NearestCustomRate(rate);
        }
    }

    void Run()
    {
        if (Selected == TimeSpeed.RealTime)
        {
            Apply(ClockMode.RealTime);
            return;
        }
        clock.FastForwardRate = Rate;
        Apply(ClockMode.FastForward);
        sinceChange = 0;
        Limited = false;
    }

    /// <summary>
    /// A one-line note for the player ("Saved", "Load failed: …"), shown where events are until
    /// the next speed change or event.
    /// </summary>
    public void Notify(string text) => notice = string.IsNullOrEmpty(text) ? null : text;

    /// <summary>The note from <see cref="Notify"/>, or null.</summary>
    public string Notice => notice;

    void Apply(ClockMode mode)
    {
        notice = null;
        lastEvents.Clear();
        stoppedByEvents = false;
        userChange = true;
        try
        {
            clock.SetMode(mode);
        }
        finally
        {
            userChange = false;
        }
    }

    void OnModeChanged(ClockMode old, ClockMode mode)
    {
        sinceChange = 0;
        Limited = false;
        if (userChange)
            return;
        // The clock pauses fast-forward itself just before it reports the events.
        if (old == ClockMode.FastForward && mode == ClockMode.Paused)
            stoppedByEvents = true;
        if (mode == ClockMode.RealTime)
        {
            // A vehicle taking control: 1× is selected and the notice goes.
            Selected = TimeSpeed.RealTime;
            lastEvents.Clear();
            stoppedByEvents = false;
        }
        else if (mode == ClockMode.FastForward)
            SelectFromRate(clock.FastForwardRate);
    }

    void OnEventsFired(IReadOnlyList<ClockEvent> events)
    {
        // A pause the events caused reports them as the stop; events in real time are notes.
        bool stop = stoppedByEvents && clock.Mode == ClockMode.Paused;
        notice = null;
        lastEvents.Clear();
        lastEvents.AddRange(events);
        stoppedByEvents = stop;
    }
}
