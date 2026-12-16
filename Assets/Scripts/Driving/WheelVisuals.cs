using UnityEngine;

/// <summary>
/// Draws a <see cref="SuspensionVehicle"/>'s wheels on the body's interpolated visual: at the
/// suspension's height, turned by the steering and rolled by the wheel's spin. Cosmetic: it
/// reads the vehicle and writes nothing back.
/// </summary>
[RequireComponent(typeof(SuspensionVehicle), typeof(InterpolatedBody))]
[DefaultExecutionOrder(105)]
public class WheelVisuals : MonoBehaviour
{
    SuspensionVehicle vehicle;
    Transform[] wheels;
    float[] roll, drop;
    double lastTime;

    /// <summary>Build a wheel for each of the vehicle's; call once its wheels are set, and again after the visual was rebuilt.</summary>
    public void Build(Material material)
    {
        vehicle = GetComponent<SuspensionVehicle>();
        Transform parent = GetComponent<InterpolatedBody>().Visual;
        int n = vehicle.wheels.Length;
        wheels = new Transform[n];
        roll = new float[n];
        drop = new float[n];
        for (int i = 0; i < n; i++)
        {
            wheels[i] = new GameObject($"Wheel {i + 1}").transform;
            wheels[i].SetParent(parent, false);
            float d = 2f * vehicle.wheelRadius;
            Shape(PrimitiveType.Cylinder, wheels[i], new Vector3(d, 0.5f * vehicle.wheelWidth, d), material);
            // A bar across the hub, so that the rolling shows.
            Shape(PrimitiveType.Cube, wheels[i], new Vector3(0.12f, 1.15f * vehicle.wheelWidth, 0.85f * d), material);
            drop[i] = vehicle.restLength;
        }
        Place(1f);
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
