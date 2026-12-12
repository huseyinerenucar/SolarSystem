using NUnit.Framework;
using UnityEngine;

/// <summary>
/// Mass properties of a compound body from its parts (<see cref="PartMass"/>): mass, centre
/// of mass, and the inertia tensor of boxes turned and moved off the centre.
/// </summary>
public class PartMassTests
{
    GameObject root;

    [TearDown]
    public void TearDown() => Object.DestroyImmediate(root);

    Rigidbody Build(params (Vector3 position, Quaternion rotation, Vector3 size, float mass)[] parts)
    {
        root = new GameObject("Body");
        foreach (var p in parts)
        {
            GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.transform.SetParent(root.transform, false);
            part.transform.localPosition = p.position;
            part.transform.localRotation = p.rotation;
            part.transform.localScale = p.size;
            part.AddComponent<PartMass>().mass = p.mass;
        }
        var rb = root.AddComponent<Rigidbody>();
        PartMass.Recompute(rb);
        return rb;
    }

    /// <summary>The body's inertia tensor in its own axes, rebuilt from the principal form.</summary>
    static Matrix4x4 Tensor(Rigidbody rb)
    {
        Matrix4x4 r = Matrix4x4.Rotate(rb.inertiaTensorRotation);
        Matrix4x4 d = Matrix4x4.Scale(rb.inertiaTensor);
        return r * d * r.transpose;
    }

    static void AssertTensor(Matrix4x4 expected, Matrix4x4 actual, float tolerance)
    {
        for (int a = 0; a < 3; a++)
            for (int b = 0; b < 3; b++)
                Assert.AreEqual(expected[a, b], actual[a, b], tolerance, $"I[{a},{b}]");
    }

    [Test]
    public void SingleBoxHasTheSolidBoxInertia()
    {
        Rigidbody rb = Build((Vector3.zero, Quaternion.identity, new Vector3(2f, 0.3f, 3.6f), 500f));
        Assert.AreEqual(500f, rb.mass, 1e-3f);
        Assert.AreEqual(Vector3.zero, rb.centerOfMass);
        Matrix4x4 expected = Matrix4x4.Scale(new Vector3(
            500f / 12f * (0.09f + 12.96f), 500f / 12f * (4f + 12.96f), 500f / 12f * (4f + 0.09f)));
        AssertTensor(expected, Tensor(rb), 0.05f);
    }

    [Test]
    public void TurnedBoxKeepsItsPrincipalMoments()
    {
        Quaternion turn = Quaternion.Euler(30f, 50f, -20f);
        Rigidbody rb = Build((Vector3.zero, turn, new Vector3(1f, 2f, 4f), 12f));
        var own = new Vector3(12f / 12f * (4f + 16f), 12f / 12f * (1f + 16f), 12f / 12f * (1f + 4f));
        Matrix4x4 r = Matrix4x4.Rotate(turn);
        AssertTensor(r * Matrix4x4.Scale(own) * r.transpose, Tensor(rb), 1e-3f);
    }

    [Test]
    public void HeavyPartMovesTheCentreAndAddsParallelAxisTerms()
    {
        // 500 kg frame at the origin, 300 kg load 0.6 m to the side and 0.45 m up.
        Rigidbody rb = Build(
            (Vector3.zero, Quaternion.identity, new Vector3(2f, 0.3f, 3.6f), 500f),
            (new Vector3(0.6f, 0.45f, 0f), Quaternion.identity, new Vector3(1.6f, 0.6f, 1.6f), 300f));
        Assert.AreEqual(800f, rb.mass, 1e-3f);
        Vector3 com = new(300f * 0.6f / 800f, 300f * 0.45f / 800f, 0f);
        Assert.AreEqual(com.x, rb.centerOfMass.x, 1e-5f);
        Assert.AreEqual(com.y, rb.centerOfMass.y, 1e-5f);
        Assert.AreEqual(0f, rb.centerOfMass.z, 1e-5f);

        // Sum of each box's own tensor and m (|d|² I − d dᵀ) about the common centre.
        var expected = Matrix4x4.zero;
        void Add(float m, Vector3 size, Vector3 centre)
        {
            Vector3 d = centre - com;
            var own = new Vector3(m / 12f * (size.y * size.y + size.z * size.z), m / 12f * (size.x * size.x + size.z * size.z), m / 12f * (size.x * size.x + size.y * size.y));
            for (int a = 0; a < 3; a++)
                for (int b = 0; b < 3; b++)
                    expected[a, b] += (a == b ? own[a] : 0f) + m * ((a == b ? d.sqrMagnitude : 0f) - d[a] * d[b]);
        }
        Add(500f, new Vector3(2f, 0.3f, 3.6f), Vector3.zero);
        Add(300f, new Vector3(1.6f, 0.6f, 1.6f), new Vector3(0.6f, 0.45f, 0f));
        AssertTensor(expected, Tensor(rb), 0.05f);
        // The off-centre load couples x and y: the principal axes are turned.
        Assert.Greater(Mathf.Abs(expected[0, 1]), 1f);
    }
}
