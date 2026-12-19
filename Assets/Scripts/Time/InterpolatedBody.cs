using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Draws a rigidbody between its last two physics steps, so a vehicle stepped at 50 Hz moves
/// smoothly on a faster display. Physics runs in Script mode (<see cref="SimulationLoop"/>),
/// where Unity's own Rigidbody interpolation does not work.
///
/// The body's renderers are drawn by a visual child without colliders: every frame it is put
/// at the pose between the previous and the latest step at
/// <see cref="SimulationLoop.InterpolationAlpha"/>. The rigidbody's own transform is never
/// written, so physics results are the same with or without this component. Unless a visual is
/// set, the body's mesh renderers (its own and its non-body children's) are copied into one
/// and the originals hidden.
///
/// Both stored poses are scene positions: when the scene frame changes (origin shift or frame
/// switch, between steps) they are carried into the new frame in double precision, so the
/// shift does not show. In fast-forward the latest step is drawn. Call <see cref="Snap"/>
/// after teleporting the body.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
[DefaultExecutionOrder(100)]
public class InterpolatedBody : MonoBehaviour
{
    [Tooltip("Child holding the renderers, without colliders. Empty: built from the body's mesh renderers.")]
    [SerializeField] Transform visual;

    static readonly List<InterpolatedBody> active = new();

    Rigidbody rb;
    Vector3 previousPosition, currentPosition;
    Quaternion previousRotation = Quaternion.identity, currentRotation = Quaternion.identity;
    // Visual's pose relative to the body's pose (rotation, translation; no scale).
    Vector3 visualLocalPosition;
    Quaternion visualLocalRotation = Quaternion.identity;
    readonly List<Renderer> hidden = new();

    /// <summary>The transform that is drawn; it carries the body's renderers.</summary>
    public Transform Visual => visual;

