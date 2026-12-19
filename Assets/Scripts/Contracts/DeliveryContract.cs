using UnityEngine;

/// <summary>
/// A delivery to a zone on a body's surface (stages 1.5 and 3.6). After every physics
/// step it checks the cargo, secured to a vehicle, standing on the ground or lying loose: inside the zone and
/// nearly still relative to the ground for <see cref="dwellSeconds"/>, the delivery is complete
/// and the company is paid once. The payment is a clock event, so it ends fast-forward.
///
/// The check is a state machine on the step, not a trigger: entering the zone is not an
/// event that a load could repeat, and the dwell time and the paid state are saved. The
/// payment reference is the contract's id, so the company refuses a second payment too.
///
/// It saves the terms resolved when it opened (state version 3): its definition, the cargo, the
/// pickup point, the zone and the payment, so a later change of the definition or of the rules
/// that place sites does not move an open job. The <see cref="ContractBoard"/> ties the body and
/// the company to it after a load.
/// </summary>
public class DeliveryContract : MonoBehaviour, ISaveable
{
    public enum State { Open, Delivered }

    [Tooltip("Body the zone is fixed to.")]
    public CelestialBody body;
    [Tooltip("Zone centre in the body's axes, metres from its centre.")]
    public Vector3D zoneCentre;
    [Tooltip("Zone radius, metres, measured along the surface plane (height ignored).")]
    public float zoneRadius = 10f;
    [Tooltip("Largest speed over the ground that counts as stopped, m/s.")]
    public float stoppedSpeed = 0.2f;
    [Tooltip("Time the cargo must stay stopped in the zone, seconds.")]
    public float dwellSeconds = 3f;
    [Tooltip("Id of the Cargo, or save id of an entity that is the cargo itself.")]
    public string cargoId;
    public string title = "Delivery";
    public long payment = 100000;
    public Company company;
    [Tooltip("Id of the ContractDefinition it was opened from; empty for a contract made by code.")]
    public string definitionId;
    [Tooltip("Save id of the company that is paid.")]
    public string payeeId;
    [Tooltip("Where the cargo was picked up: a direction from the body's centre, in its axes.")]
    public Vector3D pickup;

    /// <summary>The pickup point as a direction in body axes.</summary>
    public Unity.Mathematics.double3 PickupDirection => new(pickup.x, pickup.y, pickup.z);

    /// <summary>
    /// True after loading a state from before version 3, which saved no terms: the board fills
    /// them in from the definition and the sites as they were found then.
    /// </summary>
    public bool LegacyTerms { get; set; }

    public State Status { get; private set; } = State.Open;
    /// <summary>Time stopped in the zone so far, seconds.</summary>
    public double Dwell { get; private set; }
    public bool CargoInZone { get; private set; }
    /// <summary>Clock time of the payment, or NaN.</summary>
    public double DeliveredAt { get; private set; } = double.NaN;
    /// <summary>
    /// Damage of the cargo when it was handed over, 0 intact to 1 destroyed (stage 4.3). Recorded
    /// only: the cut from the payment is stage 5.2.
    /// </summary>
    public float DeliveredDamage { get; private set; }

    SimulationLoop loop;

    string Reference => TryGetComponent(out SaveId id) && !string.IsNullOrEmpty(id.id) ? id.id : name;

    void OnEnable() => Subscribe();

    void Start() => Subscribe();

    void OnDisable()
    {
        if (loop != null)
            loop.AfterPhysicsStep -= Check;
        loop = null;
    }

    void Subscribe()
    {
        if (loop != null || SimulationLoop.Instance == null)
            return;
        loop = SimulationLoop.Instance;
        loop.AfterPhysicsStep += Check;
    }

