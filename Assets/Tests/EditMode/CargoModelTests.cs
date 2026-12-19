using System.IO;
using NUnit.Framework;
using UnityEngine;

/// <summary>
/// Stage 4.3: the pure cargo models. A crate on a deck slides, tips or lifts where statics says
/// it does; shock damage counts only the velocity change above the cargo's shock level; cargo
/// data from before the stage reads as an intact crate.
/// </summary>
public class CargoModelTests
{
    const float Moon = 1.62f;

    static CargoRestraint.Load Crate(float tieDown = 0f) =>
        Cargo.Item.Crate("c", "Crate", 100f, new Vector3(0.7f, 0.5f, 0.7f)).Restraint(tieDown);

    static CargoRestraint.Result Check(CargoRestraint.Load load, float sideways, float up = Moon) =>
        CargoRestraint.Check(load, new Vector3(sideways, up, 0f));

    [Test]
    public void AnUnlashedCrateSlidesAtFrictionTimesGravity()
    {
        CargoRestraint.Load crate = Crate();
        float limit = crate.friction * Moon;
        Assert.AreEqual(CargoRestraint.Outcome.Held, Check(crate, 0.99f * limit).outcome);
        CargoRestraint.Result slid = Check(crate, 1.5f * limit);
        Assert.AreEqual(CargoRestraint.Outcome.Slides, slid.outcome);
        // What the deck could not give: the half of the limit that friction does not cover.
        Assert.AreEqual(crate.mass * 0.5f * limit, slid.excess.x, 1e-2f);
        Assert.AreEqual(limit, CargoRestraint.SidewaysLimit(crate, Moon), 1e-3f);
        // A sixth of the weight, the same mass: it slides at a sixth of the acceleration it stands on Earth.
        Assert.AreEqual(crate.friction * 9.81f, CargoRestraint.SidewaysLimit(crate, 9.81f), 1e-2f);
    }

    [Test]
    public void LashingsAddTheirCapacity()
    {
        CargoRestraint.Load crate = Crate(8000f);
        float limit = crate.friction * Moon + 8000f / crate.mass;
        Assert.AreEqual(CargoRestraint.Outcome.Held, Check(crate, 0.99f * limit).outcome);
        Assert.AreNotEqual(CargoRestraint.Outcome.Held, Check(crate, 1.01f * limit).outcome);
    }

    [Test]
    public void ATallCrateTipsBeforeItSlides()
    {
        CargoRestraint.Load tall = Crate();
        tall.size = new Vector3(0.4f, 2f, 0.4f);
        // Tips at g · half-width / height of the centre = 1.62 · 0.2 / 1.0, below μ g.
        Assert.AreEqual(CargoRestraint.Outcome.Held, Check(tall, 0.3f).outcome);
        Assert.AreEqual(CargoRestraint.Outcome.Tips, Check(tall, 0.35f).outcome);
        Assert.AreEqual(Moon * 0.2f, CargoRestraint.SidewaysLimit(tall, Moon), 1e-3f);
    }

    [Test]
    public void AnOffCentreLoadTipsSoonerTowardItsHeavySide()
    {
        CargoRestraint.Load load = Crate();
        load.size = new Vector3(0.4f, 2f, 0.4f);
        load.centreOfMass = new Vector3(0.1f, 0f, 0f);
        // Its centre is 0.1 m from the edge it turns about one way, 0.3 m the other way.
        Assert.AreEqual(CargoRestraint.Outcome.Tips, CargoRestraint.Check(load, new Vector3(-0.2f, Moon, 0f)).outcome);
        Assert.AreEqual(CargoRestraint.Outcome.Held, CargoRestraint.Check(load, new Vector3(0.4f, Moon, 0f)).outcome);
        // A low centre stands more.
        load.centreOfMass = new Vector3(0f, -0.8f, 0f);
        Assert.AreEqual(CargoRestraint.Outcome.Held, Check(load, 0.45f).outcome);
    }

    [Test]
    public void OnlyLashingsHoldCargoDown()
    {
        Assert.AreEqual(CargoRestraint.Outcome.Lifts, Check(Crate(), 0f, -1f).outcome);
        Assert.AreEqual(CargoRestraint.Outcome.Held, Check(Crate(8000f), 0f, -1f).outcome);
        Assert.AreEqual(CargoRestraint.Outcome.Lifts, Check(Crate(8000f), 0f, -90f).outcome);
    }

    [Test]
    public void DamageCountsTheShockAboveTheDesignLevel()
    {
        Cargo.Item crate = Cargo.Item.Crate("c", "Crate", 100f, Vector3.one);
        const float dt = 0.02f;
        Assert.AreEqual(0f, CargoDamage.Step(crate.fragility, crate.fragility, crate.breakDeltaV, dt));
        // 1 m/s above the level in one step, of the 4 m/s that wreck it.
        float knock = crate.fragility + 1f / dt;
        Assert.AreEqual(0.25f, CargoDamage.Step(knock, crate.fragility, crate.breakDeltaV, dt), 1e-5f);
        float damage = 0f;
        for (int i = 0; i < 5; i++)
            damage = CargoDamage.Add(damage, knock, crate.fragility, crate.breakDeltaV, dt);
        Assert.AreEqual(1f, damage);
        Assert.AreEqual(0f, CargoDamage.Step(1e6f, 0f, crate.breakDeltaV, dt), "cargo without a shock level cannot be damaged");
        Assert.AreEqual("intact", CargoDamage.Describe(0f));
        Assert.AreEqual("1% damaged", CargoDamage.Describe(0.001f));
        Assert.AreEqual("25% damaged", CargoDamage.Describe(0.25f));
        Assert.AreEqual("destroyed", CargoDamage.Describe(1f));
    }

    [Test]
    public void CargoDataIsSavedAndOldDataReadsAsAnIntactCrate()
    {
        Cargo.Item item = Cargo.Item.Crate("c-1", "Pump", 80f, new Vector3(0.5f, 0.4f, 0.3f));
        item.centreOfMass = new Vector3(0.1f, -0.05f, 0f);
        item.friction = 0.45f;
        item.damage = 0.3f;

        Cargo.Item read = Read(Write(w => Cargo.Write(w, item)), 2);
        Assert.AreEqual(item.centreOfMass, read.centreOfMass);
        Assert.AreEqual(item.friction, read.friction);
        Assert.AreEqual(item.fragility, read.fragility);
        Assert.AreEqual(item.breakDeltaV, read.breakDeltaV);
        Assert.AreEqual(item.damage, read.damage);

        // Before stage 4.3: id, name, mass and size only.
        Cargo.Item old = Read(Write(w =>
        {
            w.Write(item.id);
            w.Write(item.displayName);
            w.Write(item.mass);
            w.Write(item.size);
        }), 1);
        Assert.AreEqual(item.mass, old.mass);
        Assert.AreEqual(Vector3.zero, old.centreOfMass);
        Assert.AreEqual(0f, old.damage);
        Assert.Greater(old.friction, 0f);

        item.damage = 2f;
        byte[] bad = Write(w => Cargo.Write(w, item));
        Assert.Throws<InvalidDataException>(() => Read(bad, 2));
    }

    static byte[] Write(System.Action<SaveWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var w = new SaveWriter(buffer))
            body(w);
        return buffer.ToArray();
    }

    static Cargo.Item Read(byte[] data, int version)
    {
        using var buffer = new MemoryStream(data);
        using var r = new SaveReader(buffer);
        return Cargo.Read(r, version);
    }
}
