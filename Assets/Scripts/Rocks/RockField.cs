using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Streams and draws the Moon's rocks around the camera. Rock positions come from
/// <see cref="RockDistribution"/>; they are placed on the rendered LOD0 terrain mesh and
/// drawn with GPU instancing, with a view distance proportional to each rock's size.
/// </summary>
public class RockField : MonoBehaviour
{
    /// <summary>
    /// Rendering layer of the rocks (bit 1). The sun can drop it when it is below the
    /// horizon, where its shadow map is too coarse to keep it off small rocks.
    /// </summary>
    public const uint RenderingLayer = 1u << 1;

    /// <summary>
    /// Steps of the mare-to-highland ground albedo the rocks are drawn with. Mare edges
    /// span kilometres, so neighbouring rocks never differ by more than one step.
    /// </summary>
    const int GroundLevels = RockSelection.GroundLevels;

    public RockLibrary library;
    public RockFieldSettings settings;

    [Header("Debug")]
    public bool logStats;
    [SerializeField] int loadedCells;
    [SerializeField] int loadedRocks;
    [SerializeField] int drawnRocks;
    [SerializeField] int pendingCells;

    struct Cell
    {
        public (int, long) key;
        public int start, count;
        public Bounds localBounds;
    }

    public RockDistribution Distribution { get; private set; }
    public SurfaceQuery SurfaceQuery { get; private set; }
    float bodyRadius;
    CelestialBody body;
    int clearingVersion;
    RockVariantInfo[] variantInfo;
    Transform terrain;
    TerrainGroundQuery groundQuery;
    RockSelection selection;

    readonly List<Cell> cells = new();
    readonly HashSet<(int, long)> loaded = new();
    readonly HashSet<(int, long)> needed = new();
    readonly List<(int, long)> queue = new();
    readonly List<RockInstance> scratch = new();
    readonly List<(RenderParams parameters, Mesh mesh, int start, int count)> draws = new();
    readonly System.Diagnostics.Stopwatch generationTimer = new();
    System.Comparison<(int, long)> comparePriority;
    Vector3 streamDirection;

    // Mare weight from the terrain's biome value (uv0.w), as Moon.shader computes it.
    float mareThreshold, mareEdgeWidth;
    bool hasMare;
    MaterialPropertyBlock[] groundProperties;

    readonly Plane[] frustum = new Plane[6];
    Vector3 lastStreamPosition = new(float.MaxValue, 0, 0);
    bool dirty = true;
    Matrix4x4 lastWorld, lastView, lastProjection;
    Vector3 lastCamera, lastShadowOffset;
    Vector4 lastDistances;
    float lastFade, lastReach;
    int lastLayer;

    void Update()
    {
        if (!EnsureInitialized()) return;
        if (clearingVersion != RockClearing.Version)
        {
            clearingVersion = RockClearing.Version;
            if (selection != null) ClearRendering();
        }
        if (!terrain)
        {
            if (selection != null) ClearRendering();
            if (!InitializeRendering()) return;
        }

        Camera cam = Camera.main;
        if (!cam) return;

        Vector3 camLocal = terrain.InverseTransformPoint(cam.transform.position);
        StreamCells(camLocal);
        GenerateQueued();
        Draw(cam, camLocal);
    }

    void OnDisable() => ClearRendering();

    void ClearRendering()
    {
        selection?.Dispose();
        selection = null;
        terrain = null;
        cells.Clear();
        loaded.Clear();
        queue.Clear();
        draws.Clear();
        loadedRocks = loadedCells = pendingCells = drawnRocks = 0;
        lastStreamPosition = new Vector3(float.MaxValue, 0, 0);
        dirty = true;
    }

