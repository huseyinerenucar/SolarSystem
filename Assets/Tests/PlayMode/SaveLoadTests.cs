using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

/// <summary>
/// Stage 1.5 acceptance: a vehicle saved while its tyres slide inside a delivery zone, and a
/// crate asleep beside it, load back and carry on as the run that was never saved, and the
/// delivery pays once, whether the save was before or after the payment. Two loads of one
/// save give the same result.
/// </summary>
public class SaveLoadTests
{
    const float MoonRadius = 36000f;
    const float MoonGravity = 1.62f;
    const float Step = 0.02f;
    const string VehicleKind = "test-vehicle";
    const string CrateKind = "test-crate";

    readonly List<GameObject> created = new();
    float fixedDeltaTime;

    class Rig
    {
        public CelestialBody moon;
        public FloatingOriginController controller;
        public SimulationLoop loop;
        public Company company;
        public DeliveryContract contract;
    }

    /// <summary>What a run ends with.</summary>
    struct Outcome
    {
        public Vector3 vehiclePosition, vehicleVelocity, cratePosition;
        public Quaternion vehicleRotation;
        public bool crateSleeping;
        public long balance;
        public int payments;
        public double deliveredAt, clockTime;
        public uint nextRandom;

        public override string ToString() =>
            $"vehicle {vehiclePosition:F4} v {vehicleVelocity:F4}, crate {cratePosition:F4} asleep {crateSleeping}, " +
            $"{payments} payment(s), balance {balance}, delivered {deliveredAt:F2} s, clock {clockTime:F2} s";
    }

    [SetUp]
    public void SetUp() => fixedDeltaTime = Time.fixedDeltaTime;

    [TearDown]
    public void TearDown()
    {
        foreach (GameObject go in created)
            if (go != null)
                Object.DestroyImmediate(go);
        created.Clear();
        SaveRegistry.Unregister(VehicleKind);
        SaveRegistry.Unregister(CrateKind);
        GravityBody.Sources = null;
        SceneFrame.Reset();
        Time.fixedDeltaTime = fixedDeltaTime;
    }

    GameObject Make(string name, PrimitiveType? primitive = null)
    {
        GameObject go = primitive.HasValue ? GameObject.CreatePrimitive(primitive.Value) : new GameObject(name);
        go.name = name;
        created.Add(go);
        return go;
    }

    Rig BuildWorld()
    {
        var rig = new Rig();
        SceneFrame.Reset();

        GameObject moonObject = Make("Test Moon");
        moonObject.SetActive(false);
        moonObject.transform.position = new Vector3(0, -MoonRadius, 0);
        moonObject.AddComponent<Rigidbody>();
        rig.moon = moonObject.AddComponent<CelestialBody>();
        rig.moon.bodyName = "Test Moon";
        rig.moon.radius = MoonRadius;
        rig.moon.skipGeneration = true;
        typeof(CelestialBody).GetField("surfaceGravity", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(rig.moon, MoonGravity);
        moonObject.SetActive(true);
        GravityBody.Sources = new[] { rig.moon };

        GameObject slab = Make("Ground", PrimitiveType.Cube);
        slab.transform.localScale = new Vector3(2000f, 1f, 2000f);
        var anchor = slab.AddComponent<SurfaceAnchor>();
        anchor.body = rig.moon;
        anchor.bodyPosition = new Vector3D(0, MoonRadius - 0.5, 0);
        anchor.Place();

        rig.controller = Make("Frame Controller").AddComponent<FloatingOriginController>();
        rig.controller.SurfaceBody = rig.moon;
        rig.controller.ShiftThreshold = 1000f;

        GameObject loopObject = Make("Simulation Loop");
        loopObject.SetActive(false);
        rig.loop = loopObject.AddComponent<SimulationLoop>();
        rig.loop.FloatingOrigin = rig.controller;
        loopObject.SetActive(true);
        rig.loop.PhysicsStep = Step;
        rig.loop.Clock.Pause();

        GameObject companyObject = Make("Company");
        companyObject.AddComponent<SaveId>().id = "company";
        companyObject.GetComponent<SaveId>().Register();
        rig.company = companyObject.AddComponent<Company>();

        GameObject contractObject = Make("Contract");
        contractObject.AddComponent<SaveId>().id = "contract-1";
        contractObject.GetComponent<SaveId>().Register();
        rig.contract = contractObject.AddComponent<DeliveryContract>();
        rig.contract.body = rig.moon;
        rig.contract.company = rig.company;
        rig.contract.cargoId = "vehicle-1";
        rig.contract.zoneRadius = 10f;

        SaveRegistry.Register(VehicleKind, () => BuildVehicle(rig));
        SaveRegistry.Register(CrateKind, BuildCrate);
        return rig;
    }

    GameObject Part(string name, Transform parent, Vector3 position, Vector3 size, float mass)
    {
        GameObject go = Make(name, PrimitiveType.Cube);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = size;
        go.AddComponent<PartMass>().mass = mass;
        return go;
    }

    /// <summary>The stage 1.4 test vehicle: 500 kg chassis, 300 kg load, four wheels.</summary>
    GameObject BuildVehicle(Rig rig)
    {
        GameObject root = Make("Vehicle");
        root.transform.position = Vector3.up * 0.85f;
        Part("Chassis", root.transform, Vector3.zero, new Vector3(2f, 0.3f, 3.6f), 500f);
        Part("Load", root.transform, new Vector3(0.6f, 0.45f, 0), new Vector3(1.6f, 0.6f, 1.6f), 300f);
        var rb = root.AddComponent<Rigidbody>();
        PartMass.Recompute(rb);
        rb.maxAngularVelocity = 50f;
        root.AddComponent<GravityBody>();
        var vehicle = root.AddComponent<SuspensionVehicle>();
        Vector3[] corners = { new(-1.2f, 0, 1.3f), new(1.2f, 0, 1.3f), new(-1.2f, 0, -1.3f), new(1.2f, 0, -1.3f) };
        var wheels = new SuspensionVehicle.Wheel[4];
        for (int i = 0; i < 4; i++)
            wheels[i] = new SuspensionVehicle.Wheel { mount = corners[i], steer = i < 2, drive = true };
        vehicle.wheels = wheels;
        vehicle.wheelRadius = 0.4f;
        vehicle.restLength = 0.4f;
        vehicle.defaultSoil = Soil.Hard(0.6f, 0.5f);
        vehicle.driveForce = 150f;
        vehicle.Tune(MoonGravity, 0.12f, 0.9f);
        var id = root.AddComponent<SaveId>();
        id.kind = VehicleKind;
        id.id = "vehicle-1";
        id.Register();
        rig.controller.Reference = root.transform;
        return root;
    }

    GameObject BuildCrate()
    {
        GameObject crate = Make("Crate", PrimitiveType.Cube);
        crate.transform.position = new Vector3(6f, 0.5f, 4f);
        var rb = crate.AddComponent<Rigidbody>();
        rb.mass = 100f;
        crate.AddComponent<GravityBody>();
        var id = crate.AddComponent<SaveId>();
        id.kind = CrateKind;
        id.id = "crate-1";
        id.Register();
        return crate;
    }

    void Run(Rig rig, int steps)
    {
        for (int i = 0; i < steps; i++)
            rig.loop.Step(true);
    }

    static Rigidbody Body(string id) => SaveId.Find(id).GetComponent<Rigidbody>();

    static SuspensionVehicle Vehicle => SaveId.Find("vehicle-1").GetComponent<SuspensionVehicle>();

    static Outcome Measure(Rig rig)
    {
        Rigidbody vehicle = Body("vehicle-1"), crate = Body("crate-1");
        var copy = new SimRandom(0) { State = rig.loop.Random.State };
        return new Outcome
        {
            vehiclePosition = vehicle.position,
            vehicleRotation = vehicle.rotation,
            vehicleVelocity = vehicle.linearVelocity,
            cratePosition = crate.position,
            crateSleeping = crate.IsSleeping(),
            balance = rig.company.Balance,
            payments = rig.company.Payments.Count,
            deliveredAt = rig.contract.DeliveredAt,
            clockTime = rig.loop.Clock.Time,
            nextRandom = copy.NextUInt(),
        };
    }

    /// <summary>
    /// Settle, drive at 3 m/s into the zone, brake hard: returns while the tyres slide inside
    /// the zone, before the payment.
    /// </summary>
    IEnumerator Prepare(Rig rig)
    {
        // Built in id order, as a load builds them.
        SaveRegistry.Build(CrateKind);
        SaveRegistry.Build(VehicleKind);
        yield return null;
        Run(rig, 100);

        // A body under GravityBody does not fall asleep by itself: AddForce resets PhysX's
        // wake counter every step. Put the resting crate to sleep, as a sleep rule would.
        Rigidbody crate = Body("crate-1");
        Debug.Log($"Crate after 2 s at rest: speed {crate.linearVelocity.magnitude:E2} m/s, asleep {crate.IsSleeping()}");
        crate.Sleep();

        // Zone centre 11 m ahead of the vehicle, on the surface, in the Moon's axes.
        ReferenceFrame moonFrame = ReferenceFrame.BodyFixed(rig.moon, Vector3D.zero);
        rig.contract.zoneCentre = moonFrame.WorldToScene(SceneFrame.Current.SceneToWorld(new Vector3D(0, 0, 11)));

        SuspensionVehicle vehicle = Vehicle;
        vehicle.throttle = 1f;
        for (int i = 0; i < 1500 && vehicle.Body.linearVelocity.magnitude < 3f; i++)
            rig.loop.Step(true);
        vehicle.throttle = 0f;
        vehicle.brake = 1f;
        Run(rig, 10);
        rig.loop.Random.NextUInt(); // the stream has moved on from its seed
    }

    [UnityTest]
    public IEnumerator SlidingVehicleInZoneLoadsAndPaysOnce()
    {
        Rig rig = BuildWorld();
        yield return Prepare(rig);

        bool sliding = false;
        foreach (var w in Vehicle.wheels)
            sliding |= w.Sliding;
        Assert.IsTrue(sliding, "no tyre slides at the save");
        Assert.IsTrue(rig.contract.CargoInZone, "the vehicle is not in the zone at the save");
        Assert.AreEqual(0, rig.company.Payments.Count, "paid before the save");
        Assert.IsTrue(Body("crate-1").IsSleeping(), "the crate is not asleep at the save");

        byte[] save = GameSave.Capture(rig.loop);
        const int steps = 400;

        // The run that was never saved.
        Run(rig, steps);
        Outcome straight = Measure(rig);

        // Load and run the same steps, twice.
        GameSave.Restore(rig.loop, save);
        Assert.AreEqual(0, rig.company.Payments.Count, "the load kept the later payment");
        yield return null; // spawned objects of the run before are destroyed
        Run(rig, steps);
        Outcome first = Measure(rig);

        GameSave.Restore(rig.loop, save);
        yield return null;
        Run(rig, steps);
        Outcome second = Measure(rig);

        float drift = Vector3.Distance(straight.vehiclePosition, first.vehiclePosition);
        float turn = Quaternion.Angle(straight.vehicleRotation, first.vehicleRotation);
        float crateDrift = Vector3.Distance(straight.cratePosition, first.cratePosition);
        float repeat = Vector3.Distance(first.vehiclePosition, second.vehiclePosition);
        Debug.Log($"Save in a skid, {steps} steps on:\n  never saved: {straight}\n  loaded:      {first}\n  loaded again: {second}\n" +
                  $"  vehicle {drift * 1000:F3} mm, {turn:F4}° from the unsaved run; crate {crateDrift * 1000:F3} mm; " +
                  $"loads differ by {repeat * 1000:F4} mm (bit-identical: {first.vehiclePosition == second.vehiclePosition && first.vehicleRotation == second.vehicleRotation})");

        Assert.AreEqual(1, straight.payments, "the unsaved run did not pay once");
        Assert.AreEqual(1, first.payments, "the loaded run did not pay once");
        Assert.AreEqual(1, second.payments);
        Assert.AreEqual(straight.balance, first.balance);
        Assert.AreEqual(straight.deliveredAt, first.deliveredAt, 0.1, "the delivery completed at another time");
        Assert.AreEqual(straight.clockTime, first.clockTime);
        Assert.AreEqual(straight.nextRandom, first.nextRandom, "the random stream did not continue");
        Assert.Less(drift, 0.01f, "the loaded vehicle ended elsewhere");
        Assert.Less(turn, 0.5f, "the loaded vehicle ended turned");
        Assert.Less(crateDrift, 0.001f, "the sleeping crate moved");
        Assert.Less(repeat, 1e-4f, "two loads of one save differ");
        Assert.AreEqual(first.deliveredAt, second.deliveredAt);
    }

    [UnityTest]
    public IEnumerator SaveAfterPaymentDoesNotPayAgain()
    {
        Rig rig = BuildWorld();
        yield return Prepare(rig);
        Run(rig, 400);
        Assert.AreEqual(1, rig.company.Payments.Count, "the delivery did not pay");
        long balance = rig.company.Balance;

        byte[] save = GameSave.Capture(rig.loop);
        GameSave.Restore(rig.loop, save);
        yield return null;
        Assert.AreEqual(DeliveryContract.State.Delivered, rig.contract.Status);
        Run(rig, 400);
        Assert.AreEqual(1, rig.company.Payments.Count, "paid again after the load");
        Assert.AreEqual(balance, rig.company.Balance);
    }

    [UnityTest]
    public IEnumerator DamagedSaveChangesNothing()
    {
        Rig rig = BuildWorld();
        yield return Prepare(rig);
        byte[] save = GameSave.Capture(rig.loop);
        Outcome before = Measure(rig);

        byte[] cut = new byte[save.Length - 9];
        System.Array.Copy(save, cut, cut.Length);
        Assert.Throws<System.IO.InvalidDataException>(() => GameSave.Restore(rig.loop, cut));

        SaveRegistry.Unregister(CrateKind);
        Assert.Throws<System.IO.InvalidDataException>(() => GameSave.Restore(rig.loop, save));

        Outcome after = Measure(rig);
        Assert.AreEqual(before.vehiclePosition, after.vehiclePosition);
        Assert.AreEqual(before.clockTime, after.clockTime);
        Assert.AreSame(Body("vehicle-1").gameObject, Vehicle.gameObject);
    }

    /// <summary>A saved component whose block version a test can raise.</summary>
    class VersionedState : MonoBehaviour, ISaveable
    {
        public static int version = 1;
        public int value;
        public int StateVersion => version;
        public void WriteState(SaveWriter w) => w.Write(value);
        public void ReadState(SaveReader r) => value = r.ReadInt();
    }

    [UnityTest]
    public IEnumerator NewerComponentStateIsRefused()
    {
        Rig rig = BuildWorld();
        yield return Prepare(rig);
        var state = rig.company.gameObject.AddComponent<VersionedState>(); // a placed entity: a spawned one is rebuilt, so its newer block is only skipped
        try
        {
            state.value = 7;
            VersionedState.version = 2; // a later build wrote this block
            byte[] newer = GameSave.Capture(rig.loop);
            VersionedState.version = 1;
            byte[] same = GameSave.Capture(rig.loop);
            Outcome before = Measure(rig);
            state.value = 8;

            var error = Assert.Throws<System.IO.InvalidDataException>(() => GameSave.Restore(rig.loop, newer));
            StringAssert.Contains(typeof(VersionedState).FullName, error.Message);
            Assert.AreEqual(8, state.value, "a refused load changed the component");
            Assert.AreEqual(before.clockTime, Measure(rig).clockTime);

            GameSave.Restore(rig.loop, same);
            Assert.AreEqual(7, state.value);
        }
        finally
        {
            VersionedState.version = 1;
        }
    }

    /// <summary>
    /// Rewrite a version 6 save as version 5 wrote it: no header block, and no state version
    /// before each component block. Every nested block is read and written again, so this
    /// also checks the layout the version 5 reader expects.
    /// </summary>
    static byte[] AsVersion5(byte[] save)
    {
        using var input = new System.IO.MemoryStream(save, false);
        using var r = new SaveReader(input);
        using var output = new System.IO.MemoryStream();
        using (var w = new SaveWriter(output))
        {
            w.Write(r.ReadInt()); // magic
            Assert.AreEqual(6, r.ReadInt());
            w.Write(5);
            r.SkipBlock(); // header
            for (int i = 0; i < 5; i++) // clock, random, orbits, frame, islands
                w.WriteBlock(r.ReadBlockBytes());
            r.Block(entities =>
            {
                w.Block(ew =>
                {
                    int count = entities.ReadInt();
                    ew.Write(count);
                    for (int i = 0; i < count; i++)
                    {
                        ew.Write(entities.ReadString());
                        ew.Write(entities.ReadString());
                        ew.Write(entities.ReadInt());
                        entities.Block(er => ew.Block(b => EntityAsVersion5(er, b)));
                    }
                });
            });
            w.WriteBlock(r.ReadBlockBytes()); // reference
            Assert.IsTrue(r.AtEnd);
        }
        return output.ToArray();
    }

    static void EntityAsVersion5(SaveReader r, SaveWriter w)
    {
        w.Write(r.ReadVector3());
        w.Write(r.ReadQuaternion());
        int bodies = r.ReadInt();
        w.Write(bodies);
        for (int i = 0; i < bodies; i++)
        {
            w.Write(r.ReadString());
            w.Write(r.ReadVector3());
            w.Write(r.ReadQuaternion());
            w.Write(r.ReadBool());
            w.Write(r.ReadFloat());
            w.Write(r.ReadVector3());
            w.Write(r.ReadVector3());
            w.Write(r.ReadQuaternion());
            w.Write(r.ReadVector3());
            w.Write(r.ReadVector3());
            w.Write(r.ReadBool());
        }
        int joints = r.ReadInt();
        w.Write(joints);
        for (int i = 0; i < joints; i++)
        {
            w.Write(r.ReadString());
            w.Write(r.ReadInt());
            w.WriteBlock(r.ReadBlockBytes());
        }
        int roots = r.ReadInt();
        w.Write(roots);
        for (int i = 0; i < roots; i++)
        {
            w.Write(r.ReadString());
            w.WriteBlock(r.ReadBlockBytes());
        }
        int parts = r.ReadInt();
        w.Write(parts);
        for (int i = 0; i < parts; i++)
        {
            string key = r.ReadString();
            w.Write(key);
            int version = r.ReadInt();
            byte[] block = r.ReadBlockBytes();
            if (key == typeof(SuspensionVehicle).FullName && version == 3)
                w.Block(b => SaveReader.Open(block, v => VehicleAsVersion1(v, b)));
            else if (key == typeof(DeliveryContract).FullName && version == 3)
                w.Block(b => SaveReader.Open(block, v => ContractAsVersion1(v, b)));
            else
            {
                Assert.AreEqual(1, version, "this rewrite only knows version 1 component blocks");
                w.WriteBlock(block);
            }
        }
        Assert.IsTrue(r.AtEnd);
    }

    /// <summary>
    /// A version 3 SuspensionVehicle block as version 1 wrote it: without the wheels' spin and wear.
    /// The save is taken with the brakes on, so every wheel is locked and version 1 (spin 0)
    /// loads the same state.
    /// </summary>
    static void VehicleAsVersion1(SaveReader r, SaveWriter w)
    {
        w.Write(r.ReadFloat());
        w.Write(r.ReadFloat());
        w.Write(r.ReadFloat());
        w.Write(r.ReadBool());
        w.Write(r.ReadInt());
        int wheels = r.ReadInt();
        w.Write(wheels);
        for (int i = 0; i < wheels; i++)
        {
            w.Write(r.ReadBool());
            w.Write(r.ReadFloat());
            w.Write(r.ReadFloat());
            w.Write(r.ReadFloat());
            w.Write(r.ReadFloat());
            w.Write(r.ReadBool());
            Assert.AreEqual(0f, r.ReadFloat(), "a braked wheel spins at the save");
            // Version 3 added wear; version 1 wheels were always new.
            r.ReadFloat();
        }
        Assert.IsTrue(r.AtEnd);
    }

    /// <summary>
    /// A version 3 DeliveryContract block as version 1 wrote it: without the delivered cargo's
    /// damage and the saved terms. The rig's contract is a placed entity that keeps its terms.
    /// </summary>
    static void ContractAsVersion1(SaveReader r, SaveWriter w)
    {
        w.Write(r.ReadInt());
        w.Write(r.ReadDouble());
        w.Write(r.ReadBool());
        w.Write(r.ReadDouble());
        Assert.AreEqual(0f, r.ReadFloat(), "the test's cargo is not damaged");
        // Version 3: definition, cargo, title, payee, pickup, zone centre and radius, payment.
        r.ReadString();
        r.ReadString();
        r.ReadString();
        r.ReadString();
        r.ReadVector3D();
        r.ReadVector3D();
        r.ReadFloat();
        r.ReadLong();
        Assert.IsTrue(r.AtEnd);
    }

    [UnityTest]
    public IEnumerator Version5SaveStillLoads()
    {
        Rig rig = BuildWorld();
        yield return Prepare(rig);
        var savedAt = new System.DateTime(2026, 1, 1, 0, 0, 0, System.DateTimeKind.Utc);
        byte[] save = GameSave.Capture(rig.loop, savedUtc: savedAt);
        byte[] old = AsVersion5(save);
        Assert.Less(old.Length, save.Length);

        SaveHeader header = GameSave.ReadHeader(old);
        Assert.AreEqual(5, header.version);
        Assert.AreEqual(rig.loop.Clock.Time, header.gameTime);
        Assert.IsNull(header.savedUtc);
        Assert.AreEqual(rig.loop.Clock.Time, GameSave.ReadHeader(save).gameTime);

        Run(rig, 200);
        GameSave.Restore(rig.loop, save);
        yield return null;
        byte[] fromNew = GameSave.Capture(rig.loop, savedUtc: savedAt);
        Outcome newRun = Measure(rig);
        Run(rig, 200);
        GameSave.Restore(rig.loop, old);
        yield return null;
        byte[] fromOld = GameSave.Capture(rig.loop, savedUtc: savedAt);
        Outcome oldRun = Measure(rig);
        CollectionAssert.AreEqual(fromNew, fromOld, "a version 5 save loads differently from the same version 6 save");
        Assert.AreEqual(newRun.vehiclePosition, oldRun.vehiclePosition);
        Assert.AreEqual(newRun.clockTime, oldRun.clockTime);
    }
}
