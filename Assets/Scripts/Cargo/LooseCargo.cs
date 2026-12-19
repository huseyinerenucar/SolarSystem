using UnityEngine;

/// <summary>
/// Cargo that broke loose from a vehicle (stage 4.3): a saved entity of kind <see cref="Kind"/>
/// with the cargo's id, a rigidbody of its own that falls, slides and takes knocks. It starts in
/// its carrier's scene and the <see cref="IslandDirector"/> manages it like a vehicle, so it has
/// ground under it. Once it has lain still for <see cref="SettleSteps"/> steps without touching
/// another body it becomes <see cref="StandingCargo"/> again, where a vehicle can pick it up.
///
/// It does not collide with the vehicle it came from until it is clear of it: it drops through
/// the chassis to the ground. Colliding, a crate tumbles into the frame and wedges there, never
/// at rest, and nothing could take it up again.
/// </summary>
[RequireComponent(typeof(Cargo), typeof(Rigidbody), typeof(GravityBody))]
public class LooseCargo : MonoBehaviour, ISaveable
{
    public const string Kind = "loose-cargo";
    /// <summary>Steps at rest before it counts as standing on the ground.</summary>
    public const int SettleSteps = 50;
    /// <summary>Largest speed over the ground, m/s, and spin, rad/s, that count as rest.</summary>
    public const float RestSpeed = 0.05f;

    MoonSurface surface;
    Rigidbody rb;
    GravityBody gravity;
    Cargo cargo;
    SimulationLoop loop;
    Vector3 before;
    bool sampled, touching, managed;
    int stillSteps;
    // The vehicle it came from, until it is clear of it: by id for a save.
    string carrierId;
    Rigidbody carrier;
    VehicleDesign carrierDesign;
    static readonly Collider[] overlaps = new Collider[32];

    public Rigidbody Body => rb != null ? rb : rb = GetComponent<Rigidbody>();

    /// <summary>Steps it has lain still; it stands at <see cref="SettleSteps"/>.</summary>
    public int StillSteps => stillSteps;

    /// <summary>An empty entity for a load to fill in.</summary>
    public static GameObject BuildForLoad(MoonSurface surface)
    {
        var root = new GameObject("Loose cargo");
        root.AddComponent<SaveId>().kind = Kind;
        var body = root.AddComponent<Rigidbody>();
        body.useGravity = false;
        body.automaticCenterOfMass = false;
        body.automaticInertiaTensor = false;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        root.AddComponent<GravityBody>();
        root.AddComponent<Cargo>();
        root.AddComponent<LooseCargo>().surface = surface;
        return root;
    }

