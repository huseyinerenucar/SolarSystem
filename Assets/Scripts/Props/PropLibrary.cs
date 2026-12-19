using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The baked game props (Tools/Blender/props.py): one mesh and one SolarSystem/Vehicle material
/// per key, built by Tools > Props > Build Prop Library from Assets/Graphics/Props. Props are
/// looks only: colliders, mass and the shapes that layout rules test stay primitives, and code
/// that draws a prop falls back to its primitives when the library or the key is missing.
/// </summary>
[CreateAssetMenu(menuName = "Solar System/Prop Library")]
public class PropLibrary : ScriptableObject
{
    public const string ResourcePath = "PropLibrary";

    [Serializable]
    public struct Entry
    {
        public string key;
        public Mesh mesh;
        public Material material;

        /// <summary>
        /// For a sliced prop, the box (m) it was modelled to, centred on its origin; zero for
        /// a prop that only scales. Its mesh is readable.
        /// </summary>
        public Vector3 nominal;

        /// <summary>How deep (m) its ends, edges and corners reach in from the nominal box.</summary>
        public float border;

        public readonly bool Sliced => nominal.x > 0f && nominal.y > 0f && nominal.z > 0f;
    }

    public List<Entry> entries = new();

    static PropLibrary main;
    static bool searched;
    static readonly Dictionary<(string, Vector3Int), Mesh> slicedMeshes = new();
    Dictionary<string, Entry> byKey;

    /// <summary>The game's library (a Resources asset), or null before it is built.</summary>
    public static PropLibrary Main
    {
        get
        {
            if (main == null && !searched)
            {
                main = Resources.Load<PropLibrary>(ResourcePath);
                searched = true;
            }
            return main;
        }
    }

    /// <summary>Look the library up again (after it was built or rebuilt).</summary>
    public static void Forget()
    {
        main = null;
        searched = false;
        slicedMeshes.Clear();
    }

    void OnEnable() => byKey = null;
    void OnValidate() => byKey = null;

    public bool TryGet(string key, out Entry entry)
    {
        if (byKey == null)
        {
            byKey = new Dictionary<string, Entry>();
            foreach (Entry e in entries)
                if (!string.IsNullOrEmpty(e.key) && e.mesh != null && e.material != null)
                    byKey[e.key] = e;
        }
        entry = default;
        return !string.IsNullOrEmpty(key) && byKey.TryGetValue(key, out entry);
    }

    /// <summary>Is the prop available?</summary>
    public static bool Has(string key) => Main != null && Main.TryGet(key, out _);

    /// <summary>Is the prop available and fitted to a size by slicing (<see cref="PlaceSliced"/>)?</summary>
    public static bool IsSliced(string key) => Main != null && Main.TryGet(key, out Entry e) && e.Sliced;

    /// <summary>
    /// Put the prop under the parent at a local pose and scale; null if it is missing. It has no
    /// collider and casts and receives shadows.
    /// </summary>
    public static GameObject Place(Transform parent, string key, Vector3 position, Quaternion rotation, Vector3 scale)
    {
        if (Main == null || !Main.TryGet(key, out Entry e))
            return null;
        var go = new GameObject(key);
        go.layer = parent != null ? parent.gameObject.layer : 0;
        go.transform.SetParent(parent, false);
        go.transform.SetLocalPositionAndRotation(position, rotation);
        go.transform.localScale = scale;
        go.AddComponent<MeshFilter>().sharedMesh = e.mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = e.material;
        return go;
    }

    public static GameObject Place(Transform parent, string key) => Place(parent, key, Vector3.zero, Quaternion.identity, Vector3.one);

    /// <summary>
    /// The mesh <see cref="PlaceSliced"/> would draw for a size, with the scale to draw it at, for
    /// drawing without a GameObject (the garage's preview). A prop that is not sliced comes at
    /// its own size. False if the prop is missing.
    /// </summary>
    public static bool TryGetFitted(string key, Vector3 size, out Mesh mesh, out Vector3 scale)
    {
        mesh = null;
        scale = Vector3.one;
        if (Main == null || !Main.TryGet(key, out Entry e))
            return false;
        mesh = e.mesh;
        if (!e.Sliced)
            return true;
        if (e.mesh.isReadable)
        {
            mesh = SlicedMesh(e, size);
            return true;
        }
        Vector3 n = e.nominal;
        scale = new Vector3(size.x / Mathf.Max(n.x, 1e-4f), size.y / Mathf.Max(n.y, 1e-4f), size.z / Mathf.Max(n.z, 1e-4f));
        return true;
    }

