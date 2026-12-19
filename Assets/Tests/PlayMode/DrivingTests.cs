using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

/// <summary>
/// Stage 3.3: the player's base on a spinning, drifting Moon. Keys drive the manned rover from
/// an outside camera and the unmanned one through its own; a lost radio link stops the unmanned
/// rover; leaving gives the view back to the free camera; saving works at the controls.
/// </summary>
public partial class DrivingTests
{
    const double MoonRadius = 36195.83;
    const float MoonGravity = 1.62f;
    // As in SurfaceDropTests: about 100 times the real Moon's spin.
    const double MoonSpin = 0.002;
    const float Step = 0.02f;

    readonly List<GameObject> created = new();
    readonly List<Object> assets = new();
    MoonHeightField field;
    Keyboard keyboard;
    InputSettings.BackgroundBehavior background;
    InputSettings.EditorInputBehaviorInPlayMode editorInput;

    CelestialBody moon;
    SimulationLoop loop;
    MoonSurface surface;
    PlayerDriver driver;
    VehicleCamera view;
    FreeCamera free;
    PlayerFleet fleet;

    [SetUp]
    public void SetUp()
    {
        // The editor may be in the background while the tests run.
        background = InputSystem.settings.backgroundBehavior;
        editorInput = InputSystem.settings.editorInputBehaviorInPlayMode;
        InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        keyboard = InputSystem.AddDevice<Keyboard>("Test Keyboard");
    }

    [UnityTearDown]
    public IEnumerator TearDown()
    {
        InputSystem.RemoveDevice(keyboard);
        InputSystem.settings.backgroundBehavior = background;
        InputSystem.settings.editorInputBehaviorInPlayMode = editorInput;
        foreach (DriveStation s in new List<DriveStation>(DriveStation.All))
            Object.DestroyImmediate(s.gameObject);
        foreach (CommsAntenna a in new List<CommsAntenna>(CommsAntenna.All))
            Object.DestroyImmediate(a.gameObject);
        // Spawned by the fleet, not one of the objects the tests made.
        foreach (VehicleRecovery r in Object.FindObjectsByType<VehicleRecovery>(FindObjectsSortMode.None))
            Object.DestroyImmediate(r.gameObject);
        foreach (PhysicsIsland island in new List<PhysicsIsland>(PhysicsIsland.All))
            island.Close();
        foreach (GameObject go in created)
            if (go != null)
                Object.DestroyImmediate(go);
        created.Clear();
        foreach (Object o in assets)
            Object.DestroyImmediate(o);
        assets.Clear();
        yield return null;
        field?.Dispose();
        field = null;
        GravityBody.Sources = null;
        SceneFrame.Reset();
    }

    GameObject Make(string name)
    {
        var go = new GameObject(name);
        created.Add(go);
        return go;
    }

