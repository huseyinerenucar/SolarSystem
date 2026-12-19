using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

/// <summary>
/// The garage screen (stage 4.2, game design §6): V opens it on a vehicle standing in the
/// workshop, the one being driven or else the nearest. The view orbits the vehicle (right drag,
/// scroll), the pointer picks parts on it, and a part chosen in the panel follows the pointer as a
/// ghost that snaps to the attach points of the part under it: green fits, red does not. Click
/// places it, Delete or a right click removes the part under the pointer, R/T/Y turn the part
/// about the vehicle's x, y and z axes (Shift turns back), M places a mirrored copy as well,
/// Ctrl+Z and Ctrl+Y undo and redo, Shift+click picks parts for a group that can be saved and
/// placed again as one, Enter starts the refit, N renews worn wheels, Esc or V closes.
///
/// The design may be unbuildable while it is edited; the panel lists why. The work is an
/// <see cref="AssemblyJob"/>: the vehicle stays as it is until it ends. The clock keeps running.
/// </summary>
[RequireComponent(typeof(VehicleCamera), typeof(PlayerDriver), typeof(FreeCamera))]
[DefaultExecutionOrder(120)]
public class Garage : MonoBehaviour
{
    [Tooltip("Pointer movement, pixels, below which a right press is a click (remove) rather than a drag (orbit).")]
    public float clickSlop = 4f;
    public Color fits = new(0.2f, 1f, 0.35f, 0.45f), refused = new(1f, 0.25f, 0.2f, 0.45f), chosen = new(1f, 0.85f, 0.2f, 0.35f),
        added = new(0.35f, 0.65f, 1f, 0.6f), removed = new(1f, 0.1f, 0.1f, 0.3f);

    InputActionMap map;
    InputAction openAction, closeAction, turnX, turnY, turnZ, mirrorAction, removeAction, undoAction, redoAction, startAction, renewAction;
    InputAction placeAction, orbitAction, pointAction, lookAction, zoomAction;
    VehicleCamera vehicleCamera;
    PlayerDriver driver;
    FreeCamera free;
    Material ghostMaterial;
    Mesh cube;
    MaterialPropertyBlock block;
    Vector2 orbitFrom;
    bool orbiting;

    public static Garage Instance { get; private set; }

    public bool IsOpen => Vehicle != null;
    public VehicleAssembly Vehicle { get; private set; }
    public GarageDraft Draft { get; private set; }
    /// <summary>The part to place, or null.</summary>
    public string Selected { get; private set; }
    /// <summary>The group to place, or null.</summary>
    public SubAssembly SelectedGroup { get; private set; }
    public Vector3Int Turns { get; private set; }
    public bool Mirrored { get; set; }
    /// <summary>Parts picked with Shift+click, for a group.</summary>
    public IReadOnlyCollection<int> Picked => picked;
    /// <summary>Saved groups, in the order they were saved.</summary>
    public IReadOnlyList<SubAssembly> Groups => PartTrade.Instance != null && PartTrade.Instance.Ready ? PartTrade.Instance.Stock.Groups : System.Array.Empty<SubAssembly>() as IReadOnlyList<SubAssembly>;
    /// <summary>The part under the pointer, or −1.</summary>
    public int Hovered { get; private set; } = -1;
    /// <summary>Where the chosen part would go; empty if nowhere.</summary>
    public IReadOnlyList<PlacedPart> Ghost => ghost;
    public bool GhostFits { get; private set; }
    /// <summary>The work under way on the vehicle, or null: the vehicle cannot be edited then.</summary>
    public AssemblyJob Job => IsOpen && PartTrade.Instance != null ? PartTrade.Instance.JobOf(Vehicle) : null;
    /// <summary>A pointer position, screen pixels, that replaces the mouse (tests and checks); null: the mouse.</summary>
    public Vector2? PointerOverride { get; set; }
    Vector2 Pointer => PointerOverride ?? pointAction.ReadValue<Vector2>();
    /// <summary>Is the pointer over the panel? The view sets it; picking skips the vehicle then.</summary>
    public System.Func<Vector2, bool> OverPanel { get; set; }

    readonly List<PlacedPart> ghost = new();
    readonly HashSet<int> picked = new();
    // The vehicle's design the draft was made from.
    VehicleDesign draftOf;

    void Awake()
    {
        vehicleCamera = GetComponent<VehicleCamera>();
        driver = GetComponent<PlayerDriver>();
        free = GetComponent<FreeCamera>();
        block = new MaterialPropertyBlock();
        SetupInput();
    }

