using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Physically based ambient light and exposure near the lunar surface.
///
/// Ambient: the Moon has no atmosphere, so the sky adds nothing. The fill light in
/// shadows comes from the sunlit ground: regolith of albedo rho lit at solar elevation e
/// has radiance rho * E * sin(e) / pi. A surface whose normal makes angle t with the
/// local vertical sees that ground over a fraction (1 - cos t) / 2 of its hemisphere, so
/// in light units (where the sun gives albedo * intensity * N.L) the ambient term is
/// rho * I * sin(e) * (1 - n.up) / 2. That is linear in n, so it fits exactly into the
/// first two spherical-harmonic bands of RenderSettings.ambientProbe.
///
/// Earthshine: the Earth lights the Moon with up to about 13 lux at full Earth
/// (Earthshine.Illuminance), which is all the light the night side gets. Its direction
/// and colour (in the same exposure-scaled units as the sun) go to the shaders as
/// _EarthshineDirection and _EarthshineColor. Near the surface it is also put into the
/// ambient probe, as the best two-band fit of a cosine lobe, so the rocks get it too;
/// _EarthshineInSH tells the regolith shader how much of it the probe already carries.
///
/// Exposure: a reflected-light meter (ISO 2720, K = 12.5) reads the luminance of the
/// ground the camera looks at, L = albedo * E * R / pi with R from LunarPhotometry, and
/// sets EV100 = log2(L * 100 / K). This is what an auto-exposing camera does; it keeps
/// down-sun views (bright opposition surge) and up-sun views (dark) both readable.
/// With exposure 1 / (1.2 * 2^EV100) that meter puts the metered surface at 0.104 in
/// scene-linear units, while the tonemapper is built around middle grey at 0.18, so the
/// exposure is opened by log2(0.18 / 0.104) = 0.79 EV.
/// In daylight the reading is then closed by daylightCompensation (-0.7 EV), as a
/// photographer exposes for the highlights: sunlit white paint gets several times the
/// irradiance of the dark ground the meter reads, and with the ground at middle grey it
/// lands on the tonemapper's flat top. Apollo surface frames also show the regolith
/// darker than middle grey. At night the compensation fades out.
///
/// On the night side the meter reads the earthshine-lit ground. The space meter
/// (SunShadowCaster) still covers bright things in view such as the Earth: the exposure
/// is the higher of the two readings. The surface meter and ambient light fade out with
/// altitude, where the ground stops filling the view.
/// </summary>
[DefaultExecutionOrder(100)]
public class LunarSurfaceLighting : MonoBehaviour
{
    const float MeterCalibrationK = 12.5f;
    static readonly float MiddleGreyCompensation = Mathf.Log(0.18f * 1.2f * 100f / MeterCalibrationK, 2f);

    [SerializeField] SunShadowCaster sun;
    [Tooltip("Hemispherical reflectance of the surrounding regolith, linear RGB.")]
    [SerializeField] Color groundAlbedo = new(0.133f, 0.118f, 0.098f);
    [Tooltip("Altitude in metres where the surface effects start to fade, and where they are gone.")]
    [SerializeField] Vector2 fadeAltitude = new(2000f, 20000f);
    [Tooltip("The meter reads the ground at least this far below the horizon, degrees.")]
    [SerializeField] float minimumMeterDepression = 10f;
    [Tooltip("Exposure closed in daylight, EV (negative darkens), so sunlit white surfaces keep their detail.")]
    [SerializeField] float daylightCompensation = -0.7f;
    [Tooltip("Exposure limits, EV100.")]
    [SerializeField] Vector2 exposureRange = new(10.5f, 16f);

    static readonly int EarthshineDirectionId = Shader.PropertyToID("_EarthshineDirection");
    static readonly int EarthshineColorId = Shader.PropertyToID("_EarthshineColor");
    static readonly int EarthshineInSHId = Shader.PropertyToID("_EarthshineInSH");
    static readonly int MoonlightDirectionId = Shader.PropertyToID("_MoonlightDirection");
    static readonly int MoonlightIlluminanceId = Shader.PropertyToID("_MoonlightIlluminance");
    static readonly int NightSkyIlluminanceId = Shader.PropertyToID("_NightSkyIlluminance");

    Light sunLight;
    UniversalAdditionalLightData sunLightData;
    Transform moonCentre;
    float moonRadius;
    CelestialBody moonBody, earthBody;
    float shConstant, shLinear;

    void Awake()
    {
        if (!sun)
            sun = FindAnyObjectByType<SunShadowCaster>();
        if (sun)
        {
            sunLight = sun.GetComponent<Light>();
            sunLightData = sunLight ? sunLight.GetUniversalAdditionalLightData() : null;
        }
        CalibrateSphericalHarmonics();
    }

