using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Saves and loads the game at a physics step boundary (stage 1.5): the clock and its
/// pending events, the simulation's random state, the N-body state, the scene frame, and
/// every <see cref="SaveId"/> entity with its rigidbodies, joint drive targets,
/// articulations and <see cref="ISaveable"/> state.
///
/// Binary, so floats come back bit for bit. A load reads and checks the whole save before it
/// changes anything; then it restores the orbits before the frame (a body-fixed frame is
/// built from its body), removes spawned entities and builds them again in id order, puts
/// every body at its saved pose, syncs the transforms, and sets velocities or sleep last
/// (writing a velocity wakes a body, sleeping clears its velocity). If anything throws while
/// the save is applied, the game from before the load is loaded back (see <see cref="Restore"/>).
///
/// Save and load only between steps, never from a step callback.
/// See docs/yol-haritasi.md, stages 1.5 and 2.4.
///
/// Versions. <see cref="Version"/> is the layout of the file: raise it when a block is added,
/// removed or changed here, and teach <see cref="Parse"/> to read the older layout too (it
/// branches on the save's version; saves from <see cref="OldestReadable"/> on load). Saves
/// from a newer build are refused. An <see cref="ISaveable"/> component versions its own
/// block with <see cref="ISaveable.StateVersion"/>: raise that when its payload changes and
/// read older payloads by <see cref="SaveReader.StateVersion"/>; the file version stays.
/// A new system that saves through an entity's component needs only that; one that adds a
/// block of its own raises the file version.
///
/// History: 1 stage 1.5; 2 rigidbodies, joints and articulations; 3 kinematic flag and mass;
/// 4 physics islands; 5 non-rotating frame; 6 header (game time, date, scene, build, label)
/// and component state versions.
/// </summary>
public static class GameSave
{
    const int Magic = 0x56415353; // "SSAV"
    public const int Version = 6;
    /// <summary>The oldest save version this build still loads.</summary>
    public const int OldestReadable = 5;
    const int MaxHeaderBytes = 64 * 1024;

    /// <summary>
    /// After a load has put every entity back, before the loop resets: owners of spawned
    /// entities (a fleet) take the rebuilt objects over here.
    /// </summary>
    public static event Action<SimulationLoop> Loaded;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay() => Loaded = null;

    // ---- Capture ------------------------------------------------------------------------

    /// <summary>
    /// Save the game. <paramref name="label"/> is shown with the save in a list;
    /// <paramref name="savedUtc"/> is now unless given (tests that compare saves give one).
    /// </summary>
    public static byte[] Capture(SimulationLoop loop, string label = null, DateTime? savedUtc = null)
    {
        if (loop == null)
            throw new ArgumentNullException(nameof(loop));
        if (loop.Stepping)
            throw new InvalidOperationException("Save between physics steps, not from a step callback.");

        writing = null;
        using var buffer = new MemoryStream();
        using (var w = new SaveWriter(buffer))
        {
            w.Write(Magic);
            w.Write(Version);
            var header = new SaveHeader
            {
                version = Version,
                gameTime = loop.Clock.Time,
                savedUtc = savedUtc ?? DateTime.UtcNow,
                scene = loop.gameObject.scene.name,
                build = Application.version,
                label = label,
            };
            w.Block(header.Write);
            w.Block(loop.Clock.Write);
            w.Block(loop.Random.Write);
            w.Block(b => WriteOrbits(b, loop));
            w.Block(WriteFrame);
            w.Block(WriteIslands);
            w.Block(WriteEntities);
            w.Block(b => b.Write(ReferenceId(loop.FloatingOrigin)));
        }
        writing = null;
        return buffer.ToArray();
    }

    // What Capture is writing ("entity" or "entity: component"), to name it if it throws.
    static string writing;

    static void WriteOrbits(SaveWriter w, SimulationLoop loop)
    {
        w.Write(loop.NBody != null ? loop.NBody.SimulationTime : 0.0);
        List<CelestialBody> bodies = Bodies(loop);
        w.Write(bodies.Count);
        foreach (CelestialBody body in bodies)
        {
            w.Write(body.bodyName);
            w.Block(body.WriteState);
        }
    }

    static void WriteFrame(SaveWriter w)
    {
        ReferenceFrame f = SceneFrame.Current;
        w.Write(f.TracksBody ? f.body.bodyName : null);
        w.Write(f.nonRotating);
        w.Write(f.centre);
        w.Write(f.velocity);
        w.Write(f.acceleration);
        w.Write(f.rotation);
        w.Write(f.angularVelocity);
        w.Write(f.angularAcceleration);
        w.Write(f.anchor);
    }

    // Physics islands: each one's body and origin; entities name theirs by index.
    static void WriteIslands(SaveWriter w)
    {
        IReadOnlyList<PhysicsIsland> islands = PhysicsIsland.All;
        w.Write(islands.Count);
        foreach (PhysicsIsland island in islands)
        {
            w.Write(island.Scene.name);
            w.Write(island.Body != null ? island.Body.bodyName : null);
            w.Write(island.Frame.anchor);
            w.Write(island.ShiftThreshold);
            w.Write(island.Reference != null && island.Reference.TryGetComponent(out SaveId id) ? id.id : null);
        }
    }

    static int IslandIndex(SaveId e)
    {
        IReadOnlyList<PhysicsIsland> islands = PhysicsIsland.All;
        for (int i = 0; i < islands.Count; i++)
            if (islands[i].Scene == e.gameObject.scene)
                return i;
        return -1;
    }

