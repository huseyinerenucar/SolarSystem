using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Keeps the scene near its origin and, close to a surface body (the Moon), expresses the
/// scene in a frame fixed to that body, so its terrain is static for PhysX and vehicles
/// drive on it in metres.
///
/// Runs once per physics step after the N-body step and before every other script and the
/// PhysX step (driven by <see cref="SimulationLoop"/>, or in FixedUpdate without one), so
/// a shift or frame switch moves bodies, joints and colliders together between two physics
/// steps. Far from the surface body the scene is inertial with a floating origin,
/// as before. See docs/yol-haritasi.md, stage 1.1.
/// </summary>
[DefaultExecutionOrder(-90)]
public class FloatingOriginController : MonoBehaviour
{
    [Header("Reference Object")]
    [Tooltip("The object to keep near origin (usually camera or player spacecraft)")]
    [SerializeField] private Transform referenceObject;

    [Header("Threshold Settings")]
    [Tooltip("Distance from origin before triggering a shift (in Unity units)")]
    [SerializeField] private float shiftThreshold = 1000f;

    [Header("Surface Frame")]
    [Tooltip("Body whose surface frame the scene switches to near it. None keeps the scene inertial.")]
    [SerializeField] private CelestialBody surfaceBody;
    [Tooltip("Switch to the surface frame closer than this, in body radii.")]
    [SerializeField] private float enterRadii = 2f;
    [Tooltip("Switch back to the inertial frame farther than this, in body radii.")]
    [SerializeField] private float exitRadii = 3f;

    [Header("What to Shift")]
    [SerializeField] private bool shiftParticleSystems = true;
    [SerializeField] private bool shiftTrailRenderers = true;
    [SerializeField] private bool shiftLineRenderers = true;

    [Header("Debug")]
    [SerializeField] private bool logShifts = true;
    [SerializeField] private bool showDebugInfo = false;

    private int totalShifts = 0;
    private Vector3 lastShiftAmount;

    /// <summary>The object kept near the origin. Set it to a driven vehicle so its motion, not the camera's, triggers shifts.</summary>
    public Transform Reference
    {
        get => referenceObject;
        set => referenceObject = value;
    }

    public CelestialBody SurfaceBody
    {
        get => surfaceBody;
        set => surfaceBody = value;
    }

    public float ShiftThreshold
    {
        get => shiftThreshold;
        set => shiftThreshold = value;
    }

    public int TotalShifts => totalShifts;

    void Start()
    {
        if (referenceObject == null)
        {
            Camera mainCam = Camera.main;
            if (mainCam != null)
            {
                referenceObject = mainCam.transform;
                Debug.Log("FloatingOrigin: Using Main Camera as reference object");
            }
            else
                Debug.LogWarning("FloatingOrigin: No reference object specified and no Main Camera found!");
        }
    }

    void FixedUpdate()
    {
        if (!SimulationLoop.Driving)
            Tick();
    }

    /// <summary>
    /// Switch frames and shift the origin if the reference object asks for it. Called once per
    /// physics step, after the orbit step and before PhysX: by <see cref="SimulationLoop"/>,
    /// or from FixedUpdate without one.
    /// </summary>
    public void Tick()
    {
        if (referenceObject == null)
            return;

        UpdateFrameMode();

        Vector3 offset = referenceObject.position;
        if (offset.magnitude > shiftThreshold)
            ShiftOrigin(offset);
    }

    void UpdateFrameMode()
    {
        if (surfaceBody == null)
            return;

        ReferenceFrame current = SceneFrame.Current;
        float distanceRadii = Vector3.Distance(referenceObject.position, surfaceBody.Position) / surfaceBody.radius;

        if (!current.IsBodyFixed && distanceRadii < enterRadii)
        {
            // Put the new scene origin at the reference object, in body axes.
            ReferenceFrame next = ReferenceFrame.BodyFixed(surfaceBody, Vector3D.zero);
            next.anchor = next.WorldToScene(current.SceneToWorld(new Vector3D(referenceObject.position)));
            SwitchFrame(next);
        }
        else if (current.IsBodyFixed && current.body == surfaceBody && distanceRadii > exitRadii)
        {
            SwitchFrame(ReferenceFrame.Inertial(current.SceneToWorld(new Vector3D(referenceObject.position))));
        }
    }