    /// <summary>A Moon, its surface service, the player's camera 3 km up at 0°, 0° and the base at 0.5°, 0.5°.</summary>
    IEnumerator Build()
    {
        SceneFrame.Reset();
        field = new MoonHeightField(
            new[] { new CraterData { centre = math.normalize(new float3(1, 1, 0.03f)), radius = 0.004f, floor = -0.3f, smoothness = 0.8f } },
            0.42f, 1.23f, new float[] { 0, 0, 0, 4, 0.5f, 2, 400, 0.004f, 0 }, null, null);

        GameObject moonObject = Make("Test Moon");
        moonObject.SetActive(false);
        moonObject.AddComponent<Rigidbody>();
        moon = moonObject.AddComponent<CelestialBody>();
        moon.bodyName = "Test Moon";
        moon.radius = (float)MoonRadius;
        moon.skipGeneration = true;
        moon.initialVelocityVector = new Vector3D(300, 0, 120);
        moon.initialRotationVector = new Vector3D(0, 0, MoonSpin * Mathf.Rad2Deg);
        typeof(CelestialBody).GetField("surfaceGravity", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(moon, MoonGravity);
        moonObject.SetActive(true);
        GravityBody.Sources = new[] { moon };

        GameObject loopObject = Make("Simulation Loop");
        loopObject.SetActive(false);
        NBodySimulation nBody = loopObject.AddComponent<NBodySimulation>();
        loop = loopObject.AddComponent<SimulationLoop>();
        var controller = Make("Frame Controller").AddComponent<FloatingOriginController>();
        controller.SurfaceBody = moon;
        loop.NBody = nBody;
        loop.FloatingOrigin = controller;
        loopObject.SetActive(true);
        loop.PhysicsStep = Step;
        loop.AdvanceInUpdate = false;

        GameObject surfaceObject = Make("Moon Surface");
        surface = surfaceObject.AddComponent<MoonSurface>();
        surface.Initialise(moon, field, false);
        created.Add(surface.Streamer.gameObject);
        created.Add(surface.Director.gameObject);

        double3 site = surface.Ground(MoonSurface.Direction(0, 0));
        controller.SwitchFrame(ReferenceFrame.BodyFixed(moon, new Vector3D(site.x, site.y, site.z)));

        GameObject player = Make("Player");
        player.SetActive(false);
        var rb = player.AddComponent<Rigidbody>();
        rb.useGravity = false;
        // As in the scene: a 3 m box on a child.
        var box = new GameObject("Box", typeof(BoxCollider));
        box.transform.SetParent(player.transform, false);
        box.transform.localScale = 3f * Vector3.one;
        var eye = new GameObject("Eye");
        eye.transform.SetParent(player.transform, false);
        eye.AddComponent<Camera>();
        free = player.AddComponent<FreeCamera>();
        var variables = ScriptableObject.CreateInstance<ScriptableVariables>();
        variables.isUIMode = true;
        assets.Add(variables);
        typeof(FreeCamera).GetField("scriptableVariables", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(free, variables);
        view = player.AddComponent<VehicleCamera>();
        driver = player.AddComponent<PlayerDriver>();
        player.AddComponent<SaveId>().id = "player-camera";
        player.transform.position = BodyAxes.ToScene(moon, player.scene, new Vector3D(site.x, site.y, site.z) * ((MoonRadius + 1500) / MoonRadius));
        player.SetActive(true);
        controller.Reference = player.transform;
        surface.Director.focus = player.transform;

        GameObject fleetObject = Make("Player Fleet");
        fleetObject.SetActive(false);
        fleet = fleetObject.AddComponent<PlayerFleet>();
        fleet.bodyName = moon.bodyName;
        fleet.latitude = 0.5f;
        fleet.longitude = 5f;
        fleet.maxSlope = 10f;
        // These tests start the camera 3 km from the base and drive there themselves.
        fleet.startCameraAtBase = false;
        fleetObject.SetActive(true);
        for (int i = 0; i < 100 && !fleet.Ready; i++)
            yield return null;
        Assert.IsTrue(fleet.Ready, "the base did not start");
    }

    static DriveStation StationOf(string id) => SaveId.Find(id).GetComponent<DriveStation>();

    IEnumerator Press(params Key[] keys)
    {
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys));
        yield return null;
    }

    IEnumerator Tap(Key key)
    {
        yield return Press(key);
        yield return Press();
    }

    IEnumerator Run(float seconds, System.Action eachFrame = null)
    {
        int steps = Mathf.RoundToInt(seconds / Step), frames = 0;
        for (int done = 0; done < steps;)
        {
            done += loop.Advance(Step);
            Assert.Less(++frames, 20000, "a step gate never opened");
            yield return null;
            eachFrame?.Invoke();
        }
    }

    Vector3D At(Component c) => BodyAxes.FromScene(moon, c.gameObject.scene, c.transform.position);

