using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using Node = TerrainQuadtree.Node;

/// <summary>
/// The quadtree's selection and retention rules (<see cref="TerrainChunkSelector"/>) on a smooth
/// sphere of the Moon's size, with builds that take a few frames: a camera descends from 5 km to
/// 2 m, stays, turns round and climbs again. Every frame the drawn chunks cover the visible
/// sphere once; the still camera holds the chunks in use and the ancestor quota, well under
/// <c>maxChunks</c>, and allocates nothing; turning changes nothing; and climbing rebuilds fewer
/// ancestors than the rule before (every chunk on the way down kept until <c>maxChunks</c>, then
/// the finest ancestors dropped), with fewer chunks loaded.
/// </summary>
public class TerrainChunkSelectorTests
{
    const double Radius = 36195.83;
    const double FrameSeconds = 1.0 / 60;
    const int MaxJobs = 12, MaxUploads = 6, BuildFrames = 3;
    static readonly double3 Site = math.normalize(new double3(1, 0.31, 0.17));

    /// <summary>A selector with the owner's part played: builds finish after a few frames.</summary>
    sealed class Rig
    {
        public readonly TerrainChunkSelector selector = new();
        public readonly bool legacy;
        /// <summary>Builds, builds of a chunk built before, and of those the ancestors rebuilt for their children to join.</summary>
        public int built, rebuilt, rejoined;
        public int frames;
        public double time;
        readonly List<Node> building = new();
        readonly List<int> finishAt = new();
        readonly HashSet<long> everBuilt = new();
        readonly HashSet<Node> drawn = new();
        public readonly Dictionary<long, int> builtAtFrame = new();

        public Rig(bool legacy = false)
        {
            this.legacy = legacy;
            selector.Radius = Radius;
            // The real tree takes the roots' lowest vertex less 1 % of the radius.
            selector.MinSurfaceRadius = Radius * 0.985;
            for (int f = 0; f < 6; f++)
            {
                var root = new Node(f, 0, 0, 0, null);
                TerrainChunkSelector.InitialiseNode(root, Radius);
                selector.Roots[f] = root;
                Finish(root);
            }
        }

        public bool Busy => building.Count > 0 || selector.Requests.Count > 0;

        static long Key(Node n) => ((long)(n.face * 16 + n.level) << 40) | ((long)n.i << 20) | (long)n.j;

        void Finish(Node n)
        {
            n.state = Node.State.Ready;
            // A built chunk's sphere: half the diagonal of its box, no relief.
            n.centre = n.pivot;
            n.boundRadius = n.size * 0.72;
            n.lastUsed = time;
            selector.Loaded.Add(n);
            built++;
            if (!everBuilt.Add(Key(n)))
                rebuilt++;
            builtAtFrame[Key(n)] = frames;
        }

        public void Frame(double3 camera, double3 view, bool check = true)
        {
            frames++;
            time += FrameSeconds;
            int uploads = 0;
            for (int k = 0; k < building.Count && uploads < MaxUploads; k++)
            {
                if (finishAt[k] > frames)
                    continue;
                Node n = building[k];
                building.RemoveAt(k);
                finishAt.RemoveAt(k);
                Finish(n);
                uploads++;
                k--;
            }

            selector.SetCamera(camera, view, math.radians(55));
            if (legacy)
                LegacySelect();
            else
                selector.Select(time);
            if (check)
                AssertCovered();

            if (building.Count < MaxJobs && selector.Requests.Count > 0)
            {
                if (legacy)
                    selector.Requests.Sort((a, b) => a.level != b.level ? a.level.CompareTo(b.level)
                        : selector.Distance(a).CompareTo(selector.Distance(b)));
                else
                    selector.SortRequests();
                foreach (Node n in selector.Requests)
                {
                    if (building.Count >= MaxJobs)
                        break;
                    if (n.state != Node.State.Empty)
                        continue;
                    n.state = Node.State.Building;
                    if (n.children != null && everBuilt.Contains(Key(n)))
                        rejoined++;
                    building.Add(n);
                    finishAt.Add(frames + BuildFrames);
                }
            }

            if (legacy)
                LegacyEvict();
            else
                selector.Evict(time);
        }