    /// <summary>
    /// Move the scene origin by <paramref name="offset"/> (scene axes). A pure translation:
    /// velocities, rotations and joints are unchanged.
    /// </summary>
    public void ShiftOrigin(Vector3 offset)
    {
        if (logShifts)
            Debug.Log($"FloatingOrigin: Shifting by {offset.magnitude:F1} units. Total shifts: {totalShifts + 1}");

        lastShiftAmount = offset;
        totalShifts++;

        ReferenceFrame next = SceneFrame.Current;
        if (next.IsBodyFixed)
            next.anchor += new Vector3D(offset);
        else
            next.centre += next.SceneToWorldDirection(new Vector3D(offset));

        // PhysX keeps an articulation's pose itself: moving its transform does nothing.
        var articulations = new List<(ArticulationBody a, Vector3 position, Quaternion rotation)>();
        foreach (ArticulationBody a in ArticulationRoots())
            articulations.Add((a, a.transform.position - offset, a.transform.rotation));
        foreach (Transform root in SceneRoots())
            root.position -= offset;
        foreach (var (a, position, rotation) in articulations)
            a.TeleportRoot(position, rotation);

        if (shiftParticleSystems)
            ShiftParticleSystems(offset);
        if (shiftTrailRenderers)
            ShiftTrailRenderers(offset);
        if (shiftLineRenderers)
            ShiftLineRenderers(offset);

        Apply(next);
    }

    /// <summary>
    /// Re-express the scene in another frame: every object keeps its world position,
    /// orientation and velocity; rigidbody velocities get the frames' relative motion,
    /// including the turning of a body-fixed frame.
    /// </summary>
    public void SwitchFrame(ReferenceFrame next)
    {
        ReferenceFrame previous = SceneFrame.Current;
        if (logShifts)
            Debug.Log($"FloatingOrigin: Switching to {(next.IsBodyFixed ? next.body.bodyName + "-fixed" : "inertial")} frame");

        // World motion of every dynamic rigidbody, before anything moves.
        var states = new List<(Rigidbody rb, Vector3D com, Vector3D velocity, Vector3D angular)>();
        foreach (Rigidbody rb in FindObjectsByType<Rigidbody>())
        {
            if (rb.isKinematic || rb.GetComponentInParent<CelestialBody>() != null || PhysicsIsland.IsIsland(rb.gameObject.scene))
                continue;
            Vector3D com = previous.SceneToWorld(new Vector3D(rb.worldCenterOfMass));
            Vector3D velocity = previous.SceneToWorldVelocity(new Vector3D(rb.worldCenterOfMass), new Vector3D(rb.linearVelocity));
            Vector3D angular = previous.SceneToWorldDirection(new Vector3D(rb.angularVelocity)) + previous.angularVelocity;
            states.Add((rb, com, velocity, angular));
        }

        // Articulation roots: their pose and motion move with TeleportRoot and the root's
        // velocities; joint coordinates are relative and stay.
        var articulations = new List<(ArticulationBody a, Vector3D position, QuaternionD rotation, Vector3D com, Vector3D velocity, Vector3D angular)>();
        foreach (ArticulationBody a in ArticulationRoots())
        {
            Vector3D com = previous.SceneToWorld(new Vector3D(a.worldCenterOfMass));
            articulations.Add((a,
                previous.SceneToWorld(new Vector3D(a.transform.position)),
                previous.SceneToWorldRotation(new QuaternionD(a.transform.rotation)),
                com,
                previous.SceneToWorldVelocity(new Vector3D(a.worldCenterOfMass), new Vector3D(a.linearVelocity)),
                previous.SceneToWorldDirection(new Vector3D(a.angularVelocity)) + previous.angularVelocity));
        }

        foreach (Transform root in SceneRoots())
        {
            Vector3D position = previous.SceneToWorld(new Vector3D(root.position));
            QuaternionD rotation = previous.SceneToWorldRotation(new QuaternionD(root.rotation));
            root.SetPositionAndRotation(next.WorldToScene(position).ToVector3(), next.WorldToSceneRotation(rotation).ToQuaternion());
        }

        Apply(next);

        foreach (var (rb, com, velocity, angular) in states)
        {
            rb.linearVelocity = next.WorldToSceneVelocity(com, velocity).ToVector3();
            rb.angularVelocity = next.WorldToSceneDirection(angular - next.angularVelocity).ToVector3();
        }
        foreach (var (a, position, rotation, com, velocity, angular) in articulations)
        {
            a.TeleportRoot(next.WorldToScene(position).ToVector3(), next.WorldToSceneRotation(rotation).ToQuaternion());
            if (a.immovable)
                continue;
            a.linearVelocity = next.WorldToSceneVelocity(com, velocity).ToVector3();
            a.angularVelocity = next.WorldToSceneDirection(angular - next.angularVelocity).ToVector3();
        }
    }

    /// <summary>Articulation roots that move with the frame (not on a celestial body or surface anchor).</summary>
    static List<ArticulationBody> ArticulationRoots()
    {
        var roots = new List<ArticulationBody>();
        foreach (ArticulationBody a in FindObjectsByType<ArticulationBody>())
            if (a.isRoot && a.GetComponentInParent<CelestialBody>() == null && a.GetComponentInParent<SurfaceAnchor>() == null
                && !PhysicsIsland.IsIsland(a.gameObject.scene))
                roots.Add(a);
        return roots;
    }