    static void WriteEntities(SaveWriter w)
    {
        List<SaveId> entities = SortedEntities();
        w.Write(entities.Count);
        foreach (SaveId e in entities)
        {
            w.Write(e.id);
            w.Write(e.Spawned ? e.kind : null);
            w.Write(IslandIndex(e));
            w.Block(b => WriteEntity(b, e));
        }
    }

    static void WriteEntity(SaveWriter w, SaveId e)
    {
        writing = e.id;
        Transform t = e.transform;
        w.Write(t.position);
        w.Write(t.rotation);

        List<Rigidbody> bodies = InHierarchy<Rigidbody>(e);
        w.Write(bodies.Count);
        foreach (Rigidbody rb in bodies)
        {
            w.Write(PathOf(e.transform, rb.transform));
            // A kinematic body's pose is the one its owner placed (transform and body together):
            // PhysX's pose does not survive a set-and-read exactly, and a kinematic body's
            // sleep state cannot be restored, so neither belongs in the save. A dynamic root
            // body's transform is its pose, copied from PhysX after each step; reading PhysX
            // instead would give a loaded body back another value, since PhysX keeps the pose
            // at the centre of mass and the set value may not survive the round trip.
            bool kinematic = rb.isKinematic;
            bool transformPose = kinematic || rb.transform == e.transform;
            w.Write(transformPose ? rb.transform.position : rb.position);
            w.Write(transformPose ? rb.transform.rotation : rb.rotation);
            w.Write(kinematic);
            w.Write(rb.mass);
            w.Write(rb.centerOfMass);
            w.Write(rb.inertiaTensor);
            w.Write(rb.inertiaTensorRotation);
            w.Write(rb.linearVelocity);
            w.Write(rb.angularVelocity);
            w.Write(!kinematic && rb.IsSleeping());
        }

        // Joint poses follow from the bodies; what gameplay changes on a joint is its drive.
        List<Joint> joints = InHierarchy<Joint>(e);
        joints.RemoveAll(j => j is not ConfigurableJoint && j is not HingeJoint);
        w.Write(joints.Count);
        foreach (Joint joint in joints)
        {
            w.Write(PathOf(e.transform, joint.transform));
            w.Write(IndexAmongSiblings(joint));
            w.Block(b => WriteJointDrive(b, joint));
        }

        // Articulations are saved in reduced coordinates from each root.
        List<ArticulationBody> roots = InHierarchy<ArticulationBody>(e);
        roots.RemoveAll(a => !a.isRoot);
        w.Write(roots.Count);
        foreach (ArticulationBody root in roots)
        {
            w.Write(PathOf(e.transform, root.transform));
            w.Block(b => WriteArticulation(b, root));
        }

        List<(string key, ISaveable part)> parts = Parts(e);
        w.Write(parts.Count);
        foreach ((string key, ISaveable part) in parts)
        {
            writing = $"{e.id}: {key}";
            w.Write(key);
            w.Write(part.StateVersion);
            w.Block(part.WriteState);
        }
    }

    static void WriteJointDrive(SaveWriter w, Joint joint)
    {
        if (joint is ConfigurableJoint c)
        {
            w.Write(c.targetPosition);
            w.Write(c.targetRotation);
            w.Write(c.targetVelocity);
            w.Write(c.targetAngularVelocity);
        }
        else if (joint is HingeJoint h)
        {
            JointMotor motor = h.motor;
            JointSpring spring = h.spring;
            w.Write(h.useMotor);
            w.Write(motor.targetVelocity);
            w.Write(motor.force);
            w.Write(motor.freeSpin);
            w.Write(h.useSpring);
            w.Write(spring.spring);
            w.Write(spring.damper);
            w.Write(spring.targetPosition);
        }
    }

    static void ReadJointDrive(SaveReader r, Joint joint)
    {
        if (joint is ConfigurableJoint c)
        {
            c.targetPosition = r.ReadVector3();
            c.targetRotation = r.ReadQuaternion();
            c.targetVelocity = r.ReadVector3();
            c.targetAngularVelocity = r.ReadVector3();
        }
        else if (joint is HingeJoint h)
        {
            h.useMotor = r.ReadBool();
            h.motor = new JointMotor { targetVelocity = r.ReadFloat(), force = r.ReadFloat(), freeSpin = r.ReadBool() };
            h.useSpring = r.ReadBool();
            h.spring = new JointSpring { spring = r.ReadFloat(), damper = r.ReadFloat(), targetPosition = r.ReadFloat() };
        }
    }

    static readonly List<float> Scratch = new();

    static void WriteArticulation(SaveWriter w, ArticulationBody root)
    {
        w.Write(root.transform.position);
        w.Write(root.transform.rotation);
        w.Write(root.linearVelocity);
        w.Write(root.angularVelocity);
        w.Write(root.IsSleeping());
        WriteFloats(w, root.GetJointPositions);
        WriteFloats(w, root.GetJointVelocities);
        WriteFloats(w, root.GetDriveTargets);
        WriteFloats(w, root.GetDriveTargetVelocities);
    }

    static void WriteFloats(SaveWriter w, Func<List<float>, int> get)
    {
        Scratch.Clear();
        get(Scratch);
        w.Write(Scratch.Count);
        foreach (float v in Scratch)
            w.Write(v);
    }

