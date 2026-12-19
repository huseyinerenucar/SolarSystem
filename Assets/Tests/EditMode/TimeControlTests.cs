using NUnit.Framework;
using UnityEditor;
using UnityEngine.UIElements;

public class TimeControlTests
{
    const double Step = 0.02;
    const string MainUxml = "Assets/UI/UIDocument_Main.uxml";

    static int TicksUntilEvent(GameClock clock, int limit)
    {
        for (int i = 1; i <= limit; i++)
            if (clock.Tick())
                return i;
        return -1;
    }

    [Test]
    public void SpeedButtonsSetTheClockMode()
    {
        var clock = new GameClock(Step);
        using var control = new TimeControl(clock, 100);
        Assert.AreEqual(ClockMode.RealTime, clock.Mode);
        Assert.AreEqual(TimeSpeed.RealTime, control.Selected);

        control.Press(TimeSpeed.Five);
        Assert.AreEqual(ClockMode.FastForward, clock.Mode);
        Assert.AreEqual(5, clock.FastForwardRate);
        control.Press(TimeSpeed.Custom);
        Assert.AreEqual(100, clock.FastForwardRate);
        Assert.AreEqual(100, control.RequestedRate);
        control.Press(TimeSpeed.RealTime);
        Assert.AreEqual(ClockMode.RealTime, clock.Mode);
        Assert.AreEqual(1, control.RequestedRate);
    }

    [Test]
    public void PressingTheSelectedButtonPausesAndResumes()
    {
        var clock = new GameClock(Step);
        using var control = new TimeControl(clock);
        control.Press(TimeSpeed.RealTime);
        Assert.AreEqual(ClockMode.Paused, clock.Mode, "1x was already selected.");
        Assert.AreEqual(0, control.RequestedRate);
        control.Press(TimeSpeed.RealTime);
        Assert.AreEqual(ClockMode.RealTime, clock.Mode);

        control.Press(TimeSpeed.Two);
        control.Press(TimeSpeed.Two);
        Assert.AreEqual(ClockMode.Paused, clock.Mode);
        Assert.AreEqual(TimeSpeed.Two, control.Selected, "Paused, the button stays selected.");

        // Another button while paused runs that speed.
        control.Press(TimeSpeed.Five);
        Assert.AreEqual(ClockMode.FastForward, clock.Mode);
        Assert.AreEqual(5, clock.FastForwardRate);

        control.TogglePause();
        control.TogglePause();
        Assert.AreEqual(ClockMode.FastForward, clock.Mode);
        Assert.AreEqual(5, clock.FastForwardRate);
    }

    [Test]
    public void CustomRateStepsClampAndReachARunningClock()
    {
        var clock = new GameClock(Step);
        using var control = new TimeControl(clock, 1000);
        Assert.AreEqual(1000, control.CustomRate);
        control.Press(TimeSpeed.Custom);
        control.Faster();
        Assert.AreEqual(2000, clock.FastForwardRate);
        for (int i = 0; i < 30; i++)
            control.Faster();
        Assert.AreEqual(TimeControl.CustomRates[^1], control.Rate);
        for (int i = 0; i < 30; i++)
            control.Slower();
        Assert.AreEqual(TimeControl.CustomRates[0], clock.FastForwardRate);
        Assert.AreEqual(ClockMode.FastForward, clock.Mode, "Changing the ceiling keeps the mode.");

        control.Press(TimeSpeed.Two);
        control.Faster();
        Assert.AreEqual(2, clock.FastForwardRate, "Only a running custom speed takes a new ceiling.");
        Assert.AreEqual(10, control.CustomRate);
    }

    [Test]
    public void StartRateSnapsToTheNearestStep()
    {
        using var a = new TimeControl(new GameClock(Step), 9);
        Assert.AreEqual(10, a.CustomRate);
        using var b = new TimeControl(new GameClock(Step), 800);
        Assert.AreEqual(750, b.CustomRate);
    }

    [Test]
    public void EventThatStopsFastForwardIsReportedUntilThePlayerActs()
    {
        var clock = new GameClock(Step);
        using var control = new TimeControl(clock);
        clock.Schedule("Delivery due", 1.0);
        control.Press(TimeSpeed.Custom);
        Assert.AreEqual(50, TicksUntilEvent(clock, 1000));

        Assert.AreEqual(ClockMode.Paused, clock.Mode);
        Assert.IsTrue(control.StoppedByEvents);
        Assert.AreEqual("Stopped: Delivery due at Day 0 00:00:01", control.EventLine);
        StringAssert.Contains("Paused", control.StatusLine);

        // Resuming goes back to fast-forward and clears the notice.
        control.TogglePause();
        Assert.AreEqual(ClockMode.FastForward, clock.Mode);
        Assert.AreEqual("", control.EventLine);
        Assert.IsFalse(control.StoppedByEvents);
    }

