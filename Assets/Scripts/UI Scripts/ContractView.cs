using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>The contract panel (stage 3.6): the job and its pay, what to do next and where, and the company's balance.</summary>
public class ContractView
{
    readonly VisualElement panel;
    readonly Label title, task, balance;

    public ContractView(VisualElement root)
    {
        panel = Find<VisualElement>(root, "Contract_Panel");
        title = Find<Label>(root, "ContractTitle_Label");
        task = Find<Label>(root, "ContractTask_Label");
        balance = Find<Label>(root, "ContractBalance_Label");
        Refresh(null, null, null, null);
    }

    static T Find<T>(VisualElement root, string name) where T : VisualElement =>
        root.Q<T>(name) ?? throw new InvalidOperationException($"UI document has no {typeof(T).Name} '{name}'.");

    /// <summary>
    /// Show the contract, or nothing; call every frame. <paramref name="station"/> is the vehicle
    /// the player operates, or null; <paramref name="view"/> is what directions are seen from then.
    /// </summary>
    public void Refresh(DeliveryContract contract, Company company, DriveStation station, Transform view)
    {
        bool shown = contract != null && contract.body != null && company != null;
        panel.style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
        if (!shown)
            return;
        string issuer = ContractBoard.Instance != null ? ContractBoard.Instance.Definition(contract.definitionId)?.issuer : null;
        Set(title, string.IsNullOrEmpty(issuer)
            ? $"{contract.title} · {DeliveryContract.Amount(contract.payment)}"
            : $"{contract.title} for {issuer} · {DeliveryContract.Amount(contract.payment)}");
        Set(task, TaskLine(contract, station, station != null ? station.transform : view));
        Set(balance, $"Balance {DeliveryContract.Amount(company.Balance)}");
    }

    /// <summary>What to do next, with the distance and the direction.</summary>
    public static string TaskLine(DeliveryContract contract, DriveStation station, Transform from)
    {
        ContractBoard board = ContractBoard.Instance;
        if (contract.Status == DeliveryContract.State.Delivered)
        {
            string next = board != null && board.Waiting != null ? $" · {board.Waiting}" : "";
            return (contract.DeliveredDamage > 0f ? $"Delivered ({CargoDamage.Describe(contract.DeliveredDamage)}) and paid" : "Delivered and paid") + next;
        }
        Cargo cargo = Cargo.Find(contract.cargoId);
        if (cargo == null)
            return "Cargo lost";
        if (contract.CargoInZone)
            return contract.Dwell > 0 ? "In the zone: handing over" : "In the zone: stop";
        if (cargo.Loose != null)
            return $"The cargo broke loose{Where(contract.body, cargo.Loose.BodyPosition(out _), from)}";
        if (cargo.Standing == null)
            return $"Bring the cargo to the zone{Where(contract.body, contract.zoneCentre, from)}";
        CargoPlacement.Shape shape = cargo.Data.Shape;
        if (!AnyCarries(shape, out string why))
        {
            ContractDefinition definition = board != null ? board.Definition(contract.definitionId) : null;
            string step = Step(definition?.solution);
            if (step == "" && shape.Spans)
                step = $": {why}" + (string.IsNullOrEmpty(definition?.advice) ? "" : $" · {definition.advice}");
            return "Too large for your vehicles" + step;
        }
        if (station != null && !Carries(station, shape, out why))
            return shape.Spans ? $"{station.displayName} cannot carry it ({why}): take a vehicle that can"
                : $"Too large for {station.displayName}: take a vehicle that can carry it";
        if (station != null && station.TryGetComponent(out CargoBay bay) && bay.Cargo == null && bay.Nearest() == cargo)
            return station.AtRest ? "Press G to load the cargo" : "Stop to load the cargo";
        return $"Fetch the cargo{Where(contract.body, cargo.Standing.Anchor.bodyPosition, from)}";
    }

    /// <summary>Whether the empty vehicle can carry cargo of this shape, and why not; true for a vehicle without a design.</summary>
    static bool Carries(DriveStation station, in CargoPlacement.Shape shape, out string why)
    {
        why = null;
        return !station.TryGetComponent(out VehicleAssembly vehicle) || vehicle.Design == null
            || PartCarrying.Fits(shape, vehicle.Design, PartCatalogue.Main, out why);
    }

    /// <summary>Whether a vehicle of the player's can carry cargo of this shape; true without vehicles. <paramref name="why"/> is the first one's reason.</summary>
    static bool AnyCarries(in CargoPlacement.Shape shape, out string why)
    {
        why = null;
        IReadOnlyList<DriveStation> stations = DriveStation.All;
        if (stations.Count == 0)
            return true;
        for (int i = 0; i < stations.Count; i++)
        {
            if (Carries(stations[i], shape, out string reason))
                return true;
            why ??= $"{stations[i].displayName}: {reason}";
        }
        return false;
    }

    /// <summary>": buy a Cargo Rack at the depot (P)": the next step towards fitting the part, from where the player's are.</summary>
    static string Step(string part)
    {
        PartDefinition definition = string.IsNullOrEmpty(part) ? null : PartCatalogue.Main.Find(part);
        if (definition == null)
            return "";
        string name = definition.displayName;
        PartTrade trade = PartTrade.Instance;
        if (trade == null || !trade.Ready)
            return $": a {name} would carry it";
        bool depot = false, carried = false, workshop = false, fitting = false;
        foreach (var (key, count) in trade.Ledger.Entries)
        {
            if (count <= 0 || key.part != part || key.owner != CompanyRegistry.PlayerId)
                continue;
            if (key.location.kind == StockLocation.Kind.Cargo)
                carried = true;
            else if (key.location.id == PartTrade.DepotSite)
                depot = true;
            else if (key.location.id == PartTrade.WorkshopSite)
                workshop = true;
            else
                fitting = true; // reserved for an assembly job
        }
        return fitting ? $": the {name} is being fitted"
            : workshop ? $": fit the {name} in the garage (V)"
            : carried ? $": bring the {name} to the workshop"
            : depot ? $": fetch the {name} from the depot"
            : $": buy a {name} at the depot (P)";
    }

    /// <summary>" · 340 m · 35° left": the distance and the turn towards a point in body axes.</summary>
    static string Where(CelestialBody body, Vector3D point, Transform from)
    {
        if (from == null)
            return "";
        Vector3D here = BodyAxes.FromScene(body, from.gameObject.scene, from.position);
        double distance = (point - here).magnitude;
        string text = distance < 1000 ? $" · {distance:F0} m" : distance < 100000 ? $" · {distance / 1000:F1} km" : $" · {distance / 1000:F0} km";
        // From far away left and right mean nothing.
        if (distance > 50000)
            return text;

        Quaternion toScene = BodyAxes.ToSceneRotation(body, from.gameObject.scene);
        Vector3 up = toScene * here.normalized.ToVector3();
        Vector3 to = Vector3.ProjectOnPlane(toScene * (point - here).ToVector3(), up);
        Vector3 ahead = Vector3.ProjectOnPlane(from.forward, up);
        if (to.sqrMagnitude < 1e-4f || ahead.sqrMagnitude < 1e-4f)
            return text;
        int turn = Mathf.RoundToInt(Vector3.SignedAngle(ahead, to, up));
        return text + (Mathf.Abs(turn) < 3 ? " · ahead" : turn > 0 ? $" · {turn}° right" : $" · {-turn}° left");
    }

    static void Set(Label label, string text)
    {
        if (label.text != text)
            label.text = text;
    }
}
