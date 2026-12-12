using UnityEngine;

/// <summary>
/// Finds where a ray from the centre of a closed planet mesh meets its surface.
/// Triangles are indexed in a cube-sphere bucket grid, so a query tests only the
/// few hundred triangles around the ray. Works on the rendered terrain mesh, so
/// objects placed with it sit on what the player sees.
/// </summary>
public sealed class MeshSurfaceSampler
{
    readonly Vector3[] vertices;
    readonly int[] triangles;
    readonly int resolution;
    readonly int[] bucketStart;
    readonly int[] bucketItems;
    readonly int[] visited = new int[25];

    public MeshSurfaceSampler(Mesh mesh, int resolution = 96)
    {
        vertices = mesh.vertices;
        triangles = mesh.triangles;
        this.resolution = resolution;

        int bucketCount = 6 * resolution * resolution;
        int triangleCount = triangles.Length / 3;
        var keys = new int[triangles.Length];
        for (int k = 0; k < triangles.Length; k++)
            keys[k] = Bucket(vertices[triangles[k]]);

        var counts = new int[bucketCount + 1];
        for (int t = 0; t < triangleCount; t++)
        {
            int k0 = keys[3 * t], k1 = keys[3 * t + 1], k2 = keys[3 * t + 2];
            counts[k0]++;
            if (k1 != k0) counts[k1]++;
            if (k2 != k0 && k2 != k1) counts[k2]++;
        }

        bucketStart = new int[bucketCount + 1];
        for (int b = 0; b < bucketCount; b++)
            bucketStart[b + 1] = bucketStart[b] + counts[b];

        bucketItems = new int[bucketStart[bucketCount]];
        var fill = new int[bucketCount];
        for (int t = 0; t < triangleCount; t++)
        {
            int k0 = keys[3 * t], k1 = keys[3 * t + 1], k2 = keys[3 * t + 2];
            bucketItems[bucketStart[k0] + fill[k0]++] = t;
            if (k1 != k0) bucketItems[bucketStart[k1] + fill[k1]++] = t;
            if (k2 != k0 && k2 != k1) bucketItems[bucketStart[k2] + fill[k2]++] = t;
        }
    }

    int Bucket(Vector3 p)
    {
        CubeSphereGrid.CellOf(p, resolution, out int face, out int i, out int j);
        return (face * resolution + i) * resolution + j;
    }

    /// <summary>
    /// Surface point and outward face normal along dir, in the mesh's local space.
    /// </summary>
    public bool Raycast(Vector3 dir, out Vector3 point, out Vector3 normal)
    {
        dir.Normalize();
        CubeSphereGrid.Tangents(dir, out Vector3 t1, out Vector3 t2);
        // Sample a 5x5 neighbourhood at half the bucket size, so no bucket that holds
        // a vertex of the triangle under the ray is skipped, even where buckets shrink.
        float step = Mathf.PI * 0.25f / resolution;

        float best = float.MaxValue;
        point = default;
        normal = dir;
        int visitedCount = 0;

        for (int di = -2; di <= 2; di++)
        {
            for (int dj = -2; dj <= 2; dj++)
            {
                int bucket = Bucket(dir + (di * t1 + dj * t2) * step);
                bool seen = false;
                for (int v = 0; v < visitedCount; v++)
                    if (visited[v] == bucket) { seen = true; break; }
                if (seen)
                    continue;
                visited[visitedCount++] = bucket;

                for (int k = bucketStart[bucket]; k < bucketStart[bucket + 1]; k++)
                {
                    int tri = bucketItems[k] * 3;
                    if (IntersectFromOrigin(dir, vertices[triangles[tri]], vertices[triangles[tri + 1]],
                            vertices[triangles[tri + 2]], out float t, out Vector3 n) && t < best)
                    {
                        best = t;
                        normal = n;
                    }
                }
            }
        }

        if (best == float.MaxValue)
            return false;

        point = dir * best;
        if (Vector3.Dot(normal, dir) < 0f)
            normal = -normal;
        return true;
    }

    // Moller-Trumbore with the ray starting at the planet centre.
    static bool IntersectFromOrigin(Vector3 dir, Vector3 v0, Vector3 v1, Vector3 v2, out float t, out Vector3 normal)
    {
        const float tolerance = 1e-5f;
        t = 0f;
        normal = default;
        Vector3 e1 = v1 - v0;
        Vector3 e2 = v2 - v0;
        Vector3 p = Vector3.Cross(dir, e2);
        float det = Vector3.Dot(e1, p);
        if (Mathf.Abs(det) < 1e-14f)
            return false;
        float inv = 1f / det;
        Vector3 s = -v0;
        float u = Vector3.Dot(s, p) * inv;
        if (u < -tolerance || u > 1f + tolerance)
            return false;
        Vector3 q = Vector3.Cross(s, e1);
        float w = Vector3.Dot(dir, q) * inv;
        if (w < -tolerance || u + w > 1f + tolerance)
            return false;
        t = Vector3.Dot(e2, q) * inv;
        if (t <= 0f)
            return false;
        normal = Vector3.Cross(e1, e2).normalized;
        return true;
    }
}
