using UnityEngine;

/// <summary>
/// Rock meshes and materials made by Tools/Blender/lunar_rock.py. Built by
/// Tools > Rocks > Build Rock Library from the files in Assets/Graphics/Rocks.
/// </summary>
[CreateAssetMenu(menuName = "Celestial Body/Moon/Rock Library")]
public class RockLibrary : ScriptableObject
{
    [System.Serializable]
    public class Variant
    {
        public string name;
        [Tooltip("0 fresh and angular, 1 rounded by micrometeorite erosion")]
        [Range(0, 1)] public float erosion;
        [Tooltip("LOD0 (most detailed) to LOD2")]
        public Mesh[] lods;
        public Material material;
    }

    public Variant[] variants;

    public RockVariantInfo[] GetVariantInfo()
    {
        var info = new RockVariantInfo[variants.Length];
        for (int i = 0; i < variants.Length; i++)
        {
            Bounds b = variants[i].lods[0].bounds;
            info[i] = new RockVariantInfo
            {
                erosion = variants[i].erosion,
                diameter = Mathf.Max(b.size.x, b.size.z),
                bottom = b.min.y,
                height = b.size.y,
            };
        }
        return info;
    }
}