    void Check(float dt)
    {
        if (Status != State.Open || body == null || company == null)
            return;
        if (!TryLocateCargo(out Vector3D local, out double speed))
        {
            CargoInZone = false;
            Dwell = 0;
            return;
        }

        Vector3D up = zoneCentre.normalized;
        Vector3D offset = local - zoneCentre;
        Vector3D lateral = offset - up * Vector3D.Dot(offset, up);
        CargoInZone = lateral.magnitude <= zoneRadius;

        if (CargoInZone && speed <= stoppedSpeed)
            Dwell += dt;
        else
            Dwell = 0;

        if (Dwell >= dwellSeconds - 1e-6)
        {
            double now = loop.Clock.Time + loop.Clock.Step; // the clock ticks after this callback
            // A contract whose payment the company already holds (state lost or rolled back)
            // closes without paying again.
            if (!company.HasPaid(Reference))
                company.Pay(Reference, payment, now);
            Status = State.Delivered;
            DeliveredAt = now;
            Cargo cargo = Cargo.Find(cargoId);
            DeliveredDamage = cargo != null ? cargo.Data.damage : 0f;
            string condition = DeliveredDamage > 0f ? $", cargo {CargoDamage.Describe(DeliveredDamage)}" : "";
            loop.Clock.Schedule($"{title}: delivered{condition}, {Amount(payment)} paid", now);
        }
    }

    /// <summary>
    /// An amount of money as the player sees it, in groups of three digits with (no-break) spaces:
    /// a comma or a point would read as a decimal sign to half of the players.
    /// </summary>
    public static string Amount(long amount) =>
        amount.ToString("N0", System.Globalization.CultureInfo.InvariantCulture).Replace(',', '\u00a0');

    /// <summary>The cargo's position in the body's axes and its speed over the ground, whatever frame its scene is in.</summary>
    bool TryLocateCargo(out Vector3D position, out double speed)
    {
        position = default;
        speed = 0;
        Cargo cargo = Cargo.Find(cargoId);
        if (cargo != null && cargo.Standing != null)
        {
            position = cargo.Standing.Anchor.bodyPosition;
            return cargo.Standing.Anchor.body == body;
        }

        Rigidbody rb;
        Vector3 at, velocity;
        if (cargo != null && cargo.Loose != null)
        {
            // Broken loose: a body of its own, wherever it lies or rolls.
            rb = cargo.Loose.Body;
            at = rb.worldCenterOfMass;
            velocity = rb.linearVelocity;
        }
        else if (cargo != null)
        {
            rb = cargo.GetComponentInParent<Rigidbody>();
            if (rb == null)
                return false;
            at = rb.position + rb.rotation * cargo.transform.localPosition;
            velocity = rb.GetPointVelocity(at);
        }
        else
        {
            SaveId entity = SaveId.Find(cargoId);
            if (entity == null || !entity.TryGetComponent(out rb))
                return false;
            at = rb.worldCenterOfMass;
            velocity = rb.linearVelocity;
        }
        ReferenceFrame scene = PhysicsIsland.FrameOf(rb.gameObject.scene);
        Vector3D world = scene.SceneToWorld(new Vector3D(at));
        Vector3D worldVelocity = scene.SceneToWorldVelocity(new Vector3D(at), new Vector3D(velocity));
        ReferenceFrame fixedFrame = ReferenceFrame.BodyFixed(body, Vector3D.zero);
        position = fixedFrame.WorldToScene(world);
        speed = fixedFrame.WorldToSceneVelocity(world, worldVelocity).magnitude;
        return true;
    }

    /// <summary>Version 2: the damage of the delivered cargo. Version 3: the terms.</summary>
    public int StateVersion => 3;

    public void WriteState(SaveWriter w)
    {
        w.Write((int)Status);
        w.Write(Dwell);
        w.Write(CargoInZone);
        w.Write(DeliveredAt);
        w.Write(DeliveredDamage);
        w.Write(definitionId);
        w.Write(cargoId);
        w.Write(title);
        w.Write(payeeId);
        w.Write(pickup);
        w.Write(zoneCentre);
        w.Write(zoneRadius);
        w.Write(payment);
    }

    public void ReadState(SaveReader r)
    {
        Status = (State)r.ReadInt();
        Dwell = r.ReadDouble();
        CargoInZone = r.ReadBool();
        DeliveredAt = r.ReadDouble();
        DeliveredDamage = r.StateVersion >= 2 ? r.ReadFloat() : 0f;
        // Older states keep the terms the contract was built with.
        LegacyTerms = r.StateVersion < 3;
        if (LegacyTerms)
            return;
        definitionId = r.ReadString();
        cargoId = r.ReadString();
        title = r.ReadString();
        payeeId = r.ReadString();
        pickup = r.ReadVector3D();
        zoneCentre = r.ReadVector3D();
        zoneRadius = r.ReadFloat();
        payment = r.ReadLong();
    }
}
