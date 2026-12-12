using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Pulls a rigidbody with the gravity of the N-body bodies, expressed in the current scene
/// frame (toward the Moon's centre on its surface). Unity's global gravity is zero: the
/// direction of "down" depends on where the body is.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
[DefaultExecutionOrder(-80)]
public class GravityBody : MonoBehaviour
{
    Rigidbody rb;

    /// <summary>Bodies that attract; the N-body simulation's bodies unless set (tests set their own).</summary>
    public static IReadOnlyList<CelestialBody> Sources
    {
        get => sources ?? NBodySimulation.Instance?.Bodies;
        set => sources = value;
    }
    static IReadOnlyList<CelestialBody> sources;

    /// <summary>Last acceleration applied, scene axes.</summary>
    public Vector3 Acceleration { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void DisableGlobalGravity()
    {
        Physics.gravity = Vector3.zero;
        sources = null;
    }

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        rb.useGravity = false;
    }

    void FixedUpdate()
    {
        IReadOnlyList<CelestialBody> bodies = Sources;
        if (rb.isKinematic || bodies == null)
            return;
        Acceleration = SceneFrame.SceneGravity(rb.worldCenterOfMass, rb.linearVelocity, bodies);
        rb.AddForce(Acceleration, ForceMode.Acceleration);
    }
}
