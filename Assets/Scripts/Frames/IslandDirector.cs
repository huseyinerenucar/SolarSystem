using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Moves vehicles between the main scene and <see cref="PhysicsIsland"/>s (stage 1.6): a
/// vehicle that goes farther than <see cref="splitDistance"/> from the focus (the camera's
/// vehicle) leaves the main scene for an island; one that comes back within
/// <see cref="joinDistance"/> rejoins it. The gap between the two keeps a vehicle on the
/// boundary from switching every check.
///
/// Vehicles within <see cref="groupDistance"/> of each other share an island, so they collide;
/// an island member that drives off farther than twice that is moved again (split), and two
/// islands whose references come within <see cref="groupDistance"/> are merged into the older
/// one. An island left empty is closed with its streamer.
///
/// A move keeps the vehicle's world pose and velocity (through the two frames), sleep state
/// included, and hands it from the old scene's terrain streamer to the new one's: the step
/// gate then holds steps until its ground is baked there. Checks run every
/// <see cref="checkInterval"/> steps from <see cref="SimulationLoop.AfterPhysicsStep"/>, so
/// they are deterministic. Membership is saved by <see cref="GameSave"/>.
/// </summary>
[DefaultExecutionOrder(-80)]
public class IslandDirector : MonoBehaviour
{
    public CelestialBody body;
    [Tooltip("The point vehicles are measured from; the floating origin's reference if empty.")]
    public Transform focus;
    [Tooltip("Streams ground in the main scene; islands get copies of its settings.")]
    public TerrainChunkStreamer mainStreamer;
    public float splitDistance = 2500f;
    public float joinDistance = 1500f;
    public float groupDistance = 500f;
    public int checkInterval = 25;
    [Tooltip("While the main scene does not turn with the body (orbit or inertial frame), vehicles lower than this above the ground run in islands, metres.")]
    public float surfaceHold = 1000f;

    sealed class Member
    {
        public Rigidbody rb;
        public float radius;
    }

    readonly List<Member> members = new();
    readonly Dictionary<PhysicsIsland, TerrainChunkStreamer> streamers = new();
    MoonHeightField sharedField;
    int stepCount, created;
    bool subscribed;
    FloatingOriginController origin;

    public static IslandDirector Instance { get; private set; }

    /// <summary>Moves made since start: to an island, back to the main scene, and merges.</summary>
    public int Splits { get; private set; }
    public int Joins { get; private set; }
    public int Merges { get; private set; }

    /// <summary>Height source for island streamers when the main scene has none.</summary>
    public MoonHeightField HeightField
    {
        get => sharedField ?? (mainStreamer != null ? mainStreamer.HeightField : null);
        set => sharedField = value;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay() => Instance = null;

    void OnEnable()
    {
        Instance = this;
        Subscribe();
    }

    void Start() => Subscribe();

    void OnDisable()
    {
        if (Instance == this)
            Instance = null;
        if (subscribed && SimulationLoop.Instance != null)
            SimulationLoop.Instance.AfterPhysicsStep -= OnStep;
        if (origin != null)
            origin.Switching -= OnSwitching;
        origin = null;
        subscribed = false;
    }

    void Subscribe()
    {
        if (subscribed || SimulationLoop.Instance == null)
            return;
        SimulationLoop.Instance.AfterPhysicsStep += OnStep;
        origin = SimulationLoop.Instance.FloatingOrigin;
        if (origin != null)
            origin.Switching += OnSwitching;
        subscribed = true;
    }

    /// <summary>
    /// Does the main scene turn with the body? Only then does it hold vehicles on the ground:
    /// its streamed tiles are static colliders in the body's frame, and the ground under a
    /// vehicle must not move in PhysX. Islands always turn with the body.
    /// </summary>
    public bool MainTurnsWithBody
    {
        get
        {
            ReferenceFrame frame = PhysicsIsland.FrameOf(gameObject.scene);
            return frame.IsBodyFixed && frame.body == body;
        }
    }

    /// <summary>
    /// The main scene is about to stop turning with the body (the camera climbs into the orbit
    /// frame or leaves): vehicles on or near the ground go to islands first, carried through
    /// the frame they were simulated in.
    /// </summary>
    void OnSwitching(ReferenceFrame current, ReferenceFrame next)
    {
        bool turns = current.IsBodyFixed && current.body == body;
        bool willTurn = next.IsBodyFixed && next.body == body;
        if (!turns || willTurn)
            return;
        members.RemoveAll(m => m.rb == null);
        foreach (Member m in members)
        {
            if (m.rb.isKinematic || PhysicsIsland.IsIsland(m.rb.gameObject.scene))
                continue;
            Vector3D at = BodyPosition(m.rb);
            if (Low(at))
                Move(m, IslandFor(m, at));
        }
    }

    /// <summary>Within <see cref="surfaceHold"/> of the ground (body axes)?</summary>
    bool Low(Vector3D at)
    {
        MoonHeightField field = HeightField;
        double length = at.magnitude;
        double offset = field != null ? field.Offset(new Unity.Mathematics.float3((float)(at.x / length), (float)(at.y / length), (float)(at.z / length))) : 0;
        return length - body.radius * (1.0 + offset) < surfaceHold;
    }

    /// <summary>
    /// The scene a vehicle placed at <paramref name="bodyPoint"/> (body axes) should start in:
    /// the main scene if it turns with the body and the point is within
    /// <see cref="joinDistance"/> of the focus, else an island with a vehicle near the point,
    /// else a new island anchored there.
    /// </summary>
    public Scene SceneFor(Vector3D bodyPoint)
    {
        if (MainTurnsWithBody && (bodyPoint - BodyPosition(FocusPosition())).magnitude < joinDistance)
            return gameObject.scene;
        PhysicsIsland near = IslandNear(bodyPoint, default);
        return near != null ? near.Scene : CreateIsland(bodyPoint).Scene;
    }

    /// <summary>
    /// Manage a vehicle: place it now (unless <paramref name="place"/> is false: a vehicle a
    /// load just put in its saved scene stays there until the next check) and move it as it
    /// goes. Radius bounds what touches the ground.
    /// </summary>
    public void Register(Rigidbody vehicle, float radius, bool place = true)
    {
        if (members.Exists(m => m.rb == vehicle))
            return;
        members.Add(new Member { rb = vehicle, radius = radius });
        TerrainChunkStreamer s = StreamerOf(vehicle.gameObject.scene);
        if (s != null)
        {
            s.Untrack(vehicle);
            s.Track(vehicle, radius);
        }
        PhysicsIsland island = PhysicsIsland.Of(vehicle.gameObject.scene);
        if (island != null && island.Reference == null)
            island.Reference = vehicle.transform;
        SetHidden(vehicle, island != null);
        if (place)
            Place(members[^1], BodyPosition(FocusPosition()));
    }

    /// <summary>True if <paramref name="vehicle"/> is managed.</summary>
    public bool Manages(Rigidbody vehicle) => members.Exists(m => m.rb == vehicle);

    public void Unregister(Rigidbody vehicle)
    {
        int i = members.FindIndex(m => m.rb == vehicle);
        if (i < 0)
            return;
        Scene scene = vehicle.gameObject.scene;
        StreamerOf(scene)?.Untrack(vehicle);
        members.RemoveAt(i);
        // An island measured from this vehicle is measured from another member now.
        PhysicsIsland island = PhysicsIsland.Of(scene);
        if (island != null && island.Reference == vehicle.transform)
            island.Reference = FirstMember(scene);
    }

    /// <summary>Change how far a managed vehicle reaches, after its parts changed.</summary>
    public void SetRadius(Rigidbody vehicle, float radius)
    {
        Member m = members.Find(x => x.rb == vehicle);
        if (m == null || m.radius == radius)
            return;
        m.radius = radius;
        TerrainChunkStreamer s = StreamerOf(vehicle.gameObject.scene);
        if (s != null)
        {
            s.Untrack(vehicle);
            s.Track(vehicle, radius);
        }
    }

    /// <summary>The terrain streamer of a scene: the main one, or an island's.</summary>
    public TerrainChunkStreamer StreamerOf(Scene scene)
    {
        PhysicsIsland island = PhysicsIsland.Of(scene);
        if (island == null)
            return mainStreamer;
        return streamers.TryGetValue(island, out TerrainChunkStreamer s) ? s : null;
    }

    void OnStep(float dt)
    {
        if (checkInterval > 1 && ++stepCount % checkInterval != 0)
            return;
        Check();
    }

    /// <summary>Run the membership rules now (also called after a load).</summary>
    public void Check()
    {
        members.RemoveAll(m => m.rb == null);
        Vector3D focusAt = BodyPosition(FocusPosition());
        for (int i = 0; i < members.Count; i++)
            Place(members[i], focusAt);
        MergeIslands();
        CloseEmptyIslands();
    }

    void Place(Member m, Vector3D focusAt)
    {
        // A kinematic vehicle (on orbit rails) has no contacts: it stays where it is.
        if (m.rb.isKinematic)
            return;
        Scene scene = m.rb.gameObject.scene;
        PhysicsIsland island = PhysicsIsland.Of(scene);
        Vector3D at = BodyPosition(m.rb);
        double fromFocus = (at - focusAt).magnitude;

        if (island == null)
        {
            if (fromFocus > splitDistance || (!MainTurnsWithBody && Low(at)))
                Move(m, IslandFor(m, at));
            return;
        }
        if (fromFocus < joinDistance && MainTurnsWithBody)
        {
            Move(m, gameObject.scene);
            Joins++;
            return;
        }
        // Drove away from its island's group: an island of its own (or one it reached).
        Transform reference = island.Reference;
        if (reference != null && reference != m.rb.transform &&
            (at - BodyPosition(reference.position, scene)).magnitude > 2 * groupDistance)
            Move(m, IslandFor(m, at));
    }

    /// <summary>An island with a member near <paramref name="at"/>, or a new one there.</summary>
    Scene IslandFor(Member m, Vector3D at)
    {
        Splits++;
        PhysicsIsland near = IslandNear(at, m.rb.gameObject.scene);
        return near != null ? near.Scene : CreateIsland(at).Scene;
    }

    /// <summary>One of this body's islands, other than <paramref name="except"/>, with its reference within <see cref="groupDistance"/> of <paramref name="at"/>.</summary>
    PhysicsIsland IslandNear(Vector3D at, Scene except)
    {
        foreach (PhysicsIsland island in PhysicsIsland.All)
        {
            if (island.Body != body || island.Scene == except || island.Reference == null)
                continue;
            if ((BodyPosition(island.Reference.position, island.Scene) - at).magnitude <= groupDistance)
                return island;
        }
        return null;
    }

    /// <summary>A new island whose origin is at <paramref name="anchor"/> (body axes), with its streamer.</summary>
    public PhysicsIsland CreateIsland(Vector3D anchor, string name = null)
    {
        name ??= $"Island {++created}";
        PhysicsIsland island = PhysicsIsland.Create(name, body, anchor);
        var go = new GameObject($"{name} Terrain");
        go.SetActive(false);
        var s = go.AddComponent<TerrainChunkStreamer>();
        s.body = body;
        if (mainStreamer != null)
        {
            s.tilesPerFace = mainStreamer.tilesPerFace;
            s.quadsPerTile = mainStreamer.quadsPerTile;
            s.material = mainStreamer.material;
            s.margin = mainStreamer.margin;
            s.leadTime = mainStreamer.leadTime;
            s.leadRealSeconds = mainStreamer.leadRealSeconds;
            s.keepSeconds = mainStreamer.keepSeconds;
            s.maxJobs = mainStreamer.maxJobs;
            s.maxActivationsPerFrame = mainStreamer.maxActivationsPerFrame;
            s.gateSlack = mainStreamer.gateSlack;
        }
        island.Add(go);
        go.SetActive(true);
        s.HeightField = HeightField;
        streamers[island] = s;
        return island;
    }

    void MergeIslands()
    {
        IReadOnlyList<PhysicsIsland> all = PhysicsIsland.All;
        for (int a = 0; a < all.Count; a++)
        {
            PhysicsIsland keep = all[a];
            if (!streamers.ContainsKey(keep) || keep.Reference == null)
                continue;
            Vector3D keepAt = BodyPosition(keep.Reference.position, keep.Scene);
            for (int b = a + 1; b < all.Count; b++)
            {
                PhysicsIsland other = all[b];
                if (!streamers.ContainsKey(other) || other.Reference == null)
                    continue;
                if ((BodyPosition(other.Reference.position, other.Scene) - keepAt).magnitude > groupDistance)
                    continue;
                foreach (Member m in members)
                    if (m.rb.gameObject.scene == other.Scene)
                        Move(m, keep.Scene);
                Merges++;
            }
        }
    }

    void CloseEmptyIslands()
    {
        var empty = new List<PhysicsIsland>();
        foreach (KeyValuePair<PhysicsIsland, TerrainChunkStreamer> pair in streamers)
            if (!members.Exists(m => m.rb.gameObject.scene == pair.Key.Scene))
                empty.Add(pair.Key);
        foreach (PhysicsIsland island in empty)
            CloseIsland(island);
    }

    void CloseIsland(PhysicsIsland island)
    {
        if (streamers.TryGetValue(island, out TerrainChunkStreamer s) && s != null)
            s.gameObject.SetActive(false); // finishes its jobs and frees its tiles
        streamers.Remove(island);
        island.Close();
    }

    /// <summary>
    /// Close every island this director made (tests, the surface going away). Their vehicles
    /// move to this scene, unless it is being unloaded: then they go with their islands.
    /// </summary>
    public void CloseAll()
    {
        bool keepVehicles = gameObject.scene.isLoaded;
        foreach (PhysicsIsland island in new List<PhysicsIsland>(streamers.Keys))
        {
            foreach (Member m in members)
                if (keepVehicles && m.rb != null && m.rb.gameObject.scene == island.Scene)
                    Move(m, gameObject.scene);
            CloseIsland(island);
        }
    }

    /// <summary>
    /// A load: close this director's islands not in <paramref name="keep"/>, first moving
    /// whatever is in them to <paramref name="main"/> (the load then poses it).
    /// </summary>
    public void CloseIslandsExcept(ICollection<PhysicsIsland> keep, Scene main)
    {
        foreach (PhysicsIsland island in new List<PhysicsIsland>(streamers.Keys))
        {
            if (keep.Contains(island))
                continue;
            foreach (GameObject root in island.Scene.GetRootGameObjects())
                if (root != island.gameObject && !streamers.ContainsValue(root.GetComponent<TerrainChunkStreamer>()))
                    SceneManager.MoveGameObjectToScene(root, main);
            CloseIsland(island);
        }
    }

    /// <summary>After a load moved vehicles between scenes: track each in its scene's streamer only.</summary>
    public void AfterLoad()
    {
        members.RemoveAll(m => m.rb == null);
        foreach (Member m in members)
        {
            if (mainStreamer != null)
                mainStreamer.Untrack(m.rb);
            foreach (TerrainChunkStreamer s in streamers.Values)
                if (s != null)
                    s.Untrack(m.rb);
            StreamerOf(m.rb.gameObject.scene)?.Track(m.rb, m.radius);
            SetHidden(m.rb, PhysicsIsland.IsIsland(m.rb.gameObject.scene));
        }
        stepCount = 0;
    }

    /// <summary>Islands this director manages, with their streamers.</summary>
    public IReadOnlyDictionary<PhysicsIsland, TerrainChunkStreamer> Islands => streamers;

    /// <summary>Managed vehicles.</summary>
    public IEnumerable<Rigidbody> Vehicles
    {
        get
        {
            foreach (Member m in members)
                if (m.rb != null)
                    yield return m.rb;
        }
    }

    /// <summary>Move a managed vehicle to <paramref name="to"/> now (save load, tests).</summary>
    public void MoveTo(Rigidbody vehicle, Scene to)
    {
        Member m = members.Find(x => x.rb == vehicle);
        if (m != null)
            Move(m, to);
    }

    void Move(Member m, Scene to)
    {
        Scene from = m.rb.gameObject.scene;
        if (from == to)
            return;
        StreamerOf(from)?.Untrack(m.rb);
        Transfer(m.rb.transform.root.gameObject, to);
        PhysicsIsland fromIsland = PhysicsIsland.Of(from);
        if (fromIsland != null && fromIsland.Reference == m.rb.transform)
            fromIsland.Reference = FirstMember(from);
        PhysicsIsland toIsland = PhysicsIsland.Of(to);
        if (toIsland != null && toIsland.Reference == null)
            toIsland.Reference = m.rb.transform;
        StreamerOf(to)?.Track(m.rb, m.radius);
        SetHidden(m.rb, toIsland != null);
    }

    /// <summary>Islands are not drawn: the main camera renders every loaded scene, each in its own frame.</summary>
    static void SetHidden(Rigidbody vehicle, bool hidden)
    {
        foreach (Renderer r in vehicle.GetComponentsInChildren<Renderer>(true))
            r.forceRenderingOff = hidden;
    }

    Transform FirstMember(Scene scene)
    {
        foreach (Member m in members)
            if (m.rb != null && m.rb.gameObject.scene == scene)
                return m.rb.transform;
        return null;
    }

    /// <summary>
    /// Move a root object and its bodies to another scene, keeping their world poses and
    /// velocities: each scene has its own frame, so positions, rotations and velocities are
    /// carried through world space. Sleeping bodies stay asleep.
    /// </summary>
    public static void Transfer(GameObject root, Scene to)
    {
        Scene fromScene = root.scene;
        if (fromScene == to)
            return;
        ReferenceFrame from = PhysicsIsland.FrameOf(fromScene);
        ReferenceFrame dest = PhysicsIsland.FrameOf(to);
        QuaternionD turn = dest.rotation.inverse * from.rotation;

        Rigidbody[] bodies = root.GetComponentsInChildren<Rigidbody>();
        var state = new (Vector3 v, Vector3 w, bool sleeping)[bodies.Length];
        for (int i = 0; i < bodies.Length; i++)
        {
            Rigidbody rb = bodies[i];
            Vector3D p = new(rb.worldCenterOfMass);
            Vector3D world = from.SceneToWorld(p);
            Vector3D v = dest.WorldToSceneVelocity(world, from.SceneToWorldVelocity(p, new Vector3D(rb.linearVelocity)));
            Vector3D w = dest.WorldToSceneDirection(from.SceneToWorldDirection(new Vector3D(rb.angularVelocity)) + from.angularVelocity - dest.angularVelocity);
            state[i] = (v.ToVector3(), w.ToVector3(), rb.IsSleeping());
        }

        Transform t = root.transform;
        Vector3D position = dest.WorldToScene(from.SceneToWorld(new Vector3D(t.position)));
        Quaternion rotation = (turn * new QuaternionD(t.rotation)).ToQuaternion();
        if (t.parent != null)
            t.SetParent(null, true);
        SceneManager.MoveGameObjectToScene(root, to);
        t.SetPositionAndRotation(position.ToVector3(), rotation);
        Physics.SyncTransforms();

        for (int i = 0; i < bodies.Length; i++)
        {
            Rigidbody rb = bodies[i];
            rb.position = rb.transform.position;
            rb.rotation = rb.transform.rotation;
            if (rb.isKinematic)
                continue;
            if (state[i].sleeping)
                rb.Sleep();
            else
            {
                rb.linearVelocity = state[i].v;
                rb.angularVelocity = state[i].w;
            }
        }
        foreach (InterpolatedBody drawn in root.GetComponentsInChildren<InterpolatedBody>())
            drawn.Snap();
    }

    Vector3 FocusPosition()
    {
        if (focus != null)
            return focus.position;
        FloatingOriginController origin = SimulationLoop.Instance != null ? SimulationLoop.Instance.FloatingOrigin : null;
        return origin != null && origin.Reference != null ? origin.Reference.position : Vector3.zero;
    }

    Vector3D BodyPosition(Vector3 mainScenePoint) => BodyPosition(mainScenePoint, gameObject.scene);

    Vector3D BodyPosition(Rigidbody rb) => BodyPosition(rb.position, rb.gameObject.scene);

    /// <summary>A scene point in the body's axes, metres from its centre.</summary>
    Vector3D BodyPosition(Vector3 point, Scene scene)
    {
        ReferenceFrame frame = PhysicsIsland.FrameOf(scene);
        Vector3D p = new(point);
        if (frame.IsBodyFixed && frame.body == body)
            return p + frame.anchor;
        return body.worldRotation.inverse * (frame.SceneToWorld(p) - body.worldPosition);
    }
}