    void OnEnable()
    {
        Instance = this;
        map.Enable();
        GameSave.Loaded += OnLoaded;
    }

    void OnDisable()
    {
        if (Instance == this)
            Instance = null;
        map.Disable();
        GameSave.Loaded -= OnLoaded;
        if (IsOpen)
            Close();
    }

    void OnDestroy()
    {
        map?.Dispose();
        if (ghostMaterial != null)
            Destroy(ghostMaterial);
    }

    void SetupInput()
    {
        map = new InputActionMap("Garage");
        openAction = map.AddAction("Garage", InputActionType.Button, "<Keyboard>/v");
        closeAction = map.AddAction("Close", InputActionType.Button, "<Keyboard>/escape");
        turnX = map.AddAction("TurnX", InputActionType.Button, "<Keyboard>/r");
        turnY = map.AddAction("TurnY", InputActionType.Button, "<Keyboard>/t");
        turnZ = map.AddAction("TurnZ", InputActionType.Button, "<Keyboard>/y");
        mirrorAction = map.AddAction("Mirror", InputActionType.Button, "<Keyboard>/m");
        removeAction = map.AddAction("Remove", InputActionType.Button, "<Keyboard>/delete");
        undoAction = map.AddAction("Undo", InputActionType.Button, "<Keyboard>/z");
        redoAction = map.AddAction("Redo", InputActionType.Button, "<Keyboard>/y");
        startAction = map.AddAction("Start", InputActionType.Button, "<Keyboard>/enter");
        startAction.AddBinding("<Keyboard>/numpadEnter");
        renewAction = map.AddAction("Renew wheels", InputActionType.Button, "<Keyboard>/n");
        placeAction = map.AddAction("Place", InputActionType.Button, "<Mouse>/leftButton");
        orbitAction = map.AddAction("Orbit", InputActionType.Button, "<Mouse>/rightButton");
        pointAction = map.AddAction("Point", InputActionType.Value, "<Mouse>/position");
        lookAction = map.AddAction("Look", InputActionType.Value, "<Mouse>/delta");
        zoomAction = map.AddAction("Zoom", InputActionType.Value, "<Mouse>/scroll/y");
    }

    static bool Ctrl => Keyboard.current != null && Keyboard.current.ctrlKey.isPressed;
    static bool Shift => Keyboard.current != null && Keyboard.current.shiftKey.isPressed;

    void Update()
    {
        if (!IsOpen)
        {
            if (openAction.WasPressedThisFrame())
                Notify(Open(Candidate()));
            return;
        }
        if (Vehicle == null || !Vehicle.isActiveAndEnabled)
        {
            Close();
            return;
        }
        if (closeAction.WasPressedThisFrame() || openAction.WasPressedThisFrame())
        {
            Close();
            return;
        }
        HandleView();
        SyncDraft();
        if (Job != null)
        {
            ghost.Clear();
            Hovered = -1;
            return;
        }
        if (!Ctrl && renewAction.WasPressedThisFrame())
        {
            // The job uses the fitted wheels. Keep the garage open so the draft survives it.
            List<string> errors = PartTrade.Instance.StartRenewal(Vehicle);
            Notify(errors.Count > 0 ? string.Join(" ", errors) : $"{Vehicle.name}: {Vehicle.Busy}");
            return;
        }
        HandleKeys();
        if (IsOpen)
            HandlePointer();
    }

    /// <summary>The vehicle V opens: the one being driven, else the nearest one in the workshop.</summary>
    VehicleAssembly Candidate()
    {
        if (driver.Station != null)
            return driver.Station.GetComponent<VehicleAssembly>();
        PartTrade trade = PartTrade.Instance;
        if (trade == null || !trade.Ready)
            return null;
        VehicleAssembly best = null;
        float nearest = float.MaxValue;
        foreach (DriveStation s in DriveStation.All)
        {
            if (!s.TryGetComponent(out VehicleAssembly a) || trade.SiteOf(a) != PartTrade.WorkshopSite)
                continue;
            float d = s.gameObject.scene == gameObject.scene ? (s.transform.position - transform.position).sqrMagnitude : float.MaxValue / 2;
            if (d < nearest)
            {
                nearest = d;
                best = a;
            }
        }
        return best;
    }

