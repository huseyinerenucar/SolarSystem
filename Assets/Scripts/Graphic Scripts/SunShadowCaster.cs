using UnityEngine;

/// <summary>
/// Aims the directional sunlight from the Sun at the camera and sets its colour and
/// intensity from photometry.
///
/// Sunlight at 1 AU is about 128 klx, with a 5772 K blackbody colour (IAU nominal solar
/// effective temperature). URP lights a Lambert surface as albedo * intensity * N.L with
/// no 1/pi, and has no exposure control, so the intensity carries the camera exposure:
/// intensity = E * exposure / pi, exposure = 1 / (1.2 * 2^EV100).
///
/// Near the Moon, LunarSurfaceLighting meters the ground. In space a highlight meter
/// exposes for the brightest sunlit body in view (its lit disc at middle grey once it
/// is a few dozen pixels wide) and opens up to a dark-sky exposure when none is, so
/// stars show in deep space but vanish next to a sunlit planet, as in photographs.
/// The exposure adapts like a camera's auto exposure: quickly to a brighter view
/// (0.15 s) and a little more slowly back to a darker one (0.5 s). The eye's full dark
/// adaptation takes minutes; following it would hide the stars for that long after
/// every glance at a planet. The Sun's veiling glare (SunGlare) sets a floor under the
/// exposure value: the eye adapts to the stray light in it too.
///
/// The eye does not lift a dark scene to middle grey the way a camera's meter does: a
/// moonlit landscape looks dim, not like daylight. Below about 1 cd/m^2 of adaptation
/// luminance the exposure therefore follows Krawczyk's adaptive key,
/// k = 1.03 - 2 / (2 + log10(La + 1)) (Krawczyk, Myszkowski and Seidel 2005), relative to
/// the daylight key 0.18: about 2.5 stops darker than the meter at the dark-sky exposure.
/// The display exposure is published as the global shader value _CameraExposure for
/// emissive things; stars use _StarExposure, the adapted exposure without the key,
/// because the key describes how bright extended surfaces look, while a star is a point
/// whose visibility depends on the eye's adapted threshold. MesopicVision (a full-screen
/// pass) takes the colour out of dim surfaces.
/// </summary>
[RequireComponent(typeof(Light))]
public class SunShadowCaster : MonoBehaviour
{
    [Tooltip("Solar illuminance at the body, lux.")]
    [SerializeField] float illuminanceLux = 128000f;
    [Tooltip("Exposure value at ISO 100 when no meter is active (sunny 16 rule).")]
    [SerializeField] float defaultEV100 = 15f;
    [Tooltip("Time constant of adaptation towards a brighter scene (exposure value rising), seconds of real time. The eye's light adaptation is fast.")]
    [SerializeField] float brightAdaptationTime = 0.15f;
    [Tooltip("Time constant of adaptation towards a darker scene (exposure value falling), seconds of real time. Slower than light adaptation, much faster than the eye's minutes-long dark adaptation.")]
    [SerializeField] float darkAdaptationTime = 0.5f;
    [Tooltip("Colour temperature of sunlight above an atmosphere, kelvin.")]
    [SerializeField] float colorTemperature = 5772f;

    [Header("Space meter")]
    [Tooltip("Exposure with no sunlit body in view, EV100. A dark-adapted eye or a long star-field exposure is about -5.")]
    [SerializeField] float darkSkyEV100 = -5f;
    [Tooltip("Upper limit of the exposure value, EV100.")]
    [SerializeField] float maximumEV100 = 16f;
    [Tooltip("Disc diameters in pixels over which a sunlit body takes over the meter.")]
    [SerializeField] Vector2 meterTakeoverPixels = new(2f, 40f);
    [Tooltip("Lambert albedo the space meter assumes for planets (moons use LunarPhotometry).")]
    [SerializeField] float planetAlbedo = 0.3f;

    const float MeterCalibrationK = 12.5f;
    static readonly float MiddleGreyCompensation = Mathf.Log(0.18f * 1.2f * 100f / MeterCalibrationK, 2f);
    static readonly int CameraExposureId = Shader.PropertyToID("_CameraExposure");
    static readonly int StarExposureId = Shader.PropertyToID("_StarExposure");
    CelestialBody[] bodies;
    float nextBodySearch;

    Transform track;
    Light sunLight;
    SunGlare glare;
    float exposureEV100 = float.NaN;

