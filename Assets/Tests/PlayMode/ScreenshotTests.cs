using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

/// <summary>
/// Visual regression: fixed camera views of the rock library under the project's own
/// shaders and lighting, compared with reference images in Tests/Screenshots.
///
/// The first run on a machine writes the missing references and passes with a warning;
/// commit them (they are Git LFS files). A failing run writes the actual image and a
/// difference image to Logs/Screenshots. Change a reference on purpose by deleting it and
/// running the test again. References depend on the GPU, driver and quality level, so a
/// new machine starts from its own references.
/// </summary>
public class ScreenshotTests
{
    const int Width = 512, Height = 320;
    /// <summary>A channel off by more than this (of 255) makes a pixel differ.</summary>
    const int PixelTolerance = 8;
    /// <summary>Largest share of differing pixels.</summary>
    const float DifferingShare = 0.002f;
    /// <summary>Largest mean absolute difference per channel, of 255.</summary>
    const float MeanTolerance = 0.5f;

    static string ReferenceFolder => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Tests", "Screenshots"));
    static string OutputFolder => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "Screenshots"));

    static readonly Vector3 Origin = new(0, 5000, 0); // away from anything else in the test scene

    /// <summary>The default skybox's ambient probe, under which the references were taken (9 coefficients each for R, G, B).</summary>
    static readonly float[] ReferenceAmbient =
    {
        0.180283785f, -0.00568231149f, -0.0125606805f, 0.007252015f, 0.005699968f, -0.009872423f, 0.0103301583f, -0.010436317f, 0.02503557f,
        0.225714117f, 0.04134383f, -0.0197532624f, 0.0114032608f, 0.009111973f, -0.01578327f, 0.014379967f, -0.0152235953f, 0.034436062f,
        0.306922853f, 0.127484947f, -0.0340533927f, 0.0196566433f, 0.016365191f, -0.02834915f, 0.0177155528f, -0.0220852569f, 0.0404654965f,
    };

    readonly List<Object> created = new();
    AmbientMode ambientMode;
    SphericalHarmonicsL2 ambientProbe;
#if UNITY_EDITOR
    bool asyncShaders;
