using UnityEngine;

/// <summary>
/// Draws the veiling glare around the Sun (SolarSystem/Sun Glare) for the main camera.
///
/// The halo follows the CIE 146:2002 general disability glare equation with the
/// illuminance E of the Sun on the pupil, a plane facing the view direction. The brow and
/// eyelids shade the pupil from a Sun far off the line of sight. It fades as bodies cover the solar disc,
/// because glare comes from the light that enters the lens, not from the sky around
/// the Sun: with the disc hidden behind a planet or below the horizon there is none.
///
/// Only the near field (a Gaussian falloff, 20 degrees wide) is drawn as light; the shader
/// says why. The whole veil, out to the 100 degree limit of the equation, raises the
/// eye's adaptation: its mean over the view (MeanVeilLuminance) goes to
/// SunShadowCaster's meter. Without it the exposure opens up for the dark sky as soon as
/// the solar disc leaves the frame and the halo blows out.
/// Runs before SunShadowCaster so the meter reads this frame's value.
/// </summary>
[RequireComponent(typeof(SunShadowCaster))]
[DefaultExecutionOrder(-10)]
public class SunGlare : MonoBehaviour
{
    [SerializeField] Material glareMaterial;
    [Tooltip("Angle between the view direction and the Sun, in degrees, where the brow and eyelids start to shade the pupil.")]
    [SerializeField] float shadeStartAngle = 55f;
    [Tooltip("Angle between the view direction and the Sun, in degrees, where the pupil is fully shaded.")]
    [SerializeField] float shadeEndAngle = 85f;

    static readonly int AgeId = Shader.PropertyToID("_Age");
    static readonly int PigmentationId = Shader.PropertyToID("_Pigmentation");
    static readonly int GainId = Shader.PropertyToID("_Gain");
    static readonly int InnerAngleId = Shader.PropertyToID("_InnerAngle");
    static readonly int DirectionId = Shader.PropertyToID("_SunGlareDirection");
    static readonly int IlluminanceId = Shader.PropertyToID("_SunGlareIlluminance");

    SunShadowCaster sun;
    CelestialBody sunBody;
    CelestialBody[] bodies;
    float nextBodySearch;
    MeshRenderer glareRenderer;

    /// <summary>Mean veiling luminance over the view this frame, cd/m^2 (0 without glare).</summary>
    public float MeanVeilLuminance { get; private set; }

    /// <summary>
    /// CIE 146:2002 general disability glare equation: equivalent veiling luminance per
    /// lux on the pupil, (cd/m^2)/lx, at thetaDegrees from the glare source. The
    /// SolarSystem/Sun Glare shader draws it near the Sun without the constant term.
    /// </summary>
    public static float VeilPerLux(float thetaDegrees, float age, float pigmentation)
    {
        float t = thetaDegrees;
        float ageFactor = 1f + Mathf.Pow(age / 62.5f, 4f);
        return 10f / (t * t * t) + (5f / (t * t) + 0.1f * pigmentation / t) * ageFactor + 0.0025f * pigmentation;
    }

    /// <summary>Fade of the adaptation veil towards the 100 degree limit of the equation.</summary>
    public const float AdaptationFadeStart = 60f, AdaptationOuterAngle = 100f;

