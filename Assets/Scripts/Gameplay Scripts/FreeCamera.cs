using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// The free camera, and the Escape key that switches between it and UI mode. Saved
/// (<see cref="ISaveable"/>) with its view and speed when the camera carries a
/// <see cref="SaveId"/>; the save puts back its pose. While the player drives a vehicle,
/// <see cref="PlayerDriver"/> places the camera and this component is
/// <see cref="Suspended"/>: it reads only the Escape key.
/// </summary>
public class FreeCamera : MonoBehaviour, ISaveable
{
    private Camera playerCamera;
    private Rigidbody rb;
    public float moveSpeed = 100000f;
    public float sprintAdding = 1000f;
    public float slowSubs = 1000f;
    public float mouseSensitivity = 0.15f;
    public bool invertY = false;
    public float pitchMin = -85f, pitchMax = 85f;
    [SerializeField] private ScriptableVariables scriptableVariables;

    private InputAction moveAction, lookAction, sprintAction, slowAction, toggleUIAction;
    private float yaw, pitch;
    // Scene orientation of the yaw axis; turns when the scene frame changes so the view keeps its world direction.
    private Quaternion basis = Quaternion.identity;
    private Vector3 pendingMove;
    private bool suspended;

    /// <summary>Another script places the camera; Escape still switches UI mode.</summary>
    public bool Suspended
    {
        get => suspended;
        set
        {
            suspended = value;
            pendingMove = Vector3.zero;
        }
    }

    bool held, heldWasUIMode;

    /// <summary>
    /// Keep the pointer free for another screen (the garage), which reads Escape itself; when
    /// released, the mode before goes back.
    /// </summary>
    public bool HoldUIMode
    {
        get => held;
        set
        {
            if (value == held || scriptableVariables == null)
                return;
            held = value;
            if (held)
                heldWasUIMode = scriptableVariables.isUIMode;
            scriptableVariables.isUIMode = held || heldWasUIMode;
            SetCameraMode();
        }
    }

    /// <summary>Is the pointer free for the UI, so that the mouse does not turn the view?</summary>
    public bool InUIMode => scriptableVariables != null && scriptableVariables.isUIMode;

    /// <summary>
    /// Look along <paramref name="forward"/> (scene axes, level) pitched down by
    /// <paramref name="pitchDown"/> degrees, and yaw about <paramref name="up"/> from now on:
    /// near a body its local vertical, so the horizon stays level.
    /// </summary>
    public void LookFrom(Vector3 forward, Vector3 up, float pitchDown)
    {
        basis = Quaternion.LookRotation(forward, up);
        yaw = 0f;
        pitch = Mathf.Clamp(pitchDown, pitchMin, pitchMax);
        transform.rotation = basis;
        playerCamera.transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
    }

    void Awake()
    {
        playerCamera = GetComponentInChildren<Camera>();
        rb = GetComponent<Rigidbody>();

        // The camera only looks: as a solid body it threw vehicles it overlapped, and their
        // wheels stood on it. The ground has colliders only around vehicles, so it never
        // stopped the camera elsewhere either.
        foreach (Collider c in GetComponentsInChildren<Collider>(true))
            c.isTrigger = true;

        SetupInput();
        SetCameraMode();
        yaw = transform.eulerAngles.y;
        if (playerCamera != null)
            pitch = NormalizeAngle(playerCamera.transform.localEulerAngles.x);
    }

    void OnEnable()
    {
        moveAction.Enable();
        lookAction.Enable();
        sprintAction.Enable();
        slowAction.Enable();
        toggleUIAction.Enable();
        SceneFrame.Changed += OnFrameChanged;
    }

    void OnFrameChanged(ReferenceFrame previous, ReferenceFrame next)
    {
        basis = next.WorldToSceneRotation(previous.SceneToWorldRotation(new QuaternionD(basis))).ToQuaternion();
    }

    void OnDisable()
    {
        moveAction.Disable();
        lookAction.Disable();
        sprintAction.Disable();
        slowAction.Disable();
        toggleUIAction.Disable();
        SceneFrame.Changed -= OnFrameChanged;
    }

    void Update()
    {
        if (toggleUIAction.WasPressedThisFrame() && !held)
        {
            scriptableVariables.isUIMode = !scriptableVariables.isUIMode;
            SetCameraMode();
        }

        if (!scriptableVariables.isUIMode && !suspended)
        {
            HandleLook();
            HandleMovement();
        }
    }

