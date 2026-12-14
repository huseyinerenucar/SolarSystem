using UnityEngine;

/// <summary>
/// A delivery to a zone on a body's surface (prototype for stage 1.5). After every physics
/// step it checks the cargo entity: inside the zone and nearly still relative to the ground
/// for <see cref="dwellSeconds"/>, the delivery is complete and the company is paid once.
///
/// The check is a state machine on the step, not a trigger: entering the zone is not an
/// event that a load could repeat, and the dwell time and the paid state are saved. The
/// payment reference is the contract's id, so the company refuses a second payment too.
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
    [Tooltip("Save id of the entity carrying the cargo.")]
    public string cargoId;
    public long payment = 100000;
    public Company company;

    public State Status { get; private set; } = State.Open;
    /// <summary>Time stopped in the zone so far, seconds.</summary>
    public double Dwell { get; private set; }
    public bool CargoInZone { get; private set; }
    /// <summary>Clock time of the payment, or NaN.</summary>
    public double DeliveredAt { get; private set; } = double.NaN;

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
        if (Status != State.Open || body == null)
            return;
        SaveId cargo = SaveId.Find(cargoId);
        Rigidbody rb = cargo != null ? cargo.GetComponent<Rigidbody>() : null;
        if (rb == null)
        {
            CargoInZone = false;
            Dwell = 0;
            return;
        }

        // Position and velocity in the body's own axes, whatever frame the scene is in.
        ReferenceFrame scene = PhysicsIsland.FrameOf(rb.gameObject.scene);
        Vector3D world = scene.SceneToWorld(new Vector3D(rb.worldCenterOfMass));
        Vector3D worldVelocity = scene.SceneToWorldVelocity(new Vector3D(rb.worldCenterOfMass), new Vector3D(rb.linearVelocity));
        ReferenceFrame fixedFrame = ReferenceFrame.BodyFixed(body, Vector3D.zero);
        Vector3D local = fixedFrame.WorldToScene(world);
        Vector3D groundVelocity = fixedFrame.WorldToSceneVelocity(world, worldVelocity);

        Vector3D up = zoneCentre.normalized;
        Vector3D offset = local - zoneCentre;
        Vector3D lateral = offset - up * Vector3D.Dot(offset, up);
        CargoInZone = lateral.magnitude <= zoneRadius;

        if (CargoInZone && groundVelocity.magnitude <= stoppedSpeed)
            Dwell += dt;
        else
            Dwell = 0;

        if (Dwell >= dwellSeconds - 1e-6)
        {
            double now = loop.Clock.Time + loop.Clock.Step; // the clock ticks after this callback
            // A contract whose payment the company already holds (state lost or rolled back)
            // closes without paying again.
            if (company != null && !company.HasPaid(Reference))
                company.Pay(Reference, payment, now);
            Status = State.Delivered;
            DeliveredAt = now;
        }
    }

    public int StateVersion => 1;


    public void WriteState(SaveWriter w)
    {
        w.Write((int)Status);
        w.Write(Dwell);
        w.Write(CargoInZone);
        w.Write(DeliveredAt);
    }

    public void ReadState(SaveReader r)
    {
        Status = (State)r.ReadInt();
        Dwell = r.ReadDouble();
        CargoInZone = r.ReadBool();
        DeliveredAt = r.ReadDouble();
    }
}