    // Measures Unity's evaluation constants for a constant and a linear term, so the
    // coefficients are right whatever normalisation SphericalHarmonicsL2 uses.
    void CalibrateSphericalHarmonics()
    {
        var directions = new[] { Vector3.forward };
        var result = new Color[1];

        var sh = new SphericalHarmonicsL2();
        sh[0, 0] = 1;
        sh.Evaluate(directions, result);
        shConstant = result[0].r;

        sh.Clear();
        sh[0, 2] = 1; // band 1, z
        sh.Evaluate(directions, result);
        shLinear = result[0].r;
    }

    void LateUpdate()
    {
        Camera cam = Camera.main;
        if (!sunLight || !cam || !FindMoon())
            return;

        Transform view = cam.transform;
        Vector3 offset = view.position - moonCentre.position;
        Vector3 up = offset.normalized;
        float altitude = offset.magnitude - moonRadius;
        float surface = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(fadeAltitude.x, fadeAltitude.y, altitude));

        Vector3 sunTravel = sunLight.transform.forward;
        float mu0 = Vector3.Dot(up, -sunTravel);

        // Below the horizon the sun cannot reach the rocks around the camera, but its
        // shadow map is far too coarse to stop it lighting their sun-facing sides.
        // URP reads the light's layers from its additional data, not from the Light.
        bool sunUp = surface <= 0f || mu0 > -0.01f;
        uint sunLayers = sunUp ? 1u | RockField.RenderingLayer : 1u;
        if (sunLightData && sunLightData.renderingLayers.value != sunLayers)
            sunLightData.renderingLayers = sunLayers;

