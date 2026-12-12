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
    [Tooltip("Near the body, turn with it (body-fixed frame) below this altitude above its radius, metres.")]
    [SerializeField] private float surfaceAltitude = 2000f;
    [Tooltip("Leave the body-fixed frame for the body-centred, non-rotating orbit frame above this altitude, metres.")]
    [SerializeField] private float orbitAltitude = 4000f;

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

    /// <summary>Altitudes (metres above the body's radius) of the switch into the body-fixed frame and back out to the orbit frame.</summary>
    public void SetFrameAltitudes(float surface, float orbit)
    {
        surfaceAltitude = surface;
        orbitAltitude = Mathf.Max(orbit, surface);
    }

    /// <summary>Frame switches since start.</summary>
    public int TotalSwitches { get; private set; }

    /// <summary>
    /// Raised at the start of <see cref="SwitchFrame"/>, with the current and the next frame,
    /// before anything moves: the island director hands surface vehicles to islands here
    /// when the main scene is about to stop turning with their body.
    /// </summary>
    public event System.Action<ReferenceFrame, ReferenceFrame> Switching;

    void Awake()
    {
        // The legacy OnMouse* events (SendMouseEvents) cast a ray from the main camera before
        // the first physics step, while the camera is still where the scene saved it, some
        // 3×10⁹ m from the origin. More than about 10⁷ m out, the near plane is lost in float
        // rounding and Unity logs "Screen position out of view frustum". Nothing uses those
        // events, so the camera does not send them. See docs/yol-haritasi.md, stage 1.8.
        Camera mainCam = Camera.main;
        if (mainCam != null)
            mainCam.eventMask = 0;
    }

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

        // Under the simulation loop the frame is chosen in UpdateFrame, before the orbit step.
        if (!SimulationLoop.Driving)
            UpdateFrameMode();

        Vector3 offset = referenceObject.position;
        if (offset.magnitude > shiftThreshold)
            ShiftOrigin(offset);

        // Ground pinned to a body that turns or moves in this frame moves with it every step.
        SurfaceAnchor.FollowBodies(SceneFrame.Current);
    }

    /// <summary>
    /// Switch frames if the reference object asks for it. <see cref="SimulationLoop"/> calls
    /// this before the orbit step, while the scene and the frame describe the same time: after
    /// the orbit step the frame has already moved on by one step (and carries the scene with
    /// it), so a switch from a turning frame there would add that step's turn a second time
    /// (ω·r·dt, 1.6 m at 2 mrad/s and 40 km).
    /// </summary>
    public void UpdateFrame()
    {
        if (referenceObject != null)
            UpdateFrameMode();
    }

    /// <summary>
    /// Three regimes around the surface body: far away (beyond the exit radii) the scene is
    /// inertial; near it and above <see cref="orbitAltitude"/> it is body-centred with world
    /// axes (orbit frame: the body's spin adds no fictitious forces to a craft in orbit);
    /// below <see cref="surfaceAltitude"/> it turns with the body, so the ground is static
    /// for PhysX. The gap between the two altitudes keeps a craft at the boundary from
    /// switching back and forth. See docs/yol-haritasi.md, stage 1.7.
    /// </summary>
    void UpdateFrameMode()
    {
        if (surfaceBody == null)
            return;

        ReferenceFrame current = SceneFrame.Current;
        float distance = Vector3.Distance(referenceObject.position, surfaceBody.Position);
        float distanceRadii = distance / surfaceBody.radius;
        float altitude = distance - surfaceBody.radius;
        bool near = current.body == surfaceBody;

        if (!near)
        {
            if (distanceRadii < enterRadii)
                SwitchFrame(Around(current, altitude < surfaceAltitude));
        }
        else if (distanceRadii > exitRadii)
            SwitchFrame(ReferenceFrame.Inertial(current.SceneToWorld(new Vector3D(referenceObject.position))));
        else if (current.IsBodyCentred && altitude < surfaceAltitude)
            SwitchFrame(Around(current, true));
        else if (current.IsBodyFixed && altitude > orbitAltitude)
            SwitchFrame(Around(current, false));
    }

    /// <summary>A frame of the surface body (fixed or centred) with its origin at the reference object.</summary>
    ReferenceFrame Around(in ReferenceFrame current, bool fixedToBody)
    {
        ReferenceFrame next = fixedToBody
            ? ReferenceFrame.BodyFixed(surfaceBody, Vector3D.zero)
            : ReferenceFrame.BodyCentred(surfaceBody, Vector3D.zero);
        next.anchor = next.WorldToScene(current.SceneToWorld(new Vector3D(referenceObject.position)));
        return next;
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
        // Body-fixed anchors are in body axes, body-centred ones in world axes: both are scene axes.
        if (next.TracksBody)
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
        Switching?.Invoke(SceneFrame.Current, next);
        ReferenceFrame previous = SceneFrame.Current;
        if (logShifts)
            Debug.Log($"FloatingOrigin: Switching to {Describe(next)} frame");
        TotalSwitches++;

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

    static string Describe(in ReferenceFrame f) =>
        f.IsBodyFixed ? f.body.bodyName + "-fixed" : f.IsBodyCentred ? f.body.bodyName + "-centred" : "inertial";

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
                         $"Frame: {Describe(frame)}, {(frame.TracksBody ? "anchor " + frame.anchor : "origin " + frame.centre)}\n" +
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
