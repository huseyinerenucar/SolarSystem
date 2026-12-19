using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>
/// The garage panel (stage 4.2), shown while the <see cref="Garage"/> is open: the parts to place
/// with how many the workshop has, the saved groups, the turn and mirror state, why the design
/// cannot be built yet, the parts the work takes and gives back, how long it takes, and the
/// buttons that start or cancel it.
/// </summary>
public class GarageView
{
    readonly VisualElement panel, partList;
    readonly Label title, status, hint;
    readonly Button undo, redo, mirror, start, cancel, saveGroup;
    readonly List<(string part, Button button)> partButtons = new();
    readonly List<(SubAssembly group, Button button)> groupButtons = new();
    // Every panel of the document, also those that ignore the pointer.
    readonly List<VisualElement> panels;
    Garage shown;
    int groupsShown = -1;

    public GarageView(VisualElement root)
    {
        panel = Find<VisualElement>(root, "Garage_Panel");
        partList = Find<VisualElement>(root, "GarageParts_List");
        title = Find<Label>(root, "GarageTitle_Label");
        status = Find<Label>(root, "GarageStatus_Label");
        hint = Find<Label>(root, "GarageHint_Label");
        undo = Find<Button>(root, "GarageUndo_Button");
        redo = Find<Button>(root, "GarageRedo_Button");
        mirror = Find<Button>(root, "GarageMirror_Button");
        saveGroup = Find<Button>(root, "GarageGroup_Button");
        start = Find<Button>(root, "GarageStart_Button");
        cancel = Find<Button>(root, "GarageCancel_Button");
        panel.style.display = DisplayStyle.None;
        panels = root.Query<VisualElement>(className: "translucent-element").ToList();
        undo.clicked += () => shown?.Undo();
        redo.clicked += () => shown?.Redo();
        mirror.clicked += () => { if (shown != null) shown.Mirrored = !shown.Mirrored; };
        saveGroup.clicked += () => { if (shown != null) PartTrade.Notify(shown.SaveGroup($"Group {shown.Groups.Count + 1}")); };
        start.clicked += () => { if (shown != null && shown.IsOpen) PartTrade.Notify(shown.StartWork()); };
        cancel.clicked += () => { if (shown != null) PartTrade.Notify(shown.CancelWork()); };
    }

    static T Find<T>(VisualElement root, string name) where T : VisualElement =>
        root.Q<T>(name) ?? throw new InvalidOperationException($"UI document has no {typeof(T).Name} '{name}'.");

    /// <summary>Show the garage, or nothing; call every frame.</summary>
    public void Refresh(Garage garage)
    {
        bool open = garage != null && garage.IsOpen && PartTrade.Instance != null && PartTrade.Instance.Ready;
        panel.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
        if (!open)
            return;
        if (garage != shown)
        {
            shown = garage;
            garage.OverPanel = Contains;
            groupsShown = -1;
        }
        if (partButtons.Count == 0 || groupsShown != garage.Groups.Count)
            Build(garage);

        PartTrade trade = PartTrade.Instance;
        AssemblyJob job = garage.Job;
        RefitBill bill = RefitBill.Of(garage.Vehicle, garage.Draft.Design);
        Set(title, $"Garage · {garage.Vehicle.name}");
        foreach (var (part, button) in partButtons)
        {
            int available = Available(trade, bill, part);
            button.text = $"{PartCatalogue.Main.Get(part).displayName} · {available}";
            button.SetEnabled(job == null);
            Mark(button, garage.Selected == part);
        }
        foreach (var (group, button) in groupButtons)
        {
            button.SetEnabled(job == null);
            Mark(button, garage.SelectedGroup == group);
        }
        undo.SetEnabled(job == null);
        redo.SetEnabled(job == null);
        mirror.SetEnabled(job == null);
        saveGroup.SetEnabled(job == null && garage.Picked.Count > 0);
        Mark(mirror, garage.Mirrored);
        start.style.display = job == null ? DisplayStyle.Flex : DisplayStyle.None;
        cancel.style.display = job != null ? DisplayStyle.Flex : DisplayStyle.None;
        Set(status, Status(trade, garage, bill));
        Set(hint, job != null
            ? "Esc or V closes · the vehicle is locked until the work ends"
            : "Click places · right click or Del removes · right drag turns the view · R/T/Y turn the part (Shift back) · M mirror · Shift+click picks a group · Ctrl+Z/Y · Enter starts · Esc closes");
    }

