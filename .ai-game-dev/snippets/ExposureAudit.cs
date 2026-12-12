using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

/// <summary>
/// Play Mode exposure audit: puts the camera at many distances, sun angles and frame
/// positions around a body, captures the frame and measures how the sunlit part of the
/// body and the sky are exposed.
/// </summary>
public static class ExposureAudit
{
    public struct Shot
    {
        public string Label;
        public float EV, Space, AngularRadius;
        public int LitSamples;
        public float ClipFraction, DiscClip, LitMedian, SkyMean;
        public int Stars;
        public bool Pass;
        public string Why;
    }

    static float RenderRadius(CelestialBody b)
    {
        Vector3 s = b.transform.lossyScale;
        return Mathf.Max(b.radius, 0.5f * Mathf.Max(s.x, Mathf.Max(s.y, s.z)));
    }

    static async Task NextFrame()
    {
        int fc = Time.frameCount;
        while (Time.frameCount == fc) await Task.Delay(2);
    }

    /// <summary>Aim so the body's centre sits offsetDegrees right of the view axis.</summary>
    public static void Aim(CelestialBody body, float offsetDegrees)
    {
        var cam = Camera.main.transform;
        Vector3 toBody = (body.Position - cam.position).normalized;
        var look = Quaternion.LookRotation(toBody, Vector3.up) * Quaternion.Euler(0f, -offsetDegrees, 0f);
        SpaceShots.Look(look * Vector3.forward);
    }

    public static async Task<Shot> Capture(string label, CelestialBody body, string path)
    {
        if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
        ScreenCapture.CaptureScreenshot(path);
        await NextFrame(); await NextFrame();
        for (int k = 0; k < 200 && !System.IO.File.Exists(path); k++) await Task.Delay(10);
        await Task.Delay(30);
        var tex = new Texture2D(2, 2);
        tex.LoadImage(System.IO.File.ReadAllBytes(path));
        var px = tex.GetPixels32();
        int w = tex.width, h = tex.height;

        var cam = Camera.main;
        var caster = Object.FindAnyObjectByType<SunShadowCaster>();
        var bodies = Object.FindObjectsByType<CelestialBody>(FindObjectsSortMode.None);
        var sun = bodies.First(b => b.bodyType == CelestialBody.BodyType.Star);
        Vector3 eye = cam.transform.position;
        float r = RenderRadius(body);
        Vector3 c = body.Position;
        Vector3 toSunFromBody = (sun.Position - c).normalized;
        Vector3 toSun = (sun.Position - eye).normalized;
        float sx = (float)cam.pixelWidth / w, sy = (float)cam.pixelHeight / h;

        var lit = new System.Collections.Generic.List<float>();
        int clipped = 0, sky = 0, stars = 0, disc = 0, discClipped = 0;
        double skySum = 0;
        const int stride = 4;
        for (int y = 100; y < h - 180; y += stride)   // skip the UI bands
        for (int x = 0; x < w; x += stride)
        {
            var p = px[y * w + x];
            float luma = 0.2126f * p.r + 0.7152f * p.g + 0.0722f * p.b;
            Ray ray = cam.ScreenPointToRay(new Vector3(x * sx, y * sy, 0f));
            bool onBody = false;
            foreach (var b in bodies)
            {
                float rb = RenderRadius(b);
                Vector3 oc = b.Position - ray.origin;
                float t = Vector3.Dot(oc, ray.direction);
                if (t > 0f && (oc - ray.direction * t).sqrMagnitude < rb * rb * 1.21f)   // terrain relief reaches past the mean radius
                    onBody = true;
            }
            {
                Vector3 oc = c - ray.origin;
                float t = Vector3.Dot(oc, ray.direction);
                float d2 = (oc - ray.direction * t).sqrMagnitude;
                if (t > 0f && d2 < r * r * 0.95f)
                {
                    disc++;
                    if (Mathf.Max(p.r, Mathf.Max(p.g, p.b)) >= 250) discClipped++;
                    float th = t - Mathf.Sqrt(r * r - d2);
                    Vector3 n = (ray.origin + ray.direction * th - c).normalized;
                    if (Vector3.Dot(n, toSunFromBody) > 0.3f)
                    {
                        lit.Add(luma);
                        if (Mathf.Max(p.r, Mathf.Max(p.g, p.b)) >= 250) clipped++;
                    }
                }
            }
            if (!onBody && Vector3.Angle(ray.direction, toSun) > 40f)
            {
                sky++; skySum += luma;
                if (luma > 60f) stars++;
            }
        }
        Object.Destroy(tex);
        lit.Sort();
        var s = new Shot
        {
            Label = label, EV = caster.ExposureEV100, Space = caster.SpaceEV100,
            AngularRadius = Mathf.Asin(Mathf.Clamp01(r / (c - eye).magnitude)) * Mathf.Rad2Deg,
            LitSamples = lit.Count,
            ClipFraction = lit.Count > 0 ? (float)clipped / lit.Count : 0f,
            DiscClip = disc > 0 ? (float)discClipped / disc : 0f,
            LitMedian = lit.Count > 0 ? lit[lit.Count / 2] : 0f,
            SkyMean = sky > 0 ? (float)(skySum / sky) : 0f,
            Stars = stars,
        };
        var why = new StringBuilder();
        if (s.LitSamples >= 50)
        {
            if (s.ClipFraction > 0.05f) why.Append("clipped ");
            // Earth has no clouds yet: its open ocean is about as dark as in the Blue Marble.
            if (s.LitMedian < (body.name.Contains("Earth") ? 15f : 35f)) why.Append("dark ");
            if (s.LitMedian > 235f) why.Append("bright ");
        }
        if (s.DiscClip > 0.05f) why.Append("discClipped ");
        if (s.SkyMean > 8f) why.Append("greySky ");
        s.Pass = why.Length == 0;
        s.Why = why.ToString();
        return s;
    }

