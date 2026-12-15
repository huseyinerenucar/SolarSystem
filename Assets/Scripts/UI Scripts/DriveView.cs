using System;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// The driving panel: the vehicle, its speed, brake and radio link, and the keys. Over an
/// unmanned vehicle without a link it covers the view: its camera's picture comes by radio too.
/// </summary>
public class DriveView
{
    const string WarningClass = "time-warning";

    readonly VisualElement panel, noSignal;
    readonly Label title, state, keys;

    public DriveView(VisualElement root)
    {
        panel = Find<VisualElement>(root, "Drive_Panel");
        noSignal = Find<VisualElement>(root, "NoSignal_Overlay");
        title = Find<Label>(root, "DriveTitle_Label");
        state = Find<Label>(root, "DriveState_Label");
        keys = Find<Label>(root, "DriveKeys_Label");
        Refresh(null);
    }

    static T Find<T>(VisualElement root, string name) where T : VisualElement =>
        root.Q<T>(name) ?? throw new InvalidOperationException($"UI document has no {typeof(T).Name} '{name}'.");

    /// <summary>Show the station the player operates, or nothing; call every frame.</summary>
    public void Refresh(DriveStation station)
    {
        bool driving = station != null;
        Show(panel, driving);
        Show(noSignal, driving && !station.InControl);
        if (!driving)
            return;
        Set(title, station.mode == DriveMode.Seat ? $"{station.displayName} · seat" : $"{station.displayName} · remote");
        Set(state, StateLine(station));
        state.EnableInClassList(WarningClass, station.Link != LinkState.Good);
        Set(keys, "W/S drive · A/D steer · B brake · Tab next · F leave");
    }

    /// <summary>Speed, brake and link, as shown in the panel.</summary>
    public static string StateLine(DriveStation station)
    {
        float speed = station.ForwardSpeed;
        string line = $"{Mathf.Abs(speed):F1} m/s";
        if (speed < -0.05f)
            line += " · reverse";
        if (station.ParkingBrake)
            line += " · parking brake";
        if (station.mode == DriveMode.Remote)
            line += station.Link switch
            {
                LinkState.Good => " · signal good",
                LinkState.Weak => " · signal weak",
                _ => " · no signal",
            };
        return line;
    }

    static void Set(Label label, string text)
    {
        if (label.text != text)
            label.text = text;
    }

    static void Show(VisualElement e, bool on) => e.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
}