        /// <summary>Every part of the sphere is drawn once, or is behind the horizon.</summary>
        void AssertCovered()
        {
            drawn.Clear();
            foreach (Node n in selector.Drawn)
            {
                Assert.AreEqual(Node.State.Ready, n.state, $"frame {frames}: {n} is drawn without a mesh");
                Assert.IsTrue(drawn.Add(n), $"frame {frames}: {n} is drawn twice");
            }
            foreach (Node n in selector.Drawn)
                for (Node up = n.parent; up != null; up = up.parent)
                    Assert.IsFalse(drawn.Contains(up), $"frame {frames}: {n} and its ancestor {up} are both drawn");
            foreach (Node root in selector.Roots)
                AssertCovered(root);
        }

        void AssertCovered(Node n)
        {
            if (drawn.Contains(n) || selector.Hidden(n))
                return;
            Assert.IsNotNull(n.children, $"frame {frames}: hole at {n}");
            foreach (Node c in n.children)
                AssertCovered(c);
        }

        // ---- the rule before, as it was in TerrainQuadtree ----------------------------------

        void LegacySelect()
        {
            selector.Requests.Clear();
            selector.Drawn.Clear();
            foreach (Node root in selector.Roots)
                LegacySelect(root);
        }

        void LegacySelect(Node n)
        {
            TerrainChunkSelector s = selector;
            n.lastUsed = time;
            if (s.Hidden(n))
            {
                n.split = false;
                return;
            }
            double factor = n.split ? s.splitDistance * s.mergeHysteresis : s.splitDistance;
            if (n.level < s.maxLevel && s.Distance(n) < factor * n.size)
            {
                n.children ??= LegacyChildren(n);
                if (LegacyChildrenReady(n, true))
                {
                    LegacySelectChildren(n);
                    return;
                }
            }
            if (n.state == Node.State.Ready)
            {
                n.split = false;
                s.Drawn.Add(n);
                return;
            }
            if (n.state == Node.State.Empty)
                s.Requests.Add(n);
            if (n.children != null && LegacyChildrenReady(n, false))
                LegacySelectChildren(n);
            else
                n.split = false;
        }

        bool LegacyChildrenReady(Node n, bool request)
        {
            bool ready = true;
            foreach (Node c in n.children)
            {
                c.lastUsed = time;
                if (!LegacyCovered(c))
                {
                    ready = false;
                    if (request && c.state == Node.State.Empty)
                        selector.Requests.Add(c);
                }
            }
            return ready;
        }

        static bool LegacyCovered(Node n)
        {
            if (n.state == Node.State.Ready)
                return true;
            if (n.children == null)
                return false;
            foreach (Node c in n.children)
                if (!LegacyCovered(c))
                    return false;
            return true;
        }

        void LegacySelectChildren(Node n)
        {
            n.split = true;
            foreach (Node c in n.children)
                LegacySelect(c);
        }

        static Node[] LegacyChildren(Node n)
        {
            var children = new Node[4];
            for (int c = 0; c < 4; c++)
            {
                children[c] = new Node(n.face, n.level + 1, 2 * n.i + (c & 1), 2 * n.j + (c >> 1), n);
                TerrainChunkSelector.InitialiseNode(children[c], Radius);
            }
            return children;
        }