    /// <summary>Smooth fade from 1 at fadeStart to 0 at outer, degrees.</summary>
    public static float Fade(float thetaDegrees, float fadeStart, float outer) =>
        1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(fadeStart, outer, thetaDegrees));

    void Awake() => sun = GetComponent<SunShadowCaster>();

    void LateUpdate()
    {
        MeanVeilLuminance = 0f;
        var cam = Camera.main;
        if (!cam || !glareMaterial)
            return;
        EnsureRenderer(cam);
        glareRenderer.enabled = false;
        if (bodies == null || Time.unscaledTime > nextBodySearch)
        {
            bodies = FindObjectsByType<CelestialBody>(FindObjectsSortMode.None);
            sunBody = null;
            foreach (var body in bodies)
                if (body && body.bodyType == CelestialBody.BodyType.Star)
                    sunBody = body;
            nextBodySearch = Time.unscaledTime + 2f;
        }
        if (!sunBody)
            return;

        Vector3 eye = cam.transform.position;
        Vector3 toSun = sunBody.Position - eye;
        float distance = toSun.magnitude;
        Vector3 direction = toSun / distance;
        float sunAngularRadius = Mathf.Asin(Mathf.Min(1f, RenderRadius(sunBody) / distance));

        float offAxis = Vector3.Angle(cam.transform.forward, direction);
        float shade = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(shadeStartAngle, shadeEndAngle, offAxis));
        if (shade <= 0f)
            return;

        float visible = VisibleFraction(eye, direction, distance, sunAngularRadius);
        if (visible <= 0f)
            return;

        Shader.SetGlobalVector(DirectionId, direction);
        float pupil = Mathf.Cos(offAxis * Mathf.Deg2Rad) * shade;
        // A planet's air between the eye and the Sun dims the glare with the disc.
        float illuminance = sun.IlluminanceLux * pupil * visible * PlanetAtmosphere.SunTransmittance(eye, direction);
        Shader.SetGlobalFloat(IlluminanceId, illuminance);
        glareRenderer.enabled = true;
        MeanVeilLuminance = illuminance * MeanVeilPerLux(cam, direction);
    }

    // Mean of the whole veil (not only the drawn near field) over a 5x5 grid of view
    // directions across the frame.
    float MeanVeilPerLux(Camera cam, Vector3 sunDirection)
    {
        float age = glareMaterial.GetFloat(AgeId);
        float pigmentation = glareMaterial.GetFloat(PigmentationId);
        float inner = glareMaterial.GetFloat(InnerAngleId);
        const float fadeStart = AdaptationFadeStart, outer = AdaptationOuterAngle;
        float tanHalf = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
        Transform t = cam.transform;
        float sum = 0f;
        const int n = 5;
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float u = (x + 0.5f) / n * 2f - 1f;
            float v = (y + 0.5f) / n * 2f - 1f;
            Vector3 ray = (t.forward + t.right * (u * tanHalf * cam.aspect) + t.up * (v * tanHalf)).normalized;
            float theta = Vector3.Angle(ray, sunDirection);
            sum += VeilPerLux(Mathf.Max(theta, inner), age, pigmentation) * Fade(theta, fadeStart, outer);
        }
        return glareMaterial.GetFloat(GainId) * sum / (n * n);
    }

    // A full-screen triangle (the vertex shader ignores the positions) on a child of the
    // camera, with bounds that never get culled.
    void EnsureRenderer(Camera cam)
    {
        if (glareRenderer && glareRenderer.transform.parent == cam.transform)
            return;
        if (glareRenderer)
            Destroy(glareRenderer.gameObject);
        var go = new GameObject("Sun Glare");
        go.transform.SetParent(cam.transform, false);
        go.transform.localPosition = Vector3.forward * (cam.nearClipPlane * 2f);
        var mesh = new Mesh { name = "Sun Glare Triangle" };
        mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
        mesh.triangles = new[] { 0, 1, 2 };
        mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        glareRenderer = go.AddComponent<MeshRenderer>();
        glareRenderer.sharedMaterial = glareMaterial;
        glareRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        glareRenderer.receiveShadows = false;
        glareRenderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        glareRenderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
    }

    void OnDisable()
    {
        if (glareRenderer)
            glareRenderer.enabled = false;
    }

    // Fraction of the solar disc not covered by a nearer body, from the overlap of
    // their angular discs (linear in the separation of the edges; good enough for a fade).
    // On a body's surface its mean sphere is no horizon: the ground stands kilometres above and
    // below it, so the glare shone through the Moon after sunset on high ground and never shone
    // in basins. There the body is the ground under the eye, at most the eye's own radius less
    // 0.05 % (as BodyShadow in LunarLighting.hlsl takes it), so near the ground the glare goes
    // when the ground's sunlight goes.
    float VisibleFraction(Vector3 eye, Vector3 direction, float distance, float sunAngularRadius)
    {
        float visible = 1f;
        foreach (var other in bodies)
        {
            if (!other || other == sunBody)
                continue;
            Vector3 toOther = other.Position - eye;
            float otherDistance = toOther.magnitude;
            if (otherDistance >= distance)
                continue;
            float radius = RenderRadius(other);
            if (other == sun.SurfaceBody)
                radius = SurfaceHorizon(other, eye, otherDistance);
            if (otherDistance <= radius)
                return 0f;
            float otherAngularRadius = Mathf.Asin(radius / otherDistance);
            float separation = Vector3.Angle(direction, toOther) * Mathf.Deg2Rad;
            float covered = Mathf.Clamp01((otherAngularRadius + sunAngularRadius - separation) / (2f * sunAngularRadius));
            visible *= 1f - covered;
        }
        return visible;
    }

    // The sphere that hides the Sun from an eye near the surface body, as a share of the eye's
    // distance from its centre: the Sun sets about 1.8 degrees below the local horizon.
    const float SurfaceHorizonScale = 0.9995f;

    // Radius of the sphere that hides the Sun from an eye above the surface body: the ground
    // under the eye, at most SurfaceHorizonScale of the eye's distance. A body without a
    // height field keeps its render radius.
    static float SurfaceHorizon(CelestialBody body, Vector3 eye, float eyeDistance)
    {
        MoonSurface surface = MoonSurface.Of(body.name);
        if (surface == null || !surface.Ready || surface.Streamer == null)
            return RenderRadius(body);
        double ground = Unity.Mathematics.math.length(surface.Ground(surface.Streamer.SceneToBody(eye)));
        return Mathf.Min((float)ground, eyeDistance * SurfaceHorizonScale);
    }

    static float RenderRadius(CelestialBody body)
    {
        Vector3 scale = body.transform.lossyScale;
        return Mathf.Max(body.radius, 0.5f * Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z)));
    }
}
