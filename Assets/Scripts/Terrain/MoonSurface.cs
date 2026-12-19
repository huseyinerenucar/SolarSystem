using System.Collections;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// The Moon's surface as a scene service (stage 2.2): one height field, the main scene's
/// terrain streamer and the <see cref="IslandDirector"/> that moves vehicles between the main
/// scene and physics islands, built once the body and the simulation loop exist. Vehicles go
/// on the ground with <see cref="Drop"/>, at any latitude and longitude; the director then
/// keeps them in a scene that turns with the body and the streamer keeps their ground baked.
///
/// While a surface claims a body's shape, <see cref="CelestialBodyGenerator"/> builds no
/// whole-body mesh collider for it: the streamed tiles are the only ground. Teardown closes
/// the islands and stops the streamers (finishing their jobs) before the field is freed.
/// </summary>
[DefaultExecutionOrder(-90)]
public class MoonSurface : MonoBehaviour
{
    public string bodyName = "Moon";
    [Tooltip("Height source; its field is the one CPU copy of the GPU terrain.")]
    public MoonShape shape;
    [Tooltip("Collision tiles the main streamer may bake per frame.")]
    [Min(1)] public int maxActivationsPerFrame = 8;
    [Tooltip("Draw the body as a quadtree of chunks from the CPU fields instead of the generator's whole-sphere meshes.")]
    public bool drawChunks = true;
    [Tooltip("MoonHeightCube.compute: bakes the heights into a cube map so terrain shadows reach past the shadow maps.")]
    public ComputeShader heightCube;

    static readonly List<MoonSurface> surfaces = new();

    CelestialBody body;
    MoonHeightField field;
    bool ownsField;
    TerrainChunkStreamer streamer;
    IslandDirector director;
    MoonShadingField shadingField;
    TerrainQuadtree quadtree;

    public CelestialBody Body => body;
    public MoonHeightField HeightField => field;
    public TerrainChunkStreamer Streamer => streamer;
    public IslandDirector Director => director;
    /// <summary>CPU copy of the shading data (detail noise, biome distance); null until the generator has built the body.</summary>
    public MoonShadingField ShadingField => shadingField;
    /// <summary>The quadtree that draws the body; null until built or when chunks are off.</summary>
    public TerrainQuadtree Quadtree => quadtree;
    /// <summary>The field, streamer and director exist.</summary>
    public bool Ready => director != null;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay() => surfaces.Clear();

    /// <summary>The surface of the body named <paramref name="name"/>, if a scene has one.</summary>
    public static MoonSurface Of(string name)
    {
        foreach (MoonSurface s in surfaces)
            if (s != null && s.bodyName == name)
                return s;
        return null;
    }

    /// <summary>Does a surface stream this shape's collision, so the body needs no mesh collider?</summary>
    public static bool ClaimsCollision(CelestialBodyShape bodyShape)
    {
        foreach (MoonSurface s in surfaces)
            if (s != null && bodyShape != null && s.shape == bodyShape)
                return true;
        return false;
    }

    /// <summary>Does a surface draw this body as chunks, so its generator needs no meshes?</summary>
    public static bool DrawsTerrain(CelestialBodyShape bodyShape, CelestialBodyShading bodyShading)
    {
        if (bodyShading is not MoonShading)
            return false;
        foreach (MoonSurface s in surfaces)
            if (s != null && s.drawChunks && bodyShape != null && s.shape == bodyShape)
                return true;
        return false;
    }

    void Awake() => surfaces.Add(this);

    IEnumerator Start()
    {
        if (Ready)
            yield break;
        // The body and the loop exist after the spawner and loader have run.
        while ((body = FindBody()) == null || SimulationLoop.Instance == null)
            yield return null;
        if (Ready)
            yield break;
        if (shape == null)
        {
            Debug.LogWarning($"MoonSurface: no MoonShape set; {bodyName} has no streamed ground.", this);
            yield break;
        }
        Build(body, shape.CreateHeightField(), true);

        // The drawn surface needs the generator's material (its albedo statistics come from
        // the GPU shading data), so it waits for the generator to have built the body.
        CelestialBodyGenerator generator;
        while ((generator = FindGenerator()) == null)
            yield return null;
        if (generator.body.shading is MoonShading moonShading)
            shadingField = moonShading.CreateShadingField();
        if (drawChunks && shadingField != null)
            BuildQuadtree(generator);
    }