    public float IlluminanceLux => illuminanceLux;
    public float DefaultEV100 => defaultEV100;
    /// <summary>Exposure the lights and shaders use: the adapted exposure plus the night key.</summary>
    public float ExposureEV100 => exposureEV100 + NightKeyStops(exposureEV100);
    /// <summary>Exposure value the meter and the adaptation follow, without the night key.</summary>
    public float AdaptationEV100 => exposureEV100;

    /// <summary>
    /// Stops the display exposure is darker than the adapted exposure: Krawczyk's adaptive
    /// key relative to the daylight key 0.18, for the adaptation luminance the exposure
    /// value meters to middle grey. Zero above about 1.25 cd/m^2 (EV100 2.5).
    /// </summary>
    public static float NightKeyStops(float adaptationEV100)
    {
        float la = 0.18f * 1.2f * Mathf.Pow(2f, adaptationEV100);
        float key = 1.03f - 2f / (2f + Mathf.Log10(la + 1f));
        return -Mathf.Log(Mathf.Clamp(key / 0.18f, 0.15f, 1f), 2f);
    }

    /// <summary>Exposure requested by a surface meter this frame, or null for the space meter.</summary>
    public float? MeteredEV100 { get; set; }

    /// <summary>Exposure the space meter asks for this frame.</summary>
    public float SpaceEV100 { get; private set; } = 15f;

    /// <summary>
    /// A body a surface meter is looking after (the Moon near its surface). The space
    /// meter also reports its reading without that body, SpaceEV100WithoutSurfaceBody.
    /// </summary>
    public CelestialBody SurfaceBody { get; set; }
    public float SpaceEV100WithoutSurfaceBody { get; private set; } = 15f;

    public float DarkSkyEV100 => darkSkyEV100;

    /// <summary>
    /// Mean luminance of a planet's air in view, cd/m^2, set by PlanetAtmosphere: a floor
    /// for the exposure, metered like a body's disc. 0 without air in view.
    /// </summary>
    public float SkyLuminance { get; set; }

    /// <summary>Exposure that puts a uniform field of this luminance at middle grey.</summary>
    public float FieldEV100(float luminance) =>
        luminance > 0f
            ? Mathf.Min(Mathf.Log(luminance * 100f / MeterCalibrationK, 2f) - MiddleGreyCompensation, maximumEV100)
            : float.NegativeInfinity;

    public static float IntensityFor(float illuminanceLux, float exposureEV100) =>
        illuminanceLux / (1.2f * Mathf.Pow(2f, exposureEV100)) / Mathf.PI;

    void OnValidate() => ApplyPhotometry();

    void Start()
    {
        track = Camera.main != null ? Camera.main.transform : null;
        glare = GetComponent<SunGlare>();
        ApplyPhotometry();
    }

    void ApplyPhotometry()
    {
        if (!sunLight)
            sunLight = GetComponent<Light>();
        sunLight.color = Color.white;
        sunLight.useColorTemperature = true;
        sunLight.colorTemperature = colorTemperature;
        if (float.IsNaN(exposureEV100) || !Application.isPlaying)
            exposureEV100 = defaultEV100;
        sunLight.intensity = IntensityFor(illuminanceLux, ExposureEV100);
        Shader.SetGlobalFloat(CameraExposureId, 1f / (1.2f * Mathf.Pow(2f, ExposureEV100)));
        Shader.SetGlobalFloat(StarExposureId, 1f / (1.2f * Mathf.Pow(2f, exposureEV100)));
    }

