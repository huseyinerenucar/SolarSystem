using UnityEngine;

[ExecuteInEditMode]
public class LODHandler : MonoBehaviour
{
    [Header("LOD screen heights")]
    // LOD level is determined by body's screen height (1 = taking up entire screen, 0 = teeny weeny speck) 
    public float lod1Threshold = .5f;
    public float lod2Threshold = .2f;

    [Header("Debug")]
    public bool debug;
    public CelestialBody debugBody;

    Camera cam;
    Transform camT;
    CelestialBody[] bodies;
    CelestialBodyGenerator[] generators;

    void Start()
    {
        if (Application.isPlaying)
        {
            bodies = FindObjectsByType<CelestialBody>();
            generators = new CelestialBodyGenerator[bodies.Length];
            for (int i = 0; i < bodies.Length; i++)
                generators[i] = bodies[i].GetComponentInChildren<CelestialBodyGenerator>();
        }
    }

    void Update()
    {
        DebugLODInfo();

        if (Application.isPlaying)
        {
            HandleLODs();
        }

    }

    void HandleLODs()
    {
        for (int i = 0; i < bodies.Length; i++)
        {
            float screenHeight = CalculateScreenHeight(bodies[i]);
            int lodIndex = CalculateLODIndex(screenHeight);

            if (generators[i] != null)
            {
                generators[i].SetLOD(lodIndex);
            }
        }
    }

    int CalculateLODIndex(float screenHeight)
    {
        if (screenHeight > lod1Threshold)
        {
            return 0;
        }
        else if (screenHeight > lod2Threshold)
        {
            return 1;
        }
        return 2;
    }

    void DebugLODInfo()
    {
        if (debugBody && debug)
        {
            float h = CalculateScreenHeight(debugBody);
            int index = CalculateLODIndex(h);
            Debug.Log($"Screen height of {debugBody.name}: {h} (lod = {index})");
        }
    }

    float CalculateScreenHeight(CelestialBody body)
    {
        if (cam == null)
        {
            cam = Camera.main;
            camT = cam.transform;
        }

        float distance = Vector3.Distance(camT.position, body.transform.position);
        if (distance <= body.radius)
            return 1f;

        float angularDiameter = 2f * Mathf.Atan(body.radius / distance);
        return angularDiameter / (cam.fieldOfView * Mathf.Deg2Rad);
    }
}