#endif

    [SetUp]
    public void SetUp()
    {
#if UNITY_EDITOR
        // Without this the first frames draw the cyan placeholder while shaders compile.
        asyncShaders = UnityEditor.ShaderUtil.allowAsyncCompilation;
        UnityEditor.ShaderUtil.allowAsyncCompilation = false;
#endif
        // The lunar shaders read these globals; fix them instead of inheriting a scene's.
        Shader.SetGlobalVector("_EarthshineDirection", Vector3.up);
        Shader.SetGlobalColor("_EarthshineColor", Color.black);
        Shader.SetGlobalFloat("_EarthshineInSH", 0f);
        Shader.SetGlobalFloat("_CameraExposure", 1f);
        // So is the ambient light: a test that loaded a scene before this one leaves another.
        ambientMode = RenderSettings.ambientMode;
        ambientProbe = RenderSettings.ambientProbe;
        var probe = new SphericalHarmonicsL2();
        for (int i = 0; i < ReferenceAmbient.Length; i++)
            probe[i / 9, i % 9] = ReferenceAmbient[i];
        RenderSettings.ambientMode = AmbientMode.Custom;
        RenderSettings.ambientProbe = probe;
    }

    [TearDown]
    public void TearDown()
    {
        RenderSettings.ambientMode = ambientMode;
        RenderSettings.ambientProbe = ambientProbe;
#if UNITY_EDITOR
        UnityEditor.ShaderUtil.allowAsyncCompilation = asyncShaders;
#endif
        foreach (Object o in created)
            if (o != null)
                Object.DestroyImmediate(o);
        created.Clear();
    }

    T Track<T>(T o) where T : Object
    {
        created.Add(o);
        return o;
    }

    static RockLibrary LoadLibrary()
    {
#if UNITY_EDITOR
        return UnityEditor.AssetDatabase.LoadAssetAtPath<RockLibrary>("Assets/Graphics/Rocks/RockLibrary.asset");
#else
        return null;
#endif
    }

    /// <summary>Every rock variant in a 4 × 3 grid, at the given LOD.</summary>
    void PlaceRocks(RockLibrary library, int lod)
    {
        for (int i = 0; i < library.variants.Length; i++)
        {
            RockLibrary.Variant v = library.variants[i];
            var go = Track(new GameObject(v.name));
            go.transform.position = Origin + new Vector3((i % 4 - 1.5f) * 1.6f, 0, (i / 4 - 1f) * 1.6f);
            go.transform.rotation = Quaternion.Euler(0, i * 37f, 0);
            go.AddComponent<MeshFilter>().sharedMesh = v.lods[Mathf.Min(lod, v.lods.Length - 1)];
            go.AddComponent<MeshRenderer>().sharedMaterial = v.material;
        }
    }

    void Sun(float elevation, float azimuth)
    {
        var go = Track(new GameObject("Test Sun"));
        go.transform.rotation = Quaternion.Euler(elevation, azimuth, 0);
        var light = go.AddComponent<Light>();
        light.type = LightType.Directional;
        light.intensity = 1f;
        light.color = Color.white;
        light.shadows = LightShadows.Soft;
    }

    Texture2D Render(Vector3 position, Vector3 target)
    {
        var go = Track(new GameObject("Test Camera"));
        go.transform.position = Origin + position;
        go.transform.LookAt(Origin + target);
        var camera = go.AddComponent<Camera>();
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = Color.black;
        camera.fieldOfView = 40f;
        camera.nearClipPlane = 0.1f;
        camera.farClipPlane = 100f;
        camera.allowMSAA = false;
        camera.allowHDR = false;
        var target2 = Track(new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB));
        camera.targetTexture = target2;
        camera.Render();
        camera.Render(); // the second frame has warmed-up shadows and shaders

        var image = Track(new Texture2D(Width, Height, TextureFormat.RGBA32, false));
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = target2;
        image.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
        image.Apply();
        RenderTexture.active = previous;
        camera.targetTexture = null;
        return image;
    }

    void Compare(string name, Texture2D actual)
    {
        string reference = Path.Combine(ReferenceFolder, name + ".png");
        Color32[] pixels = actual.GetPixels32();
        long lit = 0;
        foreach (Color32 p in pixels)
            lit += p.r + p.g + p.b;
        Assert.Greater(lit / (3.0 * pixels.Length), 2.0, $"{name}: the image is black; the view or the lighting is broken");

        if (!File.Exists(reference))
        {
            Directory.CreateDirectory(ReferenceFolder);
            File.WriteAllBytes(reference, actual.EncodeToPNG());
            Debug.LogWarning($"Screenshot {name}: no reference, wrote {reference}. Commit it.");
            return;
        }

        var expected = Track(new Texture2D(2, 2, TextureFormat.RGBA32, false));
        Assert.IsTrue(expected.LoadImage(File.ReadAllBytes(reference)), $"{name}: cannot read {reference}");
        Assert.AreEqual(new Vector2Int(Width, Height), new Vector2Int(expected.width, expected.height), $"{name}: the reference has another size");

        Color32[] want = expected.GetPixels32();
        var diff = new Color32[pixels.Length];
        int differing = 0;
        long total = 0;
        for (int i = 0; i < pixels.Length; i++)
        {
            int dr = Mathf.Abs(pixels[i].r - want[i].r), dg = Mathf.Abs(pixels[i].g - want[i].g), db = Mathf.Abs(pixels[i].b - want[i].b);
            total += dr + dg + db;
            int worst = Mathf.Max(dr, Mathf.Max(dg, db));
            if (worst > PixelTolerance)
                differing++;
            byte d = (byte)Mathf.Min(255, worst * 8);
            diff[i] = new Color32(d, d, d, 255);
        }
        float share = differing / (float)pixels.Length;
        float mean = total / (3f * pixels.Length);
        Debug.Log($"Screenshot {name}: {share:P3} of pixels differ by more than {PixelTolerance}, mean difference {mean:F3} of 255 (quality '{QualitySettings.names[QualitySettings.GetQualityLevel()]}')");

        if (share > DifferingShare || mean > MeanTolerance)
        {
            Directory.CreateDirectory(OutputFolder);
            File.WriteAllBytes(Path.Combine(OutputFolder, name + "-actual.png"), actual.EncodeToPNG());
            var diffImage = Track(new Texture2D(Width, Height, TextureFormat.RGBA32, false));
            diffImage.SetPixels32(diff);
            File.WriteAllBytes(Path.Combine(OutputFolder, name + "-diff.png"), diffImage.EncodeToPNG());
            Assert.Fail($"{name}: {share:P3} of pixels differ, mean {mean:F3} of 255; actual and difference images are in {OutputFolder}");
        }
    }

    IEnumerator View(string name, int lod, float sunElevation, float sunAzimuth, Vector3 camera)
    {
        RockLibrary library = LoadLibrary();
        if (library == null || library.variants == null || library.variants.Length == 0)
            Assert.Ignore("No rock library (player build, or Tools > Rocks > Build Rock Library not run).");
        PlaceRocks(library, lod);
        Sun(sunElevation, sunAzimuth);
        yield return null;
        Compare(name, Render(camera, Vector3.zero));
    }

    [UnityTest]
    public IEnumerator RocksSideLit() => View("rocks-side-lit", 0, 25f, 60f, new Vector3(0, 4f, -8.5f));

    /// <summary>The Sun behind the camera: the opposition surge and the phase function.</summary>
    [UnityTest]
    public IEnumerator RocksAtOpposition() => View("rocks-opposition", 0, 30f, 0f, new Vector3(0, 4f, -8.5f));

    /// <summary>The Sun low ahead of the camera: the rocks' rims and the shadow side.</summary>
    [UnityTest]
    public IEnumerator RocksAgainstTheSun() => View("rocks-against-sun", 0, 12f, 180f, new Vector3(0, 3f, -8.5f));

    [UnityTest]
    public IEnumerator RocksLowestLod() => View("rocks-lod2", 2, 25f, 60f, new Vector3(0, 4f, -8.5f));
}
