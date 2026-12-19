using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// The player at a vehicle's controls (stage 3.3): reads the driving keys, hands them to the
/// vehicle's <see cref="DriveStation"/> and gives the view to the <see cref="VehicleCamera"/>.
/// F takes the last driven (or first) vehicle and leaves it again, Tab goes to the next one, G
/// loads the cargo beside a standing vehicle or unloads it (<see cref="CargoBay"/>), or packs
/// the parts waiting at a workshop or depot into a crate aboard (<see cref="PartTrade"/>). R
/// calls recovery (<see cref="VehicleRecovery"/>): the first press names the vehicle (the one
/// driven, else the last driven), Tab names the next one, and R again within a few seconds
/// makes the call. A manned vehicle is driven from its seat, an unmanned one from the base
/// while it has a radio link.
///
/// Taking the controls puts the clock at 1×. Pausing works while driving; fast-forward only
/// with the vehicle standing on its brakes, and any driving command ends it.
///
/// Runs before <see cref="SimulationLoop"/>, so a key press acts in the same frame's steps.
/// Saved with the camera: a load puts the player back at the same controls.
/// </summary>
[RequireComponent(typeof(VehicleCamera))]
[DefaultExecutionOrder(-1100)]
public class PlayerDriver : MonoBehaviour, ISaveable
{
    InputActionMap map;
    InputAction driveAction, steerAction, brakeAction, lookAction, zoomAction, useAction, nextAction, cargoAction, recoverAction;
    VehicleCamera vehicleCamera;
    FreeCamera free;
    UIToolkitProcessor ui;
    DriveStation station;
    string lastId, loadedId;
    bool hadControl;
    /// <summary>The vehicle named by a first press of R, and until when (real time) R confirms it.</summary>
    DriveStation recoveryTarget;
    float recoveryUntil;
    const float RecoveryConfirmSeconds = 5f;

    public static PlayerDriver Instance { get; private set; }

    /// <summary>The station being operated, or null.</summary>
    public DriveStation Station => station;
    public bool Driving => station != null;

    /// <summary>Another screen (the <see cref="Garage"/>) holds the view and the keys: no driving, and the camera stays where it puts it.</summary>
    public bool Paused { get; set; }

    /// <summary>The driving action map, for a settings screen or tests.</summary>
    public InputActionMap Actions => map;

    void Awake()
    {
        vehicleCamera = GetComponent<VehicleCamera>();
        free = GetComponent<FreeCamera>();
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
    }

    void OnDestroy() => map?.Dispose();

    void SetupInput()
    {
        map = new InputActionMap("Drive");

        driveAction = map.AddAction("Drive", InputActionType.Value);
        driveAction.AddCompositeBinding("1DAxis").With("Positive", "<Keyboard>/w").With("Negative", "<Keyboard>/s");
        driveAction.AddCompositeBinding("1DAxis").With("Positive", "<Keyboard>/upArrow").With("Negative", "<Keyboard>/downArrow");
        driveAction.AddCompositeBinding("1DAxis").With("Positive", "<Gamepad>/rightTrigger").With("Negative", "<Gamepad>/leftTrigger");

        steerAction = map.AddAction("Steer", InputActionType.Value);
        steerAction.AddCompositeBinding("1DAxis").With("Positive", "<Keyboard>/d").With("Negative", "<Keyboard>/a");
        steerAction.AddCompositeBinding("1DAxis").With("Positive", "<Keyboard>/rightArrow").With("Negative", "<Keyboard>/leftArrow");
        steerAction.AddBinding("<Gamepad>/leftStick/x");

        brakeAction = map.AddAction("ParkingBrake", InputActionType.Button);
        brakeAction.AddBinding("<Keyboard>/b");
        brakeAction.AddBinding("<Gamepad>/buttonEast");

        lookAction = map.AddAction("Look", InputActionType.Value, "<Mouse>/delta");
        zoomAction = map.AddAction("Zoom", InputActionType.Value, "<Mouse>/scroll/y");

        useAction = map.AddAction("UseVehicle", InputActionType.Button);
        useAction.AddBinding("<Keyboard>/f");
        useAction.AddBinding("<Gamepad>/buttonNorth");

        nextAction = map.AddAction("NextVehicle", InputActionType.Button);
        nextAction.AddBinding("<Keyboard>/tab");
        nextAction.AddBinding("<Gamepad>/rightShoulder");

        cargoAction = map.AddAction("Cargo", InputActionType.Button);
        cargoAction.AddBinding("<Keyboard>/g");
        cargoAction.AddBinding("<Gamepad>/buttonWest");

        recoverAction = map.AddAction("CallRecovery", InputActionType.Button);
        recoverAction.AddBinding("<Keyboard>/r");
    }