        void LegacyEvict()
        {
            TerrainChunkSelector s = selector;
            List<Node> loaded = s.Loaded;
            var scratch = new List<Node>();
            foreach (Node n in loaded)
                if (n.level > 0 && n.lastUsed < time &&
                    (n.children == null || Array.TrueForAll(n.children, c => c.state == Node.State.Empty)))
                    scratch.Add(n);
            scratch.Sort((a, b) => a.lastUsed.CompareTo(b.lastUsed));
            foreach (Node n in scratch)
            {
                if (time - n.lastUsed < s.keepSeconds && loaded.Count <= s.maxChunks)
                    break;
                n.state = Node.State.Empty;
                n.children = null;
                loaded.Remove(n);
                if (n.parent != null && n.parent.children != null &&
                    Array.TrueForAll(n.parent.children, c => c.state == Node.State.Empty))
                    n.parent.children = null;
            }
            if (loaded.Count <= s.maxChunks)
                return;
            scratch.Clear();
            foreach (Node n in loaded)
                if (n.level > 0 && n.split && n.children != null &&
                    Array.TrueForAll(n.children, c => c.state == Node.State.Ready))
                    scratch.Add(n);
            scratch.Sort((a, b) => b.level.CompareTo(a.level));
            foreach (Node n in scratch)
            {
                if (loaded.Count <= s.maxChunks)
                    break;
                n.state = Node.State.Empty;
                loaded.Remove(n);
            }
        }
    }

    static double3 Above(double height) => Site * (Radius + height);

    /// <summary>A horizontal direction at the site, turned by an angle about the vertical.</summary>
    static double3 Heading(double angle)
    {
        double3 east = math.normalize(math.cross(new double3(0, 0, 1), Site));
        double3 north = math.cross(Site, east);
        return east * Math.Cos(angle) + north * Math.Sin(angle);
    }

    static void Settle(Rig rig, double height, double3 view)
    {
        for (int k = 0; k < 5000; k++)
        {
            rig.Frame(Above(height), view);
            if (!rig.Busy)
                return;
        }
        Assert.Fail($"chunks still building after 5000 frames at {height} m");
    }

    static void Move(Rig rig, double from, double to, int frames, double3 view)
    {
        for (int k = 1; k <= frames; k++)
            rig.Frame(Above(from * Math.Pow(to / from, k / (double)frames)), view);
    }

    struct Flight
    {
        public int loadedStill, drawnStill, hiddenStill, standInStill, ancestorsStill, splitRoots, deepestStill, mostLoaded, rebuiltOnClimb, rejoinedOnClimb, loadedHigh, drawnHigh;
    }

    /// <summary>5 km, down to 2 m, 10 s still, up to 5 km again.</summary>
    static Flight Fly(Rig rig, int stillFrames = 600)
    {
        var flight = new Flight();
        double3 view = Heading(0);
        Settle(rig, 5000, view);
        Move(rig, 5000, 2, 300, view);
        Settle(rig, 2, view);
        for (int k = 0; k < stillFrames; k++)
        {
            rig.Frame(Above(2), view);
            flight.mostLoaded = Math.Max(flight.mostLoaded, rig.selector.Loaded.Count);
        }
        flight.loadedStill = rig.selector.Loaded.Count;
        flight.drawnStill = rig.selector.Drawn.Count;
        flight.hiddenStill = rig.selector.HiddenChunks;
        flight.standInStill = rig.selector.StandInChunks;
        flight.ancestorsStill = rig.selector.KeptAncestors;
        flight.deepestStill = DeepestDrawn(rig);
        // The roots are always loaded and are not counted as ancestors.
        foreach (Node root in rig.selector.Roots)
            if (root.split)
                flight.splitRoots++;

        int before = rig.rebuilt, rejoinedBefore = rig.rejoined;
        Move(rig, 2, 5000, 300, view);
        Settle(rig, 5000, view);
        flight.rebuiltOnClimb = rig.rebuilt - before;
        flight.rejoinedOnClimb = rig.rejoined - rejoinedBefore;
        for (int k = 0; k < 400; k++)
            rig.Frame(Above(5000), view);
        flight.loadedHigh = rig.selector.Loaded.Count;
        flight.drawnHigh = rig.selector.Drawn.Count;
        return flight;
    }