    static float[] ReadFloats(SaveReader r)
    {
        int n = r.ReadInt();
        if (n < 0 || n > 1 << 20)
            throw new InvalidDataException($"Bad articulation value count {n}.");
        var values = new float[n];
        for (int i = 0; i < n; i++)
            values[i] = r.ReadFloat();
        return values;
    }

    static string ReferenceId(FloatingOriginController controller)
    {
        if (controller == null || controller.Reference == null)
            return null;
        return controller.Reference.TryGetComponent(out SaveId id) && !string.IsNullOrEmpty(id.id) ? id.id : null;
    }

    // ---- Restore ------------------------------------------------------------------------

    sealed class Entity
    {
        public string id, kind;
        public int island;
        public Vector3 position;
        public Quaternion rotation;
        public readonly List<Body> bodies = new();
        public readonly List<(string path, int index, byte[] drive)> joints = new();
        public readonly List<(string path, Articulation state)> articulations = new();
        public readonly List<(string key, int version, byte[] state)> parts = new();
    }

    sealed class Body
    {
        public string path;
        public Vector3 position;
        public Quaternion rotation;
        public bool kinematic;
        public float mass;
        public Vector3 centerOfMass, inertiaTensor;
        public Quaternion inertiaTensorRotation;
        public Vector3 velocity, angularVelocity;
        public bool sleeping;
    }

    sealed class Articulation
    {
        public Vector3 position;
        public Quaternion rotation;
        public Vector3 velocity, angularVelocity;
        public bool sleeping;
        public float[] jointPositions, jointVelocities, driveTargets, driveTargetVelocities;
    }

    sealed class IslandState
    {
        public string name, referenceId;
        public CelestialBody body;
        public Vector3D anchor;
        public float shiftThreshold;
    }

    sealed class Parsed
    {
        public int version;
        public SaveHeader header;
        public byte[] clock, random;
        public double nBodyTime;
        public readonly List<(CelestialBody body, byte[] state)> bodies = new();
        public ReferenceFrame frame;
        public readonly List<IslandState> islands = new();
        public readonly List<Entity> entities = new();
        public string referenceId;
    }

    /// <summary>
    /// Replace the running game's state with <paramref name="save"/>. Throws, changing
    /// nothing, if the save is damaged or does not fit the scene (an unknown body, a placed
    /// entity missing, a kind without a factory).
    ///
    /// A save that passes those checks can still fail while it is applied (a component that
    /// cannot read its block, a <see cref="Loaded"/> listener that throws). The game is saved
    /// in memory before the first change, and on such a failure that save is loaded back: the
    /// error then comes as an <see cref="InvalidDataException"/> around the first one, and the
    /// game is what a save and load at that moment would have left (spawned entities are new
    /// objects, and what a save does not hold, such as an open screen, is as after any load).
    /// If the game cannot be put back either, a <see cref="SaveRollbackException"/> carries
    /// both errors and the game is left as the failed load left it.
    /// </summary>
    public static void Restore(SimulationLoop loop, byte[] save)
    {
        if (loop == null)
            throw new ArgumentNullException(nameof(loop));
        if (loop.Stepping)
            throw new InvalidOperationException("Load between physics steps, not from a step callback.");

        Parsed p = Parse(loop, save);

        // The game as it is, taken only once the save has parsed, and parsed here too, while
        // the game is whole: what is found wrong with it now cannot fail the way back later.
        // A game that cannot be saved (a component that throws while writing) can still be
        // loaded over, without the net.
        Parsed before = null;
        Exception captureError = null;
        Transform reference = loop.FloatingOrigin != null ? loop.FloatingOrigin.Reference : null;
        try
        {
            before = Parse(loop, Capture(loop));
        }
        catch (Exception e)
        {
            string at = writing != null ? $" (while writing {writing})" : "";
            writing = null;
            captureError = new InvalidOperationException($"the game could not be saved before the load{at}: {e.Message}", e);
            Debug.LogWarning($"Save: {captureError.Message}; a failed load cannot be undone.\n{e}");
        }

        try
        {
            Apply(loop, p);
        }
        catch (Exception error)
        {
            if (before == null)
                throw new SaveRollbackException(
                    $"The save could not be applied ({error.Message}), and there is no copy of the game from before the load: {captureError.Message}.",
                    error, captureError, noSnapshot: true);
            try
            {
                // Apply does not roll back: a failure here is reported, not undone again.
                Apply(loop, before);
                // A reference without a save id is not in the save.
                if (before.referenceId == null && loop.FloatingOrigin != null)
                    loop.FloatingOrigin.Reference = reference;
            }
            catch (Exception rollbackError)
            {
                throw new SaveRollbackException(
                    $"The save could not be applied ({error.Message}), and the game from before the load could not be put back ({rollbackError.Message}).",
                    error, rollbackError, noSnapshot: false);
            }
            throw new InvalidDataException($"The save could not be applied, and the game is as it was before the load: {error.Message}", error);
        }
    }