    void Update()
    {
        if (Paused)
            return;
        // The vehicle went away (destroyed), its driver died or something else took the controls
        // (an assembly job): the free camera takes over where the view is.
        if (station != null ? !station.CanOperate || !station.Operated : vehicleCamera.Attached)
            Leave();

        if (recoverAction.WasPressedThisFrame())
            CallRecovery();
        if (RecoveryPending && nextAction.WasPressedThisFrame())
            NameRecovery(After(recoveryTarget));
        else if (useAction.WasPressedThisFrame())
        {
            if (Driving)
                Leave();
            else
                TakeFirst(LastFirst());
        }
        else if (nextAction.WasPressedThisFrame())
            TakeFirst(After(station));

        if (!Driving)
            return;

        if (brakeAction.WasPressedThisFrame())
            station.ParkingBrake = !station.ParkingBrake;
        if (cargoAction.WasPressedThisFrame() && station.InControl && station.TryGetComponent(out CargoBay bay))
            Notify($"{station.displayName}: {HandleCargo(bay)}");
        float drive = driveAction.ReadValue<float>();
        station.Command(drive, steerAction.ReadValue<float>());
        if (!free.InUIMode)
            vehicleCamera.Look(lookAction.ReadValue<Vector2>(), Mathf.Clamp(zoomAction.ReadValue<float>(), -3f, 3f));
        KeepRealTime(drive);
        ReportLink();
    }

    /// <summary>
    /// Say when the radio link goes and comes back. It cannot go in fast-forward: that needs the
    /// vehicle at rest, and both ends of its link then stand on the same ground.
    /// </summary>
    void ReportLink()
    {
        bool inControl = station.InControl;
        if (inControl == hadControl)
            return;
        hadControl = inControl;
        Notify(inControl ? $"{station.displayName}: signal back" : $"{station.displayName}: signal lost, vehicle stopping");
    }

    /// <summary>Fast-forward only while the vehicle stands on its brakes and nobody drives it.</summary>
    void KeepRealTime(float drive)
    {
        GameClock clock = SimulationLoop.Instance != null ? SimulationLoop.Instance.Clock : null;
        if (clock == null || clock.Mode != ClockMode.FastForward)
            return;
        bool commanded = Mathf.Abs(drive) > 0.01f;
        if (!commanded && station.AtRest)
            return;
        clock.TakeControl();
        if (!commanded)
            Notify("Stop the vehicle to fast-forward");
    }

    /// <summary>Operate a vehicle, leaving the current one. False (with a note) if it has no signal, no controls or its driver is dead.</summary>
    public bool Take(DriveStation target)
    {
        if (target == null)
            return false;
        if (target == station)
            return true;
        if (!target.Take())
        {
            string busy = target.TryGetComponent(out VehicleAssembly assembly) ? assembly.Busy : null;
            Notify($"{target.displayName}: {busy ?? (!target.Equipped ? "no controls" : target.CanOperate ? "no signal" : "driver dead")}");
            return false;
        }
        if (station != null)
            station.Release();
        station = target;
        lastId = IdOf(target);
        SimulationLoop.Instance?.Clock.TakeControl();
        hadControl = true;
        vehicleCamera.Attach(target);
        return true;
    }

    /// <summary>Leave the controls: the vehicle stops and parks, the free camera takes over.</summary>
    public void Leave()
    {
        if (station != null)
            station.Release();
        station = null;
        if (vehicleCamera.Attached)
            vehicleCamera.Detach();
    }

    bool RecoveryPending => recoveryTarget != null && Time.unscaledTime <= recoveryUntil;

    /// <summary>Name a vehicle for recovery on the first press, call it on the second.</summary>
    void CallRecovery()
    {
        if (!RecoveryPending)
        {
            NameRecovery(station != null ? new List<DriveStation> { station } : LastFirst());
            return;
        }
        DriveStation target = recoveryTarget;
        recoveryTarget = null;
        VehicleRecovery recovery = VehicleRecovery.Instance;
        var assembly = target.GetComponent<VehicleAssembly>();
        string refused = recovery == null ? "Recovery is not available" : recovery.Check(assembly);
        if (refused == null)
        {
            // The view leaves with the driver; the call releases the controls itself.
            if (target == station)
                Leave();
            refused = recovery.Call(assembly);
        }
        if (refused != null)
        {
            Notify($"{target.displayName}: {refused}");
            return;
        }
        Notify($"{target.displayName}: recovery called, at the base in an hour");
    }