    [Test]
    public void AStillCameraHoldsTheChunksInUseAndTheAncestorQuota()
    {
        var rig = new Rig();
        TerrainChunkSelector s = rig.selector;
        Flight flight = Fly(rig);
        Debug.Log($"2 m: {flight.loadedStill} loaded, {flight.drawnStill} drawn, {flight.hiddenStill} behind the horizon, {flight.standInStill} standing in, " +
                              $"{flight.ancestorsStill} ancestors; most while still {flight.mostLoaded}. " +
                              $"5 km after the climb: {flight.loadedHigh} loaded, {flight.drawnHigh} drawn; {flight.rebuiltOnClimb} rebuilt on the climb.");

        Assert.AreEqual(8, flight.deepestStill, "the ground under the camera is drawn at level 8");
        Assert.LessOrEqual(flight.ancestorsStill, s.maxAncestors);
        Assert.AreEqual(flight.drawnStill + flight.hiddenStill + flight.standInStill + flight.ancestorsStill + flight.splitRoots, flight.loadedStill,
            "a still camera holds the drawn chunks, those near or standing in for the horizon, the kept ancestors and the roots, nothing else");
        Assert.Less(flight.loadedStill, s.maxChunks * 9 / 10, "a still camera stays well under maxChunks");
        Assert.Less(flight.loadedHigh, flight.drawnHigh * 5 / 4, "after the climb the chunks of the ground view are gone");
    }

    static int DeepestDrawn(Rig rig)
    {
        int deepest = 0;
        foreach (Node n in rig.selector.Drawn)
            deepest = Math.Max(deepest, n.level);
        return deepest;
    }

    [Test]
    public void AStillOrTurningCameraBuildsDropsAndAllocatesNothing()
    {
        var rig = new Rig();
        TerrainChunkSelector s = rig.selector;
        double3 view = Heading(0);
        Settle(rig, 5000, view);
        Move(rig, 5000, 2, 300, view);
        Settle(rig, 2, view);
        for (int k = 0; k < 400; k++)
            rig.Frame(Above(2), view);

        int built = rig.built, dropped = s.ChunksDropped, loaded = s.Loaded.Count;
        var drawn = new HashSet<Node>(s.Drawn);
        // Warm up the unchecked path, then measure.
        rig.Frame(Above(2), view, check: false);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int k = 0; k < 100; k++)
            rig.Frame(Above(2), view, check: false);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(0, allocated, "a still frame allocates");