    /// <summary>The workshop's loose parts plus those the edits took off the vehicle, minus those they added.</summary>
    static int Available(PartTrade trade, RefitBill bill, string part)
    {
        int n = trade.Ledger.Count(part, trade.Player.AccountId, trade.Workshop) + bill.ReturnedCount(part);
        foreach (var (id, count) in bill.needed)
            if (id == part)
                n -= count;
        return n;
    }

    static void WheelStatus(StringBuilder text, VehicleAssembly vehicle, PartCatalogue catalogue)
    {
        text.Append("Wheel wear");
        int number = 0;
        for (int i = 0; i < vehicle.Design.parts.Count; i++)
        {
            if (catalogue.Get(vehicle.Design.parts[i].part).role != PartRole.Wheel)
                continue;
            float wear = vehicle.WearOf(i);
            text.Append($" · {++number}: {Mathf.FloorToInt(wear * 100)}%");
            if (wear >= WheelWear.ScrapAt)
                text.Append('*');
        }
        if (vehicle.Busy != null)
            return;
        List<int> worn = vehicle.WornWheels();
        if (worn.Count == 0)
            text.Append($"\nN renews wheels at {WheelWear.ScrapAt * 100:0}% wear");
        else
        {
            double seconds = AssemblyLabour.RenewalSeconds(vehicle.Design, worn, catalogue);
            text.Append($"\nN · Renew {worn.Count} marked wheel{(worn.Count == 1 ? "" : "s")} (*) · {NBodySimulation.FormatTime(seconds)}");
        }
    }

    /// <summary>
    /// For each open contract's long cargo, whether the draft carries it and why not: "Steel
    /// girder: support span 2.20 / 2.50 m · lane blocked by Mast".
    /// </summary>
    static void CargoStatus(StringBuilder text, VehicleDesign design, PartCatalogue catalogue)
    {
        ContractBoard board = ContractBoard.Instance;
        if (board == null || design == null)
            return;
        foreach (DeliveryContract contract in board.Contracts)
        {
            if (contract.Status == DeliveryContract.State.Delivered)
                continue;
            Cargo cargo = Cargo.Find(contract.cargoId);
            if (cargo == null || !cargo.Data.Shape.Spans)
                continue;
            text.Append(PartCarrying.Fits(cargo.Data.Shape, design, catalogue, out string why)
                ? $"\n{cargo.Data.displayName}: carries it"
                : $"\n{cargo.Data.displayName}: {why}");
        }
    }

    /// <summary>Why the design cannot be built, what the work takes and gives back and how long it takes.</summary>
    public static string Status(PartTrade trade, Garage garage) =>
        Status(trade, garage, RefitBill.Of(garage.Vehicle, garage.Draft.Design));

