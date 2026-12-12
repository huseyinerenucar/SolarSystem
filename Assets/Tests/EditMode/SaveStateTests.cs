using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

/// <summary>Stage 1.5: the pure C# state of a save comes back exactly.</summary>
public class SaveStateTests
{
    static byte[] Write(System.Action<SaveWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var w = new SaveWriter(buffer))
            body(w);
        return buffer.ToArray();
    }

    [Test]
    public void StreamRoundTripsEveryTypeBitForBit()
    {
        var v = new Vector3(0.1f, -3.4028235e38f, float.Epsilon);
        var q = new Quaternion(0.1f, 0.2f, 0.3f, 0.9f);
        var d = new Vector3D(1e15 + 0.123, -2.5e-300, double.NaN);
        var qd = new QuaternionD(0.5, -0.5, 0.5, 0.5000000001);
        byte[] bytes = Write(w =>
        {
            w.Write(true);
            w.Write(-7);
            w.Write(long.MinValue);
            w.Write(ulong.MaxValue);
            w.Write(0.1f);
            w.Write(Mathf.PI * 1e-7f);
            w.Write(0.1 + 0.2);
            w.Write((string)null);
            w.Write("Ay üssü");
            w.Write(v);
            w.Write(q);
            w.Write(d);
            w.Write(qd);
            w.Block(b => b.Write(42));
            w.Block(b => b.Write("skipped"));
            w.Write(99);
        });
        using var r = new SaveReader(new MemoryStream(bytes));
        Assert.IsTrue(r.ReadBool());
        Assert.AreEqual(-7, r.ReadInt());
        Assert.AreEqual(long.MinValue, r.ReadLong());
        Assert.AreEqual(ulong.MaxValue, r.ReadULong());
        Assert.AreEqual(0.1f, r.ReadFloat());
        Assert.AreEqual(Mathf.PI * 1e-7f, r.ReadFloat());
        Assert.AreEqual(0.1 + 0.2, r.ReadDouble());
        Assert.IsNull(r.ReadString());
        Assert.AreEqual("Ay üssü", r.ReadString());
        Assert.AreEqual(v, r.ReadVector3());
        Assert.AreEqual(q.x, r.ReadQuaternion().x);
        Vector3D d2 = r.ReadVector3D();
        Assert.AreEqual(d.x, d2.x);
        Assert.AreEqual(d.y, d2.y);
        Assert.IsTrue(double.IsNaN(d2.z));
        QuaternionD qd2 = r.ReadQuaternionD();
        Assert.AreEqual(qd.w, qd2.w);
        int inner = 0;
        r.Block(b => inner = b.ReadInt());
        Assert.AreEqual(42, inner);
        r.SkipBlock();
        Assert.AreEqual(99, r.ReadInt());
    }

    [Test]
    public void CutShortBlockThrows()
    {
        byte[] bytes = Write(w => w.Block(b => b.Write(1234567L)));
        byte[] cut = bytes.Take(bytes.Length - 2).ToArray();
        using var r = new SaveReader(new MemoryStream(cut));
        Assert.Throws<EndOfStreamException>(() => r.Block(b => b.ReadLong()));
    }

    [Test]
    public void RandomContinuesFromTheSavedState()
    {
        var a = new SimRandom(12345);
        for (int i = 0; i < 17; i++)
            a.NextUInt();
        byte[] saved = Write(a.Write);
        uint[] expected = Enumerable.Range(0, 50).Select(_ => a.NextUInt()).ToArray();

        var b = new SimRandom(999, 3);
        SaveReader.Open(saved, b.Read);
        uint[] actual = Enumerable.Range(0, 50).Select(_ => b.NextUInt()).ToArray();
        CollectionAssert.AreEqual(expected, actual);
    }

    [Test]
    public void ClockKeepsTimeEventsAndMonitorEdges()
    {
        const double step = 0.02;
        var clock = new GameClock(step, 100);
        clock.SetMode(ClockMode.FastForward);
        clock.FastForwardRate = 250;
        clock.Schedule("late", 105, 1);
        clock.Schedule("early", 101);
        ClockEvent cancelled = clock.Schedule("cancelled", 102);
        clock.Cancel(cancelled);
        bool cargoStopped = true;
        clock.AddMonitor("cargo stopped", () => cargoStopped);
        clock.Tick(); // the monitor fires and is now held
        for (int i = 0; i < 9; i++)
            clock.Tick();
        clock.SetMode(ClockMode.FastForward); // the monitor stopped it; the player resumed
        byte[] saved = Write(clock.Write);

        // A fresh clock, as after starting the game again, with the monitor added before
        // and after the load.
        var loaded = new GameClock(0.05);
        SaveReader.Open(saved, loaded.Read);
        loaded.AddMonitor("cargo stopped", () => cargoStopped);

        Assert.AreEqual(clock.Time, loaded.Time);
        Assert.AreEqual(step, loaded.Step);
        Assert.AreEqual(ClockMode.FastForward, loaded.Mode);
        Assert.AreEqual(250, loaded.FastForwardRate);
        CollectionAssert.AreEquivalent(new[] { "late", "early" }, loaded.Scheduled.Select(e => e.Name).ToArray());

        // The held monitor does not fire again; the scheduled events fire where they would have.
        int ticks = 0;
        string first = null;
        while (ticks < 1000)
        {
            ticks++;
            if (loaded.Tick())
            {
                first = loaded.LastFired[0].Name;
                break;
            }
        }
        Assert.AreEqual("early", first, "the held monitor fired again, or the event is lost");
        Assert.AreEqual(101.0, loaded.Time, 1e-9);

        // The original clock fires at the same step.
        int originalTicks = 0;
        while (!clock.Tick())
            originalTicks++;
        Assert.AreEqual(ticks, originalTicks + 1);
    }

    [Test]
    public void MonitorUnknownToTheSaveStartsClear()
    {
        var clock = new GameClock(0.02);
        byte[] saved = Write(clock.Write);
        var loaded = new GameClock(0.02);
        loaded.AddMonitor("new", () => true);
        SaveReader.Open(saved, loaded.Read);
        Assert.IsTrue(loaded.Tick(), "a monitor the save does not know should fire on its first true step");
    }
}
