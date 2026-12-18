using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

/// <summary>
/// A load that fails while the save is applied (a component that cannot read its block, a
/// newer block in a spawned entity, a <see cref="GameSave.Loaded"/> listener that throws)
/// puts the game from before the load back: it saves byte for byte as it did, its spawned
/// entities are there, and the clock and the loop run on.
/// </summary>
public class SaveRollbackTests
{
    const float MoonRadius = 36000f;
    const float MoonGravity = 1.62f;
    const float Step = 0.02f;
    const string CrateKind = "rollback-crate";
    static readonly DateTime SavedAt = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    readonly List<GameObject> created = new();
    float fixedDeltaTime;

    class Rig
    {
        public CelestialBody moon;
        public FloatingOriginController controller;
        public SimulationLoop loop;
        public Transform probe;
        public Account account;
    }

    /// <summary>State on a placed entity.</summary>
    class Account : MonoBehaviour, ISaveable
    {
        /// <summary>Versions the next calls report, in order; 1 after them.</summary>
        public static readonly Queue<int> versions = new();
        public int value;
        public int StateVersion => versions.Count > 0 ? versions.Dequeue() : 1;
        public void WriteState(SaveWriter w) => w.Write(value);
        public void ReadState(SaveReader r) => value = r.ReadInt();
    }

    /// <summary>
    /// State on a spawned entity. A block written with <see cref="poison"/> cannot be read
    /// back, and a test can raise the version it is written with.
    /// </summary>
    class CrateState : MonoBehaviour, ISaveable
    {
        public const string PoisonMessage = "poisoned crate block";
        public static int version = 1;
        public int value;
        public bool poison;
        public int StateVersion => version;

        public void WriteState(SaveWriter w)
        {
            w.Write(value);
            w.Write(poison);
        }

        public void ReadState(SaveReader r)
        {
            value = r.ReadInt();
            if (r.ReadBool())
                throw new InvalidDataException(PoisonMessage);
        }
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
        SaveRegistry.Unregister(CrateKind);
        CrateState.version = 1;
        Account.versions.Clear();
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

    /// <summary>The Moon, frame controller and loop of <see cref="SaveLoadTests"/>, a placed account and a crate factory.</summary>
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

        // The origin's reference has no save id: a save does not hold it.
        rig.probe = Make("Probe").transform;
        rig.controller = Make("Frame Controller").AddComponent<FloatingOriginController>();
        rig.controller.SurfaceBody = rig.moon;
        rig.controller.ShiftThreshold = 1000f;
        rig.controller.Reference = rig.probe;

        GameObject loopObject = Make("Simulation Loop");
        loopObject.SetActive(false);
        rig.loop = loopObject.AddComponent<SimulationLoop>();
        rig.loop.FloatingOrigin = rig.controller;
        loopObject.SetActive(true);
        rig.loop.PhysicsStep = Step;
        rig.loop.Clock.Pause();

        GameObject accountObject = Make("Account");
        accountObject.AddComponent<SaveId>().id = "account";
        accountObject.GetComponent<SaveId>().Register();
        rig.account = accountObject.AddComponent<Account>();

        SaveRegistry.Register(CrateKind, BuildCrate);
        return rig;
    }

    /// <summary>A crate without an id: the load, or <see cref="Spawn"/>, gives it one.</summary>
    GameObject BuildCrate()
    {
        GameObject crate = Make("Crate", PrimitiveType.Cube);
        crate.AddComponent<Rigidbody>().mass = 100f;
        crate.AddComponent<CrateState>();
        crate.AddComponent<SaveId>().kind = CrateKind;
        return crate;
    }

    CrateState Spawn(string id, Vector3 position, int value)
    {
        GameObject crate = SaveRegistry.Build(CrateKind);
        crate.transform.position = position;
        var entity = crate.GetComponent<SaveId>();
        entity.id = id;
        entity.Register();
        var state = crate.GetComponent<CrateState>();
        state.value = value;
        return state;
    }

    static CrateState Crate(string id)
    {
        SaveId entity = SaveId.Find(id);
        return entity != null ? entity.GetComponent<CrateState>() : null;
    }

