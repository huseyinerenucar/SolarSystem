using NUnit.Framework;
using UnityEngine;

/// <summary>
/// Stage 3.2 soil model: Bekker sinkage and compaction resistance, Mohr–Coulomb traction, the
/// flexible tyre and hard ground, against values worked out by hand for an LRV-sized wheel
/// (0.82 m × 0.23 m) carrying a quarter of an 800 kg rover at lunar gravity (324 N).
/// </summary>
public class SoilTests
{
    const float Load = 324f;
    const float Width = 0.23f;
    const float Diameter = 0.82f;

    [Test]
    public void RigidWheelInRegolith()
    {
        Soil soil = Soil.LunarRegolith;
        // z = (3W / ((3 − n)(k_c + b k_φ)√D))^(2/3) with n = 1.
        float z = soil.Sinkage(Load, Width, Diameter);
        Assert.AreEqual(0.019983f, z, 1e-5f, "sinkage");
        // R_c = (k_c + b k_φ) z² / 2: 11.7 % of the load.
        Assert.AreEqual(37.934f, soil.RollingResistance(Load, Width, Diameter), 0.02f, "compaction resistance");
        // c b √(D z) + W tan 35°.
        Assert.AreEqual(231.87f, soil.TractionLimit(Load, Width, Diameter, false), 0.05f, "peak traction");
        float residual = 170f * Width * Mathf.Sqrt(Diameter * z) + Load * Mathf.Tan(30f * Mathf.Deg2Rad);
        Assert.AreEqual(residual, soil.TractionLimit(Load, Width, Diameter, true), 0.01f, "sliding traction");
    }

    [Test]
    public void SinkageGrowsWithLoadAndFallsWithWheelSize()
    {
        Soil soil = Soil.LunarRegolith;
        float z = soil.Sinkage(Load, Width, Diameter);
        // n = 1: z ∝ W^(2/3), ∝ D^(-1/3).
        Assert.AreEqual(z * Mathf.Pow(2f, 2f / 3f), soil.Sinkage(2f * Load, Width, Diameter), 1e-6f);
        Assert.AreEqual(z * Mathf.Pow(2f, -1f / 3f), soil.Sinkage(Load, Width, 2f * Diameter), 1e-6f);
        Assert.Less(soil.Sinkage(Load, 2f * Width, Diameter), z, "a wider wheel sinks less");
        Assert.AreEqual(0f, soil.Sinkage(0f, Width, Diameter));
        Assert.AreEqual(0f, soil.TractionLimit(0f, Width, Diameter, false));
    }

    [Test]
    public void FlexibleTyreSinksLessAndGripsWider()
    {
        Soil soil = Soil.LunarRegolith;
        const float pressure = 7000f;
        // Flattened tyre: z = p / (k_c/b + k_φ) = 8.47 mm, R_c = 2.1 % of the load, patch W/p.
        float z = soil.Sinkage(Load, Width, Diameter, pressure);
        Assert.AreEqual(pressure / (1400f / Width + 820000f), z, 1e-7f);
        Assert.AreEqual(6.821f, soil.RollingResistance(Load, Width, Diameter, pressure), 0.01f);
        float traction = 170f * Load / pressure + Load * Mathf.Tan(35f * Mathf.Deg2Rad);
        Assert.AreEqual(traction, soil.TractionLimit(Load, Width, Diameter, false, pressure), 0.01f);
        // A tyre harder than the rigid wheel's pressure behaves as a rigid wheel.
        Assert.AreEqual(soil.Sinkage(Load, Width, Diameter), soil.Sinkage(Load, Width, Diameter, 1e6f), 1e-7f);
    }

    [Test]
    public void HardGroundIsCoulombFriction()
    {
        Soil rock = Soil.Hard(0.6f, 0.5f, 0.02f);
        Assert.AreEqual(0f, rock.Sinkage(Load, Width, Diameter));
        Assert.AreEqual(0.6f * Load, rock.TractionLimit(Load, Width, Diameter, false), 1e-3f);
        Assert.AreEqual(0.5f * Load, rock.TractionLimit(Load, Width, Diameter, true), 1e-3f);
        Assert.AreEqual(0.02f * Load, rock.RollingResistance(Load, Width, Diameter), 1e-4f);
    }
}