    [Test]
    public void EventInRealTimeIsANoteNotAStop()
    {
        var clock = new GameClock(Step);
        using var control = new TimeControl(clock);
        bool low = false;
        clock.AddMonitor("Oxygen low", () => low);
        clock.Tick();
        low = true;
        Assert.IsTrue(clock.Tick());
        Assert.AreEqual(ClockMode.RealTime, clock.Mode);
        Assert.IsFalse(control.StoppedByEvents);
        StringAssert.StartsWith("Event: Oxygen low", control.EventLine);
    }

    [Test]
    public void NoticeShowsUntilTheNextSpeedChangeOrEvent()
    {
        var clock = new GameClock(Step);
        using var control = new TimeControl(clock);
        control.Notify("Saved (12 KiB)");
        Assert.AreEqual("Saved (12 KiB)", control.EventLine);
        control.Press(TimeSpeed.Two);
        Assert.AreEqual("", control.EventLine, "a speed change clears the notice");
        Assert.IsNull(control.Notice);

        control.Notify("Loaded");
        clock.Schedule("Delivery due", 0.1);
        TicksUntilEvent(clock, 100);
        StringAssert.StartsWith("Stopped: Delivery due", control.EventLine, "an event replaces the notice");
        control.TogglePause();
        Assert.AreEqual("", control.EventLine, "the notice does not come back after the event line clears");

        control.Notify("x");
        control.Notify(null);
        Assert.AreEqual("", control.EventLine);
    }

    [Test]
    public void TakingControlClearsTheStopNotice()
    {
        var clock = new GameClock(Step);
        using var control = new TimeControl(clock);
        clock.Schedule("Warning", 0.1);
        control.Press(TimeSpeed.Five);
        TicksUntilEvent(clock, 100);
        Assert.IsNotEmpty(control.EventLine);
        clock.TakeControl();
        Assert.IsEmpty(control.EventLine);
        Assert.AreEqual(TimeSpeed.RealTime, control.Selected);
    }

    [Test]
    public void ShortfallCountsOnlyAfterTheRateSettles()
    {
        var clock = new GameClock(Step);
        using var control = new TimeControl(clock, 1000);
        control.Press(TimeSpeed.Custom);
        control.Update(0.5, 100, false);
        Assert.IsFalse(control.Limited, "The measured rate is still ramping up.");
        control.Update(1.0, 100, false);
        Assert.IsTrue(control.Limited);
        StringAssert.Contains("1000× (reached 100×, frame budget)", control.StatusLine);

        control.Update(0.1, 950, false);
        Assert.IsFalse(control.Limited, "Within 10 % of the ceiling.");

        control.Slower();
        control.Update(0.1, 100, false);
        Assert.IsFalse(control.Limited, "A new ceiling settles again.");

        control.Press(TimeSpeed.RealTime);
        control.Update(5, 0.2, false);
        Assert.IsFalse(control.Limited, "Only fast-forward can fall short.");
    }

    [Test]
    public void HeldStepsShowAsWaitingForTerrain()
    {
        var clock = new GameClock(Step);
        using var control = new TimeControl(clock);
        control.Update(0.016, 0, true);
        StringAssert.EndsWith("1× · waiting for terrain", control.StatusLine);
        control.Pause();
        StringAssert.EndsWith("Paused", control.StatusLine);
    }

    [Test]
    public void ClockAndRateFormats()
    {
        Assert.AreEqual("Day 0 00:00:00", TimeControl.FormatClock(0));
        Assert.AreEqual("Day 0 00:00:59", TimeControl.FormatClock(59.99));
        Assert.AreEqual("Day 3 14:05:09", TimeControl.FormatClock(3 * 86400 + 14 * 3600 + 5 * 60 + 9));
        Assert.AreEqual("1000×", TimeControl.FormatRate(1000));
        Assert.AreEqual("340×", TimeControl.FormatRate(339.6));
        Assert.AreEqual("7.5×", TimeControl.FormatRate(7.5));
        Assert.AreEqual("0×", TimeControl.FormatRate(-1));
        Assert.AreEqual("7.5x", TimeControl.FormatButtonRate(7.5));
        Assert.AreEqual("10x", TimeControl.FormatButtonRate(10));
    }

    static VisualElement MainUI()
    {
        var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(MainUxml);
        Assert.IsNotNull(tree, MainUxml);
        return tree.Instantiate();
    }

    [Test]
    public void DrivingPanelIsHiddenWithoutAVehicle()
    {
        VisualElement root = MainUI();
        var view = new DriveView(root);
        view.Refresh(null);
        Assert.AreEqual(DisplayStyle.None, root.Q("Drive_Panel").style.display.value);
        Assert.AreEqual(DisplayStyle.None, root.Q("NoSignal_Overlay").style.display.value);
    }

