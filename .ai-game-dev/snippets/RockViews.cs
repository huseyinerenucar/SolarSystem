using System.Linq;
using UnityEngine;

public static class RockViews
{
    public static CelestialBody Moon => NBodySimulation.Instance.Bodies.First(b => b.bodyName == "Moon");

    /// Places the player 1.7 m above the terrain at angle theta (degrees) from the
    /// sub-solar point, looking along the surface at azimuth az (0 away from the Sun,
    /// 180 toward it, 90 across) and pitched down by pitch degrees.
    public static string Place(float theta, float az, float pitch, float height = 1.7f, float spin = 0f)
    {
        var moon = Moon;
        Vector3 sunTravel = RenderSettings.sun.transform.forward; // world == scene in inertial frame only
        var frame = SceneFrame.Current;
        Vector3 toSunScene = -sunTravel;
        // Basis in scene space.
        Vector3 a = toSunScene.normalized;
        Vector3 b = Vector3.Cross(a, Vector3.up).sqrMagnitude > 1e-4f ? Vector3.Cross(Vector3.up, a).normalized : Vector3.forward;
        float t = theta * Mathf.Deg2Rad;
        Vector3 up = (a * Mathf.Cos(t) + b * Mathf.Sin(t)).normalized;
        up = Quaternion.AngleAxis(spin, a) * up;
        Vector3 centre = moon.Position;
        Vector3 start = centre + up * (moon.radius * 1.2f);
        var player = GameObject.Find("DebugPlayer");
        if (!Physics.Raycast(start, -up, out RaycastHit hit, moon.radius))
            return "no ground hit";
        Vector3 awayFromSun = Vector3.ProjectOnPlane(-a, up).normalized;
        if (awayFromSun.sqrMagnitude < 0.5f) awayFromSun = Vector3.ProjectOnPlane(b, up).normalized;
        Vector3 forward = Quaternion.AngleAxis(az, up) * awayFromSun;
        forward = Quaternion.AngleAxis(pitch, Vector3.Cross(up, forward)) * forward;
        var mover = player.GetComponent<DebugMovementScript>();
        mover.enabled = false;
        var rb = player.GetComponent<Rigidbody>();
        rb.position = hit.point + up * height;
        player.transform.position = rb.position;
        rb.linearVelocity = Vector3.zero;
        player.transform.rotation = Quaternion.LookRotation(forward, up);
        rb.rotation = player.transform.rotation;
        rb.angularVelocity = Vector3.zero;
        Physics.SyncTransforms();
        var cam = Camera.main;
        cam.transform.localRotation = Quaternion.identity;
        float elevation = 90f - Vector3.Angle(hit.normal, a);
        return $"sun elevation {elevation:F1}, frame {(frame.IsBodyFixed ? "body" : "inertial")}";
    }

    static Color[] withRocks
    {
        get => (Color[])System.AppDomain.CurrentDomain.GetData("RockViews.withRocks");
        set => System.AppDomain.CurrentDomain.SetData("RockViews.withRocks", value);
    }

    /// First call: capture with rocks and hide them. Second call (a later frame):
    /// capture without rocks, show them again and compare the changed pixels.
    public static string Measure()
    {
        var cam = Camera.main;
        var rf = Object.FindAnyObjectByType<RockField>();
        int w = 960, h = 540;
        if (withRocks == null)
        {
            withRocks = Render(cam, w, h);
            rf.enabled = false;
            return "captured with rocks";
        }
        var without = Render(cam, w, h);
        rf.enabled = true;
        double rock = 0, ground = 0, all = 0; int n = 0, m = 0;
        for (int i = 0; i < withRocks.Length; i++)
        {
            float l1 = Lum(withRocks[i]), l0 = Lum(without[i]);
            if (l0 > 0.01f) { all += l0; m++; }
            if (l0 > 0.01f && Mathf.Abs(l1 - l0) > 0.1f * l0)
            {
                rock += l1; ground += l0; n++;
            }
        }
        withRocks = null;
        return n == 0 ? "no rock pixels" : $"rock pixels {n}, rock/ground {rock / ground:F2}, rock mean {rock / n:F4}, ground mean {ground / n:F4}, scene ground {all / Mathf.Max(m, 1):F4}";
    }

    /// Fraction of the lower half of the view (ground) darker than 15% of its median:
    /// the black shadow blotches.
    public static string Blotch()
    {
        var px = Render(Camera.main, 960, 540);
        var l = new System.Collections.Generic.List<float>();
        for (int y = 0; y < 270; y++) for (int x = 0; x < 960; x++) l.Add(Lum(px[y * 960 + x]));
        var sorted = l.OrderBy(v => v).ToList();
        float median = sorted[sorted.Count / 2];
        int dark = l.Count(v => v < 0.15f * median);
        return $"dark {100f * dark / l.Count:F2}% (median {median:F3})";
    }

    static float Lum(Color c) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;

    public static Color[] Render(Camera cam, int w, int h)
    {
        var rt = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        var prev = cam.targetTexture;
        cam.targetTexture = rt;
        cam.Render();
        cam.targetTexture = prev;
        var active = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(w, h, TextureFormat.RGBAHalf, false, true);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        RenderTexture.active = active;
        RenderTexture.ReleaseTemporary(rt);
        var px = tex.GetPixels();
        Object.Destroy(tex);
        return px;
    }
}
