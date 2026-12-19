using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Draws a planet's atmosphere (SolarSystem/Atmosphere) from AtmosphereModel, the real
/// Earth's air. The scene's planet is smaller than the real one (1:48), so positions
/// are divided by that scale before they reach the model: the air is as thick against
/// the planet as on Earth and has the real optical depths, hence the real colours.
///
/// The tables are built once on a worker thread; until they exist nothing is drawn and
/// the planet's own shaders get plain sunlight (_AtmosphereEnabled 0). The shell is a
/// child sphere with two materials, transmittance then in-scattered light; the shader
/// says why. Globals are set per camera, relative to it.
///
/// Clouds: one layer (CloudLayer), marched as a volume, whose cover EarthClouds.compute
/// bakes once into a cube map; the layer turns with the planet and drifts slowly east with
/// the game clock, so it needs no saved state. Moonlight and the night sky light the
/// clouds too, from LunarSurfaceLighting's globals. Without the compute shader there are
/// no clouds.
///
/// Near the planet every game camera is asked for URP's depth texture (scene views always
/// have one), and the shader ends its rays at the scene's depth (_ATMOSPHERE_DEPTH):
/// mountains and craft inside the air are not hazed as if they were on the ground sphere
/// behind them. Far away nothing inside the air is as large as a pixel, and the depth
/// texture would cost a prepass of the whole scene, so it is left alone.
///
/// It also tells SunShadowCaster the mean luminance of the air in view, a floor for the
/// exposure (from inside, the sky is the brightest thing in view and no body's disc
/// stands for it), and gives SunGlare the Sun's dimming through the air.
/// Runs before SunShadowCaster so the meter reads this frame's value.
/// </summary>
[RequireComponent(typeof(CelestialBody))]
[DefaultExecutionOrder(-10)]
public class PlanetAtmosphere : MonoBehaviour
{
    [SerializeField] Shader shader;
    [Tooltip("Radius of the planet's sea level in the scene, metres. 0 uses the body's radius.")]
    [SerializeField] float groundRadius;
    [Tooltip("Samples along a view ray.")]
    [SerializeField, Range(4, 64)] int steps = 24;
    [Tooltip("Rays per pixel near the limb once the air is thinner than a few pixels.")]
    [SerializeField, Range(1, 8)] int limbRays = 5;

    [Header("Clouds")]
    [Tooltip("EarthClouds.compute. None: no clouds.")]
    [SerializeField] ComputeShader cloudCompute;
    [SerializeField] int cloudSeed = 7;
    [Tooltip("Shifts the cover: negative clears the sky, positive fills it.")]
    [SerializeField, Range(-0.3f, 0.3f)] float cloudCoverage;
    [Tooltip("Eastward drift of the clouds over the ground, degrees per second of game time. 46 real days per turn against Earth's day, kept in proportion to the scene's 30 minute day, is about 0.0043.")]
    [SerializeField] float cloudDrift = 0.0043f;
    [Tooltip("Most steps through one stretch of the cloud layer. Far away six are used; the rest serve a camera near or inside the clouds.")]
    [SerializeField, Range(8, 64)] int cloudSteps = 32;
    [Tooltip("Read the scene's depth when the camera is nearer the centre than this many atmosphere radii.")]
    [SerializeField] float depthRange = 1.1f;

    // The unit sphere of ShellMesh is inscribed in the shell; this makes it enclose it.
    const float MeshMargin = 1.012f;
    const int MeterGrid = 5, MeterSteps = 12;
    const int CloudSize = 1024, CloudDetailSize = 64;

    static readonly int EnabledId = Shader.PropertyToID("_AtmosphereEnabled");
    static readonly int CentreId = Shader.PropertyToID("_AtmosphereCentre");
    static readonly int SunDirectionId = Shader.PropertyToID("_AtmosphereSunDirection");
    static readonly int ViewId = Shader.PropertyToID("_AtmosphereView");
    static readonly int CullId = Shader.PropertyToID("_Cull");
    static readonly int ZTestId = Shader.PropertyToID("_ZTest");
    static readonly int CloudId = Shader.PropertyToID("_AtmosphereCloud");
    static readonly int CloudFrameId = Shader.PropertyToID("_AtmosphereCloudFrame");
    static readonly int MoonlightId = Shader.PropertyToID("_AtmosphereMoonlight");
    static readonly int NightSkyId = Shader.PropertyToID("_AtmosphereNightSky");
    // Set by LunarSurfaceLighting.
    static readonly int MoonDirectionId = Shader.PropertyToID("_MoonlightDirection");
    static readonly int MoonIlluminanceId = Shader.PropertyToID("_MoonlightIlluminance");
    static readonly int NightIlluminanceId = Shader.PropertyToID("_NightSkyIlluminance");