    double EyeHeight()
    {
        Vector3D p = At(view.GetComponentInChildren<Camera>());
        return surface.Altitude(new double3(p.x, p.y, p.z));
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator KeysDriveTheMannedRover()
    {
        yield return Build();
        DriveStation seat = StationOf(PlayerFleet.SeatId);
        Assert.IsTrue(PhysicsIsland.IsIsland(seat.gameObject.scene), "the base is 3 km away: its rovers belong in an island");
        yield return Run(4);

        loop.SetSpeed(100f);
        yield return Tap(Key.F);
        Assert.AreSame(seat, driver.Station, "F did not take the manned rover");
        Assert.AreEqual(ClockMode.RealTime, loop.Clock.Mode, "taking the controls did not set real time");
        Assert.IsFalse(PhysicsIsland.IsIsland(seat.gameObject.scene), "the rover was not brought into the main scene");
        Assert.IsTrue(free.Suspended);
        yield return Run(2);

        Vector3D start = At(seat);
        double lowest = double.MaxValue, farthest = 0;
        void Watch()
        {
            lowest = math.min(lowest, EyeHeight());
            farthest = math.max(farthest, (At(view) - At(seat)).magnitude);
        }
        yield return Press(Key.W);
        yield return Run(8, Watch);
        double gone = (At(seat) - start).magnitude;
        Assert.Greater(gone, 5.0, "W did not drive the rover");
        Assert.Greater(seat.ForwardSpeed, 1f);

        Vector3 before = seat.transform.forward;
        yield return Press(Key.W, Key.D);
        yield return Run(4, Watch);
        Assert.Greater(Vector3.SignedAngle(before, seat.transform.forward, seat.transform.up), 5f, "D did not turn it right");

        // Against the motion: brake, then reverse.
        yield return Press(Key.S);
        yield return Run(15, Watch);
        Assert.Less(seat.ForwardSpeed, -0.3f, "S did not reverse");

        // Coasting takes 0.4 m/s² off, give or take the slope.
        float reverse = -seat.ForwardSpeed;
        yield return Press();
        yield return Run(5, Watch);
        Debug.Log($"reverse {reverse:F2} m/s, after 5 s of coasting {-seat.ForwardSpeed:F2} m/s");
        Assert.Less(-seat.ForwardSpeed, math.max(0.05f, reverse - 1f), "without a command it did not slow down");
        yield return Run(reverse / 0.2f, Watch);
        Assert.Less(math.abs(seat.ForwardSpeed), 0.05f, "without a command it did not stop");
        Assert.IsTrue(seat.AtRest);
        Assert.Greater(lowest, 0.3, "the outside camera went into the ground");
        Assert.Less(farthest, view.distance + 3, "the outside camera lost the rover");

        // At rest, fast-forward works; a command ends it.
        loop.SetSpeed(100f);
        yield return null;
        Assert.AreEqual(ClockMode.FastForward, loop.Clock.Mode);
        yield return Press(Key.W);
        Assert.AreEqual(ClockMode.RealTime, loop.Clock.Mode, "driving did not end fast-forward");

        // Leaving on the move: the rover stops and parks by itself, the free camera stays there.
        yield return Run(5);
        yield return Press();
        yield return Tap(Key.F);
        Assert.IsFalse(driver.Driving);
        Assert.IsFalse(free.Suspended);
        Assert.IsFalse(view.GetComponent<Rigidbody>().isKinematic);
        Assert.IsTrue(view.GetComponentInChildren<Collider>().enabled);
        yield return Run(8);
        Assert.IsTrue(seat.Vehicle.parkingBrake);
        Assert.Less(seat.Vehicle.Body.linearVelocity.magnitude, 0.05f, "the rover rolled on without a driver");
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator TheUnmannedRoverStopsWithoutSignal()
    {
        yield return Build();
        yield return Run(4);
        DriveStation remote = StationOf(PlayerFleet.RemoteId);
        yield return Tap(Key.Tab);
        yield return Tap(Key.Tab);
        Assert.AreSame(remote, driver.Station, "Tab did not reach the unmanned rover");
        Assert.AreEqual(LinkState.Good, remote.Link, "no link beside the mast");
        Assert.IsFalse(StationOf(PlayerFleet.SeatId).Operated, "the manned rover still has a driver");
        yield return Run(1);
        Assert.Less((view.transform.position - remote.transform.TransformPoint(remote.cameraMount)).magnitude, 0.1f,
            "the view is not the vehicle's camera");

        yield return Press(Key.W);
        yield return Run(8);
        Assert.Greater(remote.ForwardSpeed, 1f, "it does not drive with a link");
        Assert.IsTrue(remote.InControl);

        fleet.Mast.range = 1f;
        yield return Run(8);
        Assert.AreEqual(LinkState.Lost, remote.Link);
        Assert.IsTrue(remote.Operated);
        Assert.IsFalse(remote.InControl);
        Assert.Less(remote.Vehicle.Body.linearVelocity.magnitude, 0.05f, "it drove on without a signal");
        Assert.IsTrue(remote.Vehicle.parkingBrake);

        // Left without a signal, it cannot be taken again until the link is back.
        yield return Press();
        driver.Leave();
        Assert.IsFalse(driver.Take(remote));
        fleet.Mast.range = 10000f;
        Assert.IsTrue(driver.Take(remote));
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator SavesAndLoadsAtTheControls()
    {
        yield return Build();
        yield return Run(4);
        byte[] nobody = GameSave.Capture(loop);
        yield return Tap(Key.F);
        yield return Press(Key.W);
        yield return Run(5);
        view.yaw = 40f;
        view.distance = 12f;
        DriveStation old = driver.Station;
        Vector3D where = At(old);
        byte[] driving = GameSave.Capture(loop);

        yield return Run(5);
        yield return Press();
        yield return Tap(Key.F);
        for (int load = 0; load < 2; load++)
        {
            GameSave.Restore(loop, driving);
            yield return null;
            Assert.IsTrue(driver.Driving, "the player is not back at the controls");
            Assert.AreNotSame(old, driver.Station, "the rover was not rebuilt");
            Assert.AreEqual(PlayerFleet.SeatId, driver.Station.GetComponent<SaveId>().id);
            Assert.Less((At(driver.Station) - where).magnitude, 1e-2, "the rover moved in the load");
            Assert.AreEqual(40f, view.yaw);
            Assert.AreEqual(12f, view.distance);
            Assert.IsTrue(free.Suspended);
            Assert.AreEqual(2, DriveStation.All.Count, "rovers of an earlier run are left");
            Assert.AreEqual(1, CommsAntenna.All.Count);
            int managed = 0;
            foreach (Rigidbody _ in surface.Director.Vehicles)
                managed++;
            Assert.AreEqual(2, managed, "the director manages old or doubled rovers");
        }
        yield return Press(Key.W);
        yield return Run(4);
        Assert.Greater((At(driver.Station) - where).magnitude, 3.0, "it does not drive on after the load");
        yield return Press();

        // A save with nobody at the controls, loaded while driving: the free camera has the view.
        GameSave.Restore(loop, nobody);
        yield return null;
        Assert.IsFalse(driver.Driving);
        Assert.IsFalse(free.Suspended);
        Assert.IsFalse(view.GetComponent<Rigidbody>().isKinematic);
        Assert.IsFalse(StationOf(PlayerFleet.SeatId).Operated);
    }

    /// <summary>Use up the driver's main tank down to a share of it, between steps.</summary>
    static void DrainTo(SuitedDriver driver, double fraction)
    {
        double flow = SuitOxygen.MainFlow(driver.drivingWatts);
        driver.Oxygen.Breathe(driver.drivingWatts, (driver.Oxygen.Main - fraction * SuitOxygen.MainCapacity) / flow);
    }

    /// <summary>Fast-forward until an event pauses the clock; the simulated seconds it took.</summary>
    IEnumerator FastForward(double longest, List<string> events)
    {
        void Note(IReadOnlyList<ClockEvent> fired)
        {
            foreach (ClockEvent e in fired)
                events.Add(e.Name);
        }
        loop.Clock.EventsFired += Note;
        double end = loop.Clock.Time + longest;
        loop.SetSpeed(1000f);
        while (loop.Clock.Mode == ClockMode.FastForward && loop.Clock.Time < end)
        {
            loop.Advance(Step);
            yield return null;
        }
        loop.Clock.EventsFired -= Note;
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator TheDriverBreathesSuitOxygenAwayFromTheBase()
    {
        yield return Build();
        yield return Run(6);
        DriveStation seat = StationOf(PlayerFleet.SeatId);
        SuitedDriver suited = seat.Driver;
        Assert.IsNotNull(suited);
        Assert.IsNull(StationOf(PlayerFleet.RemoteId).Driver, "the unmanned rover has a driver");
        Assert.IsTrue(PhysicsIsland.IsIsland(seat.gameObject.scene));

        // At the base nothing is used up, and tanks fill in 600 s.
        Assert.IsTrue(suited.OnBaseSupply, "parked at the mast without its supply");
        DrainTo(suited, 0.5);
        double before = suited.Oxygen.MainFraction;
        yield return Run(6);
        Assert.AreEqual(before + 6.0 / 600, suited.Oxygen.MainFraction, 1e-6);

        // Out of its reach the parked driver breathes from the suit, asleep in an island too.
        fleet.Mast.GetComponent<LifeSupportPoint>().range = 1f;
        before = suited.Oxygen.Main;
        yield return Run(10);
        Assert.IsTrue(seat.Vehicle.Body.IsSleeping(), "the parked rover does not sleep");
        Assert.IsFalse(suited.OnBaseSupply);
        Assert.AreEqual(10 * SuitOxygen.MainFlow(suited.restingWatts), before - suited.Oxygen.Main, 1e-9);

        // Driving takes more, and there is no supply on the move even beside the mast.
        fleet.Mast.GetComponent<LifeSupportPoint>().range = 30f;
        yield return Tap(Key.F);
        yield return Press(Key.W);
        yield return Run(3);
        Assert.IsFalse(suited.OnBaseSupply, "supplied while driving");
        before = suited.Oxygen.Main;
        yield return Run(2);
        Assert.AreEqual(2 * SuitOxygen.MainFlow(suited.drivingWatts), before - suited.Oxygen.Main, 1e-9);
        yield return Press();
    }

    [UnityTest]
    [Timeout(300000)]
    public IEnumerator OxygenWarningsStopTimeAndAnEmptySuitKills()
    {
        yield return Build();
        yield return Run(6);
        fleet.Mast.GetComponent<LifeSupportPoint>().range = 1f;
        yield return Tap(Key.F);
        DriveStation seat = driver.Station;
        seat.ParkingBrake = true;
        yield return Run(4);
        byte[] full = GameSave.Capture(loop);
        var events = new List<string>();

        DrainTo(seat.Driver, 0.251);
        yield return FastForward(3600, events);
        CollectionAssert.AreEqual(new[] { "Rover 1: oxygen low" }, events);
        Assert.AreEqual(ClockMode.Paused, loop.Clock.Mode, "the warning did not stop fast-forward");
        Assert.AreEqual(SuitOxygen.LowFraction, seat.Driver.Oxygen.MainFraction, 1e-5, "it did not stop at the threshold");
        Assert.IsTrue(driver.Driving);

        // The warning is given once, in a loaded game too.
        byte[] low = GameSave.Capture(loop);
        for (int i = 0; i < 2; i++)
        {
            events.Clear();
            yield return FastForward(60, events);
            CollectionAssert.IsEmpty(events, i == 0 ? "warned again" : "warned again after a load");
            loop.Clock.Pause();
            GameSave.Restore(loop, low);
            yield return null;
            seat = driver.Station;
            Assert.AreEqual(SuitState.Low, seat.Driver.Oxygen.State);
            Assert.AreEqual(SuitOxygen.LowFraction, seat.Driver.Oxygen.MainFraction, 1e-5);
        }

        events.Clear();
        DrainTo(seat.Driver, 0.001);
        yield return FastForward(3600, events);
        CollectionAssert.AreEqual(new[] { "Rover 1: main oxygen tank empty, 30 min of reserve" }, events);
        events.Clear();
        double started = loop.Clock.Time;
        yield return FastForward(3600, events);
        CollectionAssert.AreEqual(new[] { "Rover 1: driver dead, out of oxygen" }, events);
        Assert.AreEqual(1800, loop.Clock.Time - started, 0.1);
        yield return null;
        Assert.IsFalse(driver.Driving, "a dead driver still has the controls");
        Assert.IsFalse(view.Attached);
        Assert.IsFalse(free.Suspended);
        Assert.IsFalse(driver.Take(seat), "a dead driver took the controls");

        // Death is saved; an earlier save has the living driver back at the controls.
        byte[] dead = GameSave.Capture(loop);
        GameSave.Restore(loop, full);
        yield return null;
        Assert.IsTrue(driver.Driving);
        Assert.IsTrue(driver.Station.Driver.Alive);
        GameSave.Restore(loop, dead);
        yield return null;
        seat = StationOf(PlayerFleet.SeatId);
        Assert.IsFalse(seat.Driver.Alive);
        Assert.IsFalse(driver.Driving);
        yield return Tap(Key.F);
        Assert.AreSame(StationOf(PlayerFleet.RemoteId), driver.Station, "F did not go on to the unmanned rover");
        driver.Leave();

        // A save from before the suit: the driver starts with full tanks.
        Object.DestroyImmediate(seat.Driver);
        GameSave.Restore(loop, GameSave.Capture(loop));
        yield return null;
        seat = StationOf(PlayerFleet.SeatId);
        Assert.AreEqual(1.0, seat.Driver.Oxygen.MainFraction, 1e-6);
        Assert.AreEqual(SuitState.Good, seat.Driver.Oxygen.State);
    }

    [UnityTest]
    public IEnumerator TheHorizonCutsTheLink()
    {
        yield return Build();
        var surfacePoint = new System.Func<double, double, double3>((lon, height) =>
        {
            double3 dir = MoonSurface.Direction(0.5, lon);
            return surface.Ground(dir) + dir * height;
        });
        double degree = MoonRadius * math.PI / 180;
        LinkState Link(double metres) =>
            RadioLink.Between(field, MoonRadius, surfacePoint(5, 15), surfacePoint(5 + metres / degree, 2.5), 10000);
        Assert.AreEqual(LinkState.Good, Link(200));
        // The mast sees about 1040 m, the rover 425 m: far past that the Moon is in between.
        Assert.AreEqual(LinkState.Lost, Link(3000));
        Assert.AreEqual(LinkState.Lost, Link(9000));
    }
}
