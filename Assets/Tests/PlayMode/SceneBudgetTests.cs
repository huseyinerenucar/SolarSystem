using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using Unity.PerformanceTesting;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// Stage 2.5: the budgets that need the real scene. Solar System.unity is loaded, the camera is
/// put on the Moon beside the rival fleet, and the clock runs at 1×: the CPU cost of a frame
/// (physics steps, collision streamers, the terrain quadtree) and the drawn terrain's cost and
/// memory at three heights and while the camera descends from 5 km to the ground.
/// </summary>
public class SceneBudgetTests
{
    const string SceneName = "Solar System";
    const float LoadSeconds = 180f;
    const int SettleFrames = 300;
    const int RealTimeFrames = 600;
    const int StillFrames = 120;
    const int DescentFrames = 300;

    SimulationLoop loop;
    FloatingOriginController controller;
    MoonSurface surface;
    RivalFleet fleet;
    Transform player;
    Rigidbody playerBody;

    [UnityTearDown]
    public IEnumerator TearDown()
    {
        Scene empty = SceneManager.CreateScene("Budget Empty " + Time.frameCount);
        SceneManager.SetActiveScene(empty);
        var unload = new List<Scene>();
        for (int i = 0; i < SceneManager.sceneCount; i++)
            if (SceneManager.GetSceneAt(i) != empty)
                unload.Add(SceneManager.GetSceneAt(i));
        foreach (Scene s in unload)
            yield return SceneManager.UnloadSceneAsync(s);
        yield return null;
    }