    /// <summary>Pose drawn in the last frame, scene axes.</summary>
    public Vector3 DrawnPosition { get; private set; }
    public Quaternion DrawnRotation { get; private set; } = Quaternion.identity;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay() => active.Clear();

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        if (visual == null)
            visual = BuildVisual();
        // Unscaled offset: the visual is placed from the body's pose, not its matrix.
        visualLocalPosition = Quaternion.Inverse(transform.rotation) * (visual.position - transform.position);
        visualLocalRotation = Quaternion.Inverse(transform.rotation) * visual.rotation;
    }

    /// <summary>
    /// Copy the renderers again after the body's own changed (parts taken off or put on). What
    /// others put on the old visual is gone with it. Only for a visual built by this component.
    /// </summary>
    public void Rebuild()
    {
        if (visual != null)
        {
            // Destroy waits until the end of the frame; nothing may find the old one until then.
            visual.gameObject.SetActive(false);
            visual.SetParent(null, false);
            Destroy(visual.gameObject);
        }
        // The copy takes only what is there; originals that stay are drawn by the new one.
        foreach (Renderer r in hidden)
            if (r != null)
                r.enabled = true;
        hidden.Clear();
        visual = BuildVisual();
        Draw(1f);
    }

    void OnEnable()
    {
        active.Add(this);
        SceneFrame.Changed += OnFrameChanged;
        foreach (Renderer r in hidden)
            if (r != null)
                r.enabled = false;
        if (visual != null)
            visual.gameObject.SetActive(true);
        Snap();
    }

    void OnDisable()
    {
        active.Remove(this);
        SceneFrame.Changed -= OnFrameChanged;
        // Without the component the original renderers draw the body again.
        foreach (Renderer r in hidden)
            if (r != null)
                r.enabled = true;
        if (visual != null && hidden.Count > 0)
            visual.gameObject.SetActive(false);
    }

    /// <summary>Record the pose every enabled body reached in the step just run.</summary>
    public static void CaptureAll()
    {
        for (int i = 0; i < active.Count; i++)
            active[i].Capture();
    }

    void Capture()
    {
        previousPosition = currentPosition;
        previousRotation = currentRotation;
        currentPosition = rb.position;
        currentRotation = rb.rotation;
    }

    /// <summary>Forget the previous step: draw the body where it is now (after a teleport).</summary>
    public void Snap()
    {
        currentPosition = previousPosition = rb.position;
        currentRotation = previousRotation = rb.rotation;
    }

    /// <summary>The island this body is in moved its origin by <paramref name="offset"/> (scene axes).</summary>
    public void Shift(Vector3 offset)
    {
        previousPosition -= offset;
        currentPosition -= offset;
    }

    void OnFrameChanged(ReferenceFrame from, ReferenceFrame to)
    {
        // The main scene's frame: bodies in a physics island keep their island's frame.
        if (PhysicsIsland.IsIsland(gameObject.scene))
            return;
        previousPosition = Carry(from, to, previousPosition);
        currentPosition = Carry(from, to, currentPosition);
        QuaternionD turn = to.WorldToSceneRotation(from.SceneToWorldRotation(QuaternionD.identity));
        previousRotation = (turn * new QuaternionD(previousRotation)).ToQuaternion();
        currentRotation = (turn * new QuaternionD(currentRotation)).ToQuaternion();
    }

    static Vector3 Carry(ReferenceFrame from, ReferenceFrame to, Vector3 p) =>
        to.WorldToScene(from.SceneToWorld(new Vector3D(p))).ToVector3();

    void LateUpdate()
    {
        SimulationLoop loop = SimulationLoop.Instance;
        Draw(loop != null && loop.isActiveAndEnabled ? loop.InterpolationAlpha : 1f);
    }

    /// <summary>
    /// Put the visual at <paramref name="alpha"/> between the previous (0) and the latest (1)
    /// step. Without a driving loop the body moves in FixedUpdate and is drawn where it is.
    /// </summary>
    public void Draw(float alpha)
    {
        Vector3 position;
        Quaternion rotation;
        if (SimulationLoop.Driving)
        {
            position = Vector3.LerpUnclamped(previousPosition, currentPosition, alpha);
            rotation = Quaternion.Slerp(previousRotation, currentRotation, alpha);
        }
        else
        {
            position = transform.position;
            rotation = transform.rotation;
        }
        DrawnPosition = position;
        DrawnRotation = rotation;
        visual.SetPositionAndRotation(position + rotation * visualLocalPosition, rotation * visualLocalRotation);
    }

    /// <summary>
    /// Copy the body's mesh renderers (not those of child bodies) into a new child without
    /// colliders, and hide the originals.
    /// </summary>
    Transform BuildVisual()
    {
        var root = new GameObject("Interpolated Visual").transform;
        root.SetParent(transform, false);
        root.gameObject.layer = gameObject.layer;

        foreach (MeshRenderer source in GetComponentsInChildren<MeshRenderer>())
        {
            if (source.GetComponentInParent<Rigidbody>() != rb || source.transform.IsChildOf(root))
                continue;
            if (!source.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null)
                continue;

            var copy = new GameObject(source.name);
            copy.layer = source.gameObject.layer;
            Transform t = copy.transform;
            t.SetParent(root, false);
            t.localPosition = transform.InverseTransformPoint(source.transform.position);
            t.localRotation = Quaternion.Inverse(transform.rotation) * source.transform.rotation;
            Vector3 bodyScale = transform.lossyScale, scale = source.transform.lossyScale;
            t.localScale = new Vector3(scale.x / bodyScale.x, scale.y / bodyScale.y, scale.z / bodyScale.z);

            copy.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            var renderer = copy.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = source.sharedMaterials;
            renderer.shadowCastingMode = source.shadowCastingMode;
            renderer.receiveShadows = source.receiveShadows;
            renderer.renderingLayerMask = source.renderingLayerMask;
            renderer.lightProbeUsage = source.lightProbeUsage;
            renderer.reflectionProbeUsage = source.reflectionProbeUsage;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;

            source.enabled = false;
            hidden.Add(source);
        }
        return root;
    }
}
