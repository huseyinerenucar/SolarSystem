using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// One piece of solid cargo (stage 3.6): its id, name, mass and size. The component sits on a box
/// whose transform is at its centre, either standing on the ground (<see cref="StandingCargo"/>)
/// or secured to a vehicle (<see cref="CargoBay"/>). Loading destroys the one and builds the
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
    }

    static readonly List<Cargo> all = new();

    public Item Data { get; private set; }

    /// <summary>The standing entity, or null while the cargo is on a vehicle.</summary>
    public StandingCargo Standing { get; private set; }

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
        name = item.displayName;
        gameObject.AddComponent<BoxCollider>().size = item.size;
        BuildLook(transform, item.size);
    }

    /// <summary>A painted crate with two straps, filling <paramref name="size"/>. Drawn only: no colliders.</summary>
    public static void BuildLook(Transform parent, Vector3 size)
    {
        PartCatalogue catalogue = PartCatalogue.Main;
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

    public static void Write(SaveWriter w, in Item item)
    {
        w.Write(item.id);
        w.Write(item.displayName);
        w.Write(item.mass);
        w.Write(item.size);
    }

    public static Item Read(SaveReader r) => new()
    {
        id = r.ReadString(),
        displayName = r.ReadString(),
        mass = r.ReadFloat(),
        size = r.ReadVector3(),
    };
}