    CelestialBodyGenerator FindGenerator()
    {
        foreach (CelestialBodyGenerator g in FindObjectsByType<CelestialBodyGenerator>(FindObjectsSortMode.None))
            if (g.body != null && g.body.shape == shape && g.TerrainTransform != null && g.Generated)
                return g;
        return null;
    }

    /// <summary>
    /// Replace the generator's whole-sphere terrain renderer with a quadtree drawing the same
    /// material (with its chunk keyword on). The generator keeps its transform and material,
    /// which hold the detail-normal origin and the albedo statistics.
    /// </summary>
    void BuildQuadtree(CelestialBodyGenerator generator)
    {
        var renderer = generator.TerrainTransform.GetComponent<MeshRenderer>();
        Material material = renderer.sharedMaterial;
        material.EnableKeyword("_TERRAIN_CHUNKS");
        renderer.enabled = false;

        var quadtreeObject = new GameObject($"{body.bodyName} Chunks");
        SceneManager.MoveGameObjectToScene(quadtreeObject, gameObject.scene);
        quadtree = quadtreeObject.AddComponent<TerrainQuadtree>();
        quadtree.body = body;
        quadtree.material = material;
        quadtree.layer = renderer.gameObject.layer;
        quadtree.renderingLayerMask = renderer.renderingLayerMask;
        quadtree.heightCubeCompute = heightCube;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        quadtree.Initialise(field, shadingField);
        Debug.Log($"MoonSurface: {body.bodyName} drawn as a chunk quadtree, roots built in {timer.ElapsedMilliseconds} ms.");
    }

    /// <summary>Build now with a given body and field (tests). The surface disposes the field only if it owns it.</summary>
    public void Initialise(CelestialBody target, MoonHeightField heightField, bool ownField)
    {
        body = target;
        bodyName = target.bodyName;
        Build(target, heightField, ownField);
    }

    void Build(CelestialBody target, MoonHeightField heightField, bool ownField)
    {
        field = heightField;
        ownsField = ownField;

        var streamerObject = new GameObject($"{target.bodyName} Terrain");
        SceneManager.MoveGameObjectToScene(streamerObject, gameObject.scene);
        streamerObject.SetActive(false);
        streamer = streamerObject.AddComponent<TerrainChunkStreamer>();
        streamer.body = target;
        streamer.maxActivationsPerFrame = maxActivationsPerFrame;
        streamerObject.SetActive(true);
        streamer.HeightField = field;

        var directorObject = new GameObject($"{target.bodyName} Islands");
        SceneManager.MoveGameObjectToScene(directorObject, gameObject.scene);
        directorObject.SetActive(false);
        director = directorObject.AddComponent<IslandDirector>();
        director.body = target;
        director.mainStreamer = streamer;
        director.HeightField = field;
        directorObject.SetActive(true);
    }

    void OnDestroy()
    {
        surfaces.Remove(this);
        // The quadtree's jobs read both fields: it goes first.
        if (quadtree != null)
        {
            quadtree.Clear();
            Destroy(quadtree.gameObject);
        }
        quadtree = null;
        shadingField?.Dispose();
        shadingField = null;
        if (director != null)
        {
            director.CloseAll();
            Destroy(director.gameObject);
        }
        // Streamers finish their jobs on disable; the field goes after them.
        if (streamer != null)
        {
            streamer.gameObject.SetActive(false);
            Destroy(streamer.gameObject);
        }
        if (ownsField)
            field?.Dispose();
        field = null;
        director = null;
        streamer = null;
    }

    CelestialBody FindBody()
    {
        foreach (CelestialBody b in FindObjectsByType<CelestialBody>(FindObjectsSortMode.None))
            if (b.bodyName == bodyName)
                return b;
        return null;
    }