    /// <summary>
    /// Let cargo go at a pose and velocity in <paramref name="scene"/>'s axes. Runs right after a
    /// physics step, when the carrier found that it could not hold it.
    /// </summary>
    public static LooseCargo Release(MoonSurface surface, UnityEngine.SceneManagement.Scene scene, in Cargo.Item item,
        Vector3 position, Quaternion rotation, Vector3 velocity, Vector3 angularVelocity, Rigidbody from = null)
    {
        GameObject root = BuildForLoad(surface);
        if (root.scene != scene)
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);
        root.transform.SetPositionAndRotation(position, rotation);
        Physics.SyncTransforms();
        var loose = root.GetComponent<LooseCargo>();
        Rigidbody body = loose.Body;
        body.mass = item.mass;
        body.centerOfMass = item.centreOfMass;
        // A uniform box, as PartMass weighs it aboard.
        Vector3 s = item.size;
        body.inertiaTensor = item.mass / 12f * new Vector3(s.y * s.y + s.z * s.z, s.x * s.x + s.z * s.z, s.x * s.x + s.y * s.y);
        body.inertiaTensorRotation = Quaternion.identity;
        body.position = position;
        body.rotation = rotation;
        body.linearVelocity = velocity;
        body.angularVelocity = angularVelocity;
        loose.Fill(item);
        if (from != null && from.TryGetComponent(out SaveId carrierEntity))
        {
            loose.carrierId = carrierEntity.id;
            loose.FindCarrier();
        }
        var entity = root.GetComponent<SaveId>();
        entity.id = item.id;
        entity.Register();
        loose.Manage();
        return loose;
    }

    /// <summary>The cargo's box, its friction against whatever it lies on, and what draws it.</summary>
    void Fill(in Cargo.Item item)
    {
        cargo = GetComponent<Cargo>();
        cargo.Build(item);
        GetComponent<BoxCollider>().sharedMaterial = new PhysicsMaterial("Cargo")
        {
            staticFriction = item.friction,
            dynamicFriction = item.friction,
            bounciness = 0f,
            frictionCombine = PhysicsMaterialCombine.Minimum,
            bounceCombine = PhysicsMaterialCombine.Minimum,
        };
        if (TryGetComponent(out InterpolatedBody drawn))
            drawn.Rebuild();
        else
            drawn = gameObject.AddComponent<InterpolatedBody>();
        drawn.Snap();
    }

    /// <summary>Hand the body to the director where it is, so its scene's terrain follows it.</summary>
    public void Manage()
    {
        if (managed || surface == null || surface.Director == null)
            return;
        float radius = 0.5f * GetComponent<Cargo>().Data.size.magnitude + 1f;
        surface.Director.Register(Body, radius, place: false);
        managed = true;
    }

    /// <summary>Give the body back before the cargo leaves the game or goes aboard.</summary>
    public void Leave()
    {
        if (managed && surface != null && surface.Director != null)
            surface.Director.Unregister(Body);
        managed = false;
    }

    /// <summary>Every loose cargo a load rebuilt: manage it where the save put it.</summary>
    public static void AdoptAll()
    {
        foreach (LooseCargo loose in FindObjectsByType<LooseCargo>(FindObjectsSortMode.None))
        {
            loose.Manage();
            loose.FindCarrier();
        }
    }

    /// <summary>True until the cargo is clear of the vehicle it came from.</summary>
    public bool OnCarrier => carrier != null;

    void FindCarrier()
    {
        SaveId entity = SaveId.Find(carrierId);
        carrier = entity != null ? entity.GetComponent<Rigidbody>() : null;
        if (carrier == null)
        {
            carrierId = null;
            return;
        }
        IgnoreCarrier(true);
    }

    /// <summary>Pass through the carrier's colliders, or stop doing so. Its parts are new objects after a refit.</summary>
    void IgnoreCarrier(bool ignore)
    {
        var box = GetComponent<BoxCollider>();
        foreach (Collider c in carrier.GetComponentsInChildren<Collider>())
            if (c != box)
                Physics.IgnoreCollision(box, c, ignore);
        carrierDesign = carrier.TryGetComponent(out VehicleAssembly assembly) ? assembly.Design : null;
    }

    /// <summary>Whether the box, a hand's width larger, still reaches into one of the carrier's colliders.</summary>
    bool Overlaps()
    {
        int count = PhysicsIsland.PhysicsOf(gameObject.scene).OverlapBox(rb.position, 0.5f * cargo.Data.size + 0.1f * Vector3.one, overlaps,
            rb.rotation, Physics.AllLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
            if (overlaps[i].attachedRigidbody == carrier)
                return true;
        return false;
    }

    void CheckCarrier()
    {
        if (carrier == null)
        {
            carrierId = null;
            return;
        }
        if (carrier.gameObject.scene != gameObject.scene || !Overlaps())
        {
            if (carrier.gameObject.scene == gameObject.scene)
                IgnoreCarrier(false);
            carrier = null;
            carrierId = null;
        }
        else if (carrier.TryGetComponent(out VehicleAssembly assembly) && assembly.Design != carrierDesign)
            IgnoreCarrier(true);
    }

    /// <summary>Position in the body's axes, and speed over the body's ground.</summary>
    public Vector3D BodyPosition(out double groundSpeed)
    {
        Vector3 at = Body.worldCenterOfMass;
        ReferenceFrame scene = PhysicsIsland.FrameOf(gameObject.scene);
        Vector3D world = scene.SceneToWorld(new Vector3D(at));
        Vector3D worldVelocity = scene.SceneToWorldVelocity(new Vector3D(at), new Vector3D(Body.linearVelocity));
        ReferenceFrame fixedFrame = ReferenceFrame.BodyFixed(surface.Body, Vector3D.zero);
        groundSpeed = fixedFrame.WorldToSceneVelocity(world, worldVelocity).magnitude;
        return fixedFrame.WorldToScene(world);
    }

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        gravity = GetComponent<GravityBody>();
        cargo = GetComponent<Cargo>();
    }

    void OnEnable() => Subscribe();

    void Start() => Subscribe();

    void OnDisable()
    {
        if (loop != null)
        {
            loop.BeforePhysicsStep -= Before;
            loop.AfterPhysicsStep -= After;
        }
        loop = null;
        Leave();
    }

    void Subscribe()
    {
        if (loop != null || SimulationLoop.Instance == null)
            return;
        loop = SimulationLoop.Instance;
        loop.BeforePhysicsStep += Before;
        loop.AfterPhysicsStep += After;
    }

    void Before(float dt)
    {
        if (carrierId != null)
            CheckCarrier();
        sampled = !rb.isKinematic && !rb.IsSleeping();
        before = rb.linearVelocity;
        touching = false;
    }

    void After(float dt)
    {
        if (!sampled || rb.isKinematic)
            return;
        // What an accelerometer in the crate reads: zero in free fall, the knock when it lands.
        float s = ((rb.linearVelocity - before) / dt - gravity.Acceleration).magnitude;
        Cargo.Item item = cargo.Data;
        bool whole = item.damage < 1f;
        cargo.SetDamage(CargoDamage.Add(item.damage, s, item.fragility, item.breakDeltaV, dt));
        if (whole && cargo.Data.damage >= 1f)
            loop.Clock.Schedule($"{item.displayName} destroyed", loop.Clock.Time + loop.Clock.Step);

        BodyPosition(out double speed);
        bool still = !touching && speed < RestSpeed && rb.angularVelocity.sqrMagnitude < RestSpeed * RestSpeed;
        stillSteps = still ? stillSteps + 1 : 0;
        // Under the vehicle it came from it waits, asleep, until the vehicle has gone.
        if (stillSteps >= SettleSteps && carrier != null)
            rb.Sleep();
    }

    // Lying on a vehicle it is not on the ground, however still.
    void OnCollisionStay(Collision collision)
    {
        if (collision.rigidbody != null)
            touching = true;
    }

    // Entities are made and destroyed between steps.
    void LateUpdate()
    {
        if (stillSteps < SettleSteps || carrier != null || surface == null || (loop != null && loop.Stepping))
            return;
        Cargo.Item item = cargo.Data;
        UnityEngine.SceneManagement.Scene scene = gameObject.scene;
        CelestialBody body = surface.Body;
        Vector3D centre = BodyAxes.FromScene(body, scene, transform.position);
        Quaternion rotation = Quaternion.Inverse(BodyAxes.ToSceneRotation(body, scene)) * transform.rotation;
        cargo.Remove();
        StandingCargo.Place(body, item, centre, rotation);
    }

    /// <summary>Version 2: the cargo's overhang and look (<see cref="Cargo.Write"/> layout 3; version 1 wrote layout 2).</summary>
    public int StateVersion => 2;

    public void WriteState(SaveWriter w)
    {
        Cargo.Write(w, cargo.Data);
        w.Write(stillSteps);
        w.Write(carrierId);
    }

    public void ReadState(SaveReader r)
    {
        Fill(Cargo.Read(r, r.StateVersion + 1));
        stillSteps = r.ReadInt();
        carrierId = r.ReadString();
    }
}
