using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Pulls a rigidbody with the gravity of the N-body bodies, expressed in the current scene
/// frame (toward the Moon's centre on its surface). Unity's global gravity is zero: the
/// direction of "down" depends on where the body is.
///
/// A <see cref="SimulationLoop"/> applies every gravity body before each physics step; without
/// one, each applies itself in FixedUpdate.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
[DefaultExecutionOrder(-80)]
public class GravityBody : MonoBehaviour
{
    Rigidbody rb;

    static readonly List<GravityBody> active = new();

    /// <summary>Enabled gravity bodies: while there are any, fast-forward runs PhysX steps.</summary>
    public static int ActiveCount => active.Count;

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
        active.Clear();
    }

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        rb.useGravity = false;
    }

    void OnEnable() => active.Add(this);

    void OnDisable() => active.Remove(this);

    void FixedUpdate()
    {
        if (!SimulationLoop.Driving)
            Apply();
    }

    /// <summary>Apply gravity to every enabled gravity body, for the next physics step.</summary>
    public static void ApplyAll()
    {
        for (int i = 0; i < active.Count; i++)
            active[i].Apply();
    }

    void Apply()
    {
        IReadOnlyList<CelestialBody> bodies = Sources;
        if (rb.isKinematic || bodies == null)
            return;
        // AddForce wakes the body: a body at rest would never sleep. A sleeping body is
        // woken by contacts, a joint or a script, and gets gravity again from that step.
        if (rb.IsSleeping())
            return;
        Acceleration = SceneFrame.SceneGravity(rb.worldCenterOfMass, rb.linearVelocity, bodies);
        rb.AddForce(Acceleration, ForceMode.Acceleration);
    }
}
