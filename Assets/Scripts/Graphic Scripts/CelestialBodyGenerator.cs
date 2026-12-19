using System.Collections.Generic;
using System.Linq;
using UnityEngine;

[ExecuteInEditMode]
public class CelestialBodyGenerator : MonoBehaviour
{
    public enum PreviewMode { LOD0, LOD1, LOD2, CollisionRes }
    public ResolutionSettings resolutionSettings;
    public PreviewMode previewMode;

    public bool logTimers;

    public CelestialBodySettings body;

    [SerializeField] bool debugDoubleUpdate = true;
    int debug_numUpdates;

    Mesh previewMesh;
    Mesh collisionMesh;
    Mesh[] lodMeshes;

    ComputeBuffer vertexBuffer;

    bool shapeSettingsUpdated;
    bool shadingNoiseSettingsUpdated;
    Camera cam;

    Vector2 heightMinMax;

    int activeLODIndex = -1;
    MeshFilter terrainMeshFilter;
    MeshCollider terrainCollider;
    Material terrainMatInstance;

    static Dictionary<int, MeshData> sphereGenerators;

    void Start()
    {
        if (InGameMode)
        {
            cam = Camera.main;
            HandleGameModeGeneration();
        }
    }

    void Update()
    {
        if (InEditMode)
            HandleEditModeGeneration();
    }

    // Handles creation of celestial body when entering game mode
    // This differs from the edit-mode version in the following ways:
    // � creates all LOD meshes and stores them in mesh array (to be picked based on player position)
    // � creates its own instances of materials so multiple bodies can exist with their own shading
    // � doesn't support updating of shape/shading values once generated
    void HandleGameModeGeneration()
    {
        if (CanGenerateMesh())
        {
            var generationTimer = System.Diagnostics.Stopwatch.StartNew();
            Dummy();

            // A MoonSurface that draws this body as chunks needs no meshes, only the material's
            // height range (from LOD0) and albedo statistics (from the shading data of the last
            // LOD computed, LOD2), so the values stay as they were with meshes.
            bool drawnByChunks = MoonSurface.DrawsTerrain(body.shape, body.shading);
            lodMeshes = new Mesh[ResolutionSettings.numLODLevels];
            for (int i = 0; i < lodMeshes.Length; i++)
            {
                if (drawnByChunks && i > 0 && i < lodMeshes.Length - 1)
                    continue;
                Vector2 lodTerrainHeightMinMax = GenerateTerrainMesh(ref lodMeshes[i], resolutionSettings.GetLODResolution(i), !drawnByChunks);
                if (i == 0)
                    heightMinMax = lodTerrainHeightMinMax;
            }

            // A MoonSurface streams triangle-exact collision tiles for this body: the whole-body
            // mesh collider (4 mm float rounding, 362k vertices) is then not built.
            bool ownCollider = !MoonSurface.ClaimsCollision(body.shape);
            if (ownCollider)
                GenerateCollisionMesh(resolutionSettings.collider);

            terrainMatInstance = new Material(body.shading.terrainMaterial);
            body.shading.Initialize(body.shape);
            body.shading.SetTerrainProperties(terrainMatInstance, heightMinMax, BodyScale);
            GameObject terrainHolder = GetOrCreateMeshObject("Terrain Mesh", null, terrainMatInstance);
            terrainMeshFilter = terrainHolder.GetComponent<MeshFilter>();

            if (ownCollider)
            {
                if (!terrainHolder.TryGetComponent(out terrainCollider))
                    terrainCollider = terrainHolder.AddComponent<MeshCollider>();

                var collisionBakeTimer = System.Diagnostics.Stopwatch.StartNew();
                MeshBaker.BakeMeshImmediate(collisionMesh);
                terrainCollider.sharedMesh = collisionMesh;
                LogTimer(collisionBakeTimer, "Mesh collider");
            }
            else if (terrainHolder.TryGetComponent(out terrainCollider))
                Destroy(terrainCollider);

            Generated = true;
            Debug.Log($"CelestialBodyGenerator: {name} generated in {generationTimer.ElapsedMilliseconds} ms.");
        }
        else
            Debug.Log("Could not generate mesh");

        ReleaseAllBuffers();
    }

