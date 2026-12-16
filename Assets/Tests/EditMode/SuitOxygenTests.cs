using System.IO;
using NUnit.Framework;

/// <summary>Stage 3.4: the suit's oxygen, against values worked out from its sources, and its driving panel line.</summary>
public class SuitOxygenTests
{
    const double Driving = 156, Hour = 3600;

    [Test]
    public void ConsumptionMatchesTheSources()
    {
        // Apollo 12, EVA 1: 3670 Btu (3.872 MJ) burnt 0.605 lb (0.2744 kg) of oxygen.
        Assert.AreEqual(0.2744, SuitOxygen.OxygenPerJoule * 3.872e6, 1e-4);
        // BVAD: 1.06 MJ/h outside takes 0.076 kg/h besides the leak.
        Assert.AreEqual(0.076, (SuitOxygen.MainFlow(1.06e6 / Hour) - SuitOxygen.Leak) * Hour, 0.002);
        var suit = new SuitOxygen();
        suit.Breathe(Driving, Hour);
        // 156 W for an hour: 0.5616 MJ · 0.07087 kg/MJ + 0.005 kg.
        Assert.AreEqual(0.82 - 0.0448, suit.Main, 1e-4);
        Assert.AreEqual(SuitOxygen.ReserveCapacity, suit.Reserve);
        Assert.AreEqual(1.814, suit.Reserve, 1e-3);
    }

    [Test]
    public void OneLongStepEqualsManyShortOnes()
    {
        // To the middle of the reserve: the change of supply falls inside the long step.
        double end = new SuitOxygen().TimeLeft(Driving) + 900;
        var once = new SuitOxygen();
        once.Breathe(Driving, end);
        var often = new SuitOxygen();
        long steps = (long)(end / 0.02);
        for (long i = 0; i < steps; i++)
            often.Breathe(Driving, 0.02);
        often.Breathe(Driving, end - steps * 0.02);
        Assert.AreEqual(0, once.Main);
        Assert.AreEqual(0, often.Main);
        Assert.AreEqual(SuitOxygen.ReserveCapacity / 2, once.Reserve, 1e-9);
        Assert.AreEqual(once.Reserve, often.Reserve, 1e-7);
        Assert.AreEqual(SuitState.Reserve, once.State);
    }

    [Test]
    public void StatesFollowTheTanksAndDeathIsFinal()
    {
        var suit = new SuitOxygen();
        double full = suit.TimeLeft(Driving);
        suit.Breathe(Driving, full * 0.74);
        Assert.AreEqual(SuitState.Good, suit.State);
        suit.Breathe(Driving, full * 0.02);
        Assert.AreEqual(SuitState.Low, suit.State);
        Assert.AreEqual(full * 0.24, suit.TimeLeft(Driving), 1e-3);
        suit.Breathe(Driving, full * 0.24 + 60);
        Assert.AreEqual(SuitState.Reserve, suit.State);
        Assert.AreEqual(1740, suit.TimeLeft(Driving), 1e-3);
        suit.Breathe(Driving, 1e6);
        Assert.AreEqual(SuitState.Dead, suit.State);
        Assert.AreEqual(0, suit.Main);
        Assert.AreEqual(0, suit.Reserve);
        suit.Refill(1e6, 600);
        Assert.AreEqual(SuitState.Dead, suit.State);
        Assert.AreEqual(0, suit.TimeLeft(Driving));
    }

    [Test]
    public void RefillFillsBothTanksAndClearsTheWarningWithAMargin()
    {
        var suit = new SuitOxygen();
        suit.Breathe(Driving, suit.TimeLeft(Driving) + 900);
        suit.Refill(0.3 * 600, 600);
        Assert.AreEqual(0.3, suit.MainFraction, 1e-9);
        Assert.AreEqual(SuitState.Low, suit.State, "30% is not past the margin");
        suit.Refill(0.1 * 600, 600);
        Assert.AreEqual(SuitState.Good, suit.State);
        suit.Refill(6000, 600);
        Assert.AreEqual(SuitOxygen.MainCapacity, suit.Main);
        Assert.AreEqual(SuitOxygen.ReserveCapacity, suit.Reserve);
    }

    [Test]
    public void SavesExactly()
    {
        var suit = new SuitOxygen();
        suit.Breathe(Driving, suit.TimeLeft(Driving) * 0.8);
        suit.Refill(30, 600);
        using var stream = new MemoryStream();
        using (var w = new SaveWriter(stream))
            suit.Write(w);
        stream.Position = 0;
        var loaded = new SuitOxygen();
        using (var r = new SaveReader(stream))
            loaded.Read(r);
        Assert.AreEqual(suit.Main, loaded.Main);
        Assert.AreEqual(suit.Reserve, loaded.Reserve);
        Assert.AreEqual(SuitState.Low, loaded.State, "the warning was not kept");
    }

    [Test]
    public void PanelLine()
    {
        var suit = new SuitOxygen();
        Assert.AreEqual("Oxygen 100% · base supply", DriveView.OxygenLine(suit, suit.TimeLeft(Driving), true));
        Assert.AreEqual("Oxygen 100% · 6 h 05 min left", DriveView.OxygenLine(suit, 6 * Hour + 359, false));
        suit.Breathe(Driving, suit.TimeLeft(Driving) + 120);
        Assert.AreEqual("Oxygen: reserve · 28 min left", DriveView.OxygenLine(suit, suit.TimeLeft(Driving) + 1e-3, false));
        suit.Breathe(Driving, Hour);
        Assert.AreEqual("Oxygen: none", DriveView.OxygenLine(suit, 0, false));
    }
}
