using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// One piece of solid cargo (stage 3.6): its id, name, mass and size. The component sits on a box
/// whose transform is at its centre, either standing on the ground (<see cref="StandingCargo"/>)
/// secured to a vehicle (<see cref="CargoBay"/>) or loose after breaking away from one
/// (<see cref="LooseCargo"/>). Going from one to another destroys the one and builds the
/// other, so there is never more than one with an id. It holds no state of its own for a save:
/// whichever of the two has it writes it with <see cref="Write"/>.
/// </summary>
[DisallowMultipleComponent]
public class Cargo : MonoBehaviour
{
    /// <summary>What a piece of cargo is, wherever it is.</summary>
    public struct Item
    {
        public string id, displayName;
        /// <summary>Kilograms.</summary>
        public float mass;
        /// <summary>Metres.</summary>
        public Vector3 size;
        /// <summary>Centre of mass from the box's centre, metres, cargo axes (stage 4.3).</summary>
        public Vector3 centreOfMass;
        /// <summary>Friction coefficient against a vehicle's deck.</summary>
        public float friction;
        /// <summary>Specific force it takes without harm, m/s² (0: it cannot be damaged).</summary>
        public float fragility;
        /// <summary>Velocity change above <see cref="fragility"/> that destroys it, m/s.</summary>
        public float breakDeltaV;
        /// <summary>0 intact, 1 destroyed.</summary>
        public float damage;
        /// <summary>
        /// 0 for cargo that stands on one cargo space; for long cargo (stage 4.4) the share of its
        /// length that may reach past its supports at each end (<see cref="CargoPlacement"/>).
        /// </summary>
        public float overhang;
        /// <summary>The prop it is drawn with, sliced to its size; empty for a crate.</summary>
        public string look;

        /// <summary>What <see cref="CargoPlacement"/> needs to know of it.</summary>
        public CargoPlacement.Shape Shape => new() { size = size, centreOfMass = centreOfMass, overhang = overhang };

        /// <summary>
        /// A packed crate: centre of mass at its middle, a steel-shod crate on an aluminium deck
        /// (μ 0.3; UNECE CTU Code appendix 2 gives 0.25–0.4 for crates on metal, on Earth), a
        /// design shock level of 15 g, and 4 m/s of excess shock that wrecks it.
        /// </summary>
        public static Item Crate(string id, string displayName, float mass, Vector3 size) => new()
        {
            id = id,
            displayName = displayName,
            mass = mass,
            size = size,
            friction = 0.3f,
            fragility = 15f * 9.80665f,
            breakDeltaV = 4f,
        };

        /// <summary>What the restraint needs to know of it, with the lashings of the place it stands on.</summary>
        public CargoRestraint.Load Restraint(float tieDown) => new()
        {
            mass = mass,
            size = size,
            centreOfMass = centreOfMass,
            friction = friction,
            tieDown = tieDown,
        };
    }

    static readonly List<Cargo> all = new();

    public Item Data { get; private set; }

    /// <summary>The standing entity, or null while the cargo is on a vehicle.</summary>
    public StandingCargo Standing { get; private set; }

    /// <summary>The loose entity, or null unless the cargo broke loose and has not come to rest (stage 4.3).</summary>
    public LooseCargo Loose { get; private set; }

    /// <summary>Every piece of cargo in the game, standing or carried.</summary>
    public static IReadOnlyList<Cargo> All => all;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay() => all.Clear();

    void OnEnable() => all.Add(this);
    void OnDisable() => all.Remove(this);

    public static Cargo Find(string id) => string.IsNullOrEmpty(id) ? null : all.Find(c => c.Data.id == id);

    /// <summary>Fill in the cargo and build its box: one collider on this object, and the crate that is drawn.</summary>
    public void Build(in Item item)
    {
        Data = item;
        Standing = GetComponent<StandingCargo>();
        Loose = GetComponent<LooseCargo>();
        name = item.displayName;
        if (!TryGetComponent(out BoxCollider box))
            box = gameObject.AddComponent<BoxCollider>();
        box.size = item.size;
        BuildLook(transform, item.size, item.look);
    }