    // Handles creation of celestial body in the editor
    // This allows for updating the shape/shading settings
    void HandleEditModeGeneration()
    {
        if (InEditMode)
        {
            ComputeHelper.ShouldReleaseEditModeBuffers -= ReleaseAllBuffers;
            ComputeHelper.ShouldReleaseEditModeBuffers += ReleaseAllBuffers;
        }

        if (CanGenerateMesh())
        {
            if (shapeSettingsUpdated)
            {
                shapeSettingsUpdated = false;
                shadingNoiseSettingsUpdated = false;
                Dummy();

                var terrainMeshTimer = System.Diagnostics.Stopwatch.StartNew();
                heightMinMax = GenerateTerrainMesh(ref previewMesh, PickTerrainRes());

                LogTimer(terrainMeshTimer, "Generate terrain mesh");
            }
            else if (shadingNoiseSettingsUpdated)
            {
                shadingNoiseSettingsUpdated = false;
                ComputeHelper.CreateStructuredBuffer<Vector3>(ref vertexBuffer, previewMesh.vertices);
                body.shading.Initialize(body.shape);
                Vector4[] shadingData = body.shading.GenerateShadingData(vertexBuffer);
                previewMesh.SetUVs(0, shadingData);

                // Sometimes when changing a colour property, invalid data is returned from compute shader
                // Running the shading a second time fixes it.
                // Not sure if this is my bug, or Unity's (TODO: investigate)
                debug_numUpdates++;
                if (debugDoubleUpdate && debug_numUpdates < 2)
                {
                    shadingNoiseSettingsUpdated = true;
                    HandleEditModeGeneration();
                }
                if (debug_numUpdates == 2)
                    debug_numUpdates = 0;

            }
        }

        if (body.shading)
        {
            body.shading.Initialize(body.shape);
            body.shading.SetTerrainProperties(body.shading.terrainMaterial, heightMinMax, BodyScale);
        }

        ReleaseAllBuffers();
    }

    /// <summary>Most detailed terrain mesh, in the terrain object's local space (play mode only).</summary>
    public Mesh TerrainLOD0Mesh => lodMeshes != null && lodMeshes.Length > 0 ? lodMeshes[0] : null;

    /// <summary>Has play mode generation finished (material and statistics set; meshes unless chunks draw the body)?</summary>
    public bool Generated { get; private set; }

    /// <summary>Object that renders the terrain mesh.</summary>
    public Transform TerrainTransform => terrainMeshFilter ? terrainMeshFilter.transform : null;

    public void SetLOD(int lodIndex)
    {
        if (lodIndex != activeLODIndex && terrainMeshFilter && lodMeshes != null && lodMeshes[lodIndex] != null)
        {
            activeLODIndex = lodIndex;
            terrainMeshFilter.sharedMesh = lodMeshes[lodIndex];
        }
    }

    public void OnShapeSettingChanged()
    {
        shapeSettingsUpdated = true;
    }

    public void OnShadingNoiseSettingChanged()
    {
        shadingNoiseSettingsUpdated = true;
    }

    void OnValidate()
    {
        if (body)
        {
            if (body.shape)
            {
                body.shape.OnSettingChanged -= OnShapeSettingChanged;
                body.shape.OnSettingChanged += OnShapeSettingChanged;
            }
            if (body.shading)
            {
                body.shading.OnSettingChanged -= OnShadingNoiseSettingChanged;
                body.shading.OnSettingChanged += OnShadingNoiseSettingChanged;
            }
        }

        resolutionSettings?.ClampResolutions();
        OnShapeSettingChanged();
    }

    void Dummy()
    {
        // Crude fix for a problem I was having where the values in the vertex buffer were *occasionally* all zero at start of game
        // This function runs the compute shader once with single dummy input, after which it seems the problem doesn't occur
        // (Waiting until Time.frameCount > 3 before generating is another gross hack that seems to fix the problem)
        // I don't know why...
        Vector3[] vertices = new Vector3[] { Vector3.zero };
        ComputeHelper.CreateStructuredBuffer<Vector3>(ref vertexBuffer, vertices);
        body.shape.CalculateHeights(vertexBuffer);
    }