    static void Run(Rig rig, int steps)
    {
        for (int i = 0; i < steps; i++)
            rig.loop.Step(true);
    }

    byte[] Capture(Rig rig) => GameSave.Capture(rig.loop, null, SavedAt);

    /// <summary>An account and two crates, a few steps in.</summary>
    IEnumerator Prepare(Rig rig)
    {
        rig.account.value = 10;
        Spawn("crate-1", new Vector3(2f, 0.5f, 0f), 1);
        Spawn("crate-2", new Vector3(4f, 0.5f, 0f), 2);
        Physics.SyncTransforms();
        yield return null;
        Run(rig, 5);
    }

    /// <summary>
    /// Move the game on from the save a test has just taken, so a half applied load of that
    /// save shows: later clock, another account value, crate 1 moving elsewhere, crate 2 gone
    /// and a crate 3 the save does not have. Returns the game's save, after checking that
    /// this world saves the same again after an ordinary load.
    /// </summary>
    IEnumerator MoveOn(Rig rig, Action<byte[]> result)
    {
        Run(rig, 25);
        rig.account.value = 11;
        CrateState first = Crate("crate-1");
        first.value = 5;
        first.transform.position = new Vector3(3f, 0.5f, 1f);
        Object.DestroyImmediate(Crate("crate-2").gameObject);
        Spawn("crate-3", new Vector3(-3f, 0.5f, 2f), 3);
        Physics.SyncTransforms();
        Crate("crate-1").GetComponent<Rigidbody>().linearVelocity = new Vector3(0.5f, 0f, 0f);
        yield return null;

        byte[] good = Capture(rig);
        GameSave.Restore(rig.loop, good);
        CollectionAssert.AreEqual(good, Capture(rig), "the test world saves differently after an ordinary load");
        yield return null; // the crates of before the load are destroyed
        CollectionAssert.AreEqual(good, Capture(rig), "the test world saves differently a frame after an ordinary load");
        result(good);
    }

    /// <summary>The game is the one <paramref name="good"/> was taken from, and it runs on.</summary>
    IEnumerator AssertRolledBack(Rig rig, byte[] good)
    {
        CollectionAssert.AreEqual(good, Capture(rig), "the game saves differently after the failed load");
        Assert.AreEqual(11, rig.account.value, "the placed entity kept the failed save's state");
        Assert.IsNull(SaveId.Find("crate-2"), "a crate of the failed save is still there");
        Assert.AreEqual(5, Crate("crate-1").value);
        Assert.AreEqual(3, Crate("crate-3").value);
        Assert.AreSame(rig.probe, rig.controller.Reference, "the origin's reference changed");
        Assert.AreEqual(ClockMode.Paused, rig.loop.Clock.Mode);

        yield return null; // what the failed load and the rollback replaced is destroyed

        Assert.IsNotNull(Crate("crate-1"), "crate 1 did not outlive the frame");
        Assert.IsNotNull(Crate("crate-3"), "crate 3 did not outlive the frame");
        Assert.IsTrue(Crate("crate-1").gameObject.activeInHierarchy);
        Assert.AreEqual(2, Object.FindObjectsByType<CrateState>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length,
            "crates built by the failed load were left behind");
        int spawned = 0;
        foreach (SaveId e in SaveId.All)
            if (e.Spawned)
                spawned++;
        Assert.AreEqual(2, spawned);
        CollectionAssert.AreEqual(good, Capture(rig), "the game saves differently a frame after the failed load");

        double time = rig.loop.Clock.Time;
        Run(rig, 10);
        Assert.AreEqual(time + 10 * (double)Step, rig.loop.Clock.Time, 1e-6, "the clock did not run on");
        Assert.IsFalse(rig.loop.Stepping);
        Assert.IsNotNull(Crate("crate-1"));
    }