    float MeterSpace(Camera cam, out float withoutSurfaceBody)
    {
        if (bodies == null || Time.unscaledTime > nextBodySearch)
        {
            bodies = FindObjectsByType<CelestialBody>(FindObjectsSortMode.None);
            nextBodySearch = Time.unscaledTime + 2f;
        }

        Vector3 eye = cam.transform.position;
        Vector3 forward = cam.transform.forward;
        float tanHalf = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
        float pixelAngle = 2f * tanHalf / Mathf.Max(cam.pixelHeight, 1);
        float halfDiagonal = Mathf.Atan(tanHalf * Mathf.Sqrt(1f + cam.aspect * cam.aspect));
        Vector3 sunPosition = transform.position;

        float ev = darkSkyEV100;
        withoutSurfaceBody = darkSkyEV100;
        foreach (var body in bodies)
        {
            if (!body)
                continue;
            Vector3 toBody = body.Position - eye;
            float distance = toBody.magnitude;
            float radius = RenderRadius(body);
            if (distance <= radius)
                continue;
            float angularRadius = Mathf.Asin(radius / distance);
            if (Vector3.Angle(forward, toBody) * Mathf.Deg2Rad > halfDiagonal + angularRadius)
                continue;
            if (Hidden(eye, toBody / distance, distance, body))
                continue;

            if (!MeterDisc(cam, eye, body, toBody, radius, angularRadius, sunPosition, out float litOnScreen, out float luminance))
                continue;
            float diameterPixels = 2f * angularRadius / pixelAngle * Mathf.Sqrt(litOnScreen);
            float takeover = Mathf.Clamp01(Mathf.Log(Mathf.Max(diameterPixels, 1e-3f) / meterTakeoverPixels.x)
                                           / Mathf.Log(meterTakeoverPixels.y / meterTakeoverPixels.x));
            if (takeover <= 0f)
                continue;
            float bodyEV = Mathf.Log(luminance * 100f / MeterCalibrationK, 2f) - MiddleGreyCompensation;
            float reading = Mathf.Lerp(darkSkyEV100, bodyEV, takeover);
            ev = Mathf.Max(ev, reading);
            if (body != SurfaceBody)
                withoutSurfaceBody = Mathf.Max(withoutSurfaceBody, reading);
        }
        withoutSurfaceBody = Mathf.Min(withoutSurfaceBody, maximumEV100);
        return Mathf.Min(ev, maximumEV100);
    }

    /// <summary>
    /// Light reflected onto a body's night side by another body: earthshine on the Moon,
    /// moonlight on the Earth. Set each frame by LunarSurfaceLighting so the space meter
    /// sees the night side it lights. toSource points from the body to the light.
    /// </summary>
    public void SetReflectedLight(CelestialBody body, Vector3 toSource, float lux)
    {
        if (body)
            reflectedLight[body] = (toSource, lux);
    }

    readonly System.Collections.Generic.Dictionary<CelestialBody, (Vector3 direction, float lux)> reflectedLight = new();

    const int MeterGrid = 12;
    static readonly float[] sampleLuminance = new float[MeterGrid * MeterGrid];

