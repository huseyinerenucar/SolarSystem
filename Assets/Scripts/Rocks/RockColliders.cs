using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Synchronous, camera-independent collision around player and rival vehicles.
/// Instances are transient. A rock shared by vehicles needs one collider per physics scene.
/// A rock that would first appear inside a tracked body waits until that body has left it.
/// </summary>
[RequireComponent(typeof(RockField))]
[DisallowMultipleComponent]
[DefaultExecutionOrder(-70)]
public class RockColliders : MonoBehaviour, SimulationLoop.IStepGate
{
    [Tooltip("Vehicle neighbourhood in metres, plus each rock's radius.")]
    [Min(0f)] public float radius = 30f;
    [Tooltip("Smallest rock with collision, metres.")]
    [Min(0f)] public float minDiameter = 0.3f;
    [Tooltip("A rock that would first appear within this distance of a body's collider bounds waits until the body has moved away, metres.")]
    [Min(0f)] public float standMargin = 0.3f;

    // Keep two extra metres so a small step doesn't need another spatial query.
    const float Slack = 2f;
    // Fleets and the director's vehicles are looked up again this often, in physics steps.
    const int RefreshSteps = 25;
    // Only bodies whose pivot is this close to a rock (plus its diameter) can stand in it, metres.
    const float NearBody = 12f;
    // A blocking body that moves this far has its rocks checked again, metres.
    const float BlockerMove = 0.05f;

    static readonly HashSet<Collider> rockColliders = new();
    static readonly List<Collider> colliderBuffer = new();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay() => rockColliders.Clear();

    /// <summary>True for a collider this component made for a rock (terrain tiles are MeshColliders too).</summary>
    public static bool IsRock(Collider collider) => collider && rockColliders.Contains(collider);

    // Keys hold the scene's raw handle: Scene is not IEquatable and would box on every lookup.
    readonly List<(Scene scene, ulong handle, Vector3 centre, Rigidbody rb)> vehicles = new();
    readonly List<(ulong handle, Vector3 centre)> checkedAt = new();
    readonly List<(bool known, bool any, Bounds bounds)> vehicleBounds = new();
    readonly List<(int sizeClass, long cell, int index, RockInstance rock)> hits = new();
    readonly Dictionary<(ulong, int, long, int), (SurfaceAnchor anchor, int variant)> active = new();
    readonly HashSet<(ulong, int, long, int)> needed = new();
    readonly List<(ulong, int, long, int)> stale = new();
    // Rocks (without scene) that had a collider before this query: a vehicle resting on one
    // keeps it when it changes scene. Rocks held back last time are not excused that way.
    readonly HashSet<(int, long, int)> had = new();
    HashSet<(int, long, int)> blocked = new(), blockedBefore = new();
    readonly List<(Rigidbody rb, Vector3 position, Quaternion rotation)> blockers = new();
    readonly HashSet<Rigidbody> seen = new();
    readonly List<Rigidbody> managed = new();
    Stack<SurfaceAnchor>[] pool;
    Bounds[] localBounds;
    int refreshIn;
    RockCollisionCells cells;
    int clearingVersion;
    RockField field;
    CelestialBody body;
    RivalFleet[] rivals;
    SimulationLoop loop;
    float checkedRadius, checkedDiameter;

    void OnEnable()
    {
        field = GetComponent<RockField>();
        rivals = null;
        Refresh();
        GameSave.Loaded += OnLoaded;
        SimulationLoop.AddGate(this);
        Subscribe();
    }

    void Start() => Subscribe();

    void Subscribe()
    {
        if (loop != null || SimulationLoop.Instance == null)
            return;
        loop = SimulationLoop.Instance;
        // Frame switches (including vehicle moves into islands) have happened and
        // every wheel's BeforePhysicsStep is still ahead, regardless of subscription order.
        loop.OrbitStepped += OnStep;
    }

    void OnDisable()
    {
        if (loop != null)
            loop.OrbitStepped -= OnStep;
        loop = null;
        SimulationLoop.RemoveGate(this);
        GameSave.Loaded -= OnLoaded;
        Clear();
        if (pool != null)
            foreach (var stack in pool)
                foreach (var anchor in stack)
                    if (anchor)
                        Discard(anchor.gameObject);
        rockColliders.RemoveWhere(Dead);
        managed.Clear();
        cells = null;
        pool = null;
    }