    // Generates terrain mesh based on heights generated by the Shape object
    // Shading data from the Shading object is stored in the mesh uvs
    // Returns the min/max height of the terrain
    // Without buildMesh only the heights and shading data are computed (for their statistics).
    Vector2 GenerateTerrainMesh(ref Mesh mesh, int resolution, bool buildMesh = true)
    {
        var (vertices, triangles) = CreateSphereVertsAndTris(resolution);
        ComputeHelper.CreateStructuredBuffer<Vector3>(ref vertexBuffer, vertices);

        float edgeLength = (vertices[triangles[0]] - vertices[triangles[1]]).magnitude;

        float[] heights = body.shape.CalculateHeights(vertexBuffer);

        if (body.shape.perturbVertices && body.shape.perturbCompute)
        {
            ComputeShader perturbShader = body.shape.perturbCompute;
            float maxperturbStrength = body.shape.perturbStrength * edgeLength / 2;

            perturbShader.SetBuffer(0, "points", vertexBuffer);
            perturbShader.SetInt("numPoints", vertices.Length);
            perturbShader.SetFloat("maxStrength", maxperturbStrength);

            ComputeHelper.Run(perturbShader, vertices.Length);
            vertexBuffer.GetData(vertices);
        }

        float minHeight = heights.Min();
        float maxHeight = heights.Max();
        if (!buildMesh)
        {
            body.shading.Initialize(body.shape);
            body.shading.GenerateShadingData(vertexBuffer);
            return new Vector2(minHeight, maxHeight);
        }
        for (int i = 0; i < heights.Length; i++)
        {
            float height = heights[i];
            vertices[i] *= height;
        }

        CreateMesh(ref mesh, vertices.Length);
        mesh.SetVertices(vertices);
        mesh.SetTriangles(triangles, 0, true);
        mesh.RecalculateNormals();

        body.shading.Initialize(body.shape);
        Vector4[] shadingData = body.shading.GenerateShadingData(vertexBuffer);
        mesh.SetUVs(0, shadingData);

        var normals = mesh.normals;
        var crudeTangents = new Vector4[mesh.vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 normal = normals[i];
            crudeTangents[i] = new Vector4(-normal.z, 0, normal.x, 1);
        }
        mesh.SetTangents(crudeTangents);

        return new Vector2(minHeight, maxHeight);
    }

    void GenerateCollisionMesh(int resolution)
    {
        var (vertices, triangles) = CreateSphereVertsAndTris(resolution);
        ComputeHelper.CreateStructuredBuffer<Vector3>(ref vertexBuffer, vertices);

        float[] heights = body.shape.CalculateHeights(vertexBuffer);
        for (int i = 0; i < vertices.Length; i++)
        {
            float height = heights[i];
            vertices[i] *= height;
        }

        CreateMesh(ref collisionMesh, vertices.Length);
        collisionMesh.vertices = vertices;
        collisionMesh.triangles = triangles;
    }

    void CreateMesh(ref Mesh mesh, int numVertices)
    {
        const int vertexLimit16Bit = (1 << 16) - 1;
        if (mesh == null)
            mesh = new Mesh();
        else
            mesh.Clear();

        mesh.indexFormat = (numVertices < vertexLimit16Bit) ? UnityEngine.Rendering.IndexFormat.UInt16 : UnityEngine.Rendering.IndexFormat.UInt32;
    }

    // Gets child object with specified name.
    // If it doesn't exist, then creates object with that name, adds mesh renderer/filter and attaches mesh and material
    GameObject GetOrCreateMeshObject(string name, Mesh mesh, Material material)
    {
        var child = transform.Find(name);
        if (!child)
        {
            child = new GameObject(name).transform;
            child.parent = transform;
            child.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            child.localScale = Vector3.one;
            child.gameObject.layer = gameObject.layer;
        }

        if (!child.TryGetComponent<MeshFilter>(out MeshFilter filter))
            filter = child.gameObject.AddComponent<MeshFilter>();

        filter.sharedMesh = mesh;

        if (!child.TryGetComponent<MeshRenderer>(out MeshRenderer renderer))
            renderer = child.gameObject.AddComponent<MeshRenderer>();

        renderer.sharedMaterial = material;

        return child.gameObject;
    }

    public int PickTerrainRes()
    {
        if (!Application.isPlaying)
        {
            switch (previewMode)
            {
                case PreviewMode.LOD0:
                    return resolutionSettings.lod0;
                case PreviewMode.LOD1:
                    return resolutionSettings.lod1;
                case PreviewMode.LOD2:
                    return resolutionSettings.lod2;
                case PreviewMode.CollisionRes:
                    return resolutionSettings.collider;
            }
        }

        return 0;

    }

    public float GetOceanRadius()
    {
        if (!body.shading.hasOcean)
            return 0;

        return UnscaledOceanRadius * BodyScale;
    }

    float UnscaledOceanRadius
    {
        get
        {
            return Mathf.Lerp(heightMinMax.x, 1, body.shading.oceanLevel);
        }
    }

    public float BodyScale
    {
        get
        {
            return transform.localScale.x;
        }
    }

    // Generate sphere (or reuse if already generated) and return a copy of the vertices and triangles
    (Vector3[] vertices, int[] triangles) CreateSphereVertsAndTris(int resolution)
    {
        sphereGenerators ??= new Dictionary<int, MeshData>();

        if (!sphereGenerators.ContainsKey(resolution))
            sphereGenerators.Add(resolution, SphereMesh.GenerateMeshData(resolution));

        var generator = sphereGenerators[resolution];

        var vertices = new Vector3[generator.vertices.Length];
        var triangles = new int[generator.triangles.Length];
        System.Array.Copy(generator.vertices, vertices, vertices.Length);
        System.Array.Copy(generator.triangles, triangles, triangles.Length);
        return (vertices, triangles);
    }