    /// <summary>
    /// Put a parsed save into the game. May throw part-way and leave the game half loaded:
    /// <see cref="Restore"/> then loads the game from before. It works from such a half loaded
    /// game too: it depends on the scene only for placed entities, bodies, factories and
    /// islands, which it finds by id or name.
    /// </summary>
    static void Apply(SimulationLoop loop, Parsed p)
    {
        // Pure state first: clock, random, orbits.
        SaveReader.Open(p.clock, loop.Clock.Read);
        SaveReader.Open(p.random, loop.Random.Read);
        if (loop.NBody != null)
            loop.NBody.SimulationTime = p.nBodyTime;
        foreach ((CelestialBody body, byte[] state) in p.bodies)
            SaveReader.Open(state, body.ReadState);

        // Spawned objects go; placed ones stay and take their saved state.
        var stale = new List<SaveId>();
        foreach (SaveId e in SaveId.All)
            if (e.Spawned)
                stale.Add(e);
        foreach (SaveId e in stale)
        {
            e.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(e.gameObject);
        }

        // The frame, after the orbits: surface anchors place themselves in it.
        SceneFrame.Set(p.frame);
        foreach ((CelestialBody body, byte[] _) in p.bodies)
            body.SnapRenderPosition();

        var restored = new List<(SaveId id, Entity state)>(p.entities.Count);
        foreach (Entity state in p.entities)
        {
            SaveId e;
            if (state.kind != null)
            {
                GameObject built = SaveRegistry.Build(state.kind);
                if (built == null || !built.TryGetComponent(out e))
                {
                    if (built != null)
                        UnityEngine.Object.Destroy(built);
                    throw new InvalidOperationException($"Factory for '{state.kind}' built no object with a SaveId.");
                }
                e.kind = state.kind;
                e.id = state.id;
                e.Register();
            }
            else
                e = SaveId.Find(state.id);
            restored.Add((e, state));
        }

        // Islands: rebuild them at their saved origins and put each entity in its scene.
        List<Scene> scenes = RestoreIslands(loop, p, out List<PhysicsIsland> closing);
        foreach ((SaveId e, Entity s) in restored)
        {
            Scene target = s.island < 0 ? loop.gameObject.scene : scenes[s.island];
            GameObject root = e.transform.root.gameObject;
            if (root.scene != target)
            {
                if (e.transform.parent != null)
                    e.transform.SetParent(null, true);
                SceneManager.MoveGameObjectToScene(e.gameObject, target);
            }
        }

        // Poses, mass and joint drives, then each component's own state.
        foreach ((SaveId e, Entity s) in restored)
        {
            e.transform.SetPositionAndRotation(s.position, s.rotation);
            foreach (Body b in s.bodies)
            {
                if (!Find(e, b.path, out Rigidbody rb))
                    continue;
                rb.isKinematic = b.kinematic;
                // Mass properties first: setting the centre of mass recomputes the body's pose
                // in PhysX from its centre-of-mass frame, which can move the pose by an ulp.
                rb.mass = b.mass;
                rb.centerOfMass = b.centerOfMass;
                rb.inertiaTensor = b.inertiaTensor;
                rb.inertiaTensorRotation = b.inertiaTensorRotation;
                rb.transform.SetPositionAndRotation(b.position, b.rotation);
                rb.position = b.position;
                rb.rotation = b.rotation;
            }
            foreach ((string path, int index, byte[] drive) in s.joints)
            {
                Transform at = FindPath(e.transform, path);
                Joint[] onObject = at != null ? at.GetComponents<Joint>() : Array.Empty<Joint>();
                if (index >= onObject.Length)
                {
                    Debug.LogWarning($"Save: {e.id} has no joint {index} at '{path}' any more; its drive is skipped.", e);
                    continue;
                }
                SaveReader.Open(drive, r => ReadJointDrive(r, onObject[index]));
            }
            foreach ((string path, Articulation a) in s.articulations)
            {
                if (!Find(e, path, out ArticulationBody root))
                    continue;
                root.TeleportRoot(a.position, a.rotation);
                SetFloats(root, root.SetJointPositions, root.GetJointPositions, a.jointPositions, e, "joint positions");
                SetFloats(root, root.SetDriveTargets, root.GetDriveTargets, a.driveTargets, e, "drive targets");
                SetFloats(root, root.SetDriveTargetVelocities, root.GetDriveTargetVelocities, a.driveTargetVelocities, e, "drive target velocities");
            }
            List<(string key, ISaveable part)> parts = Parts(e);
            foreach ((string key, int version, byte[] state) in s.parts)
            {
                int i = parts.FindIndex(x => x.key == key);
                if (i < 0)
                {
                    Debug.LogWarning($"Save: {e.id} has no component '{key}' any more; its state is skipped.", e);
                    continue;
                }
                // Placed entities were checked in Parse; a spawned one's factory may have built
                // an older component than the save's. Skipping the block would leave the
                // component without its state, so the load fails.
                if (version > parts[i].part.StateVersion)
                    throw new InvalidDataException($"Entity {e.id}: '{key}' state is version {version}, this build reads {parts[i].part.StateVersion}.");
                SaveReader.Open(state, parts[i].part.ReadState, version);
            }
        }

        Physics.SyncTransforms();

        // Velocities or sleep last.
        foreach ((SaveId e, Entity s) in restored)
        {
            foreach (Body b in s.bodies)
            {
                if (b.kinematic || !Find(e, b.path, out Rigidbody rb))
                    continue;
                if (b.sleeping)
                    rb.Sleep();
                else
                {
                    rb.linearVelocity = b.velocity;
                    rb.angularVelocity = b.angularVelocity;
                }
            }
            foreach ((string path, Articulation a) in s.articulations)
            {
                if (!Find(e, path, out ArticulationBody root))
                    continue;
                if (a.sleeping)
                    root.Sleep();
                else
                {
                    if (!root.immovable)
                    {
                        root.linearVelocity = a.velocity;
                        root.angularVelocity = a.angularVelocity;
                    }
                    SetFloats(root, root.SetJointVelocities, root.GetJointVelocities, a.jointVelocities, e, "joint velocities");
                }
            }
            foreach (InterpolatedBody drawn in e.GetComponentsInChildren<InterpolatedBody>())
                drawn.Snap();
        }

        for (int i = 0; i < p.islands.Count; i++)
        {
            PhysicsIsland island = PhysicsIsland.Of(scenes[i]);
            SaveId reference = p.islands[i].referenceId != null ? SaveId.Find(p.islands[i].referenceId) : null;
            island.Reference = reference != null ? reference.transform : null;
        }
        if (IslandDirector.Instance != null)
            IslandDirector.Instance.AfterLoad();
        Loaded?.Invoke(loop);

        if (p.referenceId != null && loop.FloatingOrigin != null)
        {
            SaveId reference = SaveId.Find(p.referenceId);
            if (reference != null)
                loop.FloatingOrigin.Reference = reference.transform;
        }

        // Nothing above can fail any more: now the islands the save does not have go.
        if (closing.Count > 0)
        {
            IslandDirector director = IslandDirector.Instance;
            var keep = new HashSet<PhysicsIsland>(director.Islands.Keys);
            keep.ExceptWith(closing);
            director.CloseIslandsExcept(keep, loop.gameObject.scene);
        }

        loop.ResetAfterLoad();
    }