    // Collision needs the population before there is a camera, generator or shading field.
    public bool EnsureInitialized()
    {
        if (Distribution != null) return true;
        if (!library || !settings || library.variants == null || library.variants.Length == 0)
            return false;
        MoonSurface surface = MoonSurface.Of("Moon");
        if (!surface || !surface.Body || surface.HeightField == null)
            return false;

        bodyRadius = surface.Body.radius;
        body = surface.Body;
        SurfaceQuery = new TerrainGroundQuery(surface.HeightField, null).Raycast;
        var moonShape = surface.shape;
        var craters = moonShape && moonShape.craterSettings.enabled ? moonShape.craterSettings.cachedCraters : null;
        var centres = new List<Vector3>();
        var radii = new List<float>();
        if (craters != null)
        {
            foreach (var c in craters)
            {
                centres.Add(c.centre);
                radii.Add(c.size * bodyRadius);
            }
        }

        variantInfo = library.GetVariantInfo();
        Distribution = new RockDistribution(settings, bodyRadius, centres, radii, variantInfo);
        if (logStats)
            Debug.Log($"RockField: {Distribution.Craters.Length} of {centres.Count} craters still have rocky ejecta, " +
                      $"{library.variants.Length} rock variants.");
        return true;
    }

    bool InitializeRendering()
    {
        MoonSurface surface = MoonSurface.Of("Moon");
        if (!surface || surface.ShadingField == null)
            return false;
        foreach (var g in FindObjectsByType<CelestialBodyGenerator>())
        {
            if (g.body && g.body.shape == surface.shape && g.TerrainTransform)
            {
                terrain = g.TerrainTransform;
                break;
            }
        }
        if (!terrain) return false;

        groundQuery = new TerrainGroundQuery(surface.HeightField, surface.ShadingField);
        selection = new RockSelection(library);
        draws.Capacity = library.variants.Length * 3 * 3 * GroundLevels;
        comparePriority = ComparePriority;

        var terrainMaterial = terrain.TryGetComponent(out MeshRenderer terrainRenderer) ? terrainRenderer.sharedMaterial : null;
        hasMare = terrainMaterial && terrainMaterial.HasFloat("_MareThreshold");
        if (hasMare)
        {
            mareThreshold = terrainMaterial.GetFloat("_MareThreshold");
            mareEdgeWidth = terrainMaterial.GetFloat("_MareEdgeWidth");
        }
        groundProperties = new MaterialPropertyBlock[GroundLevels];
        for (int g = 0; g < GroundLevels; g++)
        {
            groundProperties[g] = new MaterialPropertyBlock();
            float mare = g / (GroundLevels - 1f);
            groundProperties[g].SetFloat("_GroundAlbedoScale", LunarPhotometry.RockGroundScale(mare));
        }

        return true;
    }

    void StreamCells(Vector3 camLocal)
    {
        // Restream only after moving a fraction of the smallest cell.
        float smallestCell = Distribution.ViewDistance(0) / settings.cellsPerViewDistance;
        if ((camLocal - lastStreamPosition).magnitude * bodyRadius < smallestCell * 0.25f)
            return;
        lastStreamPosition = camLocal;

        // Height above the terrain under the camera, not above the reference sphere:
        // highlands rise kilometres above it.
        float groundRadius = groundQuery.Raycast(camLocal, out Vector3 groundPoint, out _) ? groundPoint.magnitude : 1f;
        float altitude = (camLocal.magnitude - groundRadius) * bodyRadius;

        Vector3 ground = camLocal.normalized;
        CubeSphereGrid.Tangents(ground, out Vector3 t1, out Vector3 t2);
        needed.Clear();

        for (int k = 0; k < settings.sizeClasses; k++)
        {
            float view = Distribution.ViewDistance(k);
            if (altitude > view)
                continue;
            float reach = Mathf.Sqrt(view * view - Mathf.Max(0f, altitude) * Mathf.Max(0f, altitude));
            int res = Distribution.CellResolution(k);
            float cellSize = Mathf.PI * 0.5f * bodyRadius / res;
            reach += cellSize;
            float step = cellSize * 0.5f;
            int steps = Mathf.CeilToInt(reach / step);
            for (int x = -steps; x <= steps; x++)
            {
                for (int y = -steps; y <= steps; y++)
                {
                    float ox = x * step, oy = y * step;
                    if (ox * ox + oy * oy > reach * reach)
                        continue;
                    Vector3 dir = ground + (t1 * ox + t2 * oy) / bodyRadius;
                    CubeSphereGrid.CellOf(dir.normalized, res, out int face, out int i, out int j);
                    needed.Add((k, CubeSphereGrid.Key(face, i, j)));
                }
            }
        }

        // Repack the surviving ranges only when a cell has actually left.
        if (!loaded.IsSubsetOf(needed))
        {
            int keep = 0;
            for (int i = 0; i < cells.Count; i++)
            {
                Cell cell = cells[i];
                if (!needed.Contains(cell.key))
                {
                    loaded.Remove(cell.key);
                    continue;
                }
                cell.start = selection.Retain(cell.start, cell.count);
                cells[keep++] = cell;
            }
            cells.RemoveRange(keep, cells.Count - keep);
            selection.FinishRetention();
            dirty = true;
        }

        queue.Clear();
        foreach (var key in needed)
            if (!loaded.Contains(key))
                queue.Add(key);

        // Nearest and largest first: big rocks are visible from further away.
        streamDirection = camLocal.normalized;
        queue.Sort(comparePriority);
        pendingCells = queue.Count;
    }

