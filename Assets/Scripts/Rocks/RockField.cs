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
    const int GroundLevels = 5;

    public RockLibrary library;
    public RockFieldSettings settings;

    [Header("Debug")]
    public bool logStats;
    [SerializeField] int loadedCells;
    [SerializeField] int loadedRocks;
    [SerializeField] int drawnRocks;
    [SerializeField] int pendingCells;

    class Cell
    {
        public int sizeClass;
        public long key;
        public RockInstance[] rocks;
        public byte[] groundLevel;
        public Bounds localBounds;
    }

    CelestialBodyGenerator generator;
    Transform terrain;
    TerrainGroundQuery groundQuery;
    RockDistribution distribution;
    SurfaceQuery surfaceQuery;
    float bodyRadius;
    RockVariantInfo[] variantInfo;

    readonly Dictionary<(int, long), Cell> cells = new();
    readonly HashSet<(int, long)> needed = new();
    readonly List<(int, long)> queue = new();
    readonly List<(int, long)> toRemove = new();
    readonly List<RockInstance> scratch = new();

    // Mare weight from the terrain's biome value (uv0.w), as Moon.shader computes it.
    float mareThreshold, mareEdgeWidth;
    bool hasMare;
    MaterialPropertyBlock[] groundProperties;

    // Instance matrices per variant, LOD, shadow mode and ground albedo step.
    List<Matrix4x4>[,,,] batches;
    readonly Plane[] frustum = new Plane[6];
    Vector3 lastStreamPosition = new(float.MaxValue, 0, 0);

    void Update()
    {
        if (distribution == null && !TryInitialize())
            return;

        Camera cam = Camera.main;
        if (!cam || !terrain)
            return;

        Vector3 camLocal = terrain.InverseTransformPoint(cam.transform.position);
        StreamCells(camLocal);
        GenerateQueued();
        Draw(cam, camLocal);
    }

    bool TryInitialize()
    {
        if (!library || !settings || library.variants == null || library.variants.Length == 0)
            return false;

        // Rocks sit on the finest terrain grid, computed from the Moon's CPU height field.
        MoonSurface surface = MoonSurface.Of("Moon");
        if (!surface || surface.HeightField == null || surface.ShadingField == null)
            return false;
        foreach (var g in FindObjectsByType<CelestialBodyGenerator>())
        {
            if (g.body && g.body.shape is MoonShape && g.TerrainTransform)
            {
                generator = g;
                break;
            }
        }
        if (!generator)
            return false;

        var timer = System.Diagnostics.Stopwatch.StartNew();
        terrain = generator.TerrainTransform;
        bodyRadius = generator.BodyScale;
        groundQuery = new TerrainGroundQuery(surface.HeightField, surface.ShadingField);
        surfaceQuery = groundQuery.Raycast;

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

        var moonShape = (MoonShape)generator.body.shape;
        var craters = moonShape.craterSettings.enabled ? moonShape.craterSettings.cachedCraters : null;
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
        distribution = new RockDistribution(settings, bodyRadius, centres, radii, variantInfo);

        batches = new List<Matrix4x4>[library.variants.Length, 3, 3, GroundLevels];
        for (int v = 0; v < library.variants.Length; v++)
            for (int l = 0; l < 3; l++)
                for (int s = 0; s < 3; s++)
                    for (int g = 0; g < GroundLevels; g++)
                        batches[v, l, s, g] = new List<Matrix4x4>(64);

        Debug.Log($"RockField ready in {timer.ElapsedMilliseconds} ms: {distribution.Craters.Length} of " +
                  $"{centres.Count} craters still have rocky ejecta, {library.variants.Length} rock variants.");
        return true;
    }

    void StreamCells(Vector3 camLocal)
    {
        // Restream only after moving a fraction of the smallest cell.
        float smallestCell = distribution.ViewDistance(0) / settings.cellsPerViewDistance;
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
            float view = distribution.ViewDistance(k);
            if (altitude > view)
                continue;
            float reach = Mathf.Sqrt(view * view - Mathf.Max(0f, altitude) * Mathf.Max(0f, altitude));
            int res = distribution.CellResolution(k);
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

        toRemove.Clear();
        foreach (var key in cells.Keys)
            if (!needed.Contains(key))
                toRemove.Add(key);
        foreach (var key in toRemove)
            cells.Remove(key);

        queue.Clear();
        foreach (var key in needed)
            if (!cells.ContainsKey(key))
                queue.Add(key);

        // Nearest and largest first: big rocks are visible from further away.
        Vector3 camDir = camLocal.normalized;
        queue.Sort((a, b) => CellPriority(a, camDir).CompareTo(CellPriority(b, camDir)));
    }

    float CellPriority((int, long) cell, Vector3 camDir)
    {
        CubeSphereGrid.FromKey(cell.Item2, out int face, out int i, out int j);
        int res = distribution.CellResolution(cell.Item1);
        Vector3 c = CubeSphereGrid.PointInCell(face, i, j, res, 0.5f, 0.5f);
        return (c - camDir).magnitude * bodyRadius / distribution.ViewDistance(cell.Item1);
    }

    void GenerateQueued()
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        int index = 0;
        while (index < queue.Count && timer.Elapsed.TotalMilliseconds < settings.generationBudgetMs)
        {
            var key = queue[index++];
            if (cells.ContainsKey(key))
                continue;

            scratch.Clear();
            distribution.GenerateCell(key.Item1, key.Item2, surfaceQuery, scratch);

            var cell = new Cell { sizeClass = key.Item1, key = key.Item2, rocks = scratch.ToArray() };
            cell.groundLevel = new byte[cell.rocks.Length];
            for (int r = 0; r < cell.rocks.Length && hasMare; r++)
            {
                float biome = groundQuery.Biome(cell.rocks[r].position);
                float mare = LunarPhotometry.MareWeight(biome, mareThreshold, mareEdgeWidth);
                cell.groundLevel[r] = (byte)Mathf.RoundToInt(mare * (GroundLevels - 1));
            }
            if (cell.rocks.Length > 0)
            {
                var bounds = new Bounds(cell.rocks[0].position, Vector3.zero);
                float maxScale = 0f;
                foreach (var r in cell.rocks)
                {
                    bounds.Encapsulate(r.position);
                    maxScale = Mathf.Max(maxScale, r.diameter / bodyRadius);
                }
                bounds.Expand(maxScale * 2f);
                cell.localBounds = bounds;
            }
            cells[key] = cell;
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
        foreach (var list in batches)
            list.Clear();

        GeometryUtility.CalculateFrustumPlanes(cam, frustum);
        Matrix4x4 localToWorld = terrain.localToWorldMatrix;
        float viewPerD = settings.viewDistancePerDiameter;
        float lod1 = settings.lod1DistancePerDiameter;
        float lod2 = settings.lod2DistancePerDiameter;

        int rocksLoaded = 0, rocksDrawn = 0;
        var worldBounds = new Bounds();
        bool hasBounds = false;

        // Rocks outside the view still shadow ground in it when they lie toward the Sun: test each
        // cell also with its bounds stretched away from the Sun by the shadow distance, and draw
        // the rocks of cells only that stretch reaches as shadow casters only.
        Light sun = SunLight();
        float shadowReach = (GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset)?.shadowDistance ?? 0f;
        Vector3 shadowOffset = sun != null && sun.isActiveAndEnabled && sun.shadows != LightShadows.None
            ? sun.transform.forward * shadowReach : Vector3.zero;

        foreach (var cell in cells.Values)
        {
            rocksLoaded += cell.rocks.Length;
            if (cell.rocks.Length == 0)
                continue;
            Bounds wb = TransformBounds(localToWorld, cell.localBounds);
            bool visible = GeometryUtility.TestPlanesAABB(frustum, wb);
            if (!visible)
            {
                if (shadowOffset == Vector3.zero)
                    continue;
                Bounds cast = wb;
                cast.Encapsulate(new Bounds(wb.center + shadowOffset, wb.size));
                if (!GeometryUtility.TestPlanesAABB(frustum, cast))
                    continue;
            }

            for (int r = 0; r < cell.rocks.Length; r++)
            {
                RockInstance rock = cell.rocks[r];
                float distance = (rock.position - camLocal).magnitude * bodyRadius;
                if (distance > viewPerD * rock.diameter)
                    continue;
                int lod = distance < lod1 * rock.diameter ? 0 : distance < lod2 * rock.diameter ? 1 : 2;
                int shadow = rock.diameter >= settings.shadowMinDiameter ? 1 : 0;
                if (!visible)
                {
                    if (shadow == 0 || distance > shadowReach + rock.diameter)
                        continue;
                    shadow = 2;
                }
                Matrix4x4 local = Matrix4x4.TRS(rock.position, rock.rotation, Vector3.one * rock.scale);
                batches[rock.variant, lod, shadow, cell.groundLevel[r]].Add(localToWorld * local);
                rocksDrawn++;
            }

            if (hasBounds) worldBounds.Encapsulate(wb);
            else { worldBounds = wb; hasBounds = true; }
        }

        loadedCells = cells.Count;
        loadedRocks = rocksLoaded;
        drawnRocks = rocksDrawn;
        if (!hasBounds)
            return;

        int layer = terrain.gameObject.layer;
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
                        var list = batches[v, l, s, g];
                        if (list.Count == 0)
                            continue;
                        var rp = new RenderParams(variant.material)
                        {
                            layer = layer,
                            worldBounds = worldBounds,
                            shadowCastingMode = s == 2 ? ShadowCastingMode.ShadowsOnly
                                : s == 1 ? ShadowCastingMode.On : ShadowCastingMode.Off,
                            receiveShadows = true,
                            renderingLayerMask = RenderingLayer,
                            matProps = groundProperties[g],
                        };
                        Graphics.RenderMeshInstanced(rp, mesh, 0, list);
                    }
                }
            }
        }
    }

    static Bounds TransformBounds(Matrix4x4 m, Bounds b)
    {
        Vector3 centre = m.MultiplyPoint3x4(b.center);
        Vector3 e = b.extents;
        Vector3 x = m.MultiplyVector(new Vector3(e.x, 0, 0));
        Vector3 y = m.MultiplyVector(new Vector3(0, e.y, 0));
        Vector3 z = m.MultiplyVector(new Vector3(0, 0, e.z));
        Vector3 extents = new(
            Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
            Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
            Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
        return new Bounds(centre, extents * 2f);
    }

    /// <summary>
    /// Loaded rocks within radius metres of a world position, for future collision,
    /// path finding and sensor queries.
    /// </summary>
    public void QueryRocks(Vector3 worldPosition, float radius, List<RockInstance> result)
    {
        result.Clear();
        if (!terrain)
            return;
        Vector3 local = terrain.InverseTransformPoint(worldPosition);
        float r = radius / bodyRadius;
        foreach (var cell in cells.Values)
        {
            if (cell.rocks.Length == 0 || cell.localBounds.SqrDistance(local) > r * r)
                continue;
            foreach (var rock in cell.rocks)
                if ((rock.position - local).sqrMagnitude <= r * r)
                    result.Add(rock);
        }
    }
}
