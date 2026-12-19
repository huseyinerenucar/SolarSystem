using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

public class VehicleCameraTests
{
    GameObject moonObject, rover, player, obstacle;
    ScriptableVariables variables;
    DriveStation station;
    VehicleCamera view;

    Vector3 Pivot => rover.transform.position + Vector3.up * 1.2f;
    float Length => Vector3.Distance(Pivot, player.transform.position);

    [SetUp]
    public void SetUp()
    {
        SceneFrame.Reset();
        moonObject = new GameObject("Test Moon", typeof(Rigidbody));
        moonObject.SetActive(false);
        var moon = moonObject.AddComponent<CelestialBody>();
        moon.bodyName = "Test Moon";
        moon.radius = 1000f;
        moon.skipGeneration = true;
        moonObject.SetActive(true);
        var surface = moonObject.AddComponent<MoonSurface>();
        surface.Initialise(moon, new MoonHeightField(System.Array.Empty<CraterData>(), 0, 0, null, null, null), true);

        rover = new GameObject("Rover");
        rover.transform.position = Vector3.up * (moon.radius + 1f);
        rover.AddComponent<Rigidbody>().isKinematic = true;
        station = rover.AddComponent<DriveStation>();
        station.surface = surface;
        station.mode = DriveMode.Seat;

        player = new GameObject("Player");
        player.SetActive(false);
        player.AddComponent<Rigidbody>();
        var eye = new GameObject("Eye");
        eye.transform.SetParent(player.transform, false);
        eye.AddComponent<Camera>().enabled = false;
        var free = player.AddComponent<FreeCamera>();
        variables = ScriptableObject.CreateInstance<ScriptableVariables>();
        variables.isUIMode = true;
        typeof(FreeCamera).GetField("scriptableVariables", BindingFlags.NonPublic | BindingFlags.Instance)
            .SetValue(free, variables);
        view = player.AddComponent<VehicleCamera>();
        player.SetActive(true);
    }

    [TearDown]
    public void TearDown()
    {
        Object.DestroyImmediate(player);
        Object.DestroyImmediate(variables);
        Object.DestroyImmediate(obstacle);
        Object.DestroyImmediate(rover);
        Object.DestroyImmediate(moonObject);
        SceneFrame.Reset();
    }

    BoxCollider BoxBehind()
    {
        obstacle = new GameObject("Obstacle");
        obstacle.transform.position = Pivot + Vector3.back * 4f;
        return obstacle.AddComponent<BoxCollider>();
    }

    [UnityTest]
    public IEnumerator StopsBeforeBoxOnAttachAndExtendsAfterRemoval()
    {
        BoxCollider box = BoxBehind();
        Physics.SyncTransforms();
        // Keep zero pitch so the boom runs along -Z.
        view.Attach(station, bring: false);
        Assert.That(box.bounds.Contains(player.transform.position), Is.False);
        Assert.That(player.transform.position.z, Is.InRange(box.bounds.max.z + 0.01f, Pivot.z - 0.01f));
        float shortened = Length;
        const float full = 9f;
        box.enabled = false;
        yield return null;
        Assert.That(Length, Is.InRange(shortened, full - 0.001f));
        float deadline = Time.realtimeSinceStartup + 5f;
        while (Length < full - 0.01f && Time.realtimeSinceStartup < deadline)
            yield return null;
        Assert.That(Length, Is.EqualTo(full).Within(0.01f));
    }

    [Test]
    public void IgnoresVehiclePartsAndTriggers()
    {
        BoxCollider part = BoxBehind();
        part.transform.SetParent(rover.transform, true);
        var trigger = moonObject.AddComponent<BoxCollider>();
        trigger.center = Pivot + Vector3.back * 2f;
        trigger.isTrigger = true;
        Physics.SyncTransforms();
        view.Attach(station, bring: false);
        Assert.That(Length, Is.EqualTo(view.distance).Within(0.001f));
    }

    [Test]
    public void ShowroomKeepsFullDistanceAndRemoteUsesMount()
    {
        BoxBehind();
        Physics.SyncTransforms();
        station.mode = DriveMode.Remote;
        view.Showroom = true;
        view.Attach(station, bring: false);
        Assert.That(Length, Is.EqualTo(view.distance).Within(0.001f));
        view.Release();
        view.Showroom = false;
        view.Attach(station, bring: false);
        Assert.That(player.transform.position, Is.EqualTo(rover.transform.TransformPoint(station.cameraMount)));
    }
}
