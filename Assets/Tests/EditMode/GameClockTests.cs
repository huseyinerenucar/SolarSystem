using System.Collections.Generic;
using NUnit.Framework;

public class GameClockTests
{
    const double Step = 0.02;

    static GameClock FastForwarding()
    {
        var clock = new GameClock(Step);
        clock.SetMode(ClockMode.FastForward);
        return clock;
    }

    static int TicksUntilEvent(GameClock clock, int limit)
    {
        for (int i = 1; i <= limit; i++)
            if (clock.Tick())
                return i;
        return -1;
    }

    [Test]
    public void TimeCountsWholeStepsWithoutDrift()
    {
        var clock = new GameClock(Step);
        for (int i = 0; i < 180000; i++)
            clock.Tick();
        Assert.AreEqual(3600.0, clock.Time, 1e-9);
    }

    [Test]
    public void ChangingTheStepKeepsTheTime()
    {
        var clock = new GameClock(Step);
        for (int i = 0; i < 10; i++)
            clock.Tick();
        clock.Step = 0.01;
        clock.Tick();
        Assert.AreEqual(0.21, clock.Time, 1e-12);
    }

    [Test]
    public void ScheduledEventFiresOnTheFirstBoundaryAtOrAfterIt()
    {
        var clock = FastForwarding();
        clock.Schedule("off grid", 10.005);
        Assert.AreEqual(501, TicksUntilEvent(clock, 1000), "10.005 s lies in step 501, ending at 10.02 s");
        Assert.AreEqual(ClockMode.Paused, clock.Mode);

        clock = FastForwarding();
        clock.Schedule("on grid", 10.0);
        Assert.AreEqual(500, TicksUntilEvent(clock, 1000));
    }

    [Test]
    public void EarliestOfCompetingEventsStopsFastForward()
    {
        var clock = FastForwarding();
        clock.Schedule("late", 40);
        double oxygen = 100;
        clock.AddMonitor("oxygen low", () => oxygen < 20);
        var reports = new List<string>();
        clock.EventsFired += events => { foreach (var e in events) reports.Add(e.Name); };

        int ticks = 0;
        while (clock.Mode == ClockMode.FastForward && ticks < 10000)
        {
            ticks++;
            oxygen = 100 - 80 * clock.Time / 25.01; // crosses 20 at 25.01 s, before "late"
            clock.Tick();
        }
        // The monitor sees the oxygen of the previous step, so it fires one step after the
        // crossing boundary at 25.02 s: at 25.04 s.
        Assert.AreEqual(new[] { "oxygen low" }, reports);
        Assert.AreEqual(25.04, clock.Time, 1e-9);
        Assert.AreEqual(ClockMode.Paused, clock.Mode);

        // Resuming does not fire the warning again while it holds; the scheduled event follows.
        clock.SetMode(ClockMode.FastForward);
        while (clock.Mode == ClockMode.FastForward && ticks < 10000)
        {
            ticks++;
            clock.Tick();
        }
        Assert.AreEqual(new[] { "oxygen low", "late" }, reports);
        Assert.AreEqual(40.0, clock.Time, 1e-9);
    }

    [Test]
    public void SameStepEventsAreOrderedByTimePriorityAndOrder()
    {
        var clock = FastForwarding();
        clock.Schedule("b", 0.015, priority: 1);
        clock.Schedule("c", 0.015, priority: 1);
        clock.Schedule("a", 0.015, priority: 0);
        clock.Schedule("first", 0.005, priority: 5);
        Assert.IsTrue(clock.Tick());
        var names = new List<string>();
        foreach (var e in clock.LastFired)
            names.Add(e.Name);
        Assert.AreEqual(new[] { "first", "a", "b", "c" }, names);
    }

    [Test]
    public void MonitorFiresWhenItBecomesTrue()
    {
        var clock = new GameClock(Step);
        bool warning = false;
        int fired = 0;
        clock.AddMonitor("warning", () => warning);
        clock.EventsFired += _ => fired++;
        clock.Tick();
        warning = true;
        clock.Tick();
        clock.Tick();
        Assert.AreEqual(1, fired, "a held warning fires once");
        warning = false;
        clock.Tick();
        warning = true;
        clock.Tick();
        Assert.AreEqual(2, fired, "it fires again after clearing");
    }

    [Test]
    public void CancelledEventDoesNotFire()
    {
        var clock = FastForwarding();
        ClockEvent e = clock.Schedule("cancelled", 0.1);
        clock.Cancel(e);
        Assert.AreEqual(-1, TicksUntilEvent(clock, 100));
        Assert.AreEqual(double.PositiveInfinity, clock.NextScheduledTime);
    }

    [Test]
    public void EventsDoNotPauseRealTime()
    {
        var clock = new GameClock(Step);
        clock.Schedule("note", 0.01);
        Assert.IsTrue(clock.Tick());
        Assert.AreEqual(ClockMode.RealTime, clock.Mode, "the player is driving: the clock keeps running");
    }

    [Test]
    public void TakingControlReturnsToRealTime()
    {
        var clock = FastForwarding();
        clock.TakeControl();
        Assert.AreEqual(ClockMode.RealTime, clock.Mode);
        clock.Pause();
        clock.TakeControl();
        Assert.AreEqual(ClockMode.RealTime, clock.Mode);
    }

    [Test]
    public void DueEventStopsBeforeAnotherStep()
    {
        var clock = FastForwarding();
        for (int i = 0; i < 5; i++)
            clock.Tick();
        clock.Schedule("already due", 0.05);
        Assert.IsTrue(clock.CheckDue());
        Assert.AreEqual(0.1, clock.Time, 1e-12);
        Assert.AreEqual(ClockMode.Paused, clock.Mode);
    }
}
