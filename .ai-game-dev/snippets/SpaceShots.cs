using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

public static class SpaceShots
{
    public static CelestialBody Body(string name) =>
        Object.FindObjectsByType<CelestialBody>(FindObjectsSortMode.None).First(b => b.bodyName == name || b.name == name);

    /// <summary>Put the camera at distance (in body radii) from a body, on its sunlit side, looking away from it.</summary>
    public static void Place(CelestialBody body, float radii, float sideAngle)
    {
        var sim = Object.FindAnyObjectByType<NBodySimulation>();
        var f = typeof(NBodySimulation).GetField("scriptableVariables", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        var sv = (ScriptableVariables)f.GetValue(sim);
        sv.currentTimeSpeed = 0f;
        sv.isUIMode = true;
        var sun = Object.FindObjectsByType<CelestialBody>(FindObjectsSortMode.None).First(b => b.bodyType == CelestialBody.BodyType.Star);
        Vector3 toSun = (sun.Position - body.Position).normalized;
        Vector3 axis = Vector3.Cross(toSun, Vector3.up).normalized;
        Vector3 dir = Quaternion.AngleAxis(sideAngle, axis) * toSun;
        var cam = Camera.main.transform;
        var player = cam.root;
        var rb = player.GetComponent<Rigidbody>();
        var fo = Object.FindAnyObjectByType<FloatingOriginController>();
        for (int k = 0; k < 3; k++)
        {
            Vector3 target = body.Position + dir * (body.radius * radii);
            player.position = target;
            if (rb) { rb.position = target; rb.isKinematic = true; }
            fo.ForceOriginShift();
        }
        cam.localPosition = Vector3.zero;
        cam.localRotation = Quaternion.identity;
    }

    /// <summary>
    /// Rebuild a view from the debug overlay: run the simulation to the shown time, then put
    /// the camera at the shown offset (in the body's radii) with the shown forward and up.
    /// The scene must be freshly in Play Mode (sim time below the target).
    /// </summary>
    public static string Restore(double simTime, string bodyName, Vector3 offsetRadii, Vector3 forward, Vector3 up)
    {
        var sim = Object.FindAnyObjectByType<NBodySimulation>();
        var f = typeof(NBodySimulation).GetField("scriptableVariables", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        var sv = (ScriptableVariables)f.GetValue(sim);
        sv.currentTimeSpeed = 0f;
        sv.isUIMode = true;
        sim.AdvanceTo(simTime);
        var body = Body(bodyName);
        var cam = Camera.main.transform;
        var player = cam.root;
        var rb = player.GetComponent<Rigidbody>();
        var fo = Object.FindAnyObjectByType<FloatingOriginController>();
        for (int k = 0; k < 3; k++)
        {
            Vector3 target = body.Position + offsetRadii * body.radius;
            player.position = target;
            if (rb) { rb.position = target; rb.isKinematic = true; }
            fo.ForceOriginShift();
        }
        cam.localPosition = Vector3.zero;
        cam.localRotation = Quaternion.identity;
        player.rotation = Quaternion.LookRotation(forward.normalized, up.normalized);
        if (rb) rb.rotation = player.rotation;
        return $"t {sim.SimulationTime:F1} at {(cam.position - body.Position) / body.radius}";
    }

    public static void Look(Vector3 worldDirection)
    {
        var cam = Camera.main.transform;
        cam.root.rotation = Quaternion.LookRotation(worldDirection.normalized, Vector3.up);
        var rb = cam.root.GetComponent<Rigidbody>();
        if (rb) rb.rotation = cam.root.rotation;
        cam.localRotation = Quaternion.identity;
    }

    /// <summary>Freeze the exposure at an EV (NaN releases it).</summary>
    public static void Freeze(float ev)
    {
        var s = Object.FindAnyObjectByType<SunShadowCaster>();
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(SunShadowCaster).GetField("brightAdaptationTime", flags).SetValue(s, float.IsNaN(ev) ? 0.15f : 1e9f);
        typeof(SunShadowCaster).GetField("darkAdaptationTime", flags).SetValue(s, float.IsNaN(ev) ? 0.5f : 1e9f);
        if (!float.IsNaN(ev)) typeof(SunShadowCaster).GetField("exposureEV100", flags).SetValue(s, ev);
    }

    public static string State()
    {
        var s = Object.FindAnyObjectByType<SunShadowCaster>();
        return $"EV {s.ExposureEV100:F2} space {s.SpaceEV100:F2} metered {s.MeteredEV100}";
    }
}
