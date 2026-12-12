using System.Linq;
using UnityEngine;

// Debug helper for agent-driven checks: puts the player on the Moon next to a crater.
public static class RockTeleport
{
    const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;

    public static T Get<T>(object o, string field) => (T)o.GetType().GetField(field, Flags).GetValue(o);

    // mode 0: rim of the freshest small crater. mode 1: plain far from any rocky crater.
    public static string Go(int mode, float height, float distanceInRadii)
    {
        var f = Object.FindAnyObjectByType<RockField>();
        var dist = Get<RockDistribution>(f, "distribution");
        var sampler = Get<MeshSurfaceSampler>(f, "sampler");
        var terrain = Get<Transform>(f, "terrain");
        var sim = Object.FindAnyObjectByType<NBodySimulation>();
        var sv = Get<ScriptableVariables>(sim, "scriptableVariables");
        sv.currentTimeSpeed = 0f;
        sv.isUIMode = true;
        float R = dist.BodyRadius;

        // The scene is lit by the directional light, so use its direction.
        var light = Object.FindObjectsByType<Light>().First(l => l.type == LightType.Directional);
        Vector3 sunDir = terrain.InverseTransformDirection(-light.transform.forward).normalized;
        var crater = dist.Craters.Where(c => Vector3.Dot(c.centre, sunDir) > 0.15f)
            .OrderByDescending(c => c.rimAreaFraction).First();
        Vector3 dir;
        if (mode == 0)
        {
            // Stand on the sun side of the crater and look across it, with the sun behind.
            Vector3 t1 = Vector3.ProjectOnPlane(sunDir, crater.centre).normalized;
            dir = (crater.centre + t1 * (distanceInRadii * crater.radius / R)).normalized;
        }
        else
        {
            dir = Vector3.forward;
            var rng = new RockDistribution.Rng(3);
            for (int n = 0; n < 1000; n++)
            {
                var d = new Vector3(rng.NextFloat() - 0.5f, rng.NextFloat() - 0.5f, rng.NextFloat() - 0.5f).normalized;
                if (Vector3.Dot(d, sunDir) > 0.4f && Vector3.Dot(d, sunDir) < 0.75f && dist.Craters.All(c => (d - c.centre).magnitude * R > 8f * c.radius)) { dir = d; break; }
            }
        }

        var fo = Object.FindAnyObjectByType<FloatingOriginController>();
        var cam = Camera.main.transform;
        var player = cam.root;
        var rb = player.GetComponent<Rigidbody>();
        sampler.Raycast(dir, out var p, out var normal);
        for (int k = 0; k < 3; k++)
        {
            Vector3 target = terrain.TransformPoint(p + dir * (height / R));
            player.position = target;
            if (rb) { rb.position = target; rb.isKinematic = true; }
            fo.ForceOriginShift();
        }
        Vector3 up = terrain.TransformDirection(dir);
        Vector3 toward = mode == 0 ? terrain.TransformPoint(crater.centre * p.magnitude) - cam.position : terrain.TransformDirection(Vector3.Cross(dir, Vector3.up));
        Vector3 look = Vector3.ProjectOnPlane(toward, up).normalized - up * 0.15f;
        player.rotation = Quaternion.LookRotation(look, up);
        if (rb) rb.rotation = player.rotation;
        cam.localRotation = Quaternion.identity;
        cam.localPosition = Vector3.zero;
        float alt = (terrain.InverseTransformPoint(cam.position).magnitude - p.magnitude) * R;
        return $"crater r={crater.radius:F0} m age={crater.age:F2} Myr rim={crater.rimAreaFraction:P1} moore={crater.rimMaxBlock:F1} m slope={Vector3.Angle(normal, dir):F0} alt={alt:F2} m";
    }

    /// <summary>Stand at the surface point in worldUp (from the Moon centre), looking along worldLook.</summary>
    public static string GoDirection(Vector3 worldUp, float height, Vector3 worldLook, float pitch)
    {
        var f = Object.FindAnyObjectByType<RockField>();
        var dist = Get<RockDistribution>(f, "distribution");
        var sampler = Get<MeshSurfaceSampler>(f, "sampler");
        var terrain = Get<Transform>(f, "terrain");
        var sim = Object.FindAnyObjectByType<NBodySimulation>();
        var sv = Get<ScriptableVariables>(sim, "scriptableVariables");
        sv.currentTimeSpeed = 0f;
        sv.isUIMode = true;
        float R = dist.BodyRadius;
        Vector3 dir = terrain.InverseTransformDirection(worldUp).normalized;
        var fo = Object.FindAnyObjectByType<FloatingOriginController>();
        var cam = Camera.main.transform;
        var player = cam.root;
        var rb = player.GetComponent<Rigidbody>();
        sampler.Raycast(dir, out var p, out var normal);
        for (int k = 0; k < 3; k++)
        {
            Vector3 target = terrain.TransformPoint(p + dir * (height / R));
            player.position = target;
            if (rb) { rb.position = target; rb.isKinematic = true; }
            fo.ForceOriginShift();
        }
        Vector3 up = terrain.TransformDirection(dir);
        Vector3 look = Vector3.ProjectOnPlane(worldLook, up).normalized + up * pitch;
        player.rotation = Quaternion.LookRotation(look, up);
        if (rb) rb.rotation = player.rotation;
        cam.localRotation = Quaternion.identity;
        cam.localPosition = Vector3.zero;
        return $"alt={(terrain.InverseTransformPoint(cam.position).magnitude - p.magnitude) * R:F2} m";
    }

    public static string Stats()
    {
        var f = Object.FindAnyObjectByType<RockField>();
        return string.Join(" ", new[] { "loadedCells", "loadedRocks", "drawnRocks", "pendingCells" }.Select(n => n + "=" + Get<int>(f, n)))
               + $" fps={1f / Time.smoothDeltaTime:F0}";
    }
}
