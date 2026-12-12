using UnityEngine;
using UnityEngine.UIElements;

[CreateAssetMenu(fileName = "ScriptableVariables", menuName = "Scriptable Objects/ScriptableVariables")]
public class ScriptableVariables : ScriptableObject
{
    public bool isUIMode = false;
    public StyleLength timeSpeedPanelWidth = new UnityEngine.UIElements.Length(StaticVariables.TimeSpeedPanelWidth, UnityEngine.UIElements.LengthUnit.Percent);
    public StyleLength timeSpeedPanelHeight = new UnityEngine.UIElements.Length(StaticVariables.TimeSpeedPanelHeight, UnityEngine.UIElements.LengthUnit.Percent);
    /// <summary>The clock rate the player asked for: 0 paused, 1 real time, else the fast-forward ceiling.</summary>
    public float currentTimeSpeed = 1;
}
