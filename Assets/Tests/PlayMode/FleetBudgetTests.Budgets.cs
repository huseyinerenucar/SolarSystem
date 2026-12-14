using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using Unity.Mathematics;
using Unity.PerformanceTesting;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

/// <summary>
/// Stage 2.5: the vehicle budgets (<see cref="PerformanceBudget"/>) on the fleet test rig.
/// Each test records its metrics with <see cref="BudgetLog"/> and fails only on a broken budget.
/// </summary>
public partial class FleetBudgetTests
{
    const int WarmupSteps = 100;
    const int Batches = 30;
    const int BatchSteps = 50;
    const int FastForwardFrames = 300;

    /// <summary>Step cost of each batch (µs/step) and the managed bytes per step over all batches.</summary>
    static IEnumerator MeasureBatches(Rig rig, List<double> perStep, Action<double> gcPerStep)
    {
        yield return Run(rig, WarmupSteps);
        long gc = 0;
        for (int b = 0; b < Batches; b++)
        {
            rig.loop.ResetTimings();
            for (int i = 0; i < BatchSteps; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                rig.loop.Step(true);
                gc += GC.GetAllocatedBytesForCurrentThread() - before;
            }
            SimulationLoop.StepTimes t = rig.loop.Timings;
            perStep.Add(t.PerStep(t.Total));
            if (b == Batches - 1)
                Debug.Log($"Last batch: {t}");
            yield return null;
        }
        gcPerStep((double)gc / (Batches * BatchSteps));
    }

    /// <summary>
    /// Fast-forward at <paramref name="rate"/> through <see cref="SimulationLoop.Advance"/>, one
    /// 60 Hz frame per Unity frame: the main-thread time of each frame and the rate reached.
    /// </summary>
    static IEnumerator MeasureFastForward(Rig rig, double rate, List<double> frameMs, Action<double> reached)
    {
        // The loop's own Update would run more frames in between.
        rig.loop.AdvanceInUpdate = false;
        rig.loop.SetSpeed((float)rate);
        long steps = 0;
        double frameTotal = 0;
        rig.loop.ResetTimings();
        int tilesBefore = rig.streamer.Tiles.Count;
        long builtBefore = rig.streamer.TilesBuilt;
        for (int f = 0; f < FastForwardFrames; f++)
        {
            steps += rig.loop.Advance(1.0 / 60.0);
            frameMs.Add(rig.loop.MillisecondsLastFrame);
            frameTotal += rig.loop.MillisecondsLastFrame;
            yield return null;
        }
        rig.loop.Clock.Pause();
        rig.loop.AdvanceInUpdate = true;
        SimulationLoop.StepTimes t = rig.loop.Timings;
        Debug.Log($"Fast-forward at {rate}×: tiles {tilesBefore} before, {rig.streamer.Tiles.Count} after, {rig.streamer.TilesBuilt - builtBefore} built; {steps} steps in {FastForwardFrames} frames, {frameTotal * 1000 / Math.Max(1, steps):F1} µs per step in all; full steps {t}");
        reached(steps * (double)Step / (FastForwardFrames / 60.0));
    }

    /// <summary>
    /// Moving rovers sharing the main scene (120 m apart, each circling at 4 m/s): the player
    /// alone, with 3 nearby and with 15 nearby. Step cost against the ceilings, the cost of each
    /// extra rover against the empty scene, garbage per step, tiles, and fast-forward at the
    /// scenario's rate inside the 12 ms frame.
    /// </summary>
    [UnityTest, Performance]
    public IEnumerator MovingVehicleBudget()
    {
        var log = new BudgetLog(nameof(MovingVehicleBudget));
        double empty = 0;
        double sixteen = 0;
        foreach (int n in new[] { 0, 1, 4, 16 })
        {
            Rig rig = Build();
            yield return null;
            var main = new World { streamer = rig.streamer };
            int side = Mathf.CeilToInt(Mathf.Sqrt(Mathf.Max(n, 1)));
            var centres = new List<double3>();
            for (int i = 0; i < n; i++)
                centres.Add(Around(Up, (i % side - (side - 1) * 0.5) * Spacing, (i / side - (side - 1) * 0.5) * Spacing));
            long native0 = Profiler.GetTotalAllocatedMemoryLong();
            if (n > 0)
                yield return Load(rig.streamer, centres.ConvertAll(c => c * MoonRadius), CircleRadius + 30f);
            var fleet = new List<SuspensionVehicle>();
            for (int i = 0; i < n; i++)
                fleet.Add(Circler(rig, main, centres[i], $"Rival {i}"));
            if (n > 0)
                rig.controller.Reference = fleet[0].transform;

            var perStep = new List<double>();
            double gc = 0;
            yield return MeasureBatches(rig, perStep, g => gc = g);
            double median = PerformanceBudget.Median(perStep);
            double mib = (Profiler.GetTotalAllocatedMemoryLong() - native0) / 1048576.0;
            foreach (SuspensionVehicle v in fleet)
                Assert.IsTrue(OnGround(v), $"{v.name} left the ground");

            if (n == 0)
            {
                empty = median;
                log.Report("empty scene step", median, SampleUnit.Microsecond, "µs");
                yield return DestroyAll();
                continue;
            }
            PerformanceBudget.Cluster c = Array.Find(PerformanceBudget.Clusters, x => x.vehicles == n);
            log.AtMost($"{c.name}: step, median", median, c.stepMicroseconds, SampleUnit.Microsecond, "µs");
            log.Report($"{c.name}: step, worst batch", PerformanceBudget.Percentile(perStep, 1), SampleUnit.Microsecond, "µs");
            log.AtMost($"{c.name}: garbage per step", gc, PerformanceBudget.GcBytesPerStep, SampleUnit.Byte, "B");
            int tiles = rig.streamer.Tiles.Count;
            if (n == 1)
            {
                log.AtMost($"{c.name}: tiles", tiles, PerformanceBudget.TilesForOneVehicle, SampleUnit.Undefined, "tiles");
                log.AtMost($"{c.name}: native memory", mib, PerformanceBudget.MebibytesForOneVehicle, SampleUnit.Megabyte, "MiB");
            }
            else
            {
                log.Report($"{c.name}: tiles", tiles, SampleUnit.Undefined, "tiles");
                log.Report($"{c.name}: native memory", mib, SampleUnit.Megabyte, "MiB");
            }
            if (n == 16)
            {
                sixteen = median;
                log.AtMost($"{c.name}: tiles (16 clustered)", tiles, PerformanceBudget.TilesForSixteenClustered, SampleUnit.Undefined, "tiles");
            }

            var frames = new List<double>();
            double reached = 0;
            yield return MeasureFastForward(rig, c.fastForwardRate, frames, r => reached = r);
            log.AtLeast($"{c.name}: fast-forward rate reached at {c.fastForwardRate}×", reached, c.fastForwardRate * 0.99, "×");
            // The loop may start one more step after the budget runs out (the frame's last).
            log.AtMost($"{c.name}: fast-forward frame, 99th percentile", PerformanceBudget.Percentile(frames, 0.99),
                PerformanceBudget.FastForwardFrameMilliseconds + c.stepMicroseconds / 1000.0, SampleUnit.Millisecond, "ms");
            foreach (SuspensionVehicle v in fleet)
                Assert.IsTrue(OnGround(v), $"{v.name} left the ground in fast-forward");
            yield return DestroyAll();
        }
        log.AtMost("cost of each moving rover", (sixteen - empty) / 16, PerformanceBudget.MicrosecondsPerMovingVehicle, SampleUnit.Microsecond, "µs");
        log.Finish();
    }

