using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Unity.PerformanceTesting;
using UnityEngine;

/// <summary>
/// Stage 2.5: the performance budgets every later stage is measured against. Limits are for
/// the editor on the development machine (a player build is faster); the reasoning and the
/// measurements are in docs/yol-haritasi.md, Aşama 2.5.
///
/// Distant autonomous vehicles are not driven by physics (stage 9.6), so the physics budgets
/// cover what is: the player's vehicle and the vehicles near it, sharing one scene.
/// </summary>
public static class PerformanceBudget
{
    // Physics, per 20 ms step, median over batches.

    /// <summary>Extra step cost of each moving four-wheel rover sharing a scene, µs.</summary>
    public const double MicrosecondsPerMovingVehicle = 35;
    /// <summary>Extra step cost of each simulated physics island (scene overhead), µs.</summary>
    public const double MicrosecondsPerIsland = 30;
    /// <summary>Managed bytes a warmed-up step may allocate.</summary>
    public const double GcBytesPerStep = 0;

    /// <summary>A scenario: moving vehicles sharing one scene, its step ceiling and fast-forward floor.</summary>
    public readonly struct Cluster
    {
        public readonly string name;
        public readonly int vehicles;
        public readonly double stepMicroseconds;
        public readonly double fastForwardRate;

        public Cluster(string name, int vehicles, double stepMicroseconds, double fastForwardRate)
        {
            this.name = name;
            this.vehicles = vehicles;
            this.stepMicroseconds = stepMicroseconds;
            this.fastForwardRate = fastForwardRate;
        }
    }

    public static readonly Cluster PlayerAlone = new("player alone", 1, 120, 100);
    public static readonly Cluster PlayerAndThree = new("player and 3 nearby", 4, 250, 50);
    public static readonly Cluster PlayerAndFifteen = new("player and 15 nearby (stress)", 16, 600, 20);
    public static readonly Cluster[] Clusters = { PlayerAlone, PlayerAndThree, PlayerAndFifteen };

    // Frames.

    /// <summary>The fast-forward frame budget (<c>SimulationLoop.frameBudgetMs</c>), ms.</summary>
    public const double FastForwardFrameMilliseconds = 12;
    /// <summary>
    /// Simulation and terrain main-thread work in a 1× frame, 95th percentile, ms: the rest
    /// of a 16.7 ms frame (13 ms) is for rendering and the game.
    /// </summary>
    public const double RealTimeCpuMilliseconds = 3.7;

    // Collision terrain (TerrainChunkStreamer).

    public const int TilesForOneVehicle = 10;
    public const double MebibytesForOneVehicle = 5;
    public const int TilesForSixteenClustered = 24;
    public const int TilesOnTraversal = 60;
    public const double MebibytesOnTraversal = 30;
    /// <summary>Worst streamer frame on a drive, ms; no step may wait for tiles after the first load.</summary>
    public const double StreamerWorstFrameMilliseconds = 3;

    // Visual terrain (TerrainQuadtree).

    public const double QuadtreeMilliseconds = 2;          // 95th percentile, camera still
    public const double QuadtreeWorstFrameMilliseconds = 12; // while the camera flies and chunks upload
    public const int QuadtreeChunks = 900;
    public const double QuadtreeMebibytes = 144;

    // Save, a 16-vehicle fixture.

    public const double SaveKibibytes = 64;
    public const double CaptureMilliseconds = 25;  // 95th percentile
    public const double RestoreMilliseconds = 100; // 95th percentile

    /// <summary>The value at fraction <paramref name="q"/> (0–1) of the sorted samples, nearest rank.</summary>
    public static double Percentile(IEnumerable<double> samples, double q)
    {
        double[] sorted = samples.OrderBy(x => x).ToArray();
        if (sorted.Length == 0)
            return 0;
        int rank = (int)Math.Ceiling(q * sorted.Length) - 1;
        return sorted[Math.Clamp(rank, 0, sorted.Length - 1)];
    }

    public static double Median(IEnumerable<double> samples) => Percentile(samples, 0.5);
}

/// <summary>
/// Records a test's budget metrics: each goes to the Performance Testing results, to
/// Logs/Budgets/latest.json, and is compared with the machine's baseline in Tests/Budgets
/// (written on the first run on a machine; delete the file to take a new one). A regression of
/// more than 20% against the baseline is a warning: editor timings vary too much to fail on.
/// Going over a budget fails the test, after every metric has been recorded.
/// </summary>
public sealed class BudgetLog
{
    const double RegressionWarning = 0.2;