    static Parsed Parse(SimulationLoop loop, byte[] save)
    {
        if (save == null)
            throw new ArgumentNullException(nameof(save));
        var p = new Parsed();
        try
        {
            using var buffer = new MemoryStream(save, false);
            using var r = new SaveReader(buffer);
            p.version = ReadVersion(r);
            if (p.version >= 6)
                p.header = ParseHeader(r.ReadBlockBytes(), p.version);
            p.clock = r.ReadBlockBytes();
            p.random = r.ReadBlockBytes();
            r.Block(b => ParseOrbits(b, loop, p));
            r.Block(b => p.frame = ParseFrame(b, loop));
            r.Block(b => ParseIslands(b, loop, p));
            r.Block(b => ParseEntities(b, p));
            if (p.version < 6)
                p.header = HeaderFromClock(p.clock, p.version);
            r.Block(b => p.referenceId = b.ReadString());
            if (buffer.Position != buffer.Length)
                throw new InvalidDataException("Bytes after the end of the save.");
            // Check the pure-state blocks parse too, on throwaway objects.
            var clock = new GameClock(loop.Clock.Step);
            SaveReader.Open(p.clock, clock.Read);
            // GameClock.Read takes what the block says: a step that is not a positive number
            // would stop the loop, and no clock could be made from it again.
            if (!(clock.Step > 0) || double.IsInfinity(clock.Step))
                throw new InvalidDataException($"Bad clock step {clock.Step}.");
            if (double.IsNaN(clock.Time) || double.IsInfinity(clock.Time))
                throw new InvalidDataException($"Bad clock time {clock.Time}.");
            if (!Enum.IsDefined(typeof(ClockMode), clock.Mode))
                throw new InvalidDataException($"Bad clock mode {(int)clock.Mode}.");
            if (double.IsNaN(clock.FastForwardRate))
                throw new InvalidDataException("Bad fast-forward rate.");
            SaveReader.Open(p.random, new SimRandom(0).Read);
        }
        catch (EndOfStreamException e)
        {
            throw new InvalidDataException("The save is cut short.", e);
        }
        return p;
    }

    static void ParseOrbits(SaveReader r, SimulationLoop loop, Parsed p)
    {
        p.nBodyTime = r.ReadDouble();
        var byName = new Dictionary<string, CelestialBody>(StringComparer.Ordinal);
        foreach (CelestialBody body in Bodies(loop))
            byName[body.bodyName] = body;
        int count = r.ReadInt();
        for (int i = 0; i < count; i++)
        {
            string name = r.ReadString();
            byte[] state = r.ReadBlockBytes();
            if (name == null || !byName.TryGetValue(name, out CelestialBody body))
                throw new InvalidDataException($"The save has a body '{name}' the scene does not.");
            p.bodies.Add((body, state));
        }
    }

    static ReferenceFrame ParseFrame(SaveReader r, SimulationLoop loop)
    {
        string bodyName = r.ReadString();
        bool nonRotating = r.ReadBool();
        var f = new ReferenceFrame
        {
            nonRotating = nonRotating,
            centre = r.ReadVector3D(),
            velocity = r.ReadVector3D(),
            acceleration = r.ReadVector3D(),
            rotation = r.ReadQuaternionD(),
            angularVelocity = r.ReadVector3D(),
            angularAcceleration = r.ReadVector3D(),
            anchor = r.ReadVector3D(),
        };
        if (bodyName != null)
        {
            f.body = Bodies(loop).Find(b => b.bodyName == bodyName);
            if (f.body == null)
                throw new InvalidDataException($"The scene frame is fixed to '{bodyName}', which the scene does not have.");
        }
        return f;
    }

    static void ParseIslands(SaveReader r, SimulationLoop loop, Parsed p)
    {
        int count = r.ReadInt();
        if (count < 0 || count > 4096)
            throw new InvalidDataException($"Bad island count {count}.");
        for (int i = 0; i < count; i++)
        {
            var island = new IslandState { name = r.ReadString() };
            string bodyName = r.ReadString();
            island.anchor = r.ReadVector3D();
            island.shiftThreshold = r.ReadFloat();
            island.referenceId = r.ReadString();
            island.body = Bodies(loop).Find(b => b.bodyName == bodyName);
            if (island.body == null)
                throw new InvalidDataException($"Island '{island.name}' is fixed to '{bodyName}', which the scene does not have.");
            p.islands.Add(island);
        }
    }