    /// <summary>
    /// Put a sliced prop under the parent, fitted to a box of the given size (m) centred on the
    /// local position, like a 3D nine-slice: what lies within the border of the nominal box
    /// keeps its size and moves with its face, and only the middle stretches. A prop without
    /// slicing data is scaled instead. Null if it is missing.
    /// </summary>
    public static GameObject PlaceSliced(Transform parent, string key, Vector3 position, Quaternion rotation, Vector3 size)
    {
        if (Main == null || !Main.TryGet(key, out Entry e))
            return null;
        if (!e.Sliced || !e.mesh.isReadable)
        {
            Vector3 n = e.Sliced ? e.nominal : e.mesh.bounds.size;
            return Place(parent, key, position, rotation,
                new Vector3(size.x / Mathf.Max(n.x, 1e-4f), size.y / Mathf.Max(n.y, 1e-4f), size.z / Mathf.Max(n.z, 1e-4f)));
        }
        GameObject go = Place(parent, key, position, rotation, Vector3.one);
        go.GetComponent<MeshFilter>().sharedMesh = SlicedMesh(e, size);
        return go;
    }

    /// <summary>
    /// Where a coordinate c of a box with half size h0 goes when the box gets half size h and
    /// keeps a border b at each end, and how much the axis is stretched there.
    /// </summary>
    public static float Slice(float c, float h0, float h, float b, out float stretch)
    {
        b = Mathf.Min(b, 0.45f * h0, 0.45f * h);
        float a = Mathf.Abs(c);
        if (a > h0 - b)
        {
            stretch = 1f;
            return Mathf.Sign(c) * (h - (h0 - a));
        }
        stretch = (h - b) / (h0 - b);
        return c * stretch;
    }

    static Mesh SlicedMesh(Entry e, Vector3 size)
    {
        var id = (e.key, Vector3Int.RoundToInt(size * 1000f));
        if (slicedMeshes.TryGetValue(id, out Mesh cached) && cached != null)
            return cached;

        Mesh mesh = Instantiate(e.mesh);
        mesh.name = $"{e.key} {size.x:0.###}x{size.y:0.###}x{size.z:0.###}";
        Vector3[] v = mesh.vertices;
        Vector3[] n = mesh.normals;
        Vector4[] t = mesh.tangents;
        Vector3 h0 = e.nominal * 0.5f, h = size * 0.5f;
        for (int i = 0; i < v.Length; i++)
        {
            Vector3 p = v[i], s;
            p.x = Slice(p.x, h0.x, h.x, e.border, out s.x);
            p.y = Slice(p.y, h0.y, h.y, e.border, out s.y);
            p.z = Slice(p.z, h0.z, h.z, e.border, out s.z);
            v[i] = p;
            // Normals take the inverse stretch, tangents the stretch.
            if (n.Length == v.Length)
                n[i] = new Vector3(n[i].x / s.x, n[i].y / s.y, n[i].z / s.z).normalized;
            if (t.Length == v.Length)
            {
                Vector3 d = new Vector3(t[i].x * s.x, t[i].y * s.y, t[i].z * s.z).normalized;
                t[i] = new Vector4(d.x, d.y, d.z, t[i].w);
            }
        }
        mesh.vertices = v;
        if (n.Length == v.Length)
            mesh.normals = n;
        if (t.Length == v.Length)
            mesh.tangents = t;
        mesh.RecalculateBounds();
        mesh.UploadMeshData(true);
        slicedMeshes[id] = mesh;
        return mesh;
    }

    /// <summary>
    /// Take the drawing off a primitive whose prop draws it instead, keeping its collider.
    /// Destroyed, not disabled: <see cref="InterpolatedBody"/> copies disabled renderers too.
    /// </summary>
    public static void Unrender(GameObject go)
    {
        if (go.TryGetComponent(out MeshRenderer r))
            DestroyImmediate(r);
        if (go.TryGetComponent(out MeshFilter f))
            DestroyImmediate(f);
    }
}