    static readonly List<PlanetAtmosphere> instances = new();
    static Task<AtmosphereModel> sharedModel;

    /// <summary>The tables, built once per run on a worker thread.</summary>
    public static Task<AtmosphereModel> Model => sharedModel ??= Task.Run(() => new AtmosphereModel());

    CelestialBody body, sunBody;
    SunShadowCaster sun;
    AtmosphereModel model;
    Texture2D transmittance, multiScattering, irradiance;
    Material transmittanceMaterial, inscatterMaterial;
    GameObject shell;
    Mesh shellMesh;
    RenderTexture cloudCover, cloudDetail;
    // Cameras asked for the depth texture, with the setting they had before.
    readonly Dictionary<UniversalAdditionalCameraData, bool> depthCameras = new();
    readonly List<UniversalAdditionalCameraData> depthReleased = new();

    /// <summary>True once the tables exist and the air is drawn.</summary>
    public bool Ready => model != null;

    float GroundRadius => groundRadius > 0f ? groundRadius : body.radius;
    double KilometresPerMetre => AtmosphereModel.GroundRadius / GroundRadius;
    float TopRadius => (float)(AtmosphereModel.TopRadius / KilometresPerMetre);

    void OnEnable()
    {
        body = GetComponent<CelestialBody>();
        instances.Add(this);
        _ = Model;
        RenderPipelineManager.beginCameraRendering += OnBeginCamera;
    }

    void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
        instances.Remove(this);
        if (model != null)
            Shader.SetGlobalFloat(EnabledId, 0f);
        if (sun)
            sun.SkyLuminance = 0f;
        Shader.SetGlobalVector(CloudId, Vector4.zero);
        foreach (var pair in depthCameras)
            if (pair.Key)
                pair.Key.requiresDepthTexture = pair.Value;
        depthCameras.Clear();
        model = null;
        Release(ref cloudCover);
        Release(ref cloudDetail);
        Destroy(shell);
        Destroy(shellMesh);
        Destroy(transmittanceMaterial);
        Destroy(inscatterMaterial);
        Destroy(transmittance);
        Destroy(multiScattering);
        Destroy(irradiance);
    }

    void LateUpdate()
    {
        if (model == null)
        {
            if (!Model.IsCompletedSuccessfully || !shader)
                return;
            Build(Model.Result);
        }
        if (!sun)
        {
            sun = FindAnyObjectByType<SunShadowCaster>();
            sunBody = sun ? sun.GetComponentInParent<CelestialBody>() : null;
        }
        if (sun)
            sun.SkyLuminance = MeanAirLuminance(Camera.main);

        // The cloud layer's axes: the planet's, turned east about its axis by the drift.
        double time = SimulationLoop.Instance != null ? SimulationLoop.Instance.Clock.Time : 0.0;
        float drift = (float)(cloudDrift * time % 360.0);
        Quaternion cloudAxes = transform.rotation * Quaternion.AngleAxis(-drift, Vector3.up);
        Shader.SetGlobalMatrix(CloudFrameId, Matrix4x4.Rotate(Quaternion.Inverse(cloudAxes)));

        // Moonlight and the night sky on the clouds, as shares of sunlight.
        Vector4 toMoon = Shader.GetGlobalVector(MoonDirectionId);
        float sunLux = sun ? Mathf.Max(sun.IlluminanceLux, 1f) : 128000f;
        Shader.SetGlobalVector(MoonlightId, new Vector4(toMoon.x, toMoon.y, toMoon.z, Shader.GetGlobalFloat(MoonIlluminanceId) / sunLux));
        Shader.SetGlobalFloat(NightSkyId, Shader.GetGlobalFloat(NightIlluminanceId) / sunLux);

        // Cameras that went away or moved off give the depth texture back.
        depthReleased.Clear();
        foreach (var pair in depthCameras)
            if (!pair.Key || !Near(pair.Key.transform.position))
                depthReleased.Add(pair.Key);
        foreach (var data in depthReleased)
        {
            if (data)
                data.requiresDepthTexture = depthCameras[data];
            depthCameras.Remove(data);
        }
    }

    bool Near(Vector3 position) => (position - body.Position).magnitude < depthRange * TopRadius;

    // Whether this camera's frame has the depth texture. A game camera near the planet is
    // asked for it here, which URP honours from the next frame on: the request is counted
    // only once it was already set when the frame began.
    bool HasDepth(Camera cam)
    {
        if (!Near(cam.transform.position))
            return false;
        if (cam.cameraType == CameraType.SceneView)
            return true;
        if (cam.cameraType != CameraType.Game || !cam.TryGetComponent(out UniversalAdditionalCameraData data))
            return false;
        bool had = data.requiresDepthTexture;
        if (!depthCameras.ContainsKey(data))
        {
            depthCameras.Add(data, had);
            data.requiresDepthTexture = true;
        }
        return had;
    }

    void BakeClouds()
    {
        if (!cloudCompute || !SystemInfo.supportsComputeShaders)
            return;
        GraphicsFormat format = SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, GraphicsFormatUsage.LoadStore)
            ? GraphicsFormat.R8_UNorm
            : GraphicsFormat.R32_SFloat;
        cloudCover = new RenderTexture(new RenderTextureDescriptor(CloudSize, CloudSize, format, GraphicsFormat.None)
        {
            dimension = TextureDimension.Cube,
            useMipMap = true,
            autoGenerateMips = false,
            msaaSamples = 1,
        }) { name = "Cloud Cover", filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp, anisoLevel = 0 };
        cloudCover.Create();
        // Compute shaders cannot write a cube map: bake the faces into an array, then copy.
        var faces = new RenderTexture(new RenderTextureDescriptor(CloudSize, CloudSize, format, GraphicsFormat.None)
        {
            dimension = TextureDimension.Tex2DArray,
            volumeDepth = 6,
            enableRandomWrite = true,
            msaaSamples = 1,
        });
        faces.Create();
        cloudDetail = new RenderTexture(new RenderTextureDescriptor(CloudDetailSize, CloudDetailSize, format, GraphicsFormat.None)
        {
            dimension = TextureDimension.Tex3D,
            volumeDepth = CloudDetailSize,
            enableRandomWrite = true,
            msaaSamples = 1,
        }) { name = "Cloud Detail", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat };
        cloudDetail.Create();

        cloudCompute.SetInt("_Seed", cloudSeed);
        cloudCompute.SetFloat("_Coverage", cloudCoverage);
        int cover = cloudCompute.FindKernel("BakeCover");
        cloudCompute.SetInt("_Size", CloudSize);
        cloudCompute.SetTexture(cover, "_Cover", faces);
        cloudCompute.Dispatch(cover, (CloudSize + 7) / 8, (CloudSize + 7) / 8, 6);
        for (int face = 0; face < 6; face++)
            Graphics.CopyTexture(faces, face, 0, cloudCover, face, 0);
        cloudCover.GenerateMips();
        faces.Release();
        Destroy(faces);
        int detail = cloudCompute.FindKernel("BakeDetail");
        cloudCompute.SetInt("_DetailSize", CloudDetailSize);
        cloudCompute.SetTexture(detail, "_Detail", cloudDetail);
        int groups = (CloudDetailSize + 3) / 4;
        cloudCompute.Dispatch(detail, groups, groups, groups);

        Shader.SetGlobalTexture("_AtmosphereCloudCover", cloudCover);
        Shader.SetGlobalTexture("_AtmosphereCloudDetail", cloudDetail);
        // A texel of the cover at a face centre, in km on the ground.
        float texel = (float)(2.0 * AtmosphereModel.GroundRadius / CloudSize);
        Shader.SetGlobalVector(CloudId, new Vector4((float)(AtmosphereModel.GroundRadius + CloudLayer.BaseAltitude),
            (float)CloudLayer.MaxOpticalDepth, (float)CloudLayer.Anisotropy, texel));
        Shader.SetGlobalVector("_AtmosphereCloudShape", new Vector4((float)(AtmosphereModel.GroundRadius + CloudLayer.TopAltitude),
            (float)CloudLayer.Thinnest, (float)CloudLayer.PerOpticalDepth, cloudSteps));
    }

    static void Release(ref RenderTexture texture)
    {
        if (!texture)
            return;
        texture.Release();
        Destroy(texture);
        texture = null;
    }

    void Build(AtmosphereModel built)
    {
        model = built;
        transmittance = Table("Atmosphere Transmittance", AtmosphereModel.TransmittanceWidth, AtmosphereModel.TransmittanceHeight, model.Transmittance);
        multiScattering = Table("Atmosphere Multiple Scattering", AtmosphereModel.MultiScatteringSize, AtmosphereModel.MultiScatteringSize, model.MultiScattering);
        irradiance = Table("Atmosphere Sky Irradiance", AtmosphereModel.IrradianceSize, 1, model.Irradiance);
        Shader.SetGlobalTexture("_AtmosphereTransmittance", transmittance);
        Shader.SetGlobalTexture("_AtmosphereMultiScattering", multiScattering);
        Shader.SetGlobalTexture("_AtmosphereIrradiance", irradiance);
        Shader.SetGlobalVector("_AtmosphereRadii", new Vector4((float)AtmosphereModel.GroundRadius, (float)AtmosphereModel.TopRadius,
            (float)AtmosphereModel.OzoneCentre, (float)AtmosphereModel.OzoneHalfWidth));
        Vector3D rayleigh = AtmosphereModel.RayleighScattering, ozone = AtmosphereModel.OzoneAbsorption;
        Shader.SetGlobalVector("_AtmosphereRayleigh", new Vector4((float)rayleigh.x, (float)rayleigh.y, (float)rayleigh.z,
            (float)(1.0 / AtmosphereModel.RayleighScaleHeight)));
        Shader.SetGlobalVector("_AtmosphereMie", new Vector4((float)AtmosphereModel.MieScattering, (float)AtmosphereModel.MieExtinction,
            (float)(1.0 / AtmosphereModel.MieScaleHeight), (float)AtmosphereModel.MieAnisotropy));
        Shader.SetGlobalVector("_AtmosphereOzone", new Vector4((float)ozone.x, (float)ozone.y, (float)ozone.z,
            (float)AtmosphereModel.SunAngularRadius));
        Shader.SetGlobalVector("_AtmosphereTableSizes", new Vector4(AtmosphereModel.TransmittanceWidth, AtmosphereModel.TransmittanceHeight,
            AtmosphereModel.MultiScatteringSize, AtmosphereModel.IrradianceSize));

        BakeClouds();

        transmittanceMaterial = PassMaterial("Atmosphere Transmittance", BlendMode.Zero, BlendMode.SrcColor, 0);
        transmittanceMaterial.EnableKeyword("_ATMOSPHERE_TRANSMITTANCE");
        // Alpha carries the clouds' transmittance: destination * alpha + light.
        inscatterMaterial = PassMaterial("Atmosphere Inscatter", BlendMode.One, BlendMode.SrcAlpha, 1);

        shellMesh = ShellMesh();
        shell = new GameObject("Atmosphere Shell");
        shell.transform.SetParent(transform, false);
        shell.transform.localScale = Vector3.one * (TopRadius * MeshMargin / Mathf.Max(transform.lossyScale.x, 1e-6f));
        shell.AddComponent<MeshFilter>().sharedMesh = shellMesh;
        var renderer = shell.AddComponent<MeshRenderer>();
        // One sub-mesh, two materials: Unity draws it once with each, in queue order.
        renderer.sharedMaterials = new[] { transmittanceMaterial, inscatterMaterial };
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        Shader.SetGlobalFloat(EnabledId, 1f);
    }

    static Texture2D Table(string name, int width, int height, float[] data)
    {
        var texture = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true)
        {
            name = name,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
        };
        texture.SetPixelData(data, 0);
        texture.Apply(false, true);
        return texture;
    }

    Material PassMaterial(string name, BlendMode source, BlendMode destination, int order)
    {
        var material = new Material(shader) { name = name };
        material.SetFloat("_SrcBlend", (float)source);
        material.SetFloat("_DstBlend", (float)destination);
        material.SetFloat("_Steps", steps);
        material.SetFloat("_LimbRays", limbRays);
        material.renderQueue = shader.renderQueue + order;
        return material;
    }

    static Mesh ShellMesh()
    {
        const int longitudes = 32, latitudes = 16;
        var vertices = new List<Vector3>();
        var triangles = new List<int>();
        for (int j = 0; j <= latitudes; j++)
        for (int i = 0; i <= longitudes; i++)
        {
            float polar = Mathf.PI * j / latitudes, azimuth = 2f * Mathf.PI * i / longitudes;
            vertices.Add(new Vector3(Mathf.Sin(polar) * Mathf.Cos(azimuth), Mathf.Cos(polar), Mathf.Sin(polar) * Mathf.Sin(azimuth)));
        }
        for (int j = 0; j < latitudes; j++)
        for (int i = 0; i < longitudes; i++)
        {
            int a = j * (longitudes + 1) + i, b = a + longitudes + 1;
            triangles.AddRange(new[] { a, a + 1, b, a + 1, b + 1, b });
        }
        var mesh = new Mesh { name = "Atmosphere Shell" };
        mesh.SetVertices(vertices);
        mesh.SetTriangles(triangles, 0);
        mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 2.2f);
        return mesh;
    }

    void OnBeginCamera(ScriptableRenderContext context, Camera cam)
    {
        if (model == null || cam.cameraType == CameraType.Preview)
            return;
        Vector3 centre = body.Position - cam.transform.position;
        Shader.SetGlobalVector(CentreId, new Vector4(centre.x, centre.y, centre.z, (float)KilometresPerMetre));
        Shader.SetGlobalVector(SunDirectionId, SunDirection());
        float pixelAngle = 2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(cam.pixelHeight, 1);
        float meshRadius = TopRadius * MeshMargin;
        Shader.SetGlobalVector(ViewId, new Vector4(pixelAngle, meshRadius, 0f, 0f));

        // Outside: front faces, depth tested, so nearer things hide the air. Inside (or
        // about to cross the shell, which the near plane would cut): back faces, always.
        bool inside = centre.magnitude < meshRadius * 1.002f + cam.nearClipPlane * 4f;
        float cull = (float)(inside ? CullMode.Front : CullMode.Back);
        float depthTest = (float)(inside ? CompareFunction.Always : CompareFunction.LessEqual);
        transmittanceMaterial.SetFloat(CullId, cull);
        transmittanceMaterial.SetFloat(ZTestId, depthTest);
        inscatterMaterial.SetFloat(CullId, cull);
        inscatterMaterial.SetFloat(ZTestId, depthTest);

        bool depth = HasDepth(cam);
        SetKeyword(transmittanceMaterial, "_ATMOSPHERE_DEPTH", depth);
        SetKeyword(inscatterMaterial, "_ATMOSPHERE_DEPTH", depth);
    }

    static void SetKeyword(Material material, string keyword, bool on)
    {
        if (on)
            material.EnableKeyword(keyword);
        else
            material.DisableKeyword(keyword);
    }

    Vector3 SunDirection()
    {
        Vector3 from = body.Position;
        Vector3 to = sunBody ? sunBody.Position : sun ? sun.transform.position : from + Vector3.up;
        return (to - from).normalized;
    }

    // Mean luminance of the air over a grid of view rays, cd/m^2. Zero far from the planet,
    // where the body meter of SunShadowCaster stands for it.
    float MeanAirLuminance(Camera cam)
    {
        if (!cam)
            return 0f;
        Vector3 offset = cam.transform.position - body.Position;
        if (offset.magnitude > 4f * TopRadius)
            return 0f;
        Vector3D origin = new Vector3D(offset) * KilometresPerMetre;
        Vector3D sunDirection = new Vector3D(SunDirection());
        float tanHalf = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
        Transform t = cam.transform;
        double sum = 0.0;
        for (int y = 0; y < MeterGrid; y++)
        for (int x = 0; x < MeterGrid; x++)
        {
            float u = (x + 0.5f) / MeterGrid * 2f - 1f;
            float v = (y + 0.5f) / MeterGrid * 2f - 1f;
            Vector3 ray = (t.forward + t.right * (u * tanHalf * cam.aspect) + t.up * (v * tanHalf)).normalized;
            sum += Luminance(model.SkyRadiance(origin, new Vector3D(ray), sunDirection, MeterSteps));
        }
        return (float)(sum / (MeterGrid * MeterGrid)) * sun.IlluminanceLux;
    }

    /// <summary>
    /// Share of the Sun's light that reaches the eye through every atmosphere on the way,
    /// as luminance. 1 in space.
    /// </summary>
    public static float SunTransmittance(Vector3 eye, Vector3 directionToSun)
    {
        double through = 1.0;
        foreach (var atmosphere in instances)
        {
            if (atmosphere.model == null)
                continue;
            Vector3D origin = new Vector3D(eye - atmosphere.body.Position) * atmosphere.KilometresPerMetre;
            through *= Luminance(atmosphere.model.ViewTransmittance(origin, new Vector3D(directionToSun)));
        }
        return (float)through;
    }

    static double Luminance(Vector3D rgb) => 0.2126 * rgb.x + 0.7152 * rgb.y + 0.0722 * rgb.z;
}