    /// <summary>
    /// Make the scene's islands those of the save: an island with the same name takes its saved
    /// origin, a missing one is made (by the island director, if there is one, with its
    /// streamer), and a director's island the save does not have is emptied into the main
    /// scene and listed in <paramref name="closing"/>. Returns the scene of each saved island,
    /// in save order.
    ///
    /// The caller closes those islands only when the load can no longer fail. A closed island's
    /// scene is unloaded asynchronously, and until then no scene of that name can be created:
    /// loading the game from before a failed load could not make its island again.
    /// </summary>
    static List<Scene> RestoreIslands(SimulationLoop loop, Parsed p, out List<PhysicsIsland> closing)
    {
        IslandDirector director = IslandDirector.Instance;
        var scenes = new List<Scene>(p.islands.Count);
        var kept = new HashSet<PhysicsIsland>();
        foreach (IslandState state in p.islands)
        {
            PhysicsIsland island = null;
            foreach (PhysicsIsland existing in PhysicsIsland.All)
                if (existing.Scene.name == state.name && !kept.Contains(existing))
                    island = existing;
            if (island != null)
                island.Reanchor(state.anchor);
            else if (director != null && director.body == state.body)
                island = director.CreateIsland(state.anchor, state.name);
            else
                island = PhysicsIsland.Create(state.name, state.body, state.anchor);
            island.ShiftThreshold = state.shiftThreshold;
            kept.Add(island);
            scenes.Add(island.Scene);
        }
        closing = new List<PhysicsIsland>();
        if (director != null)
        {
            Scene main = loop.gameObject.scene;
            var streamers = new HashSet<TerrainChunkStreamer>(director.Islands.Values);
            foreach (PhysicsIsland island in director.Islands.Keys)
            {
                if (kept.Contains(island))
                    continue;
                // As IslandDirector.CloseIslandsExcept moves them; it finds nothing left to move.
                foreach (GameObject root in island.Scene.GetRootGameObjects())
                    if (root != island.gameObject && !(root.TryGetComponent(out TerrainChunkStreamer s) && streamers.Contains(s)))
                        SceneManager.MoveGameObjectToScene(root, main);
                // Without a reference the director puts no vehicle in it meanwhile.
                island.Reference = null;
                closing.Add(island);
            }
        }
        return scenes;
    }