    [Serializable]
    class Entry
    {
        public string name;
        public string unit;
        public double value;
        public double limit;
        public bool limited;
        public bool atLeast;
    }

    [Serializable]
    class Record
    {
        public string machine;
        public string updatedUtc;
        public List<Entry> entries = new();
    }

    readonly string test;
    readonly List<Entry> entries = new();
    readonly List<string> failures = new();

    public BudgetLog(string test) => this.test = test;

    static string Machine
    {
        get
        {
            var name = new StringBuilder();
            foreach (char c in SystemInfo.processorType)
                name.Append(char.IsLetterOrDigit(c) ? c : '-');
            return name.ToString().Trim('-');
        }
    }

    static string BaselinePath => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Tests", "Budgets", Machine + ".json"));
    static string LatestPath => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "Budgets", "latest.json"));

    /// <summary>A value that must stay at or under <paramref name="limit"/>.</summary>
    public void AtMost(string name, double value, double limit, SampleUnit unit, string unitName) =>
        Add(name, value, limit, unit, unitName, false);

    /// <summary>A value that must stay at or over <paramref name="limit"/> (a rate).</summary>
    public void AtLeast(string name, double value, double limit, string unitName) =>
        Add(name, value, limit, SampleUnit.Undefined, unitName, true);

    /// <summary>A value only reported, with no limit.</summary>
    public void Report(string name, double value, SampleUnit unit, string unitName) =>
        Add(name, value, double.NaN, unit, unitName, false);

    void Add(string name, double value, double limit, SampleUnit unit, string unitName, bool atLeast)
    {
        Measure.Custom(new SampleGroup(name, unit, atLeast), value);
        bool limited = !double.IsNaN(limit);
        entries.Add(new Entry { name = $"{test}/{name}", unit = unitName, value = value, limit = limited ? limit : 0, limited = limited, atLeast = atLeast });
        if (!limited)
            return;
        bool over = atLeast ? value < limit : value > limit;
        if (over)
            failures.Add($"{name}: {value:G4} {unitName}, budget {(atLeast ? "≥" : "≤")} {limit:G4}");
    }

    /// <summary>Log the metrics, store them, compare with the baseline, and fail on a broken budget.</summary>
    public void Finish()
    {
        Record baseline = Read(BaselinePath);
        bool newBaseline = baseline == null;
        baseline ??= new Record { machine = SystemInfo.processorType };
        Record latest = Read(LatestPath) ?? new Record { machine = SystemInfo.processorType };

        var text = new StringBuilder($"Budgets, {test} (editor, {SystemInfo.processorType}):");
        foreach (Entry e in entries)
        {
            Entry before = baseline.entries.Find(b => b.name == e.name);
            string limit = !e.limited ? "" : $" (budget {(e.atLeast ? "≥" : "≤")} {e.limit:G4})";
            string change = "";
            if (before != null && Math.Abs(before.value) > 1e-9)
            {
                double ratio = e.value / before.value - 1;
                change = $", baseline {before.value:G4} ({ratio * 100:+0;-0}%)";
                bool worse = e.atLeast ? ratio < -RegressionWarning : ratio > RegressionWarning;
                if (worse && e.limited)
                    Debug.LogWarning($"{e.name} regressed {ratio * 100:+0;-0}% against the baseline: {e.value:G4} {e.unit}, was {before.value:G4}");
            }
            else
                baseline.entries.Add(e);
            text.Append($"\n  {e.name.Substring(test.Length + 1)}: {e.value:G4} {e.unit}{limit}{change}");
            latest.entries.RemoveAll(l => l.name == e.name);
            latest.entries.Add(e);
        }
        Debug.Log(text.ToString());

        latest.updatedUtc = DateTime.UtcNow.ToString("u");
        Write(LatestPath, latest);
        if (newBaseline || baseline.entries.Exists(b => entries.Contains(b)))
        {
            baseline.updatedUtc = DateTime.UtcNow.ToString("u");
            Write(BaselinePath, baseline);
        }

        if (failures.Count > 0)
            Assert.Fail("Over budget:\n  " + string.Join("\n  ", failures));
    }

    static Record Read(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            return JsonUtility.FromJson<Record>(File.ReadAllText(path));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    static void Write(string path, Record record)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, JsonUtility.ToJson(record, true));
    }
}
