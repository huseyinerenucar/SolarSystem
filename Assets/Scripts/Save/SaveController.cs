using System;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Quick save (F5) and quick load (F9) to the <see cref="SaveSlots.QuickSlot"/> slot. Both wait
/// until the scene can be saved (see <see cref="CanSave"/>) and run between physics steps. A save
/// keeps the previous quick save as a backup; a load that fails, in validation or while the
/// save is applied, leaves the game as it was (<see cref="GameSave.Restore"/> puts it back) and
/// the files as they are. Results go to the time panel's notice line and the Console.
/// </summary>
public sealed class SaveController : MonoBehaviour
{
    [Tooltip("Folder for save slots; empty means Application.persistentDataPath/Saves.")]
    [SerializeField] private string folder = "";

    InputAction saveAction, loadAction;
    bool saveRequested, loadRequested;
    SaveSlots slots;
    UIToolkitProcessor ui;

    /// <summary>The slots this controller writes to.</summary>
    public SaveSlots Slots => slots ??= string.IsNullOrEmpty(folder) ? SaveSlots.Default : new SaveSlots(folder);

    void OnEnable()
    {
        saveAction = new InputAction("QuickSave", binding: "<Keyboard>/f5");
        loadAction = new InputAction("QuickLoad", binding: "<Keyboard>/f9");
        saveAction.performed += _ => saveRequested = true;
        loadAction.performed += _ => loadRequested = true;
        saveAction.Enable();
        loadAction.Enable();
    }

    void OnDisable()
    {
        saveAction?.Dispose();
        loadAction?.Dispose();
        saveAction = loadAction = null;
    }

    void Update()
    {
        if (!saveRequested && !loadRequested)
            return;
        bool save = saveRequested, load = loadRequested;
        saveRequested = loadRequested = false;
        if (save)
            QuickSave();
        if (load)
            QuickLoad();
    }

    /// <summary>
    /// Why the scene cannot be saved or loaded now, or null when it can: the loop must exist and
    /// not be inside a step, and every Moon surface and rival fleet must have finished starting.
    /// </summary>
    public static string NotReadyReason()
    {
        SimulationLoop loop = SimulationLoop.Instance;
        if (loop == null)
            return "no simulation loop";
        if (loop.Stepping)
            return "inside a physics step";
        foreach (MoonSurface surface in FindObjectsByType<MoonSurface>(FindObjectsSortMode.None))
            if (!surface.Ready)
                return "terrain still loading";
        foreach (RivalFleet fleet in FindObjectsByType<RivalFleet>(FindObjectsSortMode.None))
            if (!fleet.Ready)
                return "rival fleet still starting";
        foreach (PlayerFleet fleet in FindObjectsByType<PlayerFleet>(FindObjectsSortMode.None))
            if (!fleet.Ready)
                return "player base still starting";
        foreach (FirstContract contract in FindObjectsByType<FirstContract>(FindObjectsSortMode.None))
            if (!contract.Ready)
                return "first contract still starting";
        foreach (PartTrade trade in FindObjectsByType<PartTrade>(FindObjectsSortMode.None))
            if (!trade.Ready)
                return "part trade still starting";
        return null;
    }

    /// <summary>True when <see cref="NotReadyReason"/> has nothing against saving.</summary>
    public static bool CanSave => NotReadyReason() == null;

    /// <summary>Saves the running game to the quick slot. Returns false and reports why if it could not.</summary>
    public bool QuickSave()
    {
        string reason = NotReadyReason();
        if (reason != null)
            return Report($"Cannot save: {reason}", false);
        try
        {
            byte[] save = GameSave.Capture(SimulationLoop.Instance, SaveSlots.QuickSlot);
            Slots.Write(SaveSlots.QuickSlot, save);
            return Report($"Saved ({save.Length / 1024} KiB)", true);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return Report($"Save failed: {e.Message}", false, e);
        }
    }

    /// <summary>
    /// Loads the quick slot into the running game. Returns false and reports why if it could not;
    /// a save that does not validate, or that fails while it is applied, leaves the game and
    /// the files unchanged. Only if the game could not be put back after such a failure is it
    /// left half loaded, and the report says so.
    /// </summary>
    public bool QuickLoad()
    {
        string reason = NotReadyReason();
        if (reason != null)
            return Report($"Cannot load: {reason}", false);
        if (!Slots.Exists(SaveSlots.QuickSlot))
            return Report("No quick save yet", false);
        try
        {
            byte[] save = Slots.Read(SaveSlots.QuickSlot);
            GameSave.Restore(SimulationLoop.Instance, save);
            return Report("Loaded", true);
        }
        catch (SaveRollbackException e)
        {
            return Report(e.NoSnapshot
                ? $"Load failed, and the game could not be saved before the load, so it could not be put back; load another save or restart. {e.Message}"
                : $"Load failed and the game could not be put back; load another save or restart. {e.Message}", false, e);
        }
        catch (Exception e)
        {
            // Reading the file, validation, or a failed load that was rolled back.
            return Report($"Load failed: {e.Message} (game unchanged)", false, e);
        }
    }

    bool Report(string text, bool ok, Exception error = null)
    {
        if (ui == null)
            ui = FindAnyObjectByType<UIToolkitProcessor>();
        ui?.TimeControl?.Notify(text);
        if (error != null)
            Debug.LogWarning($"{text}\n{error}");
        else if (ok)
            Debug.Log(text);
        else
            Debug.LogWarning(text);
        return ok;
    }
}