    void SetCameraMode()
    {
        if (scriptableVariables.isUIMode)
        {
            scriptableVariables.timeSpeedPanelWidth = new UnityEngine.UIElements.Length(StaticVariables.TimeSpeedPanelWidth, UnityEngine.UIElements.LengthUnit.Percent);
            scriptableVariables.timeSpeedPanelHeight = new UnityEngine.UIElements.Length(StaticVariables.TimeSpeedPanelHeight, UnityEngine.UIElements.LengthUnit.Percent);
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
        else
        {
            scriptableVariables.timeSpeedPanelWidth = new UnityEngine.UIElements.Length(StaticVariables.TimeSpeedPanelWidth / 3, UnityEngine.UIElements.LengthUnit.Percent);
            scriptableVariables.timeSpeedPanelHeight = new UnityEngine.UIElements.Length(StaticVariables.TimeSpeedPanelHeight / 2, UnityEngine.UIElements.LengthUnit.Percent);
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }
    }

    void HandleLook()
    {
        Vector2 look = lookAction.ReadValue<Vector2>();
        yaw += look.x * mouseSensitivity;
        pitch += look.y * mouseSensitivity * (invertY ? 1f : -1f);
        pitch = Mathf.Clamp(pitch, pitchMin, pitchMax);
        transform.rotation = basis * Quaternion.Euler(0f, yaw, 0f);
        playerCamera.transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
    }

    void HandleMovement()
    {
        Vector2 move = moveAction.ReadValue<Vector2>();
        Vector3 input = new(move.x, 0f, move.y);
        Vector3 worldMove = playerCamera.transform.TransformDirection(input);

        if (sprintAction.IsPressed())
            moveSpeed += sprintAdding;
        else if (slowAction.IsPressed())
            moveSpeed -= slowSubs;

        pendingMove = moveSpeed * worldMove;
    }

    // The camera moved pendingMove × fixedDeltaTime per frame when physics ran at 1 kHz; it
    // keeps that distance per move now that the step is 20 ms. With a SimulationLoop physics
    // does not run while the clock is paused, so the camera moves itself once per frame.
    const float MoveScale = 0.001f;

    void FixedUpdate()
    {
        if (!SimulationLoop.Driving && !scriptableVariables.isUIMode && pendingMove != Vector3.zero)
        {
            rb.MovePosition(rb.position + pendingMove * MoveScale);
            pendingMove = Vector3.zero;
        }
    }

    void LateUpdate()
    {
        if (SimulationLoop.Driving && !scriptableVariables.isUIMode && pendingMove != Vector3.zero)
        {
            Vector3 position = rb.position + pendingMove * MoveScale;
            rb.position = position;
            transform.position = position;
            pendingMove = Vector3.zero;
        }
    }

    public int StateVersion => 1;

    public void WriteState(SaveWriter w)
    {
        w.Write(yaw);
        w.Write(pitch);
        w.Write(basis);
        w.Write(moveSpeed);
    }

    public void ReadState(SaveReader r)
    {
        yaw = r.ReadFloat();
        pitch = r.ReadFloat();
        basis = r.ReadQuaternion();
        moveSpeed = r.ReadFloat();
        pendingMove = Vector3.zero;
        if (playerCamera != null)
            playerCamera.transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
    }

    void SetupInput()
    {
        var map = new InputActionMap("SpaceMove");

        moveAction = map.AddAction("Move");
        var moveComposite = moveAction.AddCompositeBinding("2DVector");
        moveComposite.With("Up", "<Keyboard>/w");
        moveComposite.With("Down", "<Keyboard>/s");
        moveComposite.With("Left", "<Keyboard>/a");
        moveComposite.With("Right", "<Keyboard>/d");

        lookAction = map.AddAction("Look");
        lookAction.AddBinding("<Mouse>/delta");

        sprintAction = map.AddAction("Sprint", binding: "<Keyboard>/leftShift");
        slowAction = map.AddAction("Slow", binding: "<Keyboard>/leftCtrl");

        toggleUIAction = map.AddAction("ToggleUI", binding: "<Keyboard>/escape");
    }

    static float NormalizeAngle(float a)
    {
        while (a > 180f) a -= 360f;
        while (a < -180f) a += 360f;
        return a;
    }
}
