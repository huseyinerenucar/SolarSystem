using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Synchronous, camera-independent collision around player and rival vehicles.
/// Instances are transient. A rock shared by vehicles needs one collider per physics scene.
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

    // Keep two extra metres so a small step doesn't need another spatial query.
    const float Slack = 2f;
    readonly List<(Scene scene, Vector3 centre)> vehicles = new();
    readonly List<(Scene scene, Vector3 centre)> checkedAt = new();
    readonly List<(int sizeClass, long cell, int index, RockInstance rock)> hits = new();
    readonly Dictionary<(Scene, int, long, int), (SurfaceAnchor anchor, int variant)> active = new();
    readonly HashSet<(Scene, int, long, int)> needed = new();
    readonly List<(Scene, int, long, int)> stale = new();
    Stack<SurfaceAnchor>[] pool;
    RockCollisionCells cells;
    RockField field;
    CelestialBody body;
    RivalFleet[] rivals;
    SimulationLoop loop;
    float checkedRadius, checkedDiameter;

    void OnEnable()
    {
        field = GetComponent<RockField>();
        rivals = FindObjectsByType<RivalFleet>();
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
                        Destroy(anchor.gameObject);
        cells = null;
        pool = null;
    }

    void OnLoaded(SimulationLoop _) => Clear();

    void Clear()
    {
        foreach (var entry in active.Values)
            Release(entry.anchor, entry.variant);
        active.Clear();
        checkedAt.Clear();
    }

    bool HasVehicles()
    {
        if (DriveStation.All.Count > 0)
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
        cells = new RockCollisionCells(field.Distribution, field.SurfaceQuery, field.library.GetVariantInfo());
        pool = new Stack<SurfaceAnchor>[field.library.variants.Length];
        for (int v = 0; v < pool.Length; v++)
            pool[v] = new Stack<SurfaceAnchor>();
        return true;
    }

    void OnStep(double dt, bool full)
    {
        if (!full || !ReadyForStep() || cells == null || !body)
            return;

        vehicles.Clear();
        var stations = DriveStation.All;
        for (int i = 0; i < stations.Count; i++)
            Track(stations[i].Vehicle.Body);
        foreach (var fleet in rivals)
            if (fleet)
                for (int i = 0; i < fleet.Fleet.Count; i++)
                    if (fleet.Fleet[i])
                        Track(fleet.Fleet[i].Body);

        if (Covered())
            return;
        checkedAt.Clear();
        checkedAt.AddRange(vehicles);
        checkedRadius = radius;
        checkedDiameter = minDiameter;

        needed.Clear();
        bool changed = false;
        foreach (var vehicle in vehicles)
        {
            hits.Clear();
            cells.Append(vehicle.centre, radius + Slack, minDiameter, hits);
            foreach (var hit in hits)
            {
                var key = (vehicle.scene, hit.sizeClass, hit.cell, hit.index);
                if (needed.Add(key) && !active.ContainsKey(key))
                {
                    active.Add(key, (Place(vehicle.scene, hit.rock), hit.rock.variant));
                    changed = true;
                }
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

    void Track(Rigidbody vehicle)
    {
        if (!vehicle || !vehicle.gameObject.activeInHierarchy)
            return;
        Scene scene = vehicle.gameObject.scene;
        Vector3 centre = BodyAxes.FromScene(body, scene, vehicle.position).ToVector3();
        // Reject bodies in space or near the centre before projecting onto the cube.
        float r = field.Distribution.BodyRadius;
        if (Mathf.Abs(centre.magnitude - r) <= 0.5f * r + radius)
            vehicles.Add((scene, centre));
    }

    bool Covered()
    {
        if (radius != checkedRadius || minDiameter != checkedDiameter || checkedAt.Count != vehicles.Count)
            return false;
        for (int i = 0; i < vehicles.Count; i++)
            if (vehicles[i].scene != checkedAt[i].scene ||
                (vehicles[i].centre - checkedAt[i].centre).sqrMagnitude > Slack * Slack)
                return false;
        return true;
    }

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
        root.SetActive(true); // SurfaceAnchor places it in the target scene's frame.
        return anchor;
    }

    void Release(SurfaceAnchor anchor, int variant)
    {
        if (!anchor)
            return; // Its island has already unloaded.
        GameObject root = anchor.gameObject;
        root.SetActive(false);
        if (!root.scene.isLoaded)
            return;
        if (!gameObject.scene.isLoaded)
        {
            Destroy(root);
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
        }
        else
        {
            Bounds bounds = lods[0].bounds;
            var box = root.AddComponent<BoxCollider>();
            box.center = bounds.center;
            box.size = bounds.size;
        }
        return root.AddComponent<SurfaceAnchor>();
    }
}
