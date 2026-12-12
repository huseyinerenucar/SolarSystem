using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public class StarFieldRenderer : MonoBehaviour
{
    // --- URP Change: Static list to hold all active instances ---
    public static readonly List<StarFieldRenderer> Instances = new();

    [Header("Star Field Settings")]
    public int randomSeed = 8;
    [Tooltip("Number of stars, brightest first. About 8000 stars are brighter than magnitude 6.5.")]
    public int starCount = 8000;
    [Tooltip("Visual magnitude of the brightest star (Sirius, -1.46).")]
    public float brightestMagnitude = -1.46f;

    [Header("Rendering Material & Gradient")]
    public Material starMaterial;
    public Gradient starColorGradient;

    // Public accessors for the render feature
    public Mesh StarMesh { get; private set; }
    public Material StarMaterial => starMaterial;
    /// <summary>Turns world directions into scene directions, so the stars stay fixed in the sky when the scene frame turns with a body.</summary>
    public static Matrix4x4 SkyRotation => Matrix4x4.Rotate(SceneFrame.Current.rotation.inverse.ToQuaternion());

    private OceanMaskRenderer oceanMaskRenderer;
    private Texture2D gradientTexture;
    private bool needsMeshRebuild = true;
    private GradientColorKey[] previousColorKeys;

    void OnEnable()
    {
        // --- URP Change: Register this instance ---
        Instances.Add(this);

        // --- Simplified Awake/Start Logic ---
        oceanMaskRenderer = FindAnyObjectByType<OceanMaskRenderer>();

        StarMesh = new Mesh
        {
            name = "StarFieldMesh",
            indexFormat = IndexFormat.UInt32
        };
        StarMesh.MarkDynamic();
        GetComponent<MeshFilter>().sharedMesh = StarMesh;

        // StarfieldRenderFeature draws the stars; the renderer stays off so they are
        // not drawn twice.
        var meshRenderer = GetComponent<MeshRenderer>();
        meshRenderer.sharedMaterial = starMaterial;
        meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
        meshRenderer.receiveShadows = false;
        meshRenderer.enabled = false;

        TextureHelper.TextureFromGradient(starColorGradient, 64, ref gradientTexture);
        starMaterial.SetTexture("_Spectrum", gradientTexture);
        previousColorKeys = starColorGradient.colorKeys;

        BuildStarFieldMesh();
    }

    void OnDisable()
    {
        // --- URP Change: Unregister this instance ---
        Instances.Remove(this);
    }

    void OnDestroy()
    {
        if (StarMesh != null) Destroy(StarMesh);
        if (gradientTexture != null) Destroy(gradientTexture);
    }

    void OnValidate()
    {
        needsMeshRebuild = true;
    }

    void Update()
    {
        if (needsMeshRebuild)
        {
            BuildStarFieldMesh();
            needsMeshRebuild = false;
        }

        if (oceanMaskRenderer)
        {
            starMaterial.SetTexture("_OceanMask", oceanMaskRenderer.oceanMaskTexture);
        }

        if (HasGradientChanged())
        {
            TextureHelper.TextureFromGradient(starColorGradient, 64, ref gradientTexture);
            starMaterial.SetTexture("_Spectrum", gradientTexture);
        }
    }

    private bool HasGradientChanged()
    {
        var currentKeys = starColorGradient.colorKeys;
        if (previousColorKeys.Length != currentKeys.Length)
        {
            previousColorKeys = currentKeys;
            return true;
        }
        for (int i = 0; i < currentKeys.Length; i++)
        {
            if (currentKeys[i].color != previousColorKeys[i].color || !Mathf.Approximately(currentKeys[i].time, previousColorKeys[i].time))
            {
                previousColorKeys = currentKeys;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// One quad per star. The vertex position is the unit direction (the shader puts it at
    /// infinity), uv0 the quad corner and uv1 the visual magnitude and spectrum position.
    /// Magnitudes follow the cumulative star count, log10 N(&lt;m) = 0.95 + 0.45 m, a fit
    /// to the visual counts of the bright stars (about 8000 brighter than m = 6.5).
    /// </summary>
    private void BuildStarFieldMesh()
    {
        if (StarMesh == null) return;
        StarMesh.Clear();

        var vertices = new List<Vector3>(starCount * 4);
        var corners = new List<Vector2>(starCount * 4);
        var stars = new List<Vector2>(starCount * 4);
        var triangles = new List<int>(starCount * 6);
        Vector2[] quad = { new(-1, -1), new(1, -1), new(1, 1), new(-1, 1) };

        Random.InitState(randomSeed);
        for (int i = 0; i < starCount; i++)
        {
            Vector3 direction = Random.onUnitSphere;
            float rank = i + Random.value;
            float magnitude = Mathf.Max(brightestMagnitude, (Mathf.Log10(Mathf.Max(rank, 1e-3f)) - 0.95f) / 0.45f);
            var star = new Vector2(magnitude, Random.value);

            int first = vertices.Count;
            for (int c = 0; c < 4; c++)
            {
                vertices.Add(direction);
                corners.Add(quad[c]);
                stars.Add(star);
            }
            triangles.Add(first); triangles.Add(first + 1); triangles.Add(first + 2);
            triangles.Add(first); triangles.Add(first + 2); triangles.Add(first + 3);
        }

        StarMesh.SetVertices(vertices);
        StarMesh.SetUVs(0, corners);
        StarMesh.SetUVs(1, stars);
        StarMesh.SetTriangles(triangles, 0);
        StarMesh.bounds = new Bounds(Vector3.zero, Vector3.one * 2f);
        StarMesh.UploadMeshData(false);
    }
}