    public static string Format(Shot s) =>
        $"{(s.Pass ? "ok  " : "FAIL")} {s.Label,-28} EV {s.EV,6:F2} space {s.Space,6:F2} angR {s.AngularRadius,5:F1} lit {s.LitSamples,6} clip {s.ClipFraction,5:P0} disc {s.DiscClip,5:P0} med {s.LitMedian,5:F0} sky {s.SkyMean,4:F1} stars {s.Stars,4} {s.Why}";

    /// <summary>Sweep distances, sun angles and frame positions around one body.</summary>
    public static async Task<string> Sweep(string bodyName, float[] radii, float[] sideAngles, string dir, float settleSeconds = 1.5f)
    {
        var body = SpaceShots.Body(bodyName);
        var cam = Camera.main;
        float halfH = Mathf.Atan(Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * cam.aspect) * Mathf.Rad2Deg;
        var sb = new StringBuilder();
        System.IO.Directory.CreateDirectory(dir);
        int fails = 0, n = 0;
        foreach (float rad in radii)
        foreach (float side in sideAngles)
        {
            SpaceShots.Place(body, rad, side);
            await NextFrame();
            float angR = Mathf.Asin(Mathf.Clamp01(1f / rad)) * Mathf.Rad2Deg;
            var offsets = new[] { ("centre", 0f), ("edgeHalf", halfH), ("sliver", halfH + 0.6f * angR) };
            foreach (var (name, off) in offsets)
            {
                if (angR > 60f && name != "centre") continue;
                Aim(body, off);
                await Task.Delay((int)(settleSeconds * 1000));
                string label = $"{bodyName} {rad}R side{side} {name}";
                var shot = await Capture(label, body, $"{dir}/{bodyName}_{rad}R_{side}_{name}.png");
                sb.AppendLine(Format(shot));
                n++; if (!shot.Pass) fails++;
            }
        }
        sb.Insert(0, $"{bodyName}: {n - fails}/{n} pass\n");
        return sb.ToString();
    }
}
