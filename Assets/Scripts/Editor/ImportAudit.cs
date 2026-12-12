using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Checks imported models and textures for the usual import mistakes: wrong scale (centimetres
/// for metres), a pivot far from the mesh, broken or missing LODs, generated or visible
/// collision meshes, and colour/data textures with the wrong colour space or type.
///
/// It only reports: each import logs a warning per problem, and Tools > Assets > Audit Imports
/// checks the whole project. Folder pipelines such as <see cref="RockAssetPipeline"/> set
/// the settings; this catches what they do not cover. The rules are pure functions,
/// tested in ImportAuditTests.
/// </summary>
public class ImportAudit : AssetPostprocessor
{
    /// <summary>Largest sensible model extent, metres. A rover part or a building is far smaller.</summary>
    public const float MaxExtent = 500f;
    /// <summary>Smallest sensible model extent, metres; smaller usually means metres read as centimetres.</summary>
    public const float MinExtent = 0.01f;
    /// <summary>Triangles above which a model should have LODs.</summary>
    public const int LodTriangles = 50000;

    static readonly Regex LodName = new(@"_LOD(\d+)$", RegexOptions.IgnoreCase);
    static readonly Regex CollisionName = new(@"(^UCX_|^UBX_|^USP_|_COL\d*$|_collider$)", RegexOptions.IgnoreCase);
    static readonly string[] NormalSuffixes = { "_normal", "_normals", "_nrm", "_n" };
    static readonly string[] DataSuffixes = { "_ao", "_rough", "_roughness", "_metal", "_metallic", "_mask", "_height", "_disp", "_displacement", "_smoothness", "_spec" };
    static readonly string[] ColourSuffixes = { "_albedo", "_basecolor", "_basecolour", "_diffuse", "_color", "_colour" };

    // ---- Rules ----------------------------------------------------------------------------

    /// <summary>A mesh of a model, as the rules see it.</summary>
    public struct MeshInfo
    {
        public string name;
        public Bounds bounds; // model space
        public int triangles;
        public bool rendered;
    }

    public static List<string> CheckModel(IReadOnlyList<MeshInfo> meshes, bool generatesColliders)
    {
        var problems = new List<string>();
        if (generatesColliders)
            problems.Add("'Generate Colliders' is on: it adds a MeshCollider per mesh. Use simple colliders or a _COL mesh.");
        var visible = meshes.Where(m => !CollisionName.IsMatch(m.name)).ToList();
        foreach (MeshInfo m in meshes)
            if (CollisionName.IsMatch(m.name) && m.rendered)
                problems.Add($"Collision mesh '{m.name}' has a renderer: it will be drawn.");
        if (visible.Count == 0)
            return problems;

        Bounds all = visible[0].bounds;
        foreach (MeshInfo m in visible)
            all.Encapsulate(m.bounds);
        float extent = Mathf.Max(all.size.x, all.size.y, all.size.z);
        if (extent > MaxExtent)
            problems.Add($"Scale: {extent:G3} m across. Exported in centimetres, or a missing scale factor?");
        else if (extent < MinExtent)
            problems.Add($"Scale: {extent * 1000:G3} mm across. Exported in metres but read as centimetres?");

        // The pivot should be inside or next to the model, not metres away.
        float gap = Mathf.Sqrt(all.SqrDistance(Vector3.zero));
        if (extent > 0 && gap > 0.25f * extent)
            problems.Add($"Pivot is {gap:G3} m outside the model ({extent:G3} m across): apply transforms before export.");

        // LODs: named _LOD0.._LODn without gaps, each lighter than the one before. A mesh named
        // like the LODs without the suffix (Rock_001 next to Rock_001_LOD1) is LOD0.
        var lods = new SortedDictionary<int, int>();
        var lodBases = new HashSet<string>();
        foreach (MeshInfo m in visible)
        {
            Match match = LodName.Match(m.name);
            if (match.Success)
            {
                int level = int.Parse(match.Groups[1].Value);
                lods.TryGetValue(level, out int t);
                lods[level] = t + m.triangles;
                lodBases.Add(m.name.Substring(0, match.Index));
            }
        }
        if (lods.Count > 0 && !lods.ContainsKey(0))
            foreach (MeshInfo m in visible)
                if (lodBases.Contains(m.name))
                {
                    lods.TryGetValue(0, out int t);
                    lods[0] = t + m.triangles;
                }
        if (lods.Count > 0)
        {
            int expected = 0, previous = int.MaxValue;
            foreach (KeyValuePair<int, int> lod in lods)
            {
                if (lod.Key != expected)
                {
                    problems.Add($"LOD{expected} is missing (levels {string.Join(", ", lods.Keys)}).");
                    break;
                }
                if (lod.Value >= previous)
                    problems.Add($"LOD{lod.Key} has {lod.Value} triangles, not fewer than LOD{lod.Key - 1} ({previous}).");
                previous = lod.Value;
                expected++;
            }
        }
        else
        {
            int triangles = visible.Sum(m => m.triangles);
            if (triangles > LodTriangles)
                problems.Add($"{triangles} triangles and no LODs (name meshes _LOD0, _LOD1, ...).");
        }
        return problems;
    }

    public enum TextureRole { Unknown, Colour, Data, Normal }

    /// <summary>The role a texture's name or folder gives it.</summary>
    public static TextureRole RoleOf(string assetPath)
    {
        string path = assetPath.Replace('\\', '/');
        string name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        if (NormalSuffixes.Any(s => name.EndsWith(s)) || path.Contains("/NormalMaps/"))
            return TextureRole.Normal;
        if (DataSuffixes.Any(s => name.EndsWith(s)))
            return TextureRole.Data;
        if (ColourSuffixes.Any(s => name.EndsWith(s)))
            return TextureRole.Colour;
        return TextureRole.Unknown;
    }

    public static List<string> CheckTexture(TextureRole role, TextureImporterType type, bool sRGB)
    {
        var problems = new List<string>();
        switch (role)
        {
            case TextureRole.Normal when type != TextureImporterType.NormalMap:
                problems.Add($"Normal map imported as {type}: set Texture Type to Normal map.");
                break;
            case TextureRole.Data when sRGB:
                problems.Add("Data texture (AO, roughness, mask, height) imported as sRGB: turn sRGB off.");
                break;
            case TextureRole.Colour when !sRGB && type == TextureImporterType.Default:
                problems.Add("Colour texture imported as linear: turn sRGB on.");
                break;
        }
        return problems;
    }

    // ---- Import hooks ---------------------------------------------------------------------

    static bool InProject(string path) => path.Replace('\\', '/').StartsWith("Assets/") && !path.Contains("/Plugins/") && !path.Contains("/TextMesh Pro/");

    void OnPostprocessModel(GameObject root)
    {
        if (!InProject(assetPath))
            return;
        Report(assetPath, CheckModel(Meshes(root), ((ModelImporter)assetImporter).addCollider));
    }

    void OnPostprocessTexture(Texture2D texture)
    {
        if (!InProject(assetPath))
            return;
        var importer = (TextureImporter)assetImporter;
        Report(assetPath, CheckTexture(RoleOf(assetPath), importer.textureType, importer.sRGBTexture));
    }

    static List<MeshInfo> Meshes(GameObject root)
    {
        var meshes = new List<MeshInfo>();
        Matrix4x4 toRoot = root.transform.worldToLocalMatrix;
        foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>(true))
        {
            Mesh mesh = filter.sharedMesh;
            if (mesh == null)
                continue;
            meshes.Add(new MeshInfo
            {
                name = filter.name,
                bounds = Transform(toRoot * filter.transform.localToWorldMatrix, mesh.bounds),
                triangles = Triangles(mesh),
                rendered = filter.TryGetComponent(out MeshRenderer renderer) && renderer.enabled,
            });
        }
        foreach (SkinnedMeshRenderer skinned in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            if (skinned.sharedMesh != null)
                meshes.Add(new MeshInfo
                {
                    name = skinned.name,
                    bounds = Transform(toRoot * skinned.transform.localToWorldMatrix, skinned.sharedMesh.bounds),
                    triangles = Triangles(skinned.sharedMesh),
                    rendered = skinned.enabled,
                });
        return meshes;
    }

    static int Triangles(Mesh mesh)
    {
        long indices = 0;
        for (int i = 0; i < mesh.subMeshCount; i++)
            indices += mesh.GetIndexCount(i);
        return (int)(indices / 3);
    }

    static Bounds Transform(Matrix4x4 m, Bounds b)
    {
        var result = new Bounds(m.MultiplyPoint3x4(b.center), Vector3.zero);
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) != 0 ? 1 : -1, (i & 2) != 0 ? 1 : -1, (i & 4) != 0 ? 1 : -1));
            result.Encapsulate(m.MultiplyPoint3x4(corner));
        }
        return result;
    }

    static void Report(string path, List<string> problems)
    {
        foreach (string problem in problems)
            Debug.LogWarning($"Import audit: {path}: {problem}", AssetDatabase.LoadMainAssetAtPath(path));
    }

    // ---- Project audit --------------------------------------------------------------------

    /// <summary>Every problem in the project's models and textures (Plugins and TextMesh Pro left out).</summary>
    public static List<(string path, string problem)> AuditProject(string folder = "Assets")
    {
        var found = new List<(string, string)>();
        foreach (string guid in AssetDatabase.FindAssets("t:Model", new[] { folder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!InProject(path) || AssetImporter.GetAtPath(path) is not ModelImporter importer)
                continue;
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (root == null)
                continue;
            foreach (string p in CheckModel(Meshes(root), importer.addCollider))
                found.Add((path, p));
        }
        foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", new[] { folder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!InProject(path) || AssetImporter.GetAtPath(path) is not TextureImporter importer)
                continue;
            foreach (string p in CheckTexture(RoleOf(path), importer.textureType, importer.sRGBTexture))
                found.Add((path, p));
        }
        return found;
    }

    [MenuItem("Tools/Assets/Audit Imports")]
    static void AuditMenu()
    {
        List<(string path, string problem)> found = AuditProject();
        var report = new StringBuilder($"Import audit: {found.Count} problem(s).\n");
        foreach ((string path, string problem) in found)
            report.AppendLine($"{path}: {problem}");
        if (found.Count == 0)
            Debug.Log(report.ToString());
        else
            Debug.LogWarning(report.ToString());
    }
}
