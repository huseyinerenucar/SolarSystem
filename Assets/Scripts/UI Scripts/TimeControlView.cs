using System;
using UnityEngine.UIElements;

/// <summary>
/// Connects the time panel of the main UI document to a <see cref="TimeControl"/>: the 1×,
/// 2×, 5× and custom speed buttons, the custom ceiling's − and + buttons, and the status
/// lines. The selected button pauses when pressed again; while paused it shows the pause
/// icon without its text. Outside UI mode only the selected button shows; the status lines
/// always show.
/// </summary>
public sealed class TimeControlView : IDisposable
{
    public const string RealTimeButtonName = "1xTimeSpeed_Button";
    public const string TwoButtonName = "2xTimeSpeed_Button";
    public const string FiveButtonName = "5xTimeSpeed_Button";
    public const string CustomButtonName = "CustomTimeSpeed_Button";
    public const string SlowerButtonName = "DecreaseCustomTimeSpeed_Button";
    public const string FasterButtonName = "IncreaseCustomTimeSpeed_Button";
    public const string PauseIconName = "PauseIcon";
    public const string StatusLabelName = "TimeStatus_Label";
    public const string EventLabelName = "TimeEvent_Label";

    /// <summary>USS classes: the selected speed, a paused selected speed, and a status line that warns.</summary>
    public const string ActiveClass = "active";
    public const string PausedClass = "paused";
    public const string WarningClass = "time-warning";

    /// <summary>
    /// The text of a paused button, a zero-width space. The icon is as tall as the button's
    /// line of text, so a button with no text at all would shrink to its padding and hide it.
    /// </summary>
    public const string PausedText = "\u200B";

    const string ImageClass = "unity-button__image";

    readonly TimeControl control;
    readonly Button[] speeds;
    readonly Background[] icons;
    readonly Background pauseIcon;
    readonly Button slower, faster;
    readonly TextElement status, eventLine;
    readonly Action[] presses;
    bool uiMode;

    public TimeControlView(VisualElement root, TimeControl control)
    {
        this.control = control ?? throw new ArgumentNullException(nameof(control));
        speeds = new[]
        {
            Find<Button>(root, RealTimeButtonName),
            Find<Button>(root, TwoButtonName),
            Find<Button>(root, FiveButtonName),
            Find<Button>(root, CustomButtonName),
        };
        slower = Find<Button>(root, SlowerButtonName);
        faster = Find<Button>(root, FasterButtonName);
        status = Find<TextElement>(root, StatusLabelName);
        eventLine = Find<TextElement>(root, EventLabelName);
        // The pause icon comes from a hidden button of the document, so the UXML owns every asset.
        pauseIcon = Find<Button>(root, PauseIconName).iconImage;

        icons = new Background[speeds.Length];
        presses = new Action[speeds.Length];
        for (int i = 0; i < speeds.Length; i++)
        {
            icons[i] = speeds[i].iconImage;
            var speed = (TimeSpeed)i;
            presses[i] = () => { control.Press(speed); Refresh(uiMode); };
            speeds[i].clicked += presses[i];
            // Space toggles the pause from the keyboard; a focused button would also take it as a click.
            speeds[i].focusable = false;
        }
        slower.focusable = false;
        faster.focusable = false;

        slower.clicked += OnSlower;
        faster.clicked += OnFaster;
        Refresh(false);
    }

    public void Dispose()
    {
        for (int i = 0; i < speeds.Length; i++)
            speeds[i].clicked -= presses[i];
        slower.clicked -= OnSlower;
        faster.clicked -= OnFaster;
    }

    public Button ButtonOf(TimeSpeed speed) => speeds[(int)speed];

    public Button SelectedButton => ButtonOf(control.Selected);

    public Background PauseIcon => pauseIcon;

    /// <summary>The icon a speed button shows now: its own, or the pause icon if it is selected and paused.</summary>
    public Background IconOf(TimeSpeed speed) =>
        speed == control.Selected && control.Paused ? pauseIcon : icons[(int)speed];

    /// <summary>Show the clock's state; call every frame (the clock can change without a click).</summary>
    public void Refresh(bool uiMode)
    {
        this.uiMode = uiMode;
        for (int i = 0; i < speeds.Length; i++)
        {
            var speed = (TimeSpeed)i;
            Button b = speeds[i];
            bool selected = speed == control.Selected;
            bool paused = selected && control.Paused;
            b.EnableInClassList(ActiveClass, selected);
            b.EnableInClassList(PausedClass, paused);
            Show(b, uiMode || selected);
            SetText(b, paused ? PausedText : control.LabelOf(speed));
            SetIcon(b, IconOf(speed));
        }
        Show(slower, uiMode);
        Show(faster, uiMode);
        slower.SetEnabled(control.CustomIndex > 0);
        faster.SetEnabled(control.CustomIndex < TimeControl.CustomRates.Length - 1);

        SetText(status, control.StatusLine);
        status.EnableInClassList(WarningClass, control.Limited);
        string events = control.EventLine;
        SetText(eventLine, events);
        Show(eventLine, events.Length > 0);
        eventLine.EnableInClassList(WarningClass, control.StoppedByEvents);
    }

    void OnSlower() { control.Slower(); Refresh(uiMode); }
    void OnFaster() { control.Faster(); Refresh(uiMode); }

    /// <summary>
    /// Sets a button's icon. <see cref="CustomIconButton"/> swaps the button's Image for a
    /// fitted element that draws its icon as a background once on a panel; before that the
    /// Image is still there.
    /// </summary>
    static void SetIcon(Button b, Background icon)
    {
        VisualElement image = b.Q(className: ImageClass);
        if (image is Image img)
        {
            if (img.sprite != icon.sprite)
                img.sprite = icon.sprite;
        }
        else if (image != null && image.style.backgroundImage.value != icon)
            image.style.backgroundImage = icon;
    }

    static void Show(VisualElement e, bool show)
    {
        DisplayStyle d = show ? DisplayStyle.Flex : DisplayStyle.None;
        if (e.style.display != d)
            e.style.display = d;
    }

    static void SetText(TextElement e, string text)
    {
        if (e.text != text)
            e.text = text;
    }

    static T Find<T>(VisualElement root, string name) where T : VisualElement =>
        root.Q<T>(name) ?? throw new ArgumentException($"The UI has no {typeof(T).Name} named {name}.");
}