    IEnumerator LoadScene()
    {
        SceneManager.LoadScene(SceneName, LoadSceneMode.Single);
        yield return null;
        float start = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - start < LoadSeconds)
        {
            surface = MoonSurface.Of("Moon");
            fleet = Object.FindAnyObjectByType<RivalFleet>();
            if (surface != null && surface.Ready && surface.Quadtree != null && surface.Quadtree.Initialised
                && fleet != null && fleet.Ready)
                break;
            yield return null;
        }
        Assert.IsTrue(surface != null && surface.Ready, "the Moon surface did not start");
        Assert.IsTrue(surface.Quadtree != null && surface.Quadtree.Initialised, "the terrain quadtree did not start");
        Assert.IsTrue(fleet != null && fleet.Ready, "the rival fleet did not start");
        loop = Object.FindAnyObjectByType<SimulationLoop>();
        controller = Object.FindAnyObjectByType<FloatingOriginController>();
        Assert.IsNotNull(loop);
        Assert.IsNotNull(controller);
        player = controller.Reference;
        Assert.IsNotNull(player, "the origin has no reference object");
        playerBody = player.GetComponent<Rigidbody>();
    }

    /// <summary>A rigidbody's centre in the Moon's axes, whichever scene it is in.</summary>
    double3 BodyPointOf(Rigidbody rb)
    {
        ReferenceFrame frame = PhysicsIsland.FrameOf(rb.gameObject.scene);
        CelestialBody moon = surface.Body;
        Vector3D world = frame.SceneToWorld(new Vector3D(rb.worldCenterOfMass));
        Vector3D local = moon.worldRotation.inverse * (world - moon.worldPosition);
        return new double3(local.x, local.y, local.z);
    }

    /// <summary>Put the camera at a Moon point, looking at <paramref name="target"/>, and settle the frame and origin.</summary>
    void PlaceCamera(double3 at, double3 target)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            Vector3 p = surface.Streamer.BodyToScene(at).ToVector3();
            Vector3 t = surface.Streamer.BodyToScene(target).ToVector3();
            player.position = p;
            if (playerBody != null)
            {
                playerBody.position = p;
                playerBody.linearVelocity = Vector3.zero;
            }
            if ((t - p).sqrMagnitude > 1e-4f)
            {
                Vector3 up = surface.Streamer.BodyToScene(at * 1.001).ToVector3() - p;
                player.rotation = Quaternion.LookRotation(t - p, up);
            }
            Physics.SyncTransforms();
            controller.UpdateFrame();
        }
        controller.ForceOriginShift();
        Physics.SyncTransforms();
    }

    double3 Above(double3 groundPoint, double height) =>
        groundPoint + math.normalize(groundPoint) * height;

    static double StreamerMilliseconds()
    {
        double total = 0;
        foreach (TerrainChunkStreamer s in Object.FindObjectsByType<TerrainChunkStreamer>(FindObjectsSortMode.None))
            total += s.MillisecondsLastFrame;
        return total;
    }

    IEnumerator WaitForChunks(float seconds)
    {
        float start = Time.realtimeSinceStartup;
        do
            yield return null;
        while (surface.Quadtree.BuildsInFlight > 0 && Time.realtimeSinceStartup - start < seconds);
    }

    /// <summary>
    /// The camera beside the four rival rovers at 1×: the 95th percentile of the frame's
    /// simulation CPU (loop steps, streamers, quadtree) stays within the real-time budget, and
    /// the drawn terrain stays within its frame time, chunk count and memory at 2 m, 300 m and
    /// 5 km, and while the camera descends.
    /// </summary>
    [UnityTest, Performance, Timeout(900000)]
    public IEnumerator RealSceneBudget()
    {
        yield return LoadScene();
        var log = new BudgetLog(nameof(RealSceneBudget));

        Rigidbody lead = fleet.Fleet[0].Body;
        double3 site = BodyPointOf(lead);
        double3 ground = surface.Ground(site);
        loop.SetSpeed(1f);
        PlaceCamera(Above(ground, 30), site);
        for (int i = 0; i < SettleFrames; i++)
            yield return null;
        yield return WaitForChunks(30f);

        // 1×: the simulation's share of a frame.
        var cpu = new List<double>(RealTimeFrames);
        var frame = new List<double>(RealTimeFrames);
        long steps = 0;
        for (int i = 0; i < RealTimeFrames; i++)
        {
            yield return null;
            steps += loop.StepsLastFrame;
            cpu.Add(loop.MillisecondsLastFrame + StreamerMilliseconds() + surface.Quadtree.MillisecondsLastFrame);
            frame.Add(Time.unscaledDeltaTime * 1000.0);
        }
        Assert.Greater(steps, 0, "the clock did not run");
        log.AtMost("1×: simulation CPU per frame, p95", PerformanceBudget.Percentile(cpu, 0.95),
            PerformanceBudget.RealTimeCpuMilliseconds, SampleUnit.Millisecond, "ms");
        log.Report("1×: simulation CPU per frame, median", PerformanceBudget.Median(cpu), SampleUnit.Millisecond, "ms");
        log.Report("1×: editor frame, median", PerformanceBudget.Median(frame), SampleUnit.Millisecond, "ms");
        log.Report("1×: editor frame, p95", PerformanceBudget.Percentile(frame, 0.95), SampleUnit.Millisecond, "ms");
        log.Report("1×: vehicles in the scene", fleet.Fleet.Count, SampleUnit.Undefined, "vehicles");

        // Drawn terrain with the camera still.
        foreach (double height in new[] { 2.0, 300.0, 5000.0 })
        {
            PlaceCamera(Above(ground, height), ground);
            yield return WaitForChunks(60f);
            Assert.AreEqual(0, surface.Quadtree.BuildsInFlight, $"chunks still building at {height} m");
            var ms = new List<double>(StillFrames);
            for (int i = 0; i < StillFrames; i++)
            {
                yield return null;
                ms.Add(surface.Quadtree.MillisecondsLastFrame);
            }
            string at = height >= 1000 ? $"{height / 1000:0} km" : $"{height:0} m";
            log.AtMost($"quadtree at {at}: frame, p95", PerformanceBudget.Percentile(ms, 0.95),
                PerformanceBudget.QuadtreeMilliseconds, SampleUnit.Millisecond, "ms");
            log.AtMost($"quadtree at {at}: loaded chunks", surface.Quadtree.LoadedChunks,
                PerformanceBudget.QuadtreeChunks, SampleUnit.Undefined, "chunks");
            log.AtMost($"quadtree at {at}: resident mesh memory", surface.Quadtree.ResidentBytes / (1024.0 * 1024.0),
                PerformanceBudget.QuadtreeMebibytes, SampleUnit.Megabyte, "MiB");
            log.Report($"quadtree at {at}: drawn chunks", surface.Quadtree.DrawnChunks, SampleUnit.Undefined, "chunks");
        }

        // Descent from 5 km to 2 m: chunks split and upload while the camera moves.
        surface.Quadtree.ResetStatistics();
        var descent = new List<double>(DescentFrames);
        int mostChunks = 0;
        for (int i = 0; i <= DescentFrames; i++)
        {
            double height = 5000.0 * math.pow(2.0 / 5000.0, i / (double)DescentFrames);
            PlaceCamera(Above(ground, height), ground);
            yield return null;
            descent.Add(surface.Quadtree.MillisecondsLastFrame);
            mostChunks = math.max(mostChunks, surface.Quadtree.LoadedChunks);
        }
        log.AtMost("descent: quadtree worst frame", surface.Quadtree.MaxMillisecondsPerFrame,
            PerformanceBudget.QuadtreeWorstFrameMilliseconds, SampleUnit.Millisecond, "ms");
        log.Report("descent: quadtree frame, p95", PerformanceBudget.Percentile(descent, 0.95), SampleUnit.Millisecond, "ms");
        log.AtMost("descent: most loaded chunks", mostChunks, PerformanceBudget.QuadtreeChunks, SampleUnit.Undefined, "chunks");

        log.Finish();
    }
}
