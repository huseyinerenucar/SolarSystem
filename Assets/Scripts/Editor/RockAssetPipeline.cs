using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Import settings for the rocks made by Tools/Blender/lunar_rock.py, and the menu
/// command that turns them into materials and a <see cref="RockLibrary"/>.
/// </summary>
public class RockAssetPipeline : AssetPostprocessor
{
    const string RockFolder = "Assets/Graphics/Rocks";
    const string MaterialFolder = RockFolder + "/Materials";
    const string LibraryPath = RockFolder + "/RockLibrary.asset";

    static bool IsRockAsset(string path) => path.Replace('\\', '/').StartsWith(RockFolder + "/");

    void OnPreprocessModel()
    {
        if (!IsRockAsset(assetPath))
            return;
        var importer = (ModelImporter)assetImporter;
        importer.materialImportMode = ModelImporterMaterialImportMode.None;
        importer.importAnimation = false;
        importer.importCameras = false;
        importer.importLights = false;
        importer.animationType = ModelImporterAnimationType.None;
        importer.useFileScale = true;
        importer.globalScale = 1f;
        importer.bakeAxisConversion = false;
        importer.importNormals = ModelImporterNormals.Import;
        importer.importTangents = ModelImporterTangents.CalculateMikk;
        importer.meshCompression = ModelImporterMeshCompression.Off;
        importer.isReadable = false;
        importer.addCollider = false;
    }

    void OnPreprocessTexture()
    {
        if (!IsRockAsset(assetPath))
            return;
        var importer = (TextureImporter)assetImporter;
        string name = Path.GetFileNameWithoutExtension(assetPath);
        importer.maxTextureSize = 1024;
        importer.mipmapEnabled = true;
        importer.streamingMipmaps = true;
        importer.anisoLevel = 4;
        if (name.EndsWith("_normal"))
        {
            importer.textureType = TextureImporterType.NormalMap;
        }
        else if (name.EndsWith("_ao"))
        {
            importer.textureType = TextureImporterType.Default;
            importer.sRGBTexture = false;
        }
        else
        {
            importer.textureType = TextureImporterType.Default;
            importer.sRGBTexture = true;
        }
    }

    [System.Serializable]
    class Sidecar
    {
        public int seed;
        public float erosion;
    }

    [MenuItem("Tools/Rocks/Build Rock Library")]
    public static void BuildLibrary()
    {
        if (!AssetDatabase.IsValidFolder(MaterialFolder))
            AssetDatabase.CreateFolder(RockFolder, "Materials");

        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        var variants = new System.Collections.Generic.List<RockLibrary.Variant>();

        foreach (string guid in AssetDatabase.FindAssets("t:Model", new[] { RockFolder }).OrderBy(g => AssetDatabase.GUIDToAssetPath(g)))
        {
            string modelPath = AssetDatabase.GUIDToAssetPath(guid);
            string name = Path.GetFileNameWithoutExtension(modelPath);
            string dir = Path.GetDirectoryName(modelPath).Replace('\\', '/');

            // LODs ordered from the most to the fewest triangles.
            Mesh[] lods = AssetDatabase.LoadAllAssetsAtPath(modelPath).OfType<Mesh>()
                .OrderByDescending(m => m.vertexCount).ToArray();
            if (lods.Length == 0)
            {
                Debug.LogWarning($"No mesh in {modelPath}");
                continue;
            }

            float erosion = 0f;
            string sidecarPath = $"{dir}/{name}.json";
            if (File.Exists(sidecarPath))
                erosion = JsonUtility.FromJson<Sidecar>(File.ReadAllText(sidecarPath)).erosion;

            string materialPath = $"{MaterialFolder}/{name}.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
            if (!material)
            {
                material = new Material(lit);
                AssetDatabase.CreateAsset(material, materialPath);
            }
            material.shader = lit;
            material.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>($"{dir}/{name}_albedo.png"));
            material.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>($"{dir}/{name}_normal.png"));
            material.SetTexture("_OcclusionMap", AssetDatabase.LoadAssetAtPath<Texture2D>($"{dir}/{name}_ao.png"));
            material.SetColor("_BaseColor", Color.white);
            material.SetFloat("_Smoothness", 0.08f);
            material.SetFloat("_Metallic", 0f);
            material.SetFloat("_OcclusionStrength", 1f);
            material.EnableKeyword("_NORMALMAP");
            material.EnableKeyword("_OCCLUSIONMAP");
            material.enableInstancing = true;
            EditorUtility.SetDirty(material);

            variants.Add(new RockLibrary.Variant { name = name, erosion = erosion, lods = lods, material = material });
        }

        var library = AssetDatabase.LoadAssetAtPath<RockLibrary>(LibraryPath);
        if (!library)
        {
            library = ScriptableObject.CreateInstance<RockLibrary>();
            AssetDatabase.CreateAsset(library, LibraryPath);
        }
        library.variants = variants.ToArray();
        EditorUtility.SetDirty(library);
        AssetDatabase.SaveAssets();
        Debug.Log($"Rock library: {variants.Count} variants, {variants.Count(v => v.erosion >= 0.5f)} eroded.");
    }
}
