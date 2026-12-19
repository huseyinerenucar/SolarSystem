using UnityEngine;
public class MeshLoader : MonoBehaviour
{
    public TextAsset loadFile;
    public Material mat;
    public bool useStaticBatching;
    public bool loadOnStart;
    public bool disableLoading;
    public bool addCollider;
    [Tooltip("Scales the heights above the lowest vertex (sea level). 1 keeps the baked relief. Earth's baked terrain is about 20 times too tall for its radius (highest point 2.7% of the radius; the real Everest is 0.14%), which would put its mountains above the atmosphere.")]
    public float reliefScale = 1f;

    void Start()
    {
        if (loadOnStart)
            Load(loadFile, mat, transform, useStaticBatching, reliefScale: reliefScale);
    }

    public LoadInfo Load()
    {
        if (disableLoading)
            return default;

        return Load(loadFile, mat, transform, useStaticBatching, gameObject.layer, addCollider, reliefScale);
    }

    public static LoadInfo Load(TextAsset loadFile, Material material, Transform parent, bool useStaticBatching, int layer = 0, bool addCollider = false, float reliefScale = 1f)
    {

        var sw = System.Diagnostics.Stopwatch.StartNew();
        LoadInfo info = new();

        MeshData[] meshData = MeshSerializer.BytesToMeshes(loadFile.bytes);

        if (reliefScale != 1f)
            ScaleRelief(meshData, reliefScale);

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

    // Heights are measured from the lowest vertex of the file: the coast, at sea level.
    static void ScaleRelief(MeshData[] meshData, float scale)
    {
        float seaLevel = float.MaxValue;
        foreach (var data in meshData)
            foreach (var vertex in data.vertices)
                seaLevel = Mathf.Min(seaLevel, vertex.magnitude);
        foreach (var data in meshData)
        {
            var vertices = data.vertices;
            for (int i = 0; i < vertices.Length; i++)
            {
                float radius = vertices[i].magnitude;
                vertices[i] *= (seaLevel + (radius - seaLevel) * scale) / radius;
            }
        }
    }

    public struct LoadInfo
    {
        public int vertexCount;
        public int numMeshes;
        public long loadDuration;
    }
}