    /// <summary>Open the garage on a vehicle. Returns why it did not open, or what it shows.</summary>
    public string Open(VehicleAssembly vehicle)
    {
        PartTrade trade = PartTrade.Instance;
        if (trade == null || !trade.Ready)
            return "No workshop yet";
        if (vehicle == null)
            return "No vehicle in the workshop";
        if (trade.SiteOf(vehicle) != PartTrade.WorkshopSite)
            return $"{vehicle.name}: drive into the workshop at the base for the garage";
        if (!vehicle.TryGetComponent(out DriveStation station))
            return $"{vehicle.name} has no controls";
        if (trade.JobOf(vehicle) == null && !station.AtRest)
            return $"{vehicle.name}: stop the vehicle for the garage";
        if (driver.Driving)
            driver.Leave();
        driver.Paused = true;
        free.HoldUIMode = true;
        vehicleCamera.Showroom = true;
        vehicleCamera.distance = Mathf.Max(vehicleCamera.distance, 8f);
        vehicleCamera.Attach(station);
        Vehicle = vehicle;
        Redraft();
        Selected = null;
        SelectedGroup = null;
        Turns = Vector3Int.zero;
        picked.Clear();
        ghost.Clear();
        return Job != null ? $"{vehicle.name}: {vehicle.Busy}" : $"Garage: {vehicle.name}";
    }

    public void Close()
    {
        if (vehicleCamera.Attached)
            vehicleCamera.Detach();
        vehicleCamera.Showroom = false;
        driver.Paused = false;
        free.HoldUIMode = false;
        Vehicle = null;
        Draft = null;
        ghost.Clear();
        picked.Clear();
        Hovered = -1;
    }

    // A load replaces the vehicles and the player's driver puts the camera back.
    void OnLoaded(SimulationLoop _)
    {
        if (!IsOpen)
            return;
        vehicleCamera.Showroom = false;
        driver.Paused = false;
        free.HoldUIMode = false;
        Vehicle = null;
        Draft = null;
        ghost.Clear();
        picked.Clear();
    }

    /// <summary>Choose a part to place (null: none, the pointer removes and picks).</summary>
    public void Select(string part)
    {
        Selected = part;
        SelectedGroup = null;
        picked.Clear();
    }

    public void SelectGroup(SubAssembly group)
    {
        SelectedGroup = group;
        Selected = null;
        picked.Clear();
    }

    /// <summary>Save the picked parts as a group under this name. Returns what happened.</summary>
    public string SaveGroup(string name)
    {
        if (picked.Count == 0)
            return "Shift+click parts first";
        if (Draft.CheckCapture(picked) is string refused)
        {
            picked.Clear();
            return refused;
        }
        PartTrade.Instance.Stock.Groups.Add(Draft.Capture(name, picked));
        int count = picked.Count;
        picked.Clear();
        return $"Saved '{name}' ({count} parts)";
    }

    public void Turn(int axis, int quarterTurns)
    {
        var v = new Vector3Int(axis == 0 ? 1 : 0, axis == 1 ? 1 : 0, axis == 2 ? 1 : 0);
        Turns = CubeRotations.Turn(Turns, v, quarterTurns);
    }

    /// <summary>Start the work on the edited design. Returns what happened.</summary>
    public string StartWork()
    {
        List<string> errors = PartTrade.Instance.StartAssembly(Vehicle, Draft.Design, out AssemblyJob job);
        if (errors.Count > 0)
            return string.Join(" ", errors);
        string name = Vehicle.name;
        Close();
        return $"{name}: refit started, done at {NBodySimulation.FormatTime(job.end)}";
    }

    public string CancelWork()
    {
        AssemblyJob job = Job;
        if (job == null)
            return "No work under way";
        PartTrade.Instance.CancelAssembly(job);
        // A renewal leaves the design as it is: the draft being edited stays.
        if (!job.IsRenewal)
            Redraft();
        return $"{Vehicle.name}: {job.Work} cancelled, its parts are back in the workshop";
    }

    /// <summary>Start the draft again from the vehicle as it is now; the picked parts and the ghost belonged to the old one.</summary>
    void Redraft()
    {
        draftOf = Vehicle.Design;
        Draft = new GarageDraft(PartCatalogue.Main, draftOf);
        picked.Clear();
        ghost.Clear();
        Hovered = -1;
    }

    /// <summary>
    /// The vehicle changed under the open garage (its work ended): the draft still held the design
    /// from before, which would show the new parts as removed and start the work back.
    /// </summary>
    void SyncDraft()
    {
        if (Draft == null || ReferenceEquals(Vehicle.Design, draftOf))
            return;
        if (Vehicle.Design.SameParts(draftOf))
            draftOf = Vehicle.Design;
        else
            Redraft();
    }

    /// <summary>Undo the last edit. The picked parts are indices into the design, so they are dropped.</summary>
    public void Undo()
    {
        if (Draft != null && Job == null && Draft.Undo())
            picked.Clear();
    }