    // Meters a body from a grid of view directions across its disc. Each sample is
    // projected on its own: near the frame edge perspective stretches a disc far beyond
    // its angular radius in pixels, so a disc whose centre projects outside the frame can
    // still cover part of it, and the cone test before this also lets in discs just past
    // the corners. Each sample on the frame gets the luminance of the surface point it
    // sees: the Sun's disc luminance for the Sun, lunar-Lambert for a moon, Lambert for a planet, each with the
    // light another body reflects onto its night side (earthshine, moonlight), so a half or crescent phase meters brighter than a full disc would, as an
    // auto exposure does. The meter averages the lit samples, those within a hundredth of
    // the brightest: the sunlit part when any shows, otherwise the reflected light.
    // litOnScreen is the lit share of the whole disc that is on the frame.
    bool MeterDisc(Camera cam, Vector3 eye, CelestialBody body, Vector3 toBody, float radius, float angularRadius,
                   Vector3 sunPosition, out float litOnScreen, out float luminance)
    {
        litOnScreen = 0f;
        luminance = 0f;
        float distance = toBody.magnitude;
        Vector3 direction = toBody / distance;
        Vector3 a = Vector3.Cross(direction, Mathf.Abs(direction.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
        Vector3 b = Vector3.Cross(direction, a);
        float spread = Mathf.Tan(Mathf.Min(angularRadius, 1.2f)); // a body filling the sky: its central part
        Vector3 toSun = (sunPosition - body.Position).normalized;
        bool moon = body.bodyType == CelestialBody.BodyType.Moon;
        float albedo = moon ? LunarPhotometry.MeanAlbedo : planetAlbedo;
        bool reflected = reflectedLight.TryGetValue(body, out var secondary) && secondary.lux > 0f;
        bool star = body.bodyType == CelestialBody.BodyType.Star;
        float starLuminance = illuminanceLux / (Mathf.PI * angularRadius * angularRadius); // disc of the Sun seen from here

        int total = 0, visible = 0;
        float brightest = 0f;
        for (int y = 0; y < MeterGrid; y++)
        for (int x = 0; x < MeterGrid; x++)
        {
            float u = (x + 0.5f) / MeterGrid * 2f - 1f;
            float v = (y + 0.5f) / MeterGrid * 2f - 1f;
            if (u * u + v * v > 1f)
                continue;
            total++;
            Vector3 ray = (direction + spread * (u * a + v * b)).normalized;
            if (!OnFrame(cam, ray))
                continue;

            float along = Vector3.Dot(ray, toBody);
            float t = along - Mathf.Sqrt(Mathf.Max(along * along - distance * distance + radius * radius, 0f));
            Vector3 normal = (ray * t - toBody) / radius;
            float mu = Mathf.Max(-Vector3.Dot(normal, ray), 0f);
            float mu0 = Vector3.Dot(normal, toSun);
            float l;
            if (star)
                l = starLuminance;
            else if (moon)
            {
                float phase = Mathf.Acos(Mathf.Clamp(-Vector3.Dot(toSun, ray), -1f, 1f));
                l = illuminanceLux * LunarPhotometry.RadianceFactor(mu0, mu, phase);
                if (reflected)
                {
                    float secondaryPhase = Mathf.Acos(Mathf.Clamp(-Vector3.Dot(secondary.direction, ray), -1f, 1f));
                    l += secondary.lux * LunarPhotometry.RadianceFactor(Vector3.Dot(normal, secondary.direction), mu, secondaryPhase);
                }
                l *= albedo / Mathf.PI;
            }
            else
                l = (illuminanceLux * Mathf.Max(mu0, 0f)
                     + (reflected ? secondary.lux * Mathf.Max(Vector3.Dot(normal, secondary.direction), 0f) : 0f)) * albedo / Mathf.PI;
            sampleLuminance[visible++] = l;
            brightest = Mathf.Max(brightest, l);
        }
        if (brightest <= 0f || total == 0)
            return false;

        int lit = 0;
        float sum = 0f;
        for (int i = 0; i < visible; i++)
        {
            if (sampleLuminance[i] < 0.01f * brightest)
                continue;
            lit++;
            sum += sampleLuminance[i];
        }
        litOnScreen = (float)lit / total;
        luminance = sum / lit;
        return true;
    }

    // Works on the direction alone: a point one metre along the ray is lost to float rounding
    // while the camera is far from the origin, as it is until the first physics step shifts it.
    static bool OnFrame(Camera cam, Vector3 ray)
    {
        Vector3 local = Quaternion.Inverse(cam.transform.rotation) * ray;
        float halfHeight = local.z * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
        return local.z > 0f && Mathf.Abs(local.y) <= halfHeight && Mathf.Abs(local.x) <= halfHeight * cam.aspect;
    }

    // True when another body stands in front of this one's centre (the Sun below the
    // horizon is hidden by the ground the camera stands on).
    bool Hidden(Vector3 eye, Vector3 direction, float distance, CelestialBody target)
    {
        foreach (var other in bodies)
        {
            if (!other || other == target)
                continue;
            Vector3 toOther = other.Position - eye;
            float along = Vector3.Dot(toOther, direction);
            if (along <= 0f || along >= distance)
                continue;
            float radius = RenderRadius(other);
            if ((toOther - direction * along).sqrMagnitude < radius * radius)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Exposure that an averaging meter (K = 12.5) gives a uniform field of this
    /// luminance, capped at the maximum: the veil shows as a haze about a tenth of white.
    /// </summary>
    public float VeilEV100(float veilLuminance) =>
        veilLuminance > 0f
            ? Mathf.Min(Mathf.Log(veilLuminance * 100f / MeterCalibrationK, 2f), maximumEV100)
            : float.NegativeInfinity;

    static float RenderRadius(CelestialBody body)
    {
        Vector3 scale = body.transform.lossyScale;
        return Mathf.Max(body.radius, 0.5f * Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z)));
    }

    void LateUpdate()
    {
        if (!track)
            return;
        transform.LookAt(track.position);

        var cam = track.GetComponent<Camera>();
        if (cam)
        {
            SpaceEV100 = MeterSpace(cam, out float withoutSurfaceBody);
            SpaceEV100WithoutSurfaceBody = withoutSurfaceBody;
        }
        else
            SpaceEV100 = SpaceEV100WithoutSurfaceBody = defaultEV100;
        float target = MeteredEV100 ?? SpaceEV100;
        if (glare && glare.enabled)
            target = Mathf.Max(target, VeilEV100(glare.MeanVeilLuminance));
        target = Mathf.Max(target, FieldEV100(SkyLuminance));
        float adaptationTime = target > exposureEV100 ? brightAdaptationTime : darkAdaptationTime;
        float blend = 1f - Mathf.Exp(-Time.unscaledDeltaTime / Mathf.Max(adaptationTime, 1e-3f));
        exposureEV100 = Mathf.Lerp(exposureEV100, target, blend);
        ApplyPhotometry();
    }
}