    [UnityTest]
    public IEnumerator UnreadableComponentStateIsRolledBack()
    {
        Rig rig = BuildWorld();
        yield return Prepare(rig);
        // Crate 2 is read after crate 1 has been rebuilt and has taken its state.
        Crate("crate-2").poison = true;
        byte[] bad = Capture(rig);
        Crate("crate-2").poison = false;
        byte[] good = null;
        yield return MoveOn(rig, save => good = save);

        var error = Assert.Throws<InvalidDataException>(() => GameSave.Restore(rig.loop, bad));
        StringAssert.Contains(CrateState.PoisonMessage, error.Message);
        Assert.IsInstanceOf<InvalidDataException>(error.InnerException);
        Assert.AreEqual(CrateState.PoisonMessage, error.InnerException.Message);
        yield return AssertRolledBack(rig, good);
    }

    [UnityTest]
    public IEnumerator ThrowingLoadedListenerIsRolledBack()
    {
        Rig rig = BuildWorld();
        yield return Prepare(rig);
        byte[] bad = Capture(rig);
        byte[] good = null;
        yield return MoveOn(rig, save => good = save);

        // Fails in the load of the save, after changing something a save does not hold; the
        // load that puts the game back raises the event again.
        int calls = 0;
        Action<SimulationLoop> listener = _ =>
        {
            if (++calls > 1)
                return;
            rig.controller.Reference = SaveId.Find("crate-2").transform;
            throw new InvalidOperationException("listener failed");
        };
        GameSave.Loaded += listener;
        try
        {
            var error = Assert.Throws<InvalidDataException>(() => GameSave.Restore(rig.loop, bad));
            StringAssert.Contains("listener failed", error.Message);
            Assert.IsInstanceOf<InvalidOperationException>(error.InnerException);
            Assert.AreEqual(2, calls, "the rollback did not raise Loaded");
        }
        finally
        {
            GameSave.Loaded -= listener;
        }
        yield return AssertRolledBack(rig, good);
    }

    [UnityTest]
    public IEnumerator NewerSpawnedComponentStateIsRolledBack()
    {
        Rig rig = BuildWorld();
        yield return Prepare(rig);
        CrateState.version = 2; // a later build wrote these blocks
        byte[] bad = Capture(rig);
        CrateState.version = 1;
        byte[] good = null;
        yield return MoveOn(rig, save => good = save);

        var error = Assert.Throws<InvalidDataException>(() => GameSave.Restore(rig.loop, bad));
        Assert.IsInstanceOf<InvalidDataException>(error.InnerException);
        StringAssert.Contains(typeof(CrateState).FullName, error.InnerException.Message);
        StringAssert.Contains("version 2", error.InnerException.Message);
        yield return AssertRolledBack(rig, good);
    }

    [UnityTest]
    public IEnumerator FailedRollbackReportsBothErrors()
    {
        Rig rig = BuildWorld();
        yield return Prepare(rig);
        byte[] bad = Capture(rig);
        byte[] good = null;
        yield return MoveOn(rig, save => good = save);

        int calls = 0;
        Action<SimulationLoop> listener = _ => throw new InvalidOperationException($"listener failed {++calls}");
        GameSave.Loaded += listener;
        try
        {
            var error = Assert.Throws<SaveRollbackException>(() => GameSave.Restore(rig.loop, bad));
            Assert.AreEqual(2, calls, "the rollback was tried more or less than once");
            Assert.AreEqual("listener failed 1", error.LoadError.Message);
            Assert.AreEqual("listener failed 2", error.RollbackError.Message);
            Assert.AreSame(error.LoadError, error.InnerException);
            StringAssert.Contains("listener failed 1", error.Message);
            StringAssert.Contains("listener failed 2", error.Message);
            StringAssert.Contains("listener failed 2", error.ToString());
            Assert.IsFalse(error.NoSnapshot);
        }
        finally
        {
            GameSave.Loaded -= listener;
        }

        // The game is half loaded, but a good save still loads over it.
        GameSave.Restore(rig.loop, good);
        CollectionAssert.AreEqual(good, Capture(rig), "a good save did not load after a failed rollback");
    }

    /// <summary>The game was not touched: the same objects, and the same save.</summary>
    void AssertUntouched(Rig rig, byte[] good, GameObject crate)
    {
        Assert.IsTrue(crate != null && crate.activeInHierarchy, "a refused load removed a crate");
        Assert.AreSame(crate, SaveId.Find("crate-1").gameObject, "a refused load rebuilt a crate");
        Assert.AreSame(rig.account.gameObject, SaveId.Find("account").gameObject);
        Assert.AreEqual(11, rig.account.value);
        CollectionAssert.AreEqual(good, Capture(rig), "a refused load changed the game");
    }

