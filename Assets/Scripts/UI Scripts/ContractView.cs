using System;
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
        Set(title, $"{contract.title} · {DeliveryContract.Amount(contract.payment)}");
        Set(task, TaskLine(contract, station, station != null ? station.transform : view));
        Set(balance, $"Balance {DeliveryContract.Amount(company.Balance)}");
    }

    /// <summary>What to do next, with the distance and the direction.</summary>
    public static string TaskLine(DeliveryContract contract, DriveStation station, Transform from)
    {
        if (contract.Status == DeliveryContract.State.Delivered)
            return contract.DeliveredDamage > 0f ? $"Delivered ({CargoDamage.Describe(contract.DeliveredDamage)}) and paid" : "Delivered and paid";
        Cargo cargo = Cargo.Find(contract.cargoId);
        if (cargo == null)
            return "Cargo lost";
        if (contract.CargoInZone)
            return contract.Dwell > 0 ? "In the zone: handing over" : "In the zone: stop";
        if (cargo.Loose != null)
            return $"The cargo broke loose{Where(contract.body, cargo.Loose.BodyPosition(out _), from)}";
        if (cargo.Standing == null)
            return $"Bring the cargo to the zone{Where(contract.body, contract.zoneCentre, from)}";
        if (station != null && station.TryGetComponent(out CargoBay bay) && bay.Cargo == null && bay.Nearest() == cargo)
            return station.AtRest ? "Press G to load the cargo" : "Stop to load the cargo";
        return $"Fetch the cargo{Where(contract.body, cargo.Standing.Anchor.bodyPosition, from)}";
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
