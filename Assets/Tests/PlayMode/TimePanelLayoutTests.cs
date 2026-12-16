#if UNITY_EDITOR
using System;
using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

/// <summary>Lays the main UI document out on a real panel and measures the speed buttons.</summary>
public class TimePanelLayoutTests
{
    GameObject host;
    ScriptableVariables variables;
    GameClock clock;
    TimeControl control;
    TimeControlView view;

    [TearDown]
    public void TearDown()
    {
        view?.Dispose();
        control?.Dispose();
        if (host != null)
            Object.DestroyImmediate(host);
        if (variables != null)
            Object.DestroyImmediate(variables);
    }

    /// <summary>
    /// The pause icon is as tall as the icon it replaces and the button keeps its height,
    /// both when only the selected button shows and in UI mode.
    /// </summary>
    [UnityTest]
    public IEnumerator PausedButtonKeepsItsIconHeight([Values] bool uiMode)
    {
        host = new GameObject("UI");
        host.SetActive(false);
        var document = host.AddComponent<UIDocument>();
        document.panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/UI/UIPanelSettings_Main.asset");
        document.visualTreeAsset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/UI/UIDocument_Main.uxml");
        host.SetActive(true);
        VisualElement root = document.rootVisualElement;

        // The panel's size for each mode, as FreeCamera sets it.
        variables = ScriptableObject.CreateInstance<ScriptableVariables>();
        variables.isUIMode = uiMode;
        if (!uiMode)
        {
            variables.timeSpeedPanelWidth = new Length(StaticVariables.TimeSpeedPanelWidth / 3, LengthUnit.Percent);
            variables.timeSpeedPanelHeight = new Length(StaticVariables.TimeSpeedPanelHeight / 2, LengthUnit.Percent);
        }
        root.Q("VisualElement").dataSource = variables;

        clock = new GameClock(0.02);
        control = new TimeControl(clock);
        view = new TimeControlView(root, control);

        foreach (TimeSpeed speed in Enum.GetValues(typeof(TimeSpeed)))
        {
            if (control.Selected != speed)
                control.Press(speed);
            if (control.Paused)
                control.TogglePause();
            view.Refresh(uiMode);
            yield return Settle();
            Button button = view.ButtonOf(speed);
            float height = button.layout.height, icon = IconOf(button).layout.height;
            Assert.Greater(icon, 5f, $"{speed}: no icon while running");

            control.Pause();
            view.Refresh(uiMode);
            yield return Settle();
            Assert.AreEqual(height, button.layout.height, 0.5f, $"{speed}: button height paused");
            Assert.AreEqual(icon, IconOf(button).layout.height, 0.5f, $"{speed}: icon height paused");
            Assert.Greater(IconOf(button).layout.width, 5f, $"{speed}: icon width paused");
        }
    }

    static VisualElement IconOf(Button button) => button.Q(className: "unity-button__image");

    // The icon swap and its fit run on the panel's scheduler, some up to 0.1 s later.
    static IEnumerator Settle()
    {
        double end = Time.realtimeSinceStartupAsDouble + 0.3;
        while (Time.realtimeSinceStartupAsDouble < end)
            yield return null;
    }
}
#endif