    public void Redo()
    {
        if (Draft != null && Job == null && Draft.Redo())
            picked.Clear();
    }

    void HandleView()
    {
        Vector2 point = Pointer;
        if (orbitAction.WasPressedThisFrame())
        {
            orbitFrom = point;
            orbiting = false;
        }
        if (orbitAction.IsPressed())
        {
            orbiting |= (point - orbitFrom).magnitude > clickSlop;
            if (orbiting)
                vehicleCamera.Look(lookAction.ReadValue<Vector2>(), 0f);
        }
        if (!Over(point))
            vehicleCamera.Look(Vector2.zero, Mathf.Clamp(zoomAction.ReadValue<float>(), -3f, 3f));
    }

    void HandleKeys()
    {
        int back = Shift ? -1 : 1;
        if (Ctrl)
        {
            if (undoAction.WasPressedThisFrame())
                Undo();
            if (redoAction.WasPressedThisFrame())
                Redo();
            return;
        }
        if (turnX.WasPressedThisFrame())
            Turn(0, back);
        if (turnY.WasPressedThisFrame())
            Turn(1, back);
        if (turnZ.WasPressedThisFrame())
            Turn(2, back);
        if (mirrorAction.WasPressedThisFrame())
            Mirrored = !Mirrored;
        if (removeAction.WasPressedThisFrame() && Hovered >= 0)
            Remove(Hovered);
        if (startAction.WasPressedThisFrame())
            Notify(StartWork());
    }

    void HandlePointer()
    {
        ghost.Clear();
        Hovered = -1;
        Vector2 point = Pointer;
        Camera view = Camera.main;
        if (view == null || Over(point) || !Vehicle.TryGetComponent(out InterpolatedBody drawn))
            return;
        Ray ray = view.ScreenPointToRay(point);
        Quaternion toVehicle = Quaternion.Inverse(drawn.DrawnRotation);
        var local = new Ray(toVehicle * (ray.origin - drawn.DrawnPosition), toVehicle * ray.direction);
        if (!Draft.Pick(local, out int index, out Vector3 hit, out _))
            return;
        Hovered = index;
        if (Selected != null && Draft.Snap(Selected, Turns, index, hit, out PlacedPart placed))
        {
            ghost.Add(placed);
            if (Mirrored && Draft.Mirror(placed, out PlacedPart mirror) && !mirror.Equals(placed))
                ghost.Add(mirror);
        }
        else if (SelectedGroup != null && Draft.SnapSubAssembly(SelectedGroup, Turns, index, hit, out List<PlacedPart> parts))
            ghost.AddRange(parts);
        GhostFits = ghost.Count > 0 && Fits(ghost);

        if (placeAction.WasPressedThisFrame())
        {
            if (Shift)
            {
                if (!picked.Remove(index))
                    picked.Add(index);
            }
            else if (ghost.Count > 0)
            {
                if (Selected != null)
                {
                    if (Mirrored)
                        Draft.PlaceMirrored(ghost[0]);
                    else
                        Draft.Place(ghost[0]);
                }
                else
                    Draft.PlaceAll(new List<PlacedPart>(ghost));
                picked.Clear();
            }
        }
        if (orbitAction.WasReleasedThisFrame() && !orbiting)
            Remove(index);
    }

    void Remove(int index)
    {
        Draft.Remove(index);
        picked.Clear();
    }

    /// <summary>A ghost fits if it adds no reason the vehicle could not be built.</summary>
    bool Fits(List<PlacedPart> parts)
    {
        VehicleDesign with = Draft.Design;
        foreach (PlacedPart p in parts)
            with = with.With(p);
        var before = new HashSet<string>(Draft.Errors);
        foreach (string e in with.Validate(PartCatalogue.Main))
            if (!before.Contains(e))
                return false;
        return true;
    }

    bool Over(Vector2 point) => OverPanel != null && OverPanel(point);