    /// <summary>
    /// Four moving rovers, first in the main scene, then each in an island of its own: the
    /// difference over four is what an island adds to a step.
    /// </summary>
    [UnityTest, Performance]
    public IEnumerator IslandOverheadBudget()
    {
        const int n = 4;
        var log = new BudgetLog(nameof(IslandOverheadBudget));
        var medians = new double[2];
        for (int layout = 0; layout < 2; layout++)
        {
            Rig rig = Build();
            yield return null;
            var fleet = new List<SuspensionVehicle>();
            if (layout == 0)
            {
                var main = new World { streamer = rig.streamer };
                var centres = new List<double3>();
                for (int i = 0; i < n; i++)
                    centres.Add(Around(Up, (i % 2 - 0.5) * Spacing, (i / 2 - 0.5) * Spacing));
                yield return Load(rig.streamer, centres.ConvertAll(c => c * MoonRadius), CircleRadius + 30f);
                foreach (double3 c in centres)
                    fleet.Add(Circler(rig, main, c, $"Rival {fleet.Count}"));
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    // 5 km apart: islands of their own.
                    double3 centre = Around(Up, (i % 2 - 0.5) * 5000, (i / 2 - 0.5) * 5000);
                    World world = MakeIsland(rig, centre, $"Island {i}");
                    yield return Load(world.streamer, new[] { centre * MoonRadius }, CircleRadius + 30f);
                    fleet.Add(Circler(rig, world, centre, $"Rival {i}"));
                }
            }
            var perStep = new List<double>();
            yield return MeasureBatches(rig, perStep, _ => { });
            medians[layout] = PerformanceBudget.Median(perStep);
            foreach (SuspensionVehicle v in fleet)
                Assert.IsTrue(OnGround(v), $"{v.name} left the ground");
            yield return DestroyAll();
        }
        log.Report("4 rovers in the main scene: step, median", medians[0], SampleUnit.Microsecond, "µs");
        log.Report("4 rovers in 4 islands: step, median", medians[1], SampleUnit.Microsecond, "µs");
        log.AtMost("cost of each island", (medians[1] - medians[0]) / n, PerformanceBudget.MicrosecondsPerIsland, SampleUnit.Microsecond, "µs");
        log.Finish();
    }

    /// <summary>
    /// One rover drives 400 m straight at 10× over terrain it has not loaded, the streamer at
    /// the real scene's activation rate: no frame waits for tiles after the start, the
    /// streamer's worst frame, and the tiles and memory it holds on the way.
    /// </summary>
    [UnityTest, Performance]
    public IEnumerator TerrainTraversalBudget()
    {
        var log = new BudgetLog(nameof(TerrainTraversalBudget));
        Rig rig = Build();
        yield return null;
        rig.streamer.maxActivationsPerFrame = 8; // as MoonSurface sets it
        var main = new World { streamer = rig.streamer };
        var route = new List<Vector3D>();
        for (int i = 0; i <= 80; i++)
            route.Add(V3D(Around(Up, 0, i * 5.0) * MoonRadius));
        long native0 = Profiler.GetTotalAllocatedMemoryLong();
        yield return Load(rig.streamer, new[] { D3(route[0]) }, 40f);
        SuspensionVehicle v = MakeVehicle(main, D3(route[0]), D3(route[1]), "Rover");
        rig.controller.Reference = v.transform;
        yield return Run(rig, 100);
        RouteDriver driver = Drive(v, rig.moon, route, false);

        rig.loop.AdvanceInUpdate = false;
        rig.loop.SetSpeed(10f);
        // Let the streamer take in the lead it asks for at this speed.
        for (int f = 0; f < 5; f++)
        {
            rig.loop.Advance(1.0 / 60.0);
            yield return null;
        }
        rig.streamer.ResetStatistics();
        int frames = 0, held = 0, off = 0, mostTiles = 0;
        double mostMib = 0;
        var streamerMs = new List<double>();
        for (; frames < 3000 && !driver.Arrived; frames++)
        {
            rig.loop.Advance(1.0 / 60.0);
            if (rig.loop.HeldLastFrame)
                held++;
            if (!OnGround(v))
                off++;
            yield return null;
            streamerMs.Add(rig.streamer.MillisecondsLastFrame);
            mostTiles = Math.Max(mostTiles, rig.streamer.Tiles.Count);
            mostMib = Math.Max(mostMib, (Profiler.GetTotalAllocatedMemoryLong() - native0) / 1048576.0);
        }
        rig.loop.Clock.Pause();
        rig.loop.AdvanceInUpdate = true;
        Assert.IsTrue(driver.Arrived, "did not finish the drive");
        Assert.AreEqual(0, off, "lost the ground");

        log.AtMost("frames held for tiles", held, 0, SampleUnit.Undefined, "frames");
        log.AtMost("streamer, worst frame", rig.streamer.MaxMillisecondsPerFrame, PerformanceBudget.StreamerWorstFrameMilliseconds, SampleUnit.Millisecond, "ms");
        log.Report("streamer, 95th percentile frame", PerformanceBudget.Percentile(streamerMs, 0.95), SampleUnit.Millisecond, "ms");
        log.AtMost("most tiles", mostTiles, PerformanceBudget.TilesOnTraversal, SampleUnit.Undefined, "tiles");
        log.AtMost("most native memory", mostMib, PerformanceBudget.MebibytesOnTraversal, SampleUnit.Megabyte, "MiB");
        log.Report("tiles built", rig.streamer.TilesBuilt, SampleUnit.Undefined, "tiles");
        log.Finish();
    }

    /// <summary>
    /// Sixteen rovers circling in the main scene: the size of a save, the time to capture it
    /// and write it to a slot, and the time to read it back and restore it.
    /// </summary>
    [UnityTest, Performance]
    public IEnumerator SaveBudget()
    {
        const int n = 16;
        var log = new BudgetLog(nameof(SaveBudget));
        Rig rig = Build();
        yield return null;
        var main = new World { streamer = rig.streamer };
        var centres = new List<double3>();
        for (int i = 0; i < n; i++)
            centres.Add(Around(Up, (i % 4 - 1.5) * Spacing, (i / 4 - 1.5) * Spacing));
        yield return Load(rig.streamer, centres.ConvertAll(c => c * MoonRadius), CircleRadius + 30f);
        for (int i = 0; i < n; i++)
        {
            SuspensionVehicle v = Circler(rig, main, centres[i], $"Rover {i}");
            SaveId id = v.gameObject.AddComponent<SaveId>();
            id.id = $"rover-{i}";
            id.Register();
        }
        yield return Run(rig, 200);

        string folder = Path.Combine(Application.temporaryCachePath, "BudgetSaves");
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        var slots = new SaveSlots(folder);
        var capture = new List<double>();
        var restore = new List<double>();
        byte[] save = null;
        var watch = new Stopwatch();
        for (int i = 0; i < 20; i++)
        {
            watch.Restart();
            save = GameSave.Capture(rig.loop, "budget", SavedAt);
            slots.Write("budget", save);
            capture.Add(watch.Elapsed.TotalMilliseconds);
            yield return Run(rig, 5);
        }
        for (int i = 0; i < 10; i++)
        {
            watch.Restart();
            GameSave.Restore(rig.loop, File.ReadAllBytes(slots.PathOf("budget")));
            restore.Add(watch.Elapsed.TotalMilliseconds);
            yield return Run(rig, 5);
        }
        Directory.Delete(folder, true);

        log.AtMost("size", save.Length / 1024.0, PerformanceBudget.SaveKibibytes, SampleUnit.Kilobyte, "KiB");
        log.AtMost("capture and write, 95th percentile", PerformanceBudget.Percentile(capture, 0.95), PerformanceBudget.CaptureMilliseconds, SampleUnit.Millisecond, "ms");
        log.AtMost("read and restore, 95th percentile", PerformanceBudget.Percentile(restore, 0.95), PerformanceBudget.RestoreMilliseconds, SampleUnit.Millisecond, "ms");
        log.Report("capture and write, median", PerformanceBudget.Median(capture), SampleUnit.Millisecond, "ms");
        log.Report("read and restore, median", PerformanceBudget.Median(restore), SampleUnit.Millisecond, "ms");
        log.Finish();
    }
}