    /// <summary>
    /// The prop <paramref name="look"/> sliced to <paramref name="size"/>, or a painted crate with
    /// two straps for none. Drawn only: no colliders.
    /// </summary>
    public static void BuildLook(Transform parent, Vector3 size, string look = null)
    {
        // The baked prop keeps its edges, corners and straps at any size; primitives otherwise.
        if (PropLibrary.PlaceSliced(parent, string.IsNullOrEmpty(look) ? "Crate" : look, Vector3.zero, Quaternion.identity, size) != null)
            return;
        PartCatalogue catalogue = PartCatalogue.Main;
        if (!string.IsNullOrEmpty(look))
        {
            Box(look, Vector3.zero, size, catalogue.strapMaterial);
            return;
        }
        const float strap = 0.01f;
        Box("Crate", Vector3.zero, size - 2 * strap * Vector3.one, catalogue.cargoMaterial);
        foreach (float side in new[] { -0.25f, 0.25f })
            Box("Strap", new Vector3(side * size.x, 0, 0), new Vector3(0.05f, size.y, size.z), catalogue.strapMaterial);

        void Box(string part, Vector3 at, Vector3 scale, Material material)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            DestroyImmediate(go.GetComponent<Collider>());
            go.name = part;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = at;
            go.transform.localScale = scale;
            if (material != null)
                go.GetComponent<Renderer>().sharedMaterial = material;
        }
    }

    /// <summary>Take the cargo out of the game now; Destroy alone waits until the end of the frame.</summary>
    public void Remove()
    {
        gameObject.SetActive(false);
        transform.SetParent(null, false);
        Destroy(gameObject);
    }

    /// <summary>The layout <see cref="Write"/> writes: 2 added the stage 4.3 fields, 3 the overhang and the look.</summary>
    public const int Format = 3;

    /// <summary>The item as its owners save it, in layout <see cref="Format"/>.</summary>
    public static void Write(SaveWriter w, in Item item)
    {
        w.Write(item.id);
        w.Write(item.displayName);
        w.Write(item.mass);
        w.Write(item.size);
        w.Write(item.centreOfMass);
        w.Write(item.friction);
        w.Write(item.fragility);
        w.Write(item.breakDeltaV);
        w.Write(item.damage);
        w.Write(item.overhang);
        w.Write(item.look ?? "");
    }

    /// <summary>
    /// Read an item written in layout <paramref name="format"/> (see <see cref="Format"/>; each
    /// owner maps its own state version to it): before 2 it was a box with no more than its mass
    /// and size, read as an intact crate; before 3 it stood on one cargo space.
    /// </summary>
    public static Item Read(SaveReader r, int format)
    {
        string id = r.ReadString(), displayName = r.ReadString();
        float mass = r.ReadFloat();
        Vector3 size = r.ReadVector3();
        Item item = Item.Crate(id, displayName, mass, size);
        if (format < 2)
            return item;
        item.centreOfMass = r.ReadVector3();
        item.friction = r.ReadFloat();
        item.fragility = r.ReadFloat();
        item.breakDeltaV = r.ReadFloat();
        item.damage = r.ReadFloat();
        if (format >= 3)
        {
            item.overhang = r.ReadFloat();
            item.look = r.ReadString();
            if (!(item.overhang >= 0f && item.overhang < 0.5f))
                throw new System.IO.InvalidDataException($"Cargo '{id}': bad overhang {item.overhang}.");
        }
        if (!(mass > 0f) || !(item.friction >= 0f) || !(item.damage >= 0f && item.damage <= 1f)
            || Mathf.Abs(item.centreOfMass.x) > 0.5f * size.x || Mathf.Abs(item.centreOfMass.y) > 0.5f * size.y
            || Mathf.Abs(item.centreOfMass.z) > 0.5f * size.z)
            throw new System.IO.InvalidDataException($"Cargo '{id}': bad mass, friction, damage or centre of mass.");
        return item;
    }

    /// <summary>Damage the cargo took, kept with its other data wherever it goes.</summary>
    public void SetDamage(float damage)
    {
        Item item = Data;
        item.damage = Mathf.Clamp01(damage);
        Data = item;
    }
}