    static string Status(PartTrade trade, Garage garage, RefitBill bill)
    {
        PartCatalogue catalogue = PartCatalogue.Main;
        VehicleDesign before = garage.Vehicle.Design, after = garage.Draft.Design;
        var text = new StringBuilder();
        WheelStatus(text, garage.Vehicle, catalogue);
        if (garage.Job != null)
            return text.Append($"\n{garage.Vehicle.Busy}").ToString();
        text.Append($"\nTurn {garage.Turns.x * 90}° {garage.Turns.y * 90}° {garage.Turns.z * 90}°");
        if (garage.Mirrored)
            text.Append(" · mirrored");
        CargoStatus(text, after, catalogue);
        double seconds = AssemblyLabour.Seconds(before, after, catalogue);
        if (seconds == 0)
        {
            text.Append("\nNo changes");
            return text.ToString();
        }
        if (bill.needed.Count > 0)
            text.Append($"\nTakes: {List(bill.needed)}");
        if (bill.returned.Count > 0 || bill.returnedUsed.Count > 0)
        {
            var back = new List<string>();
            if (bill.returned.Count > 0)
                back.Add(List(bill.returned));
            foreach (var (part, wear) in bill.returnedUsed)
                back.Add($"{catalogue.Find(part)?.displayName ?? part} ({Mathf.FloorToInt(wear * 100)}% worn)");
            text.Append($"\nGives back: {string.Join(", ", back)}");
        }
        if (bill.scrapped > 0)
            text.Append($"\nScraps {bill.scrapped} worn wheel{(bill.scrapped == 1 ? "" : "s")}");
        text.Append($"\nWork: {NBodySimulation.FormatTime(seconds)}");
        var problems = new List<string>(garage.Draft.Errors);
        problems.AddRange(bill.Missing(trade.Ledger, trade.Player.AccountId, trade.Workshop, p => catalogue.Find(p)?.displayName ?? p));
        for (int i = 0; i < Math.Min(problems.Count, 4); i++)
            text.Append($"\n× {problems[i]}");
        if (problems.Count > 4)
            text.Append($"\n× and {problems.Count - 4} more");
        return text.ToString();

        string List(List<(string part, int count)> parts)
        {
            var names = new List<string>();
            foreach (var (part, count) in parts)
            {
                string name = catalogue.Find(part)?.displayName ?? part;
                names.Add(count == 1 ? name : $"{count} × {name}");
            }
            return string.Join(", ", names);
        }
    }

    void Build(Garage garage)
    {
        partList.Clear();
        partButtons.Clear();
        groupButtons.Clear();
        var none = new Button { text = "Remove / pick", focusable = false };
        none.AddToClassList("garage-part");
        none.clicked += () => garage.Select(null);
        partList.Add(none);
        foreach (PartDefinition d in PartCatalogue.Main.parts)
        {
            if (d == null)
                continue;
            var button = new Button { focusable = false };
            button.AddToClassList("garage-part");
            string part = d.id;
            button.clicked += () => garage.Select(part);
            partList.Add(button);
            partButtons.Add((part, button));
        }
        foreach (SubAssembly group in garage.Groups)
        {
            var button = new Button { text = $"{group.Name} · {group.Parts.Count} parts", focusable = false };
            button.AddToClassList("garage-part");
            SubAssembly chosen = group;
            button.clicked += () => garage.SelectGroup(chosen);
            partList.Add(button);
            groupButtons.Add((group, button));
        }
        groupsShown = garage.Groups.Count;
    }

    // Over any element that takes the pointer: a click on the parts or the time panel must not
    // reach the vehicle behind it. The elements that hold the garage panel are the screen-wide
    // layout, not a panel.
    bool Contains(Vector2 screen)
    {
        if (panel.panel == null)
            return false;
        Vector2 point = RuntimePanelUtils.ScreenToPanel(panel.panel, new Vector2(screen.x, Screen.height - screen.y));
        VisualElement hit = panel.panel.Pick(point);
        if (hit != null && (hit == panel || !hit.Contains(panel)))
            return true;
        // The status panels (contract, drive, time status) let the pointer through, so Pick does
        // not see them; a part must not land behind their text either.
        foreach (VisualElement p in panels)
            if (p.resolvedStyle.display != DisplayStyle.None && p.worldBound.Contains(point))
                return true;
        return false;
    }

    static void Mark(VisualElement e, bool on) => e.EnableInClassList("active", on);

    static void Set(Label label, string text)
    {
        if (label.text != text)
            label.text = text;
    }
}