    void Apply(ReferenceFrame next)
    {
        SceneFrame.Set(next);
        foreach (CelestialBody body in FindObjectsByType<CelestialBody>())
            body.SnapRenderPosition();
        Physics.SyncTransforms();
    }

    /// <summary>
    /// Scene roots that move with the frame. Celestial bodies and <see cref="SurfaceAnchor"/>
    /// roots are placed from their double-precision state instead: moving them in float would
    /// round their positions by up to millimetres (anchors) or tens of metres (bodies). A
    /// terrain streamer's tiles are anchors; the streamer itself stays put, or its children's
    /// local positions would grow with every shift. Physics islands keep their own origin.
    /// </summary>
    IEnumerable<Transform> SceneRoots()
    {
        for (int s = 0; s < UnityEngine.SceneManagement.SceneManager.sceneCount; s++)
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(s);
            if (!scene.isLoaded || PhysicsIsland.IsIsland(scene))
                continue;
            foreach (GameObject obj in scene.GetRootGameObjects())
            {
                if (obj.GetComponentInChildren<CelestialBody>(true) != null || obj.TryGetComponent<SurfaceAnchor>(out _)
                    || obj.TryGetComponent<TerrainChunkStreamer>(out _))
                    continue;
                yield return obj.transform;
            }
        }
    }

    /// <summary>
    /// Shift all active particle systems in world space.
    /// </summary>
    private void ShiftParticleSystems(Vector3 offset)
    {
        ParticleSystem[] particleSystems = FindObjectsByType<ParticleSystem>();

        foreach (ParticleSystem ps in particleSystems)
        {
            if (ps.main.simulationSpace != ParticleSystemSimulationSpace.World)
                continue;

            ParticleSystem.Particle[] particles = new ParticleSystem.Particle[ps.main.maxParticles];
            int particleCount = ps.GetParticles(particles);

            for (int i = 0; i < particleCount; i++)
                particles[i].position -= offset;

            ps.SetParticles(particles, particleCount);
        }
    }

    /// <summary>
    /// Shift all trail renderers in the scene (world-space trail points would otherwise snap).
    /// </summary>
    private void ShiftTrailRenderers(Vector3 offset)
    {
        TrailRenderer[] trailRenderers = FindObjectsByType<TrailRenderer>();

        foreach (TrailRenderer trail in trailRenderers)
        {
            if (trail.positionCount == 0)
                continue;

            Vector3[] positions = new Vector3[trail.positionCount];
            trail.GetPositions(positions);

            for (int i = 0; i < positions.Length; i++)
                positions[i] -= offset;

            trail.SetPositions(positions);
        }
    }

    /// <summary>
    /// Shift all line renderers in the scene.
    /// </summary>
    private void ShiftLineRenderers(Vector3 offset)
    {
        LineRenderer[] lineRenderers = FindObjectsByType<LineRenderer>();

        foreach (LineRenderer line in lineRenderers)
        {
            if (line.positionCount == 0)
                continue;

            if (line.useWorldSpace)
            {
                Vector3[] positions = new Vector3[line.positionCount];
                line.GetPositions(positions);

                for (int i = 0; i < positions.Length; i++)
                    positions[i] -= offset;

                line.SetPositions(positions);
            }
        }
    }

    /// <summary>
    /// Manually trigger an origin shift (for testing or special cases).
    /// </summary>
    public void ForceOriginShift()
    {
        if (referenceObject != null && referenceObject.position != Vector3.zero)
            ShiftOrigin(referenceObject.position);
    }

    /// <summary>
    /// Get statistics about origin shifts.
    /// </summary>
    public void GetStatistics(out int shifts, out Vector3 lastShift)
    {
        shifts = totalShifts;
        lastShift = lastShiftAmount;
    }

    void OnGUI()
    {
        if (showDebugInfo && referenceObject != null)
        {
            GUIStyle style = new GUIStyle();
            style.normal.textColor = Color.white;
            style.fontSize = 14;
            style.padding = new RectOffset(10, 10, 10, 10);

            ReferenceFrame frame = SceneFrame.Current;
            string info = $"Floating Origin Debug:\n" +
                         $"Frame: {(frame.IsBodyFixed ? frame.body.bodyName + "-fixed, anchor " + frame.anchor : "inertial, origin " + frame.centre)}\n" +
                         $"Distance from origin: {referenceObject.position.magnitude:F1} / {shiftThreshold:F1}\n" +
                         $"Total origin shifts: {totalShifts}\n" +
                         $"Reference position: {referenceObject.position}";

            GUI.Label(new Rect(10, 10, 600, 120), info, style);
        }
    }

    void OnValidate()
    {
        if (shiftThreshold <= 0)
            shiftThreshold = 1000f;
        if (exitRadii < enterRadii)
            exitRadii = enterRadii;
    }
}
