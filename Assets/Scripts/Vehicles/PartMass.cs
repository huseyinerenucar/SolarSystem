using UnityEngine;

/// <summary>
/// Mass of one rigid part of a compound body (a chassis segment, a tank, secured cargo). The
/// parts' colliders are children of one rigidbody; <see cref="Recompute"/> sets that body's
/// mass, centre of mass and inertia from them, because Unity spreads mass over colliders by
/// volume and cannot weigh one part more than another.
///
/// Rigid modules are merged into one body rather than joined: see stage 1.4 in
/// docs/yol-haritasi.md for the measured joint error at high mass ratios.
/// </summary>
public class PartMass : MonoBehaviour
{
    [Min(0f)] public float mass = 10f;
    [Tooltip("Optional: mass, centre of mass and inertia come from here instead of the collider.")]
    public PartDefinition definition;
    [Tooltip("Parts with a BoxCollider: centre of mass from the box's centre, in the part's axes, m (cargo whose mass is off-centre).")]
    public Vector3 centreOffset;

    /// <summary>The definition's mass if there is one, else <see cref="mass"/>.</summary>
    public float Mass => definition != null ? (float)definition.Mass : mass;

    /// <summary>
    /// Set <paramref name="body"/>'s mass properties from every enabled <see cref="PartMass"/>
    /// under it. A part with a <see cref="definition"/> has that definition's mass properties (its
    /// transform must be unscaled), one with a BoxCollider is a solid box (its centre of mass moved
    /// by <see cref="centreOffset"/>, its inertia still the uniform box's); any other part is a
    /// point mass at its transform. Parts under a nested body of their own (a jointed arm) belong
    /// to that body and are left out. Call after adding, removing or moving parts.
    /// </summary>
    public static void Recompute(Rigidbody body)
    {
        PartMass[] parts = System.Array.FindAll(body.GetComponentsInChildren<PartMass>(), p => OwnBody(p.transform) == body.transform);
        Transform root = body.transform;
        Quaternion rootInverse = Quaternion.Inverse(root.rotation);

        float total = 0f;
        Vector3 weighted = Vector3.zero;
        var centres = new Vector3[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            PartMass part = parts[i];
            var box = part.GetComponent<BoxCollider>();
            Vector3 world = part.definition != null ? part.transform.TransformPoint(part.definition.CentreOfMass.ToVector3())
                : box != null ? part.transform.TransformPoint(box.center + part.centreOffset) : part.transform.position;
            centres[i] = root.InverseTransformPoint(world);
            total += part.Mass;
            weighted += part.Mass * centres[i];
        }
        if (total <= 0f)
            return;
        Vector3 com = weighted / total;

        // Inertia tensor about the centre of mass, in the body's axes.
        var tensor = new float[3, 3];
        for (int i = 0; i < parts.Length; i++)
        {
            PartMass part = parts[i];
            float m = part.Mass;
            var box = part.GetComponent<BoxCollider>();
            if (box != null || part.definition != null)
            {
                Vector3 own = part.definition != null ? part.definition.Inertia.ToVector3() : SolidBox(box, m);
                Matrix4x4 r = Matrix4x4.Rotate(rootInverse * part.transform.rotation);
                for (int a = 0; a < 3; a++)
                    for (int b = 0; b < 3; b++)
                        tensor[a, b] += r[a, 0] * own.x * r[b, 0] + r[a, 1] * own.y * r[b, 1] + r[a, 2] * own.z * r[b, 2];
            }
            Vector3 d = centres[i] - com;
            float d2 = d.sqrMagnitude;
            for (int a = 0; a < 3; a++)
                for (int b = 0; b < 3; b++)
                    tensor[a, b] += m * ((a == b ? d2 : 0f) - d[a] * d[b]);
        }

        Diagonalize(tensor, out Vector3 principal, out Quaternion axes);
        body.mass = total;
        body.centerOfMass = com;
        body.inertiaTensor = Vector3.Max(principal, Vector3.one * 1e-4f);
        body.inertiaTensorRotation = axes;
    }

    /// <summary>The nearest object at or above <paramref name="t"/> with a Rigidbody or an ArticulationBody.</summary>
    static Transform OwnBody(Transform t)
    {
        for (; t != null; t = t.parent)
            if (t.TryGetComponent(out Rigidbody _) || t.TryGetComponent(out ArticulationBody _))
                return t;
        return null;
    }

    static Vector3 SolidBox(BoxCollider box, float m)
    {
        Vector3 size = Vector3.Scale(box.size, box.transform.lossyScale);
        float x2 = size.x * size.x, y2 = size.y * size.y, z2 = size.z * size.z;
        return new(m / 12f * (y2 + z2), m / 12f * (x2 + z2), m / 12f * (x2 + y2));
    }

    /// <summary>
    /// Principal moments and axes of a symmetric 3×3 tensor (cyclic Jacobi rotations).
    /// <paramref name="axes"/> turns the principal axes into the tensor's axes.
    /// </summary>
    public static void Diagonalize(float[,] tensor, out Vector3 principal, out Quaternion axes)
    {
        var a = (float[,])tensor.Clone();
        var v = new float[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
        for (int sweep = 0; sweep < 32; sweep++)
        {
            float off = Mathf.Abs(a[0, 1]) + Mathf.Abs(a[0, 2]) + Mathf.Abs(a[1, 2]);
            if (off < 1e-9f * (Mathf.Abs(a[0, 0]) + Mathf.Abs(a[1, 1]) + Mathf.Abs(a[2, 2]) + 1e-12f))
                break;
            for (int p = 0; p < 2; p++)
                for (int q = p + 1; q < 3; q++)
                {
                    if (Mathf.Abs(a[p, q]) < 1e-20f)
                        continue;
                    float theta = (a[q, q] - a[p, p]) / (2f * a[p, q]);
                    float t = Mathf.Sign(theta) / (Mathf.Abs(theta) + Mathf.Sqrt(theta * theta + 1f));
                    if (theta == 0f)
                        t = 1f;
                    float c = 1f / Mathf.Sqrt(t * t + 1f), s = t * c;
                    for (int k = 0; k < 3; k++)
                    {
                        float akp = a[k, p], akq = a[k, q];
                        a[k, p] = c * akp - s * akq;
                        a[k, q] = s * akp + c * akq;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        float apk = a[p, k], aqk = a[q, k];
                        a[p, k] = c * apk - s * aqk;
                        a[q, k] = s * apk + c * aqk;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        float vkp = v[k, p], vkq = v[k, q];
                        v[k, p] = c * vkp - s * vkq;
                        v[k, q] = s * vkp + c * vkq;
                    }
                }
        }

        Vector3 x = new(v[0, 0], v[1, 0], v[2, 0]);
        Vector3 y = new(v[0, 1], v[1, 1], v[2, 1]);
        Vector3 z = Vector3.Cross(x, y);
        principal = new Vector3(a[0, 0], a[1, 1], a[2, 2]);
        axes = Quaternion.LookRotation(z, y);
    }
}