    /// <summary>A unit direction in body axes from latitude and longitude, degrees.</summary>
    public static double3 Direction(double latitudeDeg, double longitudeDeg)
    {
        double lat = math.radians(latitudeDeg), lon = math.radians(longitudeDeg);
        return new double3(math.cos(lat) * math.sin(lon), math.sin(lat), math.cos(lat) * math.cos(lon));
    }

    /// <summary>
    /// East at a longitude: the direction of growing longitude, (cos λ, 0, −sin λ). Defined at
    /// the poles too, where it follows the given meridian, so a heading there is measured from
    /// that meridian's north.
    /// </summary>
    public static double3 East(double longitudeDeg)
    {
        double lon = math.radians(longitudeDeg);
        return new double3(math.cos(lon), 0, -math.sin(lon));
    }

    /// <summary>The ground point (body axes, metres) under a direction.</summary>
    public double3 Ground(double3 direction)
    {
        double3 dir = math.normalize(direction);
        float3 d = (float3)dir;
        return dir * (body.radius * (1.0 + MoonSurfaceMath.Offset(ref field.Function, ref d)));
    }

    /// <summary>Height of a body point above the ground under it, metres.</summary>
    public double Altitude(double3 bodyPoint) => math.length(bodyPoint) - math.length(Ground(bodyPoint));

    /// <summary>
    /// Put a vehicle on the ground: its root <paramref name="clearance"/> metres above the
    /// ground at the given latitude and longitude (degrees), heading clockwise from north,
    /// standing on the local vertical and at rest on the ground (it turns with the body).
    /// The director picks its scene (<see cref="IslandDirector.SceneFor"/>) and manages it
    /// from then on; the step gate holds steps until its tiles are baked. Returns the root's
    /// rigidbody.
    /// </summary>
    public Rigidbody Drop(GameObject root, double latitudeDeg, double longitudeDeg, double headingDeg, float clearance, float radius)
    {
        var rb = root.GetComponent<Rigidbody>();
        double3 up = Direction(latitudeDeg, longitudeDeg);
        double3 east = East(longitudeDeg);
        double3 north = math.cross(up, east);
        double h = math.radians(headingDeg);
        double3 forward = north * math.cos(h) + east * math.sin(h);
        double3 point = Ground(up) + up * clearance;
        var at = new Vector3D(point.x, point.y, point.z);

        Scene scene = director.SceneFor(at);
        ReferenceFrame frame = PhysicsIsland.FrameOf(scene);
        QuaternionD bodyRotation = new(Quaternion.LookRotation(
            new Vector3((float)forward.x, (float)forward.y, (float)forward.z),
            new Vector3((float)up.x, (float)up.y, (float)up.z)));
        Vector3D position;
        QuaternionD rotation;
        Vector3D velocity = Vector3D.zero, angular = Vector3D.zero;
        if (frame.IsBodyFixed && frame.body == body)
        {
            // Scene axes are the body's axes: the ground is still.
            position = at - frame.anchor;
            rotation = bodyRotation;
        }
        else
        {
            Vector3D world = body.worldPosition + body.worldRotation * at;
            position = frame.WorldToScene(world);
            rotation = frame.rotation.inverse * body.worldRotation * bodyRotation;
            Vector3D groundVelocity = body.worldVelocity + Vector3D.Cross(body.worldAngularVelocity, world - body.worldPosition);
            velocity = frame.WorldToSceneVelocity(world, groundVelocity);
            angular = frame.WorldToSceneDirection(body.worldAngularVelocity - frame.angularVelocity);
        }

        if (root.transform.parent != null)
            root.transform.SetParent(null, false);
        if (root.scene != scene)
            SceneManager.MoveGameObjectToScene(root, scene);
        root.transform.SetPositionAndRotation(position.ToVector3(), rotation.ToQuaternion());
        Physics.SyncTransforms();
        rb.position = root.transform.position;
        rb.rotation = root.transform.rotation;
        if (!rb.isKinematic)
        {
            rb.linearVelocity = velocity.ToVector3();
            rb.angularVelocity = angular.ToVector3();
        }
        director.Register(rb, radius);
        foreach (InterpolatedBody drawn in root.GetComponentsInChildren<InterpolatedBody>())
            drawn.Snap();
        return rb;
    }
}
