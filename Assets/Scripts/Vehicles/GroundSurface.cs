using UnityEngine;

/// <summary>
/// The soil of the colliders under this object (a rock, a landing pad, a test slab). Ground
/// without one is the vehicle's <see cref="SuspensionVehicle.defaultSoil"/>, lunar regolith
/// unless set, so the streamed Moon terrain needs no component.
/// </summary>
public class GroundSurface : MonoBehaviour
{
    public Soil soil = Soil.LunarRegolith;
}
