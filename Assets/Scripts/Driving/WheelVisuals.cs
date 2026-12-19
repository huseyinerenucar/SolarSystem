using UnityEngine;

/// <summary>
/// Draws a <see cref="SuspensionVehicle"/>'s wheels on the body's interpolated visual: at the
/// suspension's height, turned by the steering and rolled by the wheel's spin. It also puts the
/// parts' baked props on them. Cosmetic: it reads the vehicle and writes nothing back.
/// </summary>
[RequireComponent(typeof(SuspensionVehicle), typeof(InterpolatedBody))]
[DefaultExecutionOrder(105)]
public class WheelVisuals : MonoBehaviour
{
    /// <summary>Radius and width the wheel prop was modelled at, m.</summary>
    // The baked wheel's radius and width (metres), which the prop is scaled from.
    public const float PropRadius = 0.4f, PropWidth = 0.23f;

    SuspensionVehicle vehicle;
    Transform[] wheels;
    float[] roll, drop;
    double lastTime;

    /// <summary>Build a wheel for each of the vehicle's; call once its wheels are set, and again after the visual was rebuilt.</summary>
    public void Build(Material material)
    {
        vehicle = GetComponent<SuspensionVehicle>();
        // The parts' props go on the parts themselves, so the drawn copy has to be made again.
        if (DressParts())
            GetComponent<InterpolatedBody>().Rebuild();
        Transform parent = GetComponent<InterpolatedBody>().Visual;
        int n = vehicle.wheels.Length;
        wheels = new Transform[n];
        roll = new float[n];
        drop = new float[n];
        for (int i = 0; i < n; i++)
        {
            wheels[i] = new GameObject($"Wheel {i + 1}").transform;
            wheels[i].SetParent(parent, false);
            // The baked wire-mesh wheel (Tools/Blender/props.py) has its outer face toward +x, so
            // the left wheels are turned round; without the prop, primitives.
            Vector3 scale = new(vehicle.wheelWidth / PropWidth, vehicle.wheelRadius / PropRadius, vehicle.wheelRadius / PropRadius);
            Quaternion outward = vehicle.wheels[i].mount.x < 0 ? Quaternion.Euler(0, 180, 0) : Quaternion.identity;
            if (PropLibrary.Place(wheels[i], "Wheel", Vector3.zero, outward, scale) == null)
            {
                float d = 2f * vehicle.wheelRadius;
                Shape(PrimitiveType.Cylinder, wheels[i], new Vector3(d, 0.5f * vehicle.wheelWidth, d), material);
                // A bar across the hub, so that the rolling shows.
                Shape(PrimitiveType.Cube, wheels[i], new Vector3(0.12f, 1.15f * vehicle.wheelWidth, 0.85f * d), material);
            }
            drop[i] = vehicle.restLength;
        }
        Place(1f);
    }

    /// <summary>
    /// Put each part's baked prop (<see cref="PartDefinition.prop"/>) on it and take the drawing
    /// off its shapes, which keep their colliders; parts already dressed are left alone. A sliced
    /// prop is fitted to the bounds of the part's shapes. True when anything changed.
    /// </summary>
    bool DressParts()
    {
        bool changed = false;
        foreach (PartMass part in GetComponentsInChildren<PartMass>())
        {
            PartDefinition d = part.definition;
            if (d == null || string.IsNullOrEmpty(d.prop) || part.transform.Find(d.prop) != null || !PropLibrary.Has(d.prop))
                continue;
            GameObject prop;
            if (PropLibrary.IsSliced(d.prop))
            {
                PartShape[] shapes = d.Shapes;
                if (shapes.Length == 0)
                    continue;
                Bounds b = shapes[0].Bounds;
                foreach (PartShape s in shapes)
                    b.Encapsulate(s.Bounds);
                prop = PropLibrary.PlaceSliced(part.transform, d.prop, b.center, Quaternion.identity, b.size);
            }
            else
                prop = PropLibrary.Place(part.transform, d.prop);
            foreach (Transform shape in part.transform)
                if (shape.gameObject != prop)
                    PropLibrary.Unrender(shape.gameObject);
            changed = true;
        }
        return changed;
    }

    static void Shape(PrimitiveType type, Transform parent, Vector3 scale, Material material)
    {
        GameObject go = GameObject.CreatePrimitive(type);
        DestroyImmediate(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        // A cylinder's axis is y; the axle is x.
        go.transform.localRotation = Quaternion.Euler(0, 0, 90);
        go.transform.localScale = scale;
        if (material != null)
            go.GetComponent<Renderer>().sharedMaterial = material;
    }

    void LateUpdate()
    {
        if (wheels == null)
            return;
        double now = SimulationLoop.Instance != null ? SimulationLoop.Instance.Clock.Time : 0;
        // Fast-forward or a load: the wheels' turn over the gap is not worth showing.
        float dt = Mathf.Clamp((float)(now - lastTime), 0f, 0.1f);
        lastTime = now;
        for (int i = 0; i < wheels.Length; i++)
            roll[i] = Mathf.Repeat(roll[i] + vehicle.wheels[i].Spin * dt * Mathf.Rad2Deg, 360f);
        Place(1f - Mathf.Exp(-30f * Time.unscaledDeltaTime));
    }

    void Place(float blend)
    {
        for (int i = 0; i < wheels.Length; i++)
        {
            SuspensionVehicle.Wheel w = vehicle.wheels[i];
            drop[i] = Mathf.Lerp(drop[i], vehicle.restLength - w.Compression, blend);
            wheels[i].localPosition = w.mount + Vector3.down * drop[i];
            wheels[i].localRotation = Quaternion.Euler(0, w.steer ? vehicle.steerAngle : 0f, 0) * Quaternion.Euler(roll[i], 0, 0);
        }
    }
}
