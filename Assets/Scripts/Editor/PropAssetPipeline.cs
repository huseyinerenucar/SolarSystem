using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Import settings for the props made by Tools/Blender/props.py (one folder per prop under
/// Assets/Graphics/Props: Name.fbx, Name_Albedo.png, Name_Normal.png, Name_Mask.png), and the
/// menu command that makes their SolarSystem/Vehicle materials and the <see cref="PropLibrary"/>.
/// </summary>
public class PropAssetPipeline : AssetPostprocessor
{
    const string PropFolder = "Assets/Graphics/Props";
    const string LibraryPath = PropFolder + "/Resources/" + PropLibrary.ResourcePath + ".asset";

    static bool IsProp(string path) => path.Replace('\\', '/').StartsWith(PropFolder + "/");

    void OnPreprocessModel()
    {
        if (!IsProp(assetPath))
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
        // The bake used these normals; recomputed ones would not match the normal map.
        importer.importNormals = ModelImporterNormals.Import;
        importer.importTangents = ModelImporterTangents.CalculateMikk;
        importer.meshCompression = ModelImporterMeshCompression.Off;
        // Sliced props (with a Name.json beside them) are deformed on the CPU per size.
        importer.isReadable = File.Exists(Path.ChangeExtension(assetPath, ".json"));
        importer.addCollider = false;
    }

    void OnPreprocessTexture()
    {
        if (!IsProp(assetPath))
            return;
        var importer = (TextureImporter)assetImporter;
        string name = Path.GetFileNameWithoutExtension(assetPath).ToLowerInvariant();
        importer.mipmapEnabled = true;
        importer.streamingMipmaps = true;
        importer.anisoLevel = 8;
        importer.textureCompression = TextureImporterCompression.CompressedHQ;
        if (name.EndsWith("_normal"))
            importer.textureType = TextureImporterType.NormalMap;
        else
        {
            importer.textureType = TextureImporterType.Default;
            // The mask holds data (metallic, occlusion, smoothness), not colour.
            importer.sRGBTexture = !name.EndsWith("_mask");
        }
    }

    [System.Serializable]
    struct Slicing
    {
        public float[] nominal;
        public float border;
    }

    [MenuItem("Tools/Props/Build Prop Library")]
    public static void BuildLibrary()
    {
        Shader shader = Shader.Find("SolarSystem/Vehicle");
        var entries = new List<PropLibrary.Entry>();
        foreach (string guid in AssetDatabase.FindAssets("t:Model", new[] { PropFolder }).OrderBy(AssetDatabase.GUIDToAssetPath))
        {
            string modelPath = AssetDatabase.GUIDToAssetPath(guid);
            string name = Path.GetFileNameWithoutExtension(modelPath);
            string dir = Path.GetDirectoryName(modelPath).Replace('\\', '/');
            Mesh mesh = AssetDatabase.LoadAllAssetsAtPath(modelPath).OfType<Mesh>().OrderByDescending(m => m.vertexCount).FirstOrDefault();
            if (mesh == null)
            {
                Debug.LogWarning($"Prop library: no mesh in {modelPath}");
                continue;
            }

            string materialPath = $"{dir}/{name}.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
            if (material == null)
            {
                material = new Material(shader);
                AssetDatabase.CreateAsset(material, materialPath);
            }
            material.shader = shader;
            var normal = AssetDatabase.LoadAssetAtPath<Texture2D>($"{dir}/{name}_Normal.png");
            material.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>($"{dir}/{name}_Albedo.png"));
            material.SetTexture("_BumpMap", normal);
            material.SetTexture("_MaskMap", AssetDatabase.LoadAssetAtPath<Texture2D>($"{dir}/{name}_Mask.png"));
            // The maps hold the values; these only scale them.
            material.SetColor("_BaseColor", Color.white);
            material.SetFloat("_Metallic", 1f);
            material.SetFloat("_Smoothness", 1f);
            material.SetFloat("_BumpScale", 1f);
            material.SetFloat("_OcclusionStrength", 1f);
            if (normal != null)
                material.EnableKeyword("_NORMALMAP");
            else
                material.DisableKeyword("_NORMALMAP");
            material.enableInstancing = true;
            EditorUtility.SetDirty(material);
            var entry = new PropLibrary.Entry { key = name, mesh = mesh, material = material };
            var sidecar = AssetDatabase.LoadAssetAtPath<TextAsset>($"{dir}/{name}.json");
            if (sidecar != null)
            {
                var slicing = JsonUtility.FromJson<Slicing>(sidecar.text);
                if (slicing.nominal != null && slicing.nominal.Length == 3)
                {
                    entry.nominal = new Vector3(slicing.nominal[0], slicing.nominal[1], slicing.nominal[2]);
                    entry.border = slicing.border;
                }
                if (!mesh.isReadable)
                    Debug.LogWarning($"Prop library: {name} is sliced but its mesh is not readable; reimport {modelPath}.");
            }
            entries.Add(entry);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(LibraryPath));
        AssetDatabase.Refresh();
        var library = AssetDatabase.LoadAssetAtPath<PropLibrary>(LibraryPath);
        if (library == null)
        {
            library = ScriptableObject.CreateInstance<PropLibrary>();
            AssetDatabase.CreateAsset(library, LibraryPath);
        }
        library.entries = entries;
        EditorUtility.SetDirty(library);
        AssetDatabase.SaveAssets();
        PropLibrary.Forget();
        Debug.Log($"Prop library: {entries.Count} props ({string.Join(", ", entries.Select(e => e.key))}).");
    }
}
