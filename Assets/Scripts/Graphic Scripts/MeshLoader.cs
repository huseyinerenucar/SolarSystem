using UnityEngine;
public class MeshLoader : MonoBehaviour
{
    public TextAsset loadFile;
    public Material mat;
    public bool useStaticBatching;
    public bool loadOnStart;
    public bool disableLoading;
    public bool addCollider;

    void Start()
    {
        if (loadOnStart)
            Load(loadFile, mat, transform, useStaticBatching);
    }

    public LoadInfo Load()
    {
        if (disableLoading)
            return default;

        return Load(loadFile, mat, transform, useStaticBatching, gameObject.layer, addCollider);
    }

    public static LoadInfo Load(TextAsset loadFile, Material material, Transform parent, bool useStaticBatching, int layer = 0, bool addCollider = false)
    {

        var sw = System.Diagnostics.Stopwatch.StartNew();
        LoadInfo info = new();

        MeshData[] meshData = MeshSerializer.BytesToMeshes(loadFile.bytes);

        GameObject[] allObjects = new GameObject[meshData.Length];

        for (int i = 0; i < meshData.Length; i++)
        {
            var renderObject = MeshHelper.CreateRendererObject(meshData[i].name, meshData[i], material, parent: parent, layer: layer);

            allObjects[i] = renderObject.gameObject;

            if (addCollider)
            {
                var collider = allObjects[i].AddComponent<MeshCollider>();
                collider.sharedMesh = renderObject.meshFilter.sharedMesh;
            }

            if (useStaticBatching)
                allObjects[i].isStatic = true;

            info.vertexCount += meshData[i].vertices.Length;
            info.numMeshes++;
        }

        if (useStaticBatching)
            StaticBatchingUtility.Combine(allObjects, parent.gameObject);

        info.loadDuration = sw.ElapsedMilliseconds;

        return info;
    }

    public struct LoadInfo
    {
        public int vertexCount;
        public int numMeshes;
        public long loadDuration;
    }
}