    int ComparePriority((int, long) a, (int, long) b) =>
        CellPriority(a, streamDirection).CompareTo(CellPriority(b, streamDirection));

    float CellPriority((int, long) cell, Vector3 camDir)
    {
        CubeSphereGrid.FromKey(cell.Item2, out int face, out int i, out int j);
        int res = Distribution.CellResolution(cell.Item1);
        Vector3 c = CubeSphereGrid.PointInCell(face, i, j, res, 0.5f, 0.5f);
        return (c - camDir).magnitude * bodyRadius / Distribution.ViewDistance(cell.Item1);
    }

    void GenerateQueued()
    {
        if (queue.Count == 0) return;
        generationTimer.Restart();
        int index = 0;
        while (index < queue.Count && generationTimer.Elapsed.TotalMilliseconds < settings.generationBudgetMs)
        {
            var key = queue[index++];
            scratch.Clear();
            Distribution.GenerateCell(key.Item1, key.Item2, SurfaceQuery, scratch);
            RockClearing.Remove(body, bodyRadius, scratch);

            var cell = new Cell { key = key, start = selection.Count, count = scratch.Count };
            if (scratch.Count > 0)
            {
                var bounds = new Bounds(scratch[0].position, Vector3.zero);
                float maxScale = 0f;
                foreach (var rock in scratch)
                {
                    int level = 0;
                    if (hasMare)
                    {
                        float biome = groundQuery.Biome(rock.position);
                        float mare = LunarPhotometry.MareWeight(biome, mareThreshold, mareEdgeWidth);
                        level = Mathf.RoundToInt(mare * (GroundLevels - 1));
                    }
                    selection.Add(rock, level, variantInfo[rock.variant].bottom);
                    bounds.Encapsulate(rock.position);
                    maxScale = Mathf.Max(maxScale, rock.diameter / bodyRadius);
                }
                bounds.Expand(maxScale * 2f);
                cell.localBounds = bounds;
            }
            loaded.Add(key);
            cells.Add(cell);
            dirty = true;
        }
        queue.RemoveRange(0, index);
        pendingCells = queue.Count;
    }

    Light sunLight;

    Light SunLight()
    {
        if (sunLight == null)
        {
            sunLight = RenderSettings.sun;
            if (sunLight == null)
            {
                var caster = FindFirstObjectByType<SunShadowCaster>();
                if (caster != null)
                    sunLight = caster.GetComponent<Light>();
            }
        }
        return sunLight;
    }