    /// <summary>The save with the clock's step (after its epoch and tick count) set to zero.</summary>
    static byte[] WithZeroClockStep(byte[] save)
    {
        byte[] bad = (byte[])save.Clone();
        int header = BitConverter.ToInt32(bad, 8); // after the magic and the version
        int clock = 8 + 4 + header + 4;            // the clock block's payload
        Assert.AreEqual((double)Step, BitConverter.ToDouble(bad, clock + 16), 1e-6, "the clock's step is not where the test expects it");
        Array.Clear(bad, clock + 16, 8);
        return bad;
    }

    [UnityTest]
    public IEnumerator ZeroClockStepIsRefused()
    {
        Rig rig = BuildWorld();
        yield return Prepare(rig);
        byte[] bad = WithZeroClockStep(Capture(rig));
        byte[] good = null;
        yield return MoveOn(rig, save => good = save);
        GameObject crate = Crate("crate-1").gameObject;

        var error = Assert.Throws<InvalidDataException>(() => GameSave.Restore(rig.loop, bad));
        StringAssert.Contains("clock step", error.Message);
        Assert.IsNull(error.InnerException, "the save was applied and rolled back, not refused");
        AssertUntouched(rig, good, crate);
        Assert.Greater(rig.loop.Clock.Step, 0.0);
    }

    [UnityTest]
    public IEnumerator SpawnedRecordWithPlacedIdIsRefused()
    {
        Rig rig = BuildWorld();
        yield return Prepare(rig);
        // A save in which a crate has the placed account's id, and the account has no record.
        SaveId account = rig.account.GetComponent<SaveId>();
        account.enabled = false;
        CrateState impostor = Spawn("account", new Vector3(8f, 0.5f, 0f), 9);
        byte[] bad = Capture(rig);
        Object.DestroyImmediate(impostor.gameObject);
        account.enabled = true;
        Assert.AreSame(account, SaveId.Find("account"));
        byte[] good = null;
        yield return MoveOn(rig, save => good = save);
        GameObject crate = Crate("crate-1").gameObject;

        var error = Assert.Throws<InvalidDataException>(() => GameSave.Restore(rig.loop, bad));
        StringAssert.Contains("'account'", error.Message);
        Assert.IsNull(error.InnerException, "the save was applied and rolled back, not refused");
        AssertUntouched(rig, good, crate);
    }

    /// <summary>
    /// A copy of the game that cannot be read back is found before the load changes anything:
    /// the load goes on without it, and when it then fails, the error says there was no copy.
    /// </summary>
    [UnityTest]
    public IEnumerator UnreadableSnapshotIsFoundBeforeTheLoad()
    {
        Rig rig = BuildWorld();
        yield return Prepare(rig);
        Crate("crate-2").poison = true;
        byte[] bad = Capture(rig);
        Crate("crate-2").poison = false;
        byte[] good = null;
        yield return MoveOn(rig, save => good = save);

        // The account's version is asked for once as the save is checked, once as the game is
        // saved, and then as that copy is checked: the copy says 2 where the build reads 1.
        Account.versions.Clear();
        Account.versions.Enqueue(1);
        Account.versions.Enqueue(2);
        var error = Assert.Throws<SaveRollbackException>(() => GameSave.Restore(rig.loop, bad));
        Assert.IsTrue(error.NoSnapshot, "the copy was only found unreadable after the load failed");
        Assert.AreEqual(0, Account.versions.Count);
        Assert.AreEqual(CrateState.PoisonMessage, error.LoadError.Message);
        StringAssert.Contains(typeof(Account).FullName, error.RollbackError.Message);

        // Without a version from a later build the same game is kept and put back.
        GameSave.Restore(rig.loop, good);
        Assert.Throws<InvalidDataException>(() => GameSave.Restore(rig.loop, bad));
        CollectionAssert.AreEqual(good, Capture(rig));
    }
}