    void NameRecovery(List<DriveStation> candidates)
    {
        recoveryTarget = candidates.Count > 0 ? candidates[0] : null;
        if (recoveryTarget == null)
        {
            Notify("No vehicle to recover");
            return;
        }
        recoveryUntil = Time.unscaledTime + RecoveryConfirmSeconds;
        string refused = VehicleRecovery.Instance != null ? VehicleRecovery.Instance.Check(recoveryTarget.GetComponent<VehicleAssembly>()) : null;
        string hint = candidates.Count > 1 || station == null ? ", Tab for another vehicle" : "";
        Notify(refused != null
            ? $"{recoveryTarget.displayName}: {refused}{hint}"
            : $"Recover {recoveryTarget.displayName} to the base (1 h)? R to call{hint}");
    }

    void TakeFirst(List<DriveStation> candidates)
    {
        if (candidates.Count == 0)
            Notify("No other vehicle to drive");
        foreach (DriveStation s in candidates)
            if (Take(s))
                return;
    }

    static List<DriveStation> ById()
    {
        var list = new List<DriveStation>(DriveStation.All);
        list.Sort((a, b) => string.CompareOrdinal(IdOf(a), IdOf(b)));
        return list;
    }

    /// <summary>The vehicles in id order, the last one driven first.</summary>
    List<DriveStation> LastFirst()
    {
        List<DriveStation> list = ById();
        int i = list.FindIndex(s => IdOf(s) == lastId);
        if (i > 0)
        {
            DriveStation last = list[i];
            list.RemoveAt(i);
            list.Insert(0, last);
        }
        return list;
    }

    /// <summary>The other vehicles in id order, from the one after <paramref name="current"/> round to the one before it.</summary>
    static List<DriveStation> After(DriveStation current)
    {
        List<DriveStation> list = ById();
        int i = current != null ? list.IndexOf(current) : -1;
        if (i < 0)
            return list;
        List<DriveStation> rest = list.GetRange(i + 1, list.Count - i - 1);
        rest.AddRange(list.GetRange(0, i));
        return rest;
    }

    static string IdOf(DriveStation s) => s.TryGetComponent(out SaveId e) && !string.IsNullOrEmpty(e.id) ? e.id : s.name;

    /// <summary>Unload, load the nearest cargo, or else pack the parts of ours waiting at a workshop or depot.</summary>
    static string HandleCargo(CargoBay bay)
    {
        PartTrade trade = PartTrade.Instance;
        if (bay.Cargo == null && bay.Nearest() == null && trade != null && trade.HasWaiting(bay))
            return trade.Collect(bay);
        return bay.Toggle();
    }

    void Notify(string text)
    {
        if (ui == null)
            ui = FindAnyObjectByType<UIToolkitProcessor>();
        if (ui != null)
            ui.TimeControl?.Notify(text);
    }

    public int StateVersion => 1;

    public void WriteState(SaveWriter w)
    {
        w.Write(station != null ? IdOf(station) : null);
        w.Write(vehicleCamera.yaw);
        w.Write(vehicleCamera.pitch);
        w.Write(vehicleCamera.distance);
    }

    public void ReadState(SaveReader r)
    {
        // The load may still be putting the vehicle together: OnLoaded takes it.
        loadedId = r.ReadString();
        vehicleCamera.yaw = r.ReadFloat();
        vehicleCamera.pitch = r.ReadFloat();
        vehicleCamera.distance = r.ReadFloat();
    }

    /// <summary>
    /// The load replaced every vehicle: sit down again in the saved one, which is already
    /// operated. A save from before stage 3.3 has no driver, so nobody drives after it.
    /// </summary>
    void OnLoaded(SimulationLoop _)
    {
        string id = loadedId;
        loadedId = null;
        station = null;
        SaveId entity = SaveId.Find(id);
        if (entity != null && entity.TryGetComponent(out DriveStation saved) && saved.CanOperate)
        {
            station = saved;
            lastId = id;
            hadControl = saved.InControl;
            vehicleCamera.Attach(saved, bring: false);
        }
        else if (vehicleCamera.Attached)
            vehicleCamera.Release();
        else if (TryGetComponent(out Rigidbody rig) && rig.isKinematic)
        {
            // Saved while the camera followed a vehicle that is not driven (the garage) and
            // loaded on the free camera: the load made the rig kinematic, as Attach had.
            rig.isKinematic = false;
            rig.linearVelocity = Vector3.zero;
            rig.angularVelocity = Vector3.zero;
        }
    }
}
