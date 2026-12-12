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
/// (writing a velocity wakes a body, sleeping clears its velocity).
///
/// Save and load only between steps, never from a step callback.
/// See docs/yol-haritasi.md, stage 1.5.
/// </summary>
public static class GameSave
{
    const int Magic = 0x56415353; // "SSAV"
    public const int Version = 5;

    // ---- Capture ------------------------------------------------------------------------

    public static byte[] Capture(SimulationLoop loop)
    {
        if (loop == null)
            throw new ArgumentNullException(nameof(loop));
        if (loop.Stepping)
            throw new InvalidOperationException("Save between physics steps, not from a step callback.");

        using var buffer = new MemoryStream();
        using (var w = new SaveWriter(buffer))
        {
            w.Write(Magic);
            w.Write(Version);
            w.Block(loop.Clock.Write);
            w.Block(loop.Random.Write);
            w.Block(b => WriteOrbits(b, loop));
            w.Block(WriteFrame);
            w.Block(WriteIslands);
            w.Block(WriteEntities);
            w.Block(b => b.Write(ReferenceId(loop.FloatingOrigin)));
        }
        return buffer.ToArray();
    }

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
        Transform t = e.transform;
        w.Write(t.position);
        w.Write(t.rotation);

        List<Rigidbody> bodies = InHierarchy<Rigidbody>(e);
        w.Write(bodies.Count);
        foreach (Rigidbody rb in bodies)
        {
            w.Write(PathOf(e.transform, rb.transform));
            w.Write(rb.position);
            w.Write(rb.rotation);
            w.Write(rb.isKinematic);
            w.Write(rb.mass);
            w.Write(rb.centerOfMass);
            w.Write(rb.inertiaTensor);
            w.Write(rb.inertiaTensorRotation);
            w.Write(rb.linearVelocity);
            w.Write(rb.angularVelocity);
            w.Write(rb.IsSleeping());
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
            w.Write(key);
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
        public readonly List<(string key, byte[] state)> parts = new();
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
    /// </summary>
    public static void Restore(SimulationLoop loop, byte[] save)
    {
        if (loop == null)
            throw new ArgumentNullException(nameof(loop));
        if (loop.Stepping)
            throw new InvalidOperationException("Load between physics steps, not from a step callback.");

        Parsed p = Parse(loop, save);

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
                    throw new InvalidOperationException($"Factory for '{state.kind}' built no object with a SaveId.");
                e.kind = state.kind;
                e.id = state.id;
                e.Register();
            }
            else
                e = SaveId.Find(state.id);
            restored.Add((e, state));
        }

        // Islands: rebuild them at their saved origins and put each entity in its scene.
        List<Scene> scenes = RestoreIslands(loop, p);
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
            foreach ((string key, byte[] state) in s.parts)
            {
                int i = parts.FindIndex(x => x.key == key);
                if (i < 0)
                {
                    Debug.LogWarning($"Save: {e.id} has no component '{key}' any more; its state is skipped.", e);
                    continue;
                }
                SaveReader.Open(state, parts[i].part.ReadState);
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

        if (p.referenceId != null && loop.FloatingOrigin != null)
        {
            SaveId reference = SaveId.Find(p.referenceId);
            if (reference != null)
                loop.FloatingOrigin.Reference = reference.transform;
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
            if (r.ReadInt() != Magic)
                throw new InvalidDataException("Not a save file.");
            int version = r.ReadInt();
            if (version != Version)
                throw new InvalidDataException($"Save version {version}; this build reads {Version}.");
            p.clock = r.ReadBlockBytes();
            p.random = r.ReadBlockBytes();
            r.Block(b => ParseOrbits(b, loop, p));
            r.Block(b => p.frame = ParseFrame(b, loop));
            r.Block(b => ParseIslands(b, loop, p));
            r.Block(b => ParseEntities(b, p));
            r.Block(b => p.referenceId = b.ReadString());
            if (buffer.Position != buffer.Length)
                throw new InvalidDataException("Bytes after the end of the save.");
            // Check the pure-state blocks parse too, on throwaway objects.
            var clock = new GameClock(loop.Clock.Step);
            SaveReader.Open(p.clock, clock.Read);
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
    /// streamer), and a director's island the save does not have is closed. Returns the scene
    /// of each saved island, in save order.
    /// </summary>
    static List<Scene> RestoreIslands(SimulationLoop loop, Parsed p)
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
        if (director != null)
            director.CloseIslandsExcept(kept, loop.gameObject.scene);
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
            r.Block(b => ParseEntity(b, e));
            p.entities.Add(e);
        }
    }

    static void ParseEntity(SaveReader r, Entity e)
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
            e.parts.Add((key, r.ReadBlockBytes()));
        }
    }

    static int Count(SaveReader r)
    {
        int n = r.ReadInt();
        if (n < 0 || n > 1 << 16)
            throw new InvalidDataException($"Bad count {n}.");
        return n;
    }

    // ---- Files --------------------------------------------------------------------------

    /// <summary>Write <paramref name="save"/> to a temporary file, then replace <paramref name="path"/> with it.</summary>
    public static void WriteFile(string path, byte[] save)
    {
        string temporary = path + ".tmp";
        File.WriteAllBytes(temporary, save);
        if (File.Exists(path))
            File.Replace(temporary, path, null);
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
