using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// Stage 1.8: one camera draws everything from 0.1 m to the Sun (3×10⁹ m). With a reversed,
/// floating-point depth buffer the smallest gap the depth test resolves is a fixed share of
/// the distance, about 1–3×10⁻⁷ when measured, so no camera stack or scaled space is
/// needed. These tests fail if the depth buffer loses that property (a 24-bit or
/// forward-Z buffer resolves nothing far away), and check that the camera sends no mouse
/// events, whose raycast breaks far from the origin. See docs/yol-haritasi.md, stage 1.8.
/// </summary>
public class DepthPrecisionTests
{
    /// <summary>The main camera's planes in Solar System.unity.</summary>
    const float Near = 0.1f, Far = 1.916667e11f;
    /// <summary>Gaps of this share of the distance must always be resolved.</summary>
    const double ResolvedShare = 1e-6;
    /// <summary>Gaps of this share must not be (shows the probe can see z-fighting).</summary>
    const double UnresolvedShare = 1e-9;
    const int Size = 128;
    const int Layer = 31;

    readonly List<Object> created = new();

    [TearDown]
    public void TearDown()
    {
        foreach (Object o in created)
            if (o != null)
                Object.DestroyImmediate(o);
        created.Clear();
        SceneFrame.Reset(); // the floating origin may have shifted the frame
    }

    T Track<T>(T o) where T : Object
    {
        created.Add(o);
        return o;
    }

    Material Unlit(Color colour, int queue)
    {
        var m = Track(new Material(Shader.Find("Universal Render Pipeline/Unlit")));
        m.SetColor("_BaseColor", colour);
        m.renderQueue = queue;
        return m;
    }

    /// <summary>
    /// Share of the covered pixels where the far quad shows through the near one. Both are
    /// opaque, at d and d + gap, tilted by <paramref name="tilt"/> degrees; the one in the
    /// lower queue draws first.
    /// </summary>
    float Leak(Camera camera, RenderTexture target, double d, double gap, float tilt, bool nearFirst)
    {
        Material near = Unlit(Color.green, nearFirst ? 2000 : 2001);
        Material far = Unlit(Color.red, nearFirst ? 2001 : 2000);
        var root = Track(new GameObject("Depth probe"));
        foreach ((Material m, double z) in new[] { (near, d), (far, d + gap) })
        {
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Object.DestroyImmediate(quad.GetComponent<Collider>());
            quad.layer = Layer;
            quad.transform.SetParent(root.transform, false);
            quad.transform.SetPositionAndRotation(new Vector3(0, 0, (float)z), Quaternion.Euler(tilt, 0, 0));
            quad.transform.localScale = Vector3.one * (float)d;
            quad.GetComponent<Renderer>().sharedMaterial = m;
        }

        camera.Render();
        var image = Track(new Texture2D(Size, Size, TextureFormat.RGBA32, false));
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = target;
        image.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
        RenderTexture.active = previous;
        Object.DestroyImmediate(root);

        int red = 0, covered = 0;
        foreach (Color32 p in image.GetPixels32())
        {
            if (p.r > 128 && p.g < 100) red++;
            if (p.r > 128 || p.g > 128) covered++;
        }
        Assert.Greater(covered, Size * Size / 20,$"the quads at {d:E0} m cover too little of the image");
        return (float)red / covered;
    }

    [Test]
    public void DepthBufferResolvesAFixedShareOfTheDistance()
    {
        Assert.IsTrue(SystemInfo.usesReversedZBuffer, $"{SystemInfo.graphicsDeviceType} has no reversed depth buffer");

        var go = Track(new GameObject("Depth Camera"));
        var camera = go.AddComponent<Camera>();
        camera.enabled = false;
        camera.nearClipPlane = Near;
        camera.farClipPlane = Far;
        camera.fieldOfView = 60f;
        camera.cullingMask = 1 << Layer;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = Color.black;
        camera.allowMSAA = false;
        var target = Track(new RenderTexture(Size, Size, 32, RenderTextureFormat.ARGB32));
        camera.targetTexture = target;

        var report = new System.Text.StringBuilder();
        bool sawFighting = false;
        for (double d = 0.3; d < 4e9; d *= 10)
            foreach (float tilt in new[] { 0f, 75f })
                foreach (bool nearFirst in new[] { true, false })
                {
                    float leak = Leak(camera, target, d, d * ResolvedShare, tilt, nearFirst);
                    report.AppendLine($"{d:E0} m, tilt {tilt}°, near first {nearFirst}: leak {leak:P1}");
                    Assert.Less(leak, 0.01f, $"a gap of {d * ResolvedShare:G3} m at {d:E0} m is not resolved\n{report}");
                    // Only a far quad drawn second can win a tie in the depth test.
                    if (nearFirst && Leak(camera, target, d, d * UnresolvedShare, tilt, true) > 0.5f)
                        sawFighting = true;
                }
        camera.targetTexture = null;
        Debug.Log($"Depth precision, gap = {ResolvedShare:E0} of the distance:\n{report}");
        Assert.IsTrue(sawFighting, "even a gap of 1e-9 of the distance was resolved: the probe cannot see z-fighting");
    }

    [UnityTest]
    public IEnumerator CameraFarFromTheOriginSendsNoMouseEvents()
    {
        var cameraObject = Track(new GameObject("Main Camera") { tag = "MainCamera" });
        cameraObject.transform.position = new Vector3(3.06e9f, 0, 0);
        var camera = cameraObject.AddComponent<Camera>();
        camera.nearClipPlane = Near;
        camera.farClipPlane = Far;
        Assert.AreNotEqual(0, camera.eventMask);

        int frustumErrors = 0;
        void Count(string message, string stack, LogType type)
        {
            if (message.Contains("out of view frustum"))
                frustumErrors++;
        }
        Application.logMessageReceived += Count;
        try
        {
            Track(new GameObject("Floating Origin")).AddComponent<FloatingOriginController>();
            Assert.AreEqual(0, camera.eventMask, "the main camera still sends mouse events");
            yield return null;
            yield return null;
            Assert.AreEqual(0, frustumErrors);
        }
        finally
        {
            Application.logMessageReceived -= Count;
        }
    }
}