    static readonly System.Predicate<Collider> Dead = c => !c;

    static void Discard(GameObject root)
    {
        if (root.TryGetComponent(out Collider collider))
            rockColliders.Remove(collider);
        Destroy(root);
    }

    // Keys are deterministic, so the colliders stay: removing them would wake a vehicle asleep
    // on a rock. Forget where the vehicles were checked, and the next step's query keeps what
    // is still needed and releases the rest. A load may have closed islands: their colliders
    // were destroyed with them or moved into another scene.
    void OnLoaded(SimulationLoop _)
    {
        checkedAt.Clear();
        Refresh();
        stale.Clear();
        foreach (var pair in active)
            if (!pair.Value.anchor || pair.Value.anchor.gameObject.scene.handle.GetRawData() != pair.Key.Item1)
                stale.Add(pair.Key);
        foreach (var key in stale)
        {
            var entry = active[key];
            active.Remove(key);
            if (!entry.anchor)
                continue;
            var moved = (entry.anchor.gameObject.scene.handle.GetRawData(), key.Item2, key.Item3, key.Item4);
            if (active.ContainsKey(moved))
                Release(entry.anchor, entry.variant);
            else
            {
                entry.anchor.Place(); // It still has its pose in the closed island's frame.
                active.Add(moved, entry);
            }
        }
        if (stale.Count > 0)
            Physics.SyncTransforms();
        rockColliders.RemoveWhere(Dead);
    }

    void Clear()
    {
        foreach (var entry in active.Values)
            Release(entry.anchor, entry.variant);
        active.Clear();
        checkedAt.Clear();
        blockers.Clear();
        blocked.Clear();
        blockedBefore.Clear();
    }

    // A fleet enabled after this component, and vehicles only the director knows.
    void Refresh()
    {
        refreshIn = RefreshSteps;
        bool anyFleet = false;
        if (rivals != null)
            foreach (var fleet in rivals)
                anyFleet |= fleet;
        if (!anyFleet)
            rivals = FindObjectsByType<RivalFleet>();
        managed.Clear();
        IslandDirector director = IslandDirector.Instance;
        if (director)
            managed.AddRange(director.Vehicles);
    }

    bool HasVehicles()
    {
        if (DriveStation.All.Count > 0 || managed.Count > 0)
            return true;
        foreach (var fleet in rivals)
            if (fleet && fleet.Fleet.Count > 0)
                return true;
        return false;
    }

    // The only asynchronous prerequisite is the initial Moon height field.
    public bool ReadyForStep()
    {
        Subscribe();
        if (cells != null || !HasVehicles() || !field.library || !field.settings ||
            field.library.variants == null || field.library.variants.Length == 0)
            return true;
        MoonSurface surface = MoonSurface.Of("Moon");
        if (!surface)
            return true;
        if (!surface.Body || !field.EnsureInitialized())
            return false;

        body = surface.Body;
        cells = new RockCollisionCells(field.Distribution, field.SurfaceQuery, field.library.GetVariantInfo(), body);
        clearingVersion = RockClearing.Version;
        pool = new Stack<SurfaceAnchor>[field.library.variants.Length];
        localBounds = new Bounds[pool.Length];
        for (int v = 0; v < pool.Length; v++)
        {
            pool[v] = new Stack<SurfaceAnchor>();
            Mesh[] lods = field.library.variants[v].lods;
            Mesh mesh = lods[Mathf.Min(2, lods.Length - 1)];
            localBounds[v] = mesh && mesh.isReadable ? mesh.bounds : lods[0].bounds;
        }
        return true;
    }