    void LateUpdate()
    {
        if (!IsOpen || Vehicle == null || !Vehicle.TryGetComponent(out InterpolatedBody drawn))
            return;
        // PartTrade finishes work in its LateUpdate, before this one.
        SyncDraft();
        Matrix4x4 toScene = Matrix4x4.TRS(drawn.DrawnPosition, drawn.DrawnRotation, Vector3.one);
        foreach (PlacedPart p in ghost)
            Draw(toScene, p, GhostFits ? fits : refused, 0.005f);
        VehicleDesign design = Draft.Design;
        // The vehicle keeps its parts until the work is done: show the edits over it.
        var unmatched = new List<PlacedPart>(Vehicle.Design.parts);
        foreach (PlacedPart p in design.parts)
        {
            int same = unmatched.FindIndex(q => Same(p, q));
            if (same >= 0)
                unmatched.RemoveAt(same);
            else
                Draw(toScene, p, added, 0f);
        }
        foreach (PlacedPart p in unmatched)
            Draw(toScene, p, removed, 0.01f);
        foreach (int i in picked)
            if (i < design.parts.Count)
                Draw(toScene, design.parts[i], chosen, 0.02f);
        if (Hovered >= 0 && Hovered < design.parts.Count && ghost.Count == 0)
            Draw(toScene, design.parts[Hovered], Selected == null && SelectedGroup == null ? refused : chosen, 0.02f);
    }

    static bool Same(PlacedPart a, PlacedPart b) =>
        a.part == b.part && a.cell == b.cell && CubeRotations.Canonical(a.turns) == CubeRotations.Canonical(b.turns);

    /// <summary>
    /// Draw a part as a tinted shell of its baked prop, its wheel included, grown by grow metres
    /// along its normals; without the prop, its boxes (and a wheel's tyre space).
    /// </summary>
    void Draw(Matrix4x4 toScene, PlacedPart p, Color colour, float grow)
    {
        PartDefinition d = PartCatalogue.Main.Find(p.part);
        if (d == null)
            return;
        EnsureGhost();
        block.SetColor("_BaseColor", colour);
        block.SetFloat("_Grow", grow);
        var parameters = new RenderParams(ghostMaterial)
        {
            matProps = block,
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false,
            layer = gameObject.layer,
        };
        PartShape[] shapes = d.Shapes;
        bool drawn = false;
        if (!string.IsNullOrEmpty(d.prop) && shapes.Length > 0)
        {
            // As WheelVisuals.DressParts puts it on the part: a sliced prop fills the shapes' bounds.
            Bounds b = shapes[0].Bounds;
            foreach (PartShape s in shapes)
                b.Encapsulate(s.Bounds);
            bool sliced = PropLibrary.IsSliced(d.prop);
            if (PropLibrary.TryGetFitted(d.prop, b.size, out Mesh mesh, out Vector3 scale))
            {
                Vector3 at = sliced ? p.ToVehicle(b.center) : p.Position;
                Graphics.RenderMesh(parameters, mesh, 0, toScene * Matrix4x4.TRS(at, p.Rotation, scale));
                drawn = true;
            }
        }
        if (!drawn)
            foreach (PartShape s in shapes)
                Box(p.ToVehicle(s.Bounds), grow);
        if (d.role == PartRole.Wheel)
        {
            // The wheel hangs at rest below its mount, its outer face away from the middle.
            Vector3 mount = p.ToVehicle(d.wheel.mount);
            Vector3 size = new(d.wheel.width / WheelVisuals.PropWidth, d.wheel.radius / WheelVisuals.PropRadius, d.wheel.radius / WheelVisuals.PropRadius);
            if (PropLibrary.TryGetFitted("Wheel", Vector3.one, out Mesh wheel, out _))
                Graphics.RenderMesh(parameters, wheel, 0, toScene * Matrix4x4.TRS(mount + d.wheel.restLength * Vector3.down,
                    mount.x < 0 ? Quaternion.Euler(0, 180, 0) : Quaternion.identity, size));
            else
                Box(p.ToVehicle(d.wheel.Travel), grow);
        }

        void Box(Bounds b, float g)
        {
            block.SetFloat("_Grow", 0f);
            Graphics.RenderMesh(parameters, cube, 0, toScene * Matrix4x4.TRS(b.center, Quaternion.identity, b.size + 2 * g * Vector3.one));
            block.SetFloat("_Grow", grow);
        }
    }

    void EnsureGhost()
    {
        if (ghostMaterial != null)
            return;
        cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        Shader shell = Shader.Find("SolarSystem/Garage Ghost");
        if (shell != null && shell.isSupported)
        {
            ghostMaterial = new Material(shell) { name = "Garage Ghost" };
            return;
        }
        ghostMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { name = "Garage Ghost", renderQueue = (int)RenderQueue.Transparent };
        ghostMaterial.SetFloat("_Surface", 1);
        ghostMaterial.SetFloat("_Blend", 0);
        ghostMaterial.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        ghostMaterial.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        ghostMaterial.SetFloat("_ZWrite", 0);
        ghostMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        ghostMaterial.SetOverrideTag("RenderType", "Transparent");
    }

    static void Notify(string text) => PartTrade.Notify(text);
}
