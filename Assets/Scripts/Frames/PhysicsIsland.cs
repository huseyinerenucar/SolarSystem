using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// A physics island: a Unity scene with its own PhysX scene (<see cref="LocalPhysicsMode.Physics3D"/>)
/// and its own body-fixed frame, so vehicles far from the camera keep metre-scale coordinates.
///
/// A float at 36–72 km (the Moon's radius to its diameter at 1:48) rounds by 4–8 mm, more
/// than a wheel's contact offset, so one scene cannot hold vehicles on opposite sides of the
/// Moon. Each island has an anchor on its body (L in <see cref="ReferenceFrame"/>), shifts its
/// own origin when its reference object goes past <see cref="ShiftThreshold"/>, and is stepped
/// by <see cref="SimulationLoop"/> right after the main scene with the same step. All islands
/// share the body's axes, so velocities need no conversion between them.
///
/// Components that read the scene frame or cast against PhysX ask for their scene's frame and
/// PhysX scene (<see cref="FrameOf"/>, <see cref="PhysicsOf"/>): <see cref="GravityBody"/>,
/// <see cref="SurfaceAnchor"/>, <see cref="SuspensionVehicle"/>, <see cref="TerrainChunkStreamer"/>.
/// Unity still renders every loaded scene with the main camera: islands are for objects that
/// are not drawn (their renderers are switched off). Stage 1.6 in docs/yol-haritasi.md.
/// </summary>
[DefaultExecutionOrder(-90)]
public class PhysicsIsland : MonoBehaviour
{
    static readonly List<PhysicsIsland> islands = new();

    /// <summary>Every island, in creation order (the order they are stepped in).</summary>
    public static IReadOnlyList<PhysicsIsland> All => islands;

    public CelestialBody Body { get; private set; }
    public Scene Scene { get; private set; }
    public PhysicsScene Physics { get; private set; }

    ReferenceFrame frame;

    /// <summary>The island's body-fixed frame, following the body each step.</summary>
    public ReferenceFrame Frame => frame;

    /// <summary>Kept near the island's origin; usually its vehicle.</summary>
    public Transform Reference { get; set; }

    /// <summary>Distance from the origin, metres, past which the island shifts.</summary>
    public float ShiftThreshold { get; set; } = 1000f;

    public int Shifts { get; private set; }

    /// <summary>Has the island an awake gravity body this step? Set by the loop; an idle island is not simulated.</summary>
    public bool Awake { get; set; } = true;

    /// <summary>Raised after the island's origin moved; the argument is the shift in scene axes.</summary>
    public event System.Action<Vector3> Shifted;

    /// <summary>
    /// Create an island fixed to <paramref name="body"/> whose scene origin is at
    /// <paramref name="anchor"/> (metres from the body's centre, body axes).
    /// </summary>
    public static PhysicsIsland Create(string name, CelestialBody body, Vector3D anchor)
    {
        Scene scene = SceneManager.CreateScene(name, new CreateSceneParameters(LocalPhysicsMode.Physics3D));
        var go = new GameObject($"{name} Island");
        SceneManager.MoveGameObjectToScene(go, scene);
        var island = go.AddComponent<PhysicsIsland>();
        island.Body = body;
        island.Scene = scene;
        island.Physics = scene.GetPhysicsScene();
        island.frame = ReferenceFrame.BodyFixed(body, anchor);
        return island;
    }

    void OnEnable()
    {
        if (!islands.Contains(this))
            islands.Add(this);
    }

    void OnDisable() => islands.Remove(this);

    /// <summary>Move a root object (with everything under it) into the island, keeping its scene pose.</summary>
    public void Add(GameObject root)
    {
        if (root.transform.parent != null)
            root.transform.SetParent(null, true);
        SceneManager.MoveGameObjectToScene(root, Scene);
    }

    /// <summary>The island of a scene, or null for a scene that is not one (the main scene).</summary>
    public static PhysicsIsland Of(Scene scene)
    {
        for (int i = 0; i < islands.Count; i++)
            if (islands[i].Scene == scene)
                return islands[i];
        return null;
    }

    public static bool IsIsland(Scene scene) => Of(scene) != null;

    /// <summary>The frame a scene is expressed in: its island's, or the main <see cref="SceneFrame"/>.</summary>
    public static ReferenceFrame FrameOf(Scene scene)
    {
        PhysicsIsland island = Of(scene);
        return island != null ? island.frame : SceneFrame.Current;
    }

    /// <summary>The PhysX scene objects of a scene collide in.</summary>
    public static PhysicsScene PhysicsOf(Scene scene)
    {
        PhysicsIsland island = Of(scene);
        return island != null ? island.Physics : UnityEngine.Physics.defaultPhysicsScene;
    }

    /// <summary>
    /// Before the step's forces: follow the body, then shift the origin if the reference
    /// object went too far. Called by <see cref="SimulationLoop"/> for every island.
    /// </summary>
    public void Tick()
    {
        frame.Track();
        if (Reference == null)
            return;
        Vector3 offset = Reference.position;
        if (offset.magnitude > ShiftThreshold)
            ShiftOrigin(offset);
    }

    /// <summary>
    /// Move the island's origin by <paramref name="offset"/> (scene axes): a translation of every
    /// free root; anchored roots are placed again from their double position.
    /// </summary>
    public void ShiftOrigin(Vector3 offset)
    {
        frame.anchor += new Vector3D(offset);
        foreach (GameObject root in Scene.GetRootGameObjects())
        {
            if (root.TryGetComponent<SurfaceAnchor>(out _) || root.TryGetComponent<TerrainChunkStreamer>(out _) || root == gameObject)
                continue;
            root.transform.position -= offset;
        }
        foreach (GameObject root in Scene.GetRootGameObjects())
        {
            foreach (SurfaceAnchor anchor in root.GetComponentsInChildren<SurfaceAnchor>())
                anchor.Place();
            foreach (InterpolatedBody body in root.GetComponentsInChildren<InterpolatedBody>())
                body.Shift(offset);
        }
        UnityEngine.Physics.SyncTransforms();
        Shifts++;
        Shifted?.Invoke(offset);
    }

    /// <summary>Put the island's origin at <paramref name="anchor"/> (body axes) and place its anchored objects there (a load).</summary>
    public void Reanchor(Vector3D anchor)
    {
        frame = ReferenceFrame.BodyFixed(Body, anchor);
        foreach (GameObject root in Scene.GetRootGameObjects())
            foreach (SurfaceAnchor a in root.GetComponentsInChildren<SurfaceAnchor>())
                a.Place();
    }

    /// <summary>Run the island's PhysX scene for one step.</summary>
    public void Simulate(float dt) => Physics.Simulate(dt);

    /// <summary>Destroy the island and unload its scene (tests, despawns).</summary>
    public void Close()
    {
        islands.Remove(this);
        if (Scene.isLoaded)
            SceneManager.UnloadSceneAsync(Scene);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay() => islands.Clear();
}