    static void ParseEntities(SaveReader r, Parsed p)
    {
        int count = r.ReadInt();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            var e = new Entity { id = r.ReadString(), kind = r.ReadString(), island = r.ReadInt() };
            if (e.island < -1 || e.island >= p.islands.Count)
                throw new InvalidDataException($"Entity {e.id} is in island {e.island}, which the save does not have.");
            if (string.IsNullOrEmpty(e.id) || !seen.Add(e.id))
                throw new InvalidDataException($"Empty or repeated entity id '{e.id}'.");
            if (e.kind != null && !SaveRegistry.Has(e.kind))
                throw new InvalidDataException($"No factory for saved kind '{e.kind}' (entity {e.id}).");
            if (e.kind == null && SaveId.Find(e.id) == null)
                throw new InvalidDataException($"The scene has no placed entity '{e.id}'.");
            // Built under that id, it would take the placed entity's place in the registry.
            if (e.kind != null && SaveId.Find(e.id) is SaveId taken && !taken.Spawned)
                throw new InvalidDataException($"Spawned entity '{e.id}' ({e.kind}) has the id of the placed entity {taken.name}.");
            if (e.kind == null && SaveId.Find(e.id).Spawned)
                throw new InvalidDataException($"Placed entity '{e.id}' has the id of a spawned entity ({SaveId.Find(e.id).kind}).");
            r.Block(b => ParseEntity(b, e, p.version));
            if (e.kind == null)
                CheckStateVersions(e);
            p.entities.Add(e);
        }
    }

    static void ParseEntity(SaveReader r, Entity e, int version)
    {
        e.position = r.ReadVector3();
        e.rotation = r.ReadQuaternion();
        int bodies = Count(r);
        for (int i = 0; i < bodies; i++)
            e.bodies.Add(new Body
            {
                path = r.ReadString(),
                position = r.ReadVector3(),
                rotation = r.ReadQuaternion(),
                kinematic = r.ReadBool(),
                mass = r.ReadFloat(),
                centerOfMass = r.ReadVector3(),
                inertiaTensor = r.ReadVector3(),
                inertiaTensorRotation = r.ReadQuaternion(),
                velocity = r.ReadVector3(),
                angularVelocity = r.ReadVector3(),
                sleeping = r.ReadBool(),
            });
        int joints = Count(r);
        for (int i = 0; i < joints; i++)
            e.joints.Add((r.ReadString(), r.ReadInt(), r.ReadBlockBytes()));
        int articulations = Count(r);
        for (int i = 0; i < articulations; i++)
        {
            string path = r.ReadString();
            var a = new Articulation();
            r.Block(b =>
            {
                a.position = b.ReadVector3();
                a.rotation = b.ReadQuaternion();
                a.velocity = b.ReadVector3();
                a.angularVelocity = b.ReadVector3();
                a.sleeping = b.ReadBool();
                a.jointPositions = ReadFloats(b);
                a.jointVelocities = ReadFloats(b);
                a.driveTargets = ReadFloats(b);
                a.driveTargetVelocities = ReadFloats(b);
            });
            e.articulations.Add((path, a));
        }
        int count = Count(r);
        for (int i = 0; i < count; i++)
        {
            string key = r.ReadString();
            // Before version 6 components had no state version: theirs was 1.
            int stateVersion = version >= 6 ? r.ReadInt() : 1;
            if (stateVersion < 1)
                throw new InvalidDataException($"Entity {e.id}: bad state version {stateVersion} for '{key}'.");
            // Renamed in stage 3.3: saves from before it keep the camera's view.
            if (key == "DebugMovementScript")
                key = nameof(FreeCamera);
            byte[] state = r.ReadBlockBytes();
            if (SaveRegistry.TryGetCheck(key, out Action<SaveReader> check))
                SaveReader.Open(state, check, stateVersion);
            e.parts.Add((key, stateVersion, state));
        }
    }

    /// <summary>A placed entity's components must read the state versions the save has.</summary>
    static void CheckStateVersions(Entity e)
    {
        SaveId placed = SaveId.Find(e.id);
        List<(string key, ISaveable part)> parts = Parts(placed);
        foreach ((string key, int version, byte[] _) in e.parts)
        {
            int i = parts.FindIndex(x => x.key == key);
            if (i >= 0 && version > parts[i].part.StateVersion)
                throw new InvalidDataException($"Entity {e.id}: '{key}' state is version {version}, this build reads {parts[i].part.StateVersion}.");
        }
    }

    static int Count(SaveReader r)
    {
        int n = r.ReadInt();
        if (n < 0 || n > 1 << 16)
            throw new InvalidDataException($"Bad count {n}.");
        return n;
    }

    // ---- Header -------------------------------------------------------------------------

    /// <summary>Magic and version; refuses what is not a save, or a version this build does not read.</summary>
    static int ReadVersion(SaveReader r)
    {
        if (r.ReadInt() != Magic)
            throw new InvalidDataException("Not a save file.");
        int version = r.ReadInt();
        if (version > Version)
            throw new InvalidDataException($"Save version {version} is from a newer build; this build reads up to {Version}.");
        if (version < OldestReadable)
            throw new InvalidDataException($"Save version {version} is too old; this build reads {OldestReadable} to {Version}.");
        return version;
    }

    /// <summary>
    /// What a save is (game time, date, scene, build, label) without loading it or reading
    /// more than its start. Saves before version 6 have no header: their game time comes
    /// from the clock block, the rest is unknown. Throws <see cref="InvalidDataException"/>
    /// on a damaged save or one from a newer build.
    /// </summary>
    public static SaveHeader ReadHeader(Stream stream)
    {
        if (stream == null)
            throw new ArgumentNullException(nameof(stream));
        try
        {
            using var r = new SaveReader(stream);
            int version = ReadVersion(r);
            if (version >= 6)
            {
                int length = r.ReadInt();
                if (length < 0 || length > MaxHeaderBytes)
                    throw new InvalidDataException($"Bad save header length {length}.");
                stream.Seek(-4, SeekOrigin.Current);
                return ParseHeader(r.ReadBlockBytes(), version);
            }
            return HeaderFromClock(r.ReadBlockBytes(), version);
        }
        catch (EndOfStreamException e)
        {
            throw new InvalidDataException("The save is cut short.", e);
        }
    }

    public static SaveHeader ReadHeader(byte[] save)
    {
        if (save == null)
            throw new ArgumentNullException(nameof(save));
        using var buffer = new MemoryStream(save, false);
        return ReadHeader(buffer);
    }

    static SaveHeader ParseHeader(byte[] block, int version)
    {
        if (block.Length > MaxHeaderBytes)
            throw new InvalidDataException($"Bad save header length {block.Length}.");
        var header = new SaveHeader { version = version };
        SaveReader.Open(block, header.Read);
        return header;
    }

    static SaveHeader HeaderFromClock(byte[] clock, int version)
    {
        var header = new SaveHeader { version = version };
        SaveReader.Open(clock, r =>
        {
            double epoch = r.ReadDouble();
            long ticks = r.ReadLong();
            double step = r.ReadDouble();
            header.gameTime = epoch + ticks * step;
        });
        return header;
    }

    // ---- Files --------------------------------------------------------------------------

    /// <summary>
    /// Write <paramref name="save"/> to a temporary file, then replace <paramref name="path"/>
    /// with it; the replaced file is kept as <paramref name="backup"/> if one is given.
    /// </summary>
    public static void WriteFile(string path, byte[] save, string backup = null)
    {
        string temporary = path + ".tmp";
        File.WriteAllBytes(temporary, save);
        if (File.Exists(path))
        {
            if (backup != null && File.Exists(backup))
                File.Delete(backup);
            File.Replace(temporary, path, backup);
        }
        else
            File.Move(temporary, path);
    }

    public static byte[] ReadFile(string path) => File.ReadAllBytes(path);

    // ---- Helpers ------------------------------------------------------------------------

    static List<CelestialBody> Bodies(SimulationLoop loop)
    {
        var bodies = new List<CelestialBody>();
        if (loop.NBody != null)
            bodies.AddRange(loop.NBody.Bodies);
        else
            bodies.AddRange(UnityEngine.Object.FindObjectsByType<CelestialBody>(FindObjectsSortMode.None));
        bodies.RemoveAll(b => b == null);
        bodies.Sort((a, b) => string.CompareOrdinal(a.bodyName, b.bodyName));
        return bodies;
    }

    static List<SaveId> SortedEntities()
    {
        var list = new List<SaveId>();
        foreach (SaveId e in SaveId.All)
            if (e != null && !string.IsNullOrEmpty(e.id))
                list.Add(e);
        list.Sort((a, b) => string.CompareOrdinal(a.id, b.id));
        return list;
    }

    /// <summary>Components of type T in the entity's hierarchy, in hierarchy order.</summary>
    static List<T> InHierarchy<T>(SaveId e) where T : Component
    {
        var list = new List<T>();
        e.GetComponentsInChildren(true, list);
        return list;
    }

    /// <summary>Sibling indices from <paramref name="root"/> down to <paramref name="t"/>: "" for the root, "0/2" below it.</summary>
    static string PathOf(Transform root, Transform t)
    {
        var steps = new List<string>();
        for (; t != root; t = t.parent)
            steps.Add(t.GetSiblingIndex().ToString(System.Globalization.CultureInfo.InvariantCulture));
        steps.Reverse();
        return string.Join("/", steps);
    }

    static Transform FindPath(Transform root, string path)
    {
        if (string.IsNullOrEmpty(path))
            return root;
        Transform t = root;
        foreach (string step in path.Split('/'))
        {
            if (!int.TryParse(step, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int i) || i >= t.childCount)
                return null;
            t = t.GetChild(i);
        }
        return t;
    }

    static bool Find<T>(SaveId e, string path, out T component) where T : Component
    {
        Transform at = FindPath(e.transform, path);
        component = null;
        if (at != null && at.TryGetComponent(out component))
            return true;
        Debug.LogWarning($"Save: {e.id} has no {typeof(T).Name} at '{path}' any more; its state is skipped.", e);
        return false;
    }

    static int IndexAmongSiblings(Joint joint) => Array.IndexOf(joint.GetComponents<Joint>(), joint);

    static void SetFloats(ArticulationBody root, Action<List<float>> set, Func<List<float>, int> get, float[] values, SaveId e, string what)
    {
        Scratch.Clear();
        int expected = get(Scratch);
        if (expected != values.Length)
        {
            Debug.LogWarning($"Save: {e.id}'s articulation has {expected} {what}, the save {values.Length}; skipped.", e);
            return;
        }
        Scratch.Clear();
        Scratch.AddRange(values);
        set(Scratch);
    }

    /// <summary>The entity's saveable components, keyed by type and index among that type.</summary>
    static List<(string key, ISaveable part)> Parts(SaveId e)
    {
        var parts = new List<(string, ISaveable)>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (MonoBehaviour component in e.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (component is not ISaveable saveable)
                continue;
            string type = component.GetType().FullName;
            counts.TryGetValue(type, out int n);
            counts[type] = n + 1;
            parts.Add((n == 0 ? type : $"{type}#{n}", saveable));
        }
        return parts;
    }
}

/// <summary>
/// The start of a save (version 6 on), readable without loading it: what a save list shows.
/// Read by <see cref="GameSave.ReadHeader(byte[])"/>. New fields go at the end of the block;
/// an older reader stops before them.
/// </summary>
public sealed class SaveHeader
{
    public int version;
    /// <summary>Game clock time, seconds.</summary>
    public double gameTime;
    /// <summary>When it was saved, UTC; null if unknown (saves before version 6).</summary>
    public DateTime? savedUtc;
    /// <summary>Scene it was saved from; null if unknown.</summary>
    public string scene;
    /// <summary><see cref="Application.version"/> of the build that saved it; null if unknown.</summary>
    public string build;
    /// <summary>Name the player or the game gave it; may be null.</summary>
    public string label;

    internal void Write(SaveWriter w)
    {
        w.Write(gameTime);
        w.Write(savedUtc.HasValue ? savedUtc.Value.Ticks : 0L);
        w.Write(scene);
        w.Write(build);
        w.Write(label);
    }

    internal void Read(SaveReader r)
    {
        gameTime = r.ReadDouble();
        long ticks = r.ReadLong();
        if (ticks < 0 || ticks > DateTime.MaxValue.Ticks)
            throw new InvalidDataException($"Bad save date {ticks}.");
        savedUtc = ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc);
        scene = r.ReadString();
        build = r.ReadString();
        label = r.ReadString();
    }
}

/// <summary>
/// A load failed while the save was applied, and the game from before the load could not be
/// put back either: the game is half loaded. <see cref="LoadError"/> (also the inner
/// exception) is why the save could not be applied, <see cref="RollbackError"/> why the game
/// could not be put back.
/// </summary>
public sealed class SaveRollbackException : Exception
{
    public Exception LoadError { get; }
    public Exception RollbackError { get; }
    /// <summary>
    /// True if there was nothing to go back to: the game could not be saved before the load
    /// (<see cref="RollbackError"/> says why), and the load went on without that copy.
    /// </summary>
    public bool NoSnapshot { get; }

    public SaveRollbackException(string message, Exception loadError, Exception rollbackError, bool noSnapshot) : base(message, loadError)
    {
        LoadError = loadError;
        RollbackError = rollbackError;
        NoSnapshot = noSnapshot;
    }

    public override string ToString() => $"{base.ToString()}\n---> The game could not be put back: {RollbackError}";
}