    void OnStep(double dt, bool full)
    {
        if (!full)
            return;
        if (--refreshIn <= 0)
            Refresh();
        if (!ReadyForStep() || cells == null || !body)
            return;
        if (clearingVersion != RockClearing.Version)
        {
            // A rock's key is its ordinal in its cell, which a new clearing changes.
            clearingVersion = RockClearing.Version;
            Clear();
        }

        vehicles.Clear();
        seen.Clear();
        var stations = DriveStation.All;
        for (int i = 0; i < stations.Count; i++)
            Track(stations[i].Vehicle.Body);
        foreach (var fleet in rivals)
            if (fleet)
                for (int i = 0; i < fleet.Fleet.Count; i++)
                    if (fleet.Fleet[i])
                        Track(fleet.Fleet[i].Body);
        // A kinematic body (a craft on rails) is not pushed by rocks.
        foreach (var rb in managed)
            if (rb && !rb.isKinematic)
                Track(rb);

        if (Covered() && !BlockerMoved())
            return;
        checkedAt.Clear();
        foreach (var vehicle in vehicles)
            checkedAt.Add((vehicle.handle, vehicle.centre));
        checkedRadius = radius;
        checkedDiameter = minDiameter;

        had.Clear();
        foreach (var key in active.Keys)
            had.Add((key.Item2, key.Item3, key.Item4));
        (blocked, blockedBefore) = (blockedBefore, blocked);
        blocked.Clear();
        blockers.Clear();
        vehicleBounds.Clear();
        for (int i = 0; i < vehicles.Count; i++)
            vehicleBounds.Add(default);

        needed.Clear();
        bool changed = false;
        foreach (var vehicle in vehicles)
        {
            hits.Clear();
            cells.Append(vehicle.centre, radius + Slack, minDiameter, hits);
            foreach (var hit in hits)
            {
                var key = (vehicle.handle, hit.sizeClass, hit.cell, hit.index);
                if (!needed.Add(key) || active.ContainsKey(key))
                    continue;
                var id = (hit.sizeClass, hit.cell, hit.index);
                SurfaceAnchor anchor = Place(vehicle.scene, hit.rock);
                if ((!had.Contains(id) || blockedBefore.Contains(id)) && Blocked(anchor, hit.rock, vehicle.handle))
                {
                    // A body already stands here: PhysX would throw it out of the rock.
                    blocked.Add(id);
                    Release(anchor, hit.rock.variant);
                    continue;
                }
                anchor.gameObject.SetActive(true); // SurfaceAnchor places it in the target scene's frame.
                active.Add(key, (anchor, hit.rock.variant));
                changed = true;
            }
        }
        cells.Trim();

        stale.Clear();
        foreach (var key in active.Keys)
            if (!needed.Contains(key))
                stale.Add(key);
        foreach (var key in stale)
        {
            var entry = active[key];
            Release(entry.anchor, entry.variant);
            active.Remove(key);
        }
        if (changed || stale.Count > 0)
            Physics.SyncTransforms();
    }

    // Does a tracked body in this scene stand where the rock would appear?
    bool Blocked(SurfaceAnchor anchor, in RockInstance rock, ulong handle)
    {
        Vector3 at = rock.position * field.Distribution.BodyRadius;
        float reach = NearBody + rock.diameter;
        bool have = false;
        Bounds rockBounds = default;
        for (int i = 0; i < vehicles.Count; i++)
        {
            if (vehicles[i].handle != handle || (vehicles[i].centre - at).sqrMagnitude > reach * reach)
                continue;
            if (!have)
            {
                rockBounds = SceneBounds(anchor.transform, localBounds[rock.variant]);
                have = true;
            }
            var entry = vehicleBounds[i];
            Rigidbody rb = vehicles[i].rb;
            if (!entry.known)
            {
                entry = (true, false, default);
                // Collider.bounds is PhysX's: stale for a body moved by its transform since the
                // last step (a drop, a load, a transfer between scenes).
                Physics.SyncTransforms();
                rb.GetComponentsInChildren(colliderBuffer);
                foreach (Collider c in colliderBuffer)
                {
                    if (!c.enabled || c.isTrigger || c.attachedRigidbody != rb)
                        continue;
                    if (entry.any)
                        entry.bounds.Encapsulate(c.bounds);
                    else
                        entry.bounds = c.bounds;
                    entry.any = true;
                }
                colliderBuffer.Clear();
                entry.bounds.Expand(2f * standMargin);
                vehicleBounds[i] = entry;
            }
            if (entry.any && entry.bounds.Intersects(rockBounds))
            {
                blockers.Add((rb, rb.position, rb.rotation));
                return true;
            }
        }
        return false;
    }