        // Half a turn in two seconds: the view only orders builds, so nothing changes.
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int k = 1; k <= 120; k++)
            rig.Frame(Above(2), Heading(Math.PI * k / 120), check: false);
        allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(0, allocated, "a turning frame allocates");
        rig.Frame(Above(2), Heading(Math.PI));

        Assert.AreEqual(built, rig.built, "chunks were built while the camera stood or turned");
        Assert.AreEqual(dropped, s.ChunksDropped, "chunks were dropped while the camera stood or turned");
        Assert.AreEqual(loaded, s.Loaded.Count);
        Assert.IsTrue(drawn.SetEquals(s.Drawn), "turning the camera changed the drawn chunks");
    }

    [Test]
    public void JoiningRebuildsFewerAncestorsThanTheRuleBeforeWithFewerChunks()
    {
        var rig = new Rig();
        Flight flight = Fly(rig);
        // The rule before, with its 900 chunks: at that limit it dropped the finest ancestors,
        // the first ones a climb needs.
        var old = new Rig(legacy: true);
        Flight before = Fly(old);
        Debug.Log($"Ancestors rebuilt on the climb: {flight.rejoinedOnClimb} with {flight.loadedStill} chunks at the ground " +
                  $"({flight.rebuiltOnClimb} rebuilt in all, the others came back over the horizon); " +
                  $"before {before.rejoinedOnClimb} with {before.loadedStill} ({before.rebuiltOnClimb} in all).");

        Assert.AreEqual(before.drawnStill, flight.drawnStill, "both rules draw the same chunks");
        Assert.Less(flight.loadedStill, before.loadedStill, "the new rule holds fewer chunks");
        Assert.Less(flight.rejoinedOnClimb, before.rejoinedOnClimb, "and rebuilds fewer ancestors when their children join");
    }

    [Test]
    public void WithoutStandInsChunksBehindTheHorizonAreBuiltAndKept()
    {
        var rig = new Rig();
        rig.selector.standInBehindHorizon = false;
        Flight flight = Fly(rig, stillFrames: 320);
        Flight standIn = Fly(new Rig(), stillFrames: 320);
        Debug.Log($"Behind the horizon at 2 m: {flight.hiddenStill} kept without stand-ins ({flight.loadedStill} loaded); " +
                  $"{standIn.hiddenStill} kept and {standIn.standInStill} standing in with them ({standIn.loadedStill} loaded).");
        Assert.AreEqual(0, flight.standInStill);
        Assert.AreEqual(flight.drawnStill + flight.hiddenStill + flight.ancestorsStill + flight.splitRoots, flight.loadedStill);
        Assert.AreEqual(flight.drawnStill, standIn.drawnStill, "standing in does not change what is drawn");
        Assert.Less(standIn.hiddenStill + standIn.standInStill, flight.hiddenStill, "standing in holds fewer chunks for the far side");
    }

    [Test]
    public void NoHolesWithoutAnyAncestorKept()
    {
        var rig = new Rig();
        rig.selector.maxAncestors = 0;
        Flight flight = Fly(rig, stillFrames: 320);
        Assert.AreEqual(0, flight.ancestorsStill);
        Assert.AreEqual(flight.drawnStill + flight.hiddenStill + flight.standInStill + flight.splitRoots, flight.loadedStill);

        // A camera that jumps (a test, a loaded save): far round the Moon and back.
        double3 view = Heading(0);
        double3 far = math.normalize(new double3(-0.4, 1, 0.3)) * (Radius + 300);
        for (int k = 0; k < 200; k++)
            rig.Frame(far, view);
        Settle(rig, 2, view);
        Assert.AreEqual(8, DeepestDrawn(rig));
    }

    [Test]
    public void ChunksInViewAreBuiltFirst()
    {
        var rig = new Rig();
        TerrainChunkSelector s = rig.selector;
        double3 view = Heading(0.3);
        // The request order itself: nothing out of the cone before something in it.
        for (int k = 0; k < 60; k++)
        {
            rig.Frame(Above(2), view);
            s.SortRequests();
            bool outside = false;
            foreach (Node n in s.Requests)
            {
                // Chunks still behind the horizon are built last, wherever the camera looks.
                if (s.Hidden(n))
                    continue;
                if (!s.InView(n))
                    outside = true;
                else
                    Assert.IsFalse(outside, $"frame {k}: {n} is in view but queued behind a chunk that is not");
            }
        }
        Settle(rig, 2, view);

        // And its effect: the finest chunks ahead were built before those behind.
        double ahead = 0, behind = 0;
        int aheadCount = 0, behindCount = 0;
        foreach (Node n in s.Drawn)
        {
            if (n.level != 8)
                continue;
            long key = ((long)(n.face * 16 + n.level) << 40) | ((long)n.i << 20) | (long)n.j;
            int frame = rig.builtAtFrame[key];
            double along = math.dot(math.normalize(n.centre - Above(2)), view);
            if (along > 0.5)
            {
                ahead += frame;
                aheadCount++;
            }
            else if (along < -0.5)
            {
                behind += frame;
                behindCount++;
            }
        }
        Assert.Greater(aheadCount, 4);
        Assert.Greater(behindCount, 4);
        Debug.Log($"Level 8 built at frame {ahead / aheadCount:F0} ahead ({aheadCount}), {behind / behindCount:F0} behind ({behindCount}).");
        Assert.Less(ahead / aheadCount, behind / behindCount, "chunks ahead should be built before chunks behind");
        // Behind the camera the same chunks are drawn all the same: the cone does not select.
        Assert.AreEqual(8, DeepestDrawn(rig));
    }
}
