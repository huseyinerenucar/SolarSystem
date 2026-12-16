using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

public class SpaceMeterTests
{
    readonly List<GameObject> created = new();

    [TearDown]
    public void TearDown()
    {
        foreach (GameObject go in created)
            Object.DestroyImmediate(go);
        created.Clear();
    }

    /// <summary>
    /// Before the first physics step the origin has not shifted and the camera is 3e9 m from
    /// it. Paused there, the meter must still see the sunlit planet in front of the camera.
    /// </summary>
    [Test]
    public void ReadingDoesNotDependOnTheDistanceToTheOrigin()
    {
        // Along the view, where rounding loses the rays; multiples of 256 are exact in float at 3e9.
        float near = Meter(Vector3.zero);
        float far = Meter(Vector3.forward * (256f * 11968496f));
        Assert.Greater(near, 10f, "a sunlit planet fills much of the frame");
        Assert.AreEqual(near, far, 0.01f);
    }

    /// <summary>A planet beside the frame, out of view, leaves the dark-sky exposure.</summary>
    [Test]
    public void BodyOutsideTheFrameIsNotMetered() =>
        Assert.AreEqual(-5f, Meter(Vector3.zero, 90f), 1e-4f);

    float Meter(Vector3 offset, float cameraYaw = 0f)
    {
        const float distance = 256f * 2400f, radius = 132729f;
        var sun = Make("Sun", offset + Vector3.back * 256f * 4000000f);
        sun.AddComponent<Light>();
        var caster = sun.AddComponent<SunShadowCaster>();
        var planet = Make("Planet", offset + Vector3.forward * distance).AddComponent<CelestialBody>();
        planet.bodyType = CelestialBody.BodyType.Planet;
        planet.radius = radius;
        var cam = Make("Camera", offset).AddComponent<Camera>();
        cam.transform.rotation = Quaternion.Euler(0f, cameraYaw, 0f);
        cam.fieldOfView = 60f;
        cam.aspect = 16f / 9f;

        // Only this test's planet, not the bodies of the open scene.
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        typeof(SunShadowCaster).GetField("bodies", flags).SetValue(caster, new[] { planet });
        typeof(SunShadowCaster).GetField("nextBodySearch", flags).SetValue(caster, float.PositiveInfinity);
        return (float)typeof(SunShadowCaster).GetMethod("MeterSpace", flags).Invoke(caster, new object[] { cam, 0f });
    }

    GameObject Make(string name, Vector3 position)
    {
        var go = new GameObject(name);
        go.transform.position = position;
        created.Add(go);
        return go;
    }
}