    [Test]
    public void ViewShowsOnlyTheSelectedSpeedOutsideUIMode()
    {
        var clock = new GameClock(Step);
        using var control = new TimeControl(clock, 1000);
        VisualElement root = MainUI();
        using var view = new TimeControlView(root, control);
        var one = view.ButtonOf(TimeSpeed.RealTime);
        var five = view.ButtonOf(TimeSpeed.Five);
        var custom = view.ButtonOf(TimeSpeed.Custom);
        var faster = root.Q<Button>(TimeControlView.FasterButtonName);

        view.Refresh(false);
        Assert.IsTrue(one.ClassListContains(TimeControlView.ActiveClass));
        Assert.AreEqual(DisplayStyle.Flex, one.style.display.value);
        Assert.AreEqual(DisplayStyle.None, five.style.display.value);
        Assert.AreEqual(DisplayStyle.None, faster.style.display.value);
        Assert.AreEqual("1x", one.text);
        Assert.AreEqual("1000x", custom.text);

        control.Press(TimeSpeed.Five);
        view.Refresh(false);
        Assert.AreSame(five, view.SelectedButton);
        Assert.IsFalse(one.ClassListContains(TimeControlView.ActiveClass));
        Assert.AreEqual(DisplayStyle.None, one.style.display.value);
        Assert.AreEqual(DisplayStyle.Flex, five.style.display.value);

        view.Refresh(true);
        foreach (string name in new[] { TimeControlView.RealTimeButtonName, TimeControlView.TwoButtonName,
                     TimeControlView.FiveButtonName, TimeControlView.CustomButtonName,
                     TimeControlView.SlowerButtonName, TimeControlView.FasterButtonName })
            Assert.AreEqual(DisplayStyle.Flex, root.Q<Button>(name).style.display.value, name);
        Assert.IsFalse(one.focusable, "Space would click a focused button as well as toggle the pause.");
    }

    [Test]
    public void PausedButtonShowsThePauseIconWithoutText()
    {
        var clock = new GameClock(Step);
        using var control = new TimeControl(clock);
        VisualElement root = MainUI();
        using var view = new TimeControlView(root, control);
        var one = view.ButtonOf(TimeSpeed.RealTime);
        Assert.IsNotNull(view.PauseIcon.sprite, "The document carries the pause icon.");
        Background play = view.IconOf(TimeSpeed.RealTime);
        Assert.AreNotEqual(view.PauseIcon, play);

        // A click on the selected 1x button pauses.
        using (var click = ClickEvent.GetPooled())
            typeof(Clickable).GetMethod("Invoke", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .Invoke(one.clickable, new object[] { click });
        Assert.AreEqual(ClockMode.Paused, clock.Mode);
        Assert.AreEqual(TimeControlView.PausedText, one.text);
        Assert.IsTrue(one.ClassListContains(TimeControlView.PausedClass));
        Assert.AreEqual(view.PauseIcon, view.IconOf(TimeSpeed.RealTime));
        Assert.AreEqual(view.PauseIcon.sprite, one.Q<Image>(className: "unity-button__image").sprite);

        control.TogglePause();
        view.Refresh(false);
        Assert.AreEqual("1x", one.text);
        Assert.IsFalse(one.ClassListContains(TimeControlView.PausedClass));
        Assert.AreEqual(play.sprite, one.Q<Image>(className: "unity-button__image").sprite);
    }

    [Test]
    public void ViewShowsStatusAndStopNotice()
    {
        var clock = new GameClock(Step);
        using var control = new TimeControl(clock, 100);
        VisualElement root = MainUI();
        using var view = new TimeControlView(root, control);
        var status = root.Q<Label>(TimeControlView.StatusLabelName);
        var events = root.Q<Label>(TimeControlView.EventLabelName);

        view.Refresh(false);
        Assert.AreEqual("Day 0 00:00:00 · 1×", status.text);
        Assert.AreEqual(DisplayStyle.None, events.style.display.value);

        clock.Schedule("Oxygen low", 0.5);
        control.Press(TimeSpeed.Custom);
        TicksUntilEvent(clock, 100);
        view.Refresh(false);
        Assert.AreEqual("Day 0 00:00:00 · Paused", status.text);
        Assert.AreEqual(DisplayStyle.Flex, events.style.display.value);
        Assert.AreEqual("Stopped: Oxygen low at Day 0 00:00:00", events.text);
        Assert.IsTrue(events.ClassListContains(TimeControlView.WarningClass));
        var custom = view.ButtonOf(TimeSpeed.Custom);
        Assert.AreSame(custom, view.SelectedButton, "The stopped speed stays selected, paused.");
        Assert.AreEqual(TimeControlView.PausedText, custom.text);
    }
}