    static Bounds SceneBounds(Transform t, Bounds local)
    {
        Matrix4x4 m = t.localToWorldMatrix;
        Vector3 e = local.extents;
        Vector3 size = default;
        for (int axis = 0; axis < 3; axis++)
            size[axis] = 2f * (Mathf.Abs(m[axis, 0]) * e.x + Mathf.Abs(m[axis, 1]) * e.y + Mathf.Abs(m[axis, 2]) * e.z);
        return new Bounds(m.MultiplyPoint3x4(local.center), size);
    }

    // The cheap re-check for rocks held back: only when the body standing in one has moved.
    bool BlockerMoved()
    {
        foreach (var blocker in blockers)
            if (!blocker.rb || (blocker.rb.position - blocker.position).sqrMagnitude > BlockerMove * BlockerMove ||
                Mathf.Abs(Quaternion.Dot(blocker.rb.rotation, blocker.rotation)) < 0.99999f)
                return true;
        return false;
    }

    void Track(Rigidbody vehicle)
    {
        if (!vehicle || !vehicle.gameObject.activeInHierarchy || !seen.Add(vehicle))
            return;
        Scene scene = vehicle.gameObject.scene;
        Vector3 centre = BodyAxes.FromScene(body, scene, vehicle.position).ToVector3();
        // Reject bodies in space or near the centre before projecting onto the cube.
        float r = field.Distribution.BodyRadius;
        if (Mathf.Abs(centre.magnitude - r) <= 0.5f * r + radius)
            vehicles.Add((scene, scene.handle.GetRawData(), centre, vehicle));
    }

    bool Covered()
    {
        if (radius != checkedRadius || minDiameter != checkedDiameter || checkedAt.Count != vehicles.Count)
            return false;
        for (int i = 0; i < vehicles.Count; i++)
            if (vehicles[i].handle != checkedAt[i].handle ||
                (vehicles[i].centre - checkedAt[i].centre).sqrMagnitude > Slack * Slack)
                return false;
        return true;
    }

    // Poses a pooled collider in the scene's frame; it stays inactive until the caller enables it.
    SurfaceAnchor Place(Scene scene, RockInstance rock)
    {
        var stack = pool[rock.variant];
        SurfaceAnchor anchor = stack.Count > 0 ? stack.Pop() : Create(rock.variant);
        GameObject root = anchor.gameObject;
        if (root.scene != scene)
            SceneManager.MoveGameObjectToScene(root, scene);
        float r = field.Distribution.BodyRadius;
        anchor.body = body;
        anchor.bodyPosition = new Vector3D(rock.position) * r;
        anchor.bodyRotation = rock.rotation;
        root.transform.localScale = Vector3.one * (rock.scale * r);
        anchor.Place();
        return anchor;
    }

    void Release(SurfaceAnchor anchor, int variant)
    {
        if (!anchor)
        {
            rockColliders.RemoveWhere(Dead);
            return; // Its island has already unloaded.
        }
        GameObject root = anchor.gameObject;
        root.SetActive(false);
        if (!root.scene.isLoaded)
        {
            if (root.TryGetComponent(out Collider collider))
                rockColliders.Remove(collider);
            return;
        }
        if (!gameObject.scene.isLoaded)
        {
            Discard(root);
            return;
        }
        if (root.scene != gameObject.scene)
            SceneManager.MoveGameObjectToScene(root, gameObject.scene);
        pool[variant].Push(anchor);
    }

    SurfaceAnchor Create(int variant)
    {
        var root = new GameObject("Moon rock");
        root.SetActive(false);
        root.AddComponent<GroundSurface>().soil = Soil.Hard(0.8f, 0.6f);
        Mesh[] lods = field.library.variants[variant].lods;
        Mesh mesh = lods[Mathf.Min(2, lods.Length - 1)];
        if (mesh && mesh.isReadable)
        {
            var collider = root.AddComponent<MeshCollider>();
            collider.convex = true;
            collider.sharedMesh = mesh;
            rockColliders.Add(collider);
        }
        else
        {
            Bounds bounds = lods[0].bounds;
            var box = root.AddComponent<BoxCollider>();
            box.center = bounds.center;
            box.size = bounds.size;
            rockColliders.Add(box);
        }
        return root.AddComponent<SurfaceAnchor>();
    }
}