    void ReleaseAllBuffers()
    {
        ComputeHelper.Release(vertexBuffer);
        if (body.shape)
            body.shape.ReleaseBuffers();
        if (body.shading)
            body.shading.ReleaseBuffers();
    }

    void OnDestroy()
    {
        ReleaseAllBuffers();
    }

    static readonly int DetailOriginWSId = Shader.PropertyToID("_DetailOriginWS");
    static readonly int DetailOriginTilesId = Shader.PropertyToID("_DetailOriginTiles");
    static readonly int DetailNormalTilesId = Shader.PropertyToID("_DetailNormalTiles");
    readonly Vector4[] detailOriginTiles = new Vector4[2];

    /// <summary>Spacing in metres of the lattice that the detail normal origin snaps to.</summary>
    const double DetailOriginSpacing = 1024;

    void OnEnable()
    {
        UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering += SetDetailOrigin;
    }

    void OnDisable()
    {
        UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering -= SetDetailOrigin;
    }

    // The regolith shader samples its small-crater normal map with coordinates measured
    // from a point near the camera, so they stay small enough for float precision. The
    // point is a lattice point in the terrain's object space (in metres), so it only
    // moves when the camera crosses a lattice cell; its fractional tile position comes
    // from double arithmetic and keeps the pattern continuous across that jump.
    void SetDetailOrigin(UnityEngine.Rendering.ScriptableRenderContext context, Camera camera)
    {
        if (!InGameMode || !terrainMatInstance || !terrainMeshFilter || !terrainMatInstance.HasVector(DetailNormalTilesId))
            return;

        Transform t = terrainMeshFilter.transform;
        double scale = terrainMatInstance.GetFloat("bodyScale");
        if (scale <= 0)
            return;

        Vector3 cameraOS = t.InverseTransformPoint(camera.transform.position) * (float)scale;
        double ox = System.Math.Round(cameraOS.x / DetailOriginSpacing) * DetailOriginSpacing;
        double oy = System.Math.Round(cameraOS.y / DetailOriginSpacing) * DetailOriginSpacing;
        double oz = System.Math.Round(cameraOS.z / DetailOriginSpacing) * DetailOriginSpacing;

        // World position of the lattice point with the same float matrix the GPU uses.
        Matrix4x4 m = t.localToWorldMatrix;
        double lx = ox / scale, ly = oy / scale, lz = oz / scale;
        var originWS = new Vector3(
            (float)(m.m03 + m.m00 * lx + m.m01 * ly + m.m02 * lz),
            (float)(m.m13 + m.m10 * lx + m.m11 * ly + m.m12 * lz),
            (float)(m.m23 + m.m20 * lx + m.m21 * ly + m.m22 * lz));

        Vector4 tiles = terrainMatInstance.GetVector(DetailNormalTilesId);
        for (int i = 0; i < 2; i++)
        {
            double tile = tiles[i] > 0 ? tiles[i] : 1;
            detailOriginTiles[i] = new Vector4((float)Frac(ox / tile), (float)Frac(oy / tile), (float)Frac(oz / tile), 0);
        }
        Shader.SetGlobalVector(DetailOriginWSId, originWS);
        Shader.SetGlobalVectorArray(DetailOriginTilesId, detailOriginTiles);
    }

    static double Frac(double x) => x - System.Math.Floor(x);

    bool CanGenerateMesh()
    {
        return ComputeHelper.CanRunEditModeCompute && body.shape && body.shape.heightMapCompute;
    }

    void LogTimer(System.Diagnostics.Stopwatch sw, string text)
    {
        if (logTimers)
            Debug.Log(text + " " + sw.ElapsedMilliseconds + " ms.");
    }

    bool InGameMode
    {
        get
        {
            return Application.isPlaying;
        }
    }

    bool InEditMode
    {
        get
        {
            return !Application.isPlaying;
        }
    }

    public class TerrainData
    {
        public float[] heights;
        public Vector4[] uvs;
    }

    [System.Serializable]
    public class ResolutionSettings
    {

        public const int numLODLevels = 3;
        const int maxAllowedResolution = 500;

        public int lod0 = 300;
        public int lod1 = 100;
        public int lod2 = 50;
        public int collider = 100;

        public int GetLODResolution(int lodLevel)
        {
            switch (lodLevel)
            {
                case 0:
                    return lod0;
                case 1:
                    return lod1;
                case 2:
                    return lod2;
            }
            return lod2;
        }

        public void ClampResolutions()
        {
            lod0 = Mathf.Min(maxAllowedResolution, lod0);
            lod1 = Mathf.Min(maxAllowedResolution, lod1);
            lod2 = Mathf.Min(maxAllowedResolution, lod2);
            collider = Mathf.Min(maxAllowedResolution, collider);
        }
    }
}