        Vector3 toEarth = UpdateEarthshine(out float earthLux);
        sun.SurfaceBody = surface > 0f ? moonBody : null;
        UpdateExposure(view.forward, up, sunTravel, mu0, toEarth, earthLux, surface);
        UpdateAmbient(up, Mathf.Max(0f, mu0) * surface, toEarth, surface);
    }

    /// <summary>Sets the earthshine globals and returns the direction to the Earth.</summary>
    Vector3 UpdateEarthshine(out float lux)
    {
        lux = 0f;
        Vector3 toEarth = Vector3.up;
        if (earthBody)
        {
            Vector3 earthToMoon = moonCentre.position - earthBody.Position;
            float distance = earthToMoon.magnitude;
            toEarth = -earthToMoon / Mathf.Max(distance, 1e-3f);
            Vector3 earthToSun = sunLight.transform.position - earthBody.Position;
            float phaseAngle = Vector3.Angle(earthToSun, earthToMoon) * Mathf.Deg2Rad;
            lux = Earthshine.Illuminance(sun.IlluminanceLux, earthBody.radius, distance, phaseAngle);
        }
        sun.SetReflectedLight(moonBody, toEarth, lux);
        UpdateMoonlight();
        Color color = Earthshine.Tint * SunShadowCaster.IntensityFor(lux, sun.ExposureEV100);
        Shader.SetGlobalVector(EarthshineDirectionId, toEarth);
        Shader.SetGlobalColor(EarthshineColorId, color);
        return toEarth;
    }

    /// <summary>Moonlight on the Earth's night side from the Moon's phase and direction.</summary>
    void UpdateMoonlight()
    {
        float lux = 0f;
        Vector3 toMoon = Vector3.up;
        if (earthBody)
        {
            Vector3 moonToEarth = earthBody.Position - moonCentre.position;
            float distance = moonToEarth.magnitude;
            toMoon = -moonToEarth / Mathf.Max(distance, 1e-3f);
            Vector3 moonToSun = sunLight.transform.position - moonCentre.position;
            float phaseAngle = Vector3.Angle(moonToSun, moonToEarth) * Mathf.Deg2Rad;
            lux = Moonlight.Illuminance(sun.IlluminanceLux, moonRadius, distance, phaseAngle);
            sun.SetReflectedLight(earthBody, toMoon, lux);
        }
        Shader.SetGlobalVector(MoonlightDirectionId, toMoon);
        Shader.SetGlobalFloat(MoonlightIlluminanceId, lux);
        Shader.SetGlobalFloat(NightSkyIlluminanceId, Moonlight.NightSkyIlluminance);
    }

    void UpdateExposure(Vector3 forward, Vector3 up, Vector3 sunTravel, float mu0, Vector3 toEarth, float earthLux, float surface)
    {
        if (surface <= 0f)
        {
            sun.MeteredEV100 = null;
            return;
        }

        // Meter the flat ground along the view, or just below the horizon when looking up.
        float minimumDepression = Mathf.Sin(minimumMeterDepression * Mathf.Deg2Rad);
        Vector3 meter = forward;
        if (-Vector3.Dot(meter, up) < minimumDepression)
        {
            Vector3 horizontal = Vector3.ProjectOnPlane(forward, up);
            if (horizontal.sqrMagnitude < 1e-8f)
                horizontal = Vector3.ProjectOnPlane(sunTravel, up);
            meter = (horizontal.normalized * Mathf.Sqrt(1f - minimumDepression * minimumDepression) - up * minimumDepression).normalized;
        }

        float mu = -Vector3.Dot(meter, up);
        float phase = Mathf.Acos(Mathf.Clamp(Vector3.Dot(meter, sunTravel), -1f, 1f));
        float sunFactor = LunarPhotometry.RadianceFactor(mu0, mu, phase);
        float earthMu0 = Vector3.Dot(up, toEarth);
        float earthPhase = Mathf.Acos(Mathf.Clamp(Vector3.Dot(meter, -toEarth), -1f, 1f));
        float earthFactor = LunarPhotometry.RadianceFactor(earthMu0, mu, earthPhase);
        float luminance = LunarPhotometry.MeanAlbedo * (sun.IlluminanceLux * sunFactor + earthLux * earthFactor) / Mathf.PI;

        // In daylight the ground reading keeps to the photographic range; at night it may
        // open up as far as the dark-sky exposure.
        float daylight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.02f, 0.05f, mu0));
        float lowest = Mathf.Lerp(sun.DarkSkyEV100, exposureRange.x, daylight);
        float ground = luminance > 0f
            ? Mathf.Log(luminance * 100f / MeterCalibrationK, 2f) - MiddleGreyCompensation - daylightCompensation * daylight
            : lowest;
        ground = Mathf.Clamp(ground, lowest, exposureRange.y);

        // Bright things in view other than this ground (the Earth, the Sun) still count.
        float nearSurface = Mathf.Max(ground, sun.SpaceEV100WithoutSurfaceBody);
        sun.MeteredEV100 = Mathf.Lerp(sun.SpaceEV100, nearSurface, surface);
    }

    void UpdateAmbient(Vector3 up, float sunElevationSine, Vector3 toEarth, float surface)
    {
        Color sunColor = sunLight.color.linear * sunLight.intensity;
        if (sunLight.useColorTemperature)
            sunColor *= Mathf.CorrelatedColorTemperatureToRGB(sunLight.colorTemperature);
        Color earthColor = Shader.GetGlobalColor(EarthshineColorId) * surface;
        Color bounce = groundAlbedo * (sunColor * sunElevationSine + earthColor * Mathf.Max(0f, Vector3.Dot(up, toEarth)));

        // Ground bounce: f(n) = bounce / 2 - (bounce / 2) * (n . up).
        // Earthshine: best two-band fit of max(0, n . d), 1/4 + (n . d) / 2.
        var sh = new SphericalHarmonicsL2();
        for (int c = 0; c < 3; c++)
        {
            float half = bounce[c] * 0.5f;
            float earth = earthColor[c];
            sh[c, 0] = (half + earth * 0.25f) / shConstant;
            sh[c, 1] = (-half * up.y + earth * 0.5f * toEarth.y) / shLinear;
            sh[c, 2] = (-half * up.z + earth * 0.5f * toEarth.z) / shLinear;
            sh[c, 3] = (-half * up.x + earth * 0.5f * toEarth.x) / shLinear;
        }
        Shader.SetGlobalFloat(EarthshineInSHId, surface);
        RenderSettings.ambientMode = AmbientMode.Custom;
        RenderSettings.ambientProbe = sh;
    }

    bool FindMoon()
    {
        if (moonCentre)
            return true;
        foreach (var generator in FindObjectsByType<CelestialBodyGenerator>())
        {
            if (generator.body && generator.body.shape is MoonShape)
            {
                moonCentre = generator.transform;
                moonRadius = generator.BodyScale;
                FindBodies();
                return true;
            }
        }
        return false;
    }

    void FindBodies()
    {
        moonBody = moonCentre.GetComponentInParent<CelestialBody>();
        foreach (var body in FindObjectsByType<CelestialBody>(FindObjectsSortMode.None))
        {
            if (!moonBody && body.bodyType == CelestialBody.BodyType.Moon)
                moonBody = body;
            if (body.bodyType == CelestialBody.BodyType.Planet && (!earthBody || body.bodyName == "Earth" || body.name == "Earth"))
                earthBody = body;
        }
        if (moonBody && moonBody.tidalLockTarget)
            earthBody = moonBody.tidalLockTarget;
    }
}