    void Draw(Camera cam, Vector3 camLocal)
    {
        Matrix4x4 world = terrain.localToWorldMatrix;
        Matrix4x4 view = cam.worldToCameraMatrix;
        Matrix4x4 projection = cam.projectionMatrix;
        int layer = terrain.gameObject.layer;
        Light sun = SunLight();
        float reach = (GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset)?.shadowDistance ?? 0f;
        Vector3 offset = sun != null && sun.isActiveAndEnabled && sun.shadows != LightShadows.None
            ? sun.transform.forward * reach : Vector3.zero;
        Vector4 distances = new(settings.viewDistancePerDiameter, settings.lod1DistancePerDiameter,
            settings.lod2DistancePerDiameter, settings.shadowMinDiameter);

        // Exact comparisons: a small change in body axes can be metres on the surface.
        if (dirty || !lastCamera.Equals(camLocal) || !lastWorld.Equals(world) || !lastView.Equals(view)
            || !lastProjection.Equals(projection) || !lastShadowOffset.Equals(offset) || lastReach != reach
            || !lastDistances.Equals(distances) || lastFade != settings.fadeFraction || layer != lastLayer)
        {
            GeometryUtility.CalculateFrustumPlanes(cam, frustum);
            selection.BeginSelection();
            foreach (Cell cell in cells)
            {
                if (cell.count == 0) continue;
                Bounds wb = RockSelection.TransformBounds(world, cell.localBounds);
                bool visible = GeometryUtility.TestPlanesAABB(frustum, wb);
                if (!visible)
                {
                    // Off-screen cells can still shadow visible ground toward the camera.
                    if (offset == Vector3.zero) continue;
                    wb.Encapsulate(new Bounds(wb.center + offset, wb.size));
                    if (!GeometryUtility.TestPlanesAABB(frustum, wb)) continue;
                }
                selection.IncludeCell(cell.start, cell.count, visible);
            }
            loadedCells = cells.Count;
            loadedRocks = selection.Count;
            drawnRocks = selection.Select(camLocal, bodyRadius, world, reach, settings);
            PrepareDraws(layer);
            lastLayer = layer;
            lastWorld = world;
            lastView = view;
            lastProjection = projection;
            lastCamera = camLocal;
            lastShadowOffset = offset;
            lastReach = reach;
            lastDistances = distances;
            lastFade = settings.fadeFraction;
            dirty = false;
        }

        if (draws.Count == 0) return;
        var matrices = selection.Matrices;
        foreach (var draw in draws)
            Graphics.RenderMeshInstanced(draw.parameters, draw.mesh, 0, matrices, draw.count, draw.start);
    }

    void PrepareDraws(int layer)
    {
        draws.Clear();
        if (drawnRocks == 0) return;
        for (int v = 0; v < library.variants.Length; v++)
        {
            var variant = library.variants[v];
            for (int l = 0; l < 3; l++)
            {
                Mesh mesh = variant.lods[Mathf.Min(l, variant.lods.Length - 1)];
                for (int s = 0; s < 3; s++)
                {
                    for (int g = 0; g < GroundLevels; g++)
                    {
                        var batch = selection.GetBatch(v, l, s, g);
                        if (batch.count == 0)
                            continue;
                        var rp = new RenderParams(variant.material)
                        {
                            layer = layer,
                            worldBounds = batch.bounds,
                            shadowCastingMode = s == 2 ? ShadowCastingMode.ShadowsOnly
                                : s == 1 ? ShadowCastingMode.On : ShadowCastingMode.Off,
                            receiveShadows = true,
                            renderingLayerMask = RenderingLayer,
                            matProps = groundProperties[g],
                        };
                        draws.Add((rp, mesh, batch.start, batch.count));
                    }
                }
            }
        }
    }

    /// <summary>Loaded, full-size rocks within radius metres of a world position.</summary>
    public void QueryRocks(Vector3 worldPosition, float radius, List<RockInstance> result)
    {
        result.Clear();
        if (!terrain)
            return;
        Vector3 local = terrain.InverseTransformPoint(worldPosition);
        float r = radius / bodyRadius;
        foreach (var cell in cells)
        {
            if (cell.count == 0 || cell.localBounds.SqrDistance(local) > r * r)
                continue;
            for (int i = cell.start; i < cell.start + cell.count; i++)
            {
                RockInstance rock = selection.RockAt(i);
                if ((rock.position - local).sqrMagnitude <= r * r)
                    result.Add(rock);
            }
        }
    }
}
