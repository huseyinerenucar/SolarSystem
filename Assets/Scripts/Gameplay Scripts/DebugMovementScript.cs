using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// The free camera. Saved (<see cref="ISaveable"/>) with its view and speed when the camera
/// carries a <see cref="SaveId"/>; the save puts back its pose.
/// </summary>
public class DebugMovementScript : MonoBehaviour, ISaveable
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

    void Awake()
    {
        playerCamera = GetComponentInChildren<Camera>();
        rb = GetComponent<Rigidbody>();

        var col = GetComponent<Collider>();
        if (col != null)
        {
            var noBounceMat = new PhysicsMaterial("NoBounce")
            {
                bounciness = 0f,
                bounceCombine = PhysicsMaterialCombine.Minimum
            };
            col.material = noBounceMat;
        }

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
        if (toggleUIAction.WasPressedThisFrame())
        {
            scriptableVariables.isUIMode = !scriptableVariables.isUIMode;
            SetCameraMode();
        }

        if (!scriptableVariables.isUIMode)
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

    void OnCollisionEnter(Collision collision)
    {
        pendingMove = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.linearVelocity = Vector3.zero;
    }

    void OnCollisionStay(Collision collision)
    {
        pendingMove = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.linearVelocity = Vector3.zero;
    }

    void OnCollisionExit(Collision collision)
    {
        pendingMove = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.linearVelocity = Vector3.zero;
    }
}
