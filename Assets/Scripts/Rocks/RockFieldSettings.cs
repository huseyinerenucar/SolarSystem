using UnityEngine;

/// <summary>
/// Parameters of the lunar rock population. Defaults follow published lunar data:
/// <list type="bullet">
/// <item>Cumulative size-frequency N(&gt;=D) is a power law. Surface photography of cm-dm
/// fragments gives slopes near -2; orbital counts of metre-scale boulders are steeper
/// (Shoemaker and Morris 1968; Cintala and McBride 1995, NASA TM-104804).</item>
/// <item>LRO Diviner: rocks of 1 m and larger cover 0.4% of the surface on average
/// within 60 degrees of the equator (Bandfield et al. 2011). The average is pulled up by
/// rocky crater ejecta, so the intercrater background here is lower.</item>
/// <item>Rock abundance of crater ejecta falls with crater age as age^-0.46 and the rocky
/// signature disappears after about 1 Gyr (Ghent et al. 2014).</item>
/// <item>The largest ejecta block near the rim is K * D^(2/3) for crater diameter D in
/// metres, with K between 0.1 and 0.3 (Moore 1971; Bart and Melosh 2007).</item>
/// </list>
/// </summary>
[CreateAssetMenu(menuName = "Celestial Body/Moon/Rock Field Settings")]
public class RockFieldSettings : ScriptableObject
{
    [Header("Determinism")]
    public int seed = 1969;

    [Header("Size-frequency distribution")]
    [Tooltip("Smallest rock rendered as a mesh, metres. Smaller fragments belong in the ground texture.")]
    public float minDiameter = 0.1f;
    [Tooltip("Number of size classes; each class doubles the diameter range.")]
    [Range(1, 10)] public int sizeClasses = 8;
    [Tooltip("Cumulative power-law exponent below 1 m (surface photography, about 2).")]
    public float exponentSmall = 2.0f;
    [Tooltip("Cumulative power-law exponent above 1 m (orbital boulder counts, 2.5-3).")]
    public float exponentLarge = 2.5f;

    [Header("Background (intercrater regolith)")]
    [Tooltip("Fraction of the area covered by rocks of 1 m or larger, away from fresh craters.")]
    public float backgroundAreaFraction = 0.002f;
    [Tooltip("Largest background rock, metres. Bigger blocks come only from crater ejecta.")]
    public float backgroundMaxDiameter = 3f;
    [Tooltip("Wavelength of the regional variation of the background, metres.")]
    public float backgroundNoiseWavelength = 2000f;
    public Vector2 backgroundNoiseRange = new(0.4f, 1.6f);

    [Header("Fresh crater ejecta")]
    [Tooltip("Area fraction of 1 m+ rocks at the rim of a 10 Myr old crater.")]
    public float rimAreaFractionAt10Myr = 0.08f;
    [Tooltip("Exponent of the age decay of ejecta rock abundance.")]
    public float ageExponent = -0.46f;
    [Tooltip("Age at which the rocky ejecta signature is gone, Myr.")]
    public float haloEraseAge = 1000f;
    [Tooltip("Crater ages are spread uniformly up to this age, Myr.")]
    public float maxCraterAge = 3500f;
    [Tooltip("Upper limit of the covered area fraction anywhere.")]
    public float maxAreaFraction = 0.3f;
    [Tooltip("Ejecta rocks reach this many crater radii from the centre.")]
    public float haloExtent = 5f;
    [Tooltip("Rock density on the crater floor, relative to the rim.")]
    [Range(0, 1)] public float floorFraction = 0.3f;
    [Tooltip("K in largest block = K * crater diameter^(2/3).")]
    public float mooreK = 0.25f;

    [Header("Slopes")]
    [Tooltip("Steep slopes shed regolith and expose more rocks: density is multiplied by up to 1 + boost.")]
    public float slopeBoost = 2f;
    public float slopeStartDegrees = 15f;
    public float slopeFullDegrees = 35f;

    [Header("Placement")]
    [Tooltip("Fraction of the rock height below the ground, fresh and eroded rocks.")]
    public Vector2 freshBurial = new(0.05f, 0.25f);
    public Vector2 erodedBurial = new(0.2f, 0.5f);
    public float freshMaxTilt = 25f;
    public float erodedMaxTilt = 10f;
    [Tooltip("Probability that a background rock uses an eroded variant; ejecta use fresh ones.")]
    [Range(0, 1)] public float backgroundErodedChance = 0.6f;

    [Header("Streaming and rendering")]
    [Tooltip("Rocks are drawn up to this many diameters away.")]
    public float viewDistancePerDiameter = 300f;
    [Tooltip("Fraction of the view distance over which rocks grow from their buried base. Zero disables fading.")]
    [Range(0, 1)] public float fadeFraction = 0.15f;
    public float lod1DistancePerDiameter = 25f;
    public float lod2DistancePerDiameter = 80f;
    [Tooltip("Rocks smaller than this cast no shadow.")]
    public float shadowMinDiameter = 0.3f;
    [Tooltip("Cells per view distance of a size class.")]
    public float cellsPerViewDistance = 3f;
    [Tooltip("Time spent generating cells per frame, milliseconds.")]
    public float generationBudgetMs = 4f;
}
