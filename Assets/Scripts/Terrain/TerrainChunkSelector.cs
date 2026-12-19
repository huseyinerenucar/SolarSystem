using System;
using System.Collections.Generic;
using Unity.Mathematics;
using Node = TerrainQuadtree.Node;

/// <summary>
/// Which chunks of a <see cref="TerrainQuadtree"/> are drawn, which are built next and which stay
/// loaded: the tree's logic without jobs, meshes or the scene, so a test can fly a camera through
/// it. The owner builds what <see cref="Requests"/> asks for, adds finished chunks to
/// <see cref="Loaded"/> and draws <see cref="Drawn"/>.
///
/// Selection. A chunk splits when the camera is within <see cref="splitDistance"/> chunk sizes of
/// it and joins again beyond that times <see cref="mergeHysteresis"/>; chunks behind the horizon
/// are neither drawn nor split. The view direction plays no part, so turning the camera rebuilds
/// nothing and chunks behind it still cast their shadows. A node hands over to its children only
/// when all four can be drawn (built, or covered by their own children) or are behind the
/// horizon, and every node the walk reaches is covered that way or behind the horizon, so the
/// drawn set has no holes whatever is dropped below: the roots are never dropped.
///
/// Behind the horizon (<see cref="standInBehindHorizon"/>). A child behind the horizon is not
/// drawn, so it is not built either while its parent is: it is requested when it comes within
/// 0.1 chunk sizes of the horizon and let go again 0.25 sizes behind it. The parent stays
/// loaded for it: should the child come into sight unbuilt (a camera that jumps), the parent is
/// drawn in place of its four children until the child is there. Before, a quarter of the chunks
/// in use on the ground were far-side chunks that were never drawn.
///
/// Retention. After selection a loaded chunk is one of three things:
/// - In use: drawn, a sibling waiting for the other three, a built chunk just behind the
///   horizon (or behind it with a dropped parent, whose children must stay drawable), or a
///   parent standing in for a child behind the horizon. Always kept.
/// - An ancestor: built, but its children are drawn in its place. It is only needed again when
///   the camera backs away and the children join. The <see cref="maxAncestors"/> nearest to
///   joining (largest distance over join distance) are kept, so a join near the edge of a level's
///   ring finds its chunk ready; the others, deep inside their rings, are dropped at once. A
///   dropped ancestor is not rebuilt while it is split; when its children should join it is
///   requested and they are drawn until it is built.
/// - Idle: not reached this frame (left behind by the camera). Kept <see cref="keepSeconds"/>,
///   least recently used dropped first.
/// Over <see cref="maxChunks"/>, idle chunks go first and then the remaining ancestors; chunks in
/// use are never dropped. A still camera therefore holds the chunks in use plus at most
/// <see cref="maxAncestors"/>.
///
/// Build order. Requests in the view cone come first, then by level (coarse first) and distance:
/// the cone only orders the builds.
/// </summary>
public sealed class TerrainChunkSelector
{
    public int maxLevel = 8;
    public double splitDistance = 2.5;
    public double mergeHysteresis = 1.2;
    /// <summary>Seconds an idle chunk stays loaded.</summary>
    public double keepSeconds = 5;
    /// <summary>Chunks loaded at most, as far as the chunks in use allow.</summary>
    public int maxChunks = 900;
    /// <summary>Built chunks kept although their children are drawn in their place.</summary>
    public int maxAncestors = 48;
    /// <summary>Leave children behind the horizon unbuilt while their built parent can stand in.</summary>
    public bool standInBehindHorizon = true;

    public readonly Node[] Roots = new Node[6];
    /// <summary>Built chunks. The owner adds a chunk when its build is finished.</summary>
    public readonly List<Node> Loaded = new();
    /// <summary>Chunks to draw this frame.</summary>
    public readonly List<Node> Drawn = new();
    /// <summary>Chunks to build, in no order until <see cref="SortRequests"/>.</summary>
    public readonly List<Node> Requests = new();

    /// <summary>The body's radius, m.</summary>
    public double Radius;
    /// <summary>A radius no ground lies below: the horizon is taken over it.</summary>
    public double MinSurfaceRadius;

    /// <summary>Ancestors kept loaded after the last <see cref="Evict"/>.</summary>
    public int KeptAncestors { get; private set; }
    /// <summary>Built chunks behind the horizon that are kept, last <see cref="Select"/>.</summary>
    public int HiddenChunks { get; private set; }
    /// <summary>Built chunks kept to stand in for a child behind the horizon, last <see cref="Select"/>.</summary>
    public int StandInChunks { get; private set; }
    /// <summary>Chunks dropped since the start.</summary>
    public int ChunksDropped { get; private set; }

    // Request order: view cone, then level, then distance (below 1e9 m), in one key.
    const double TierStep = 1e12, LevelStep = 1e9;
    // A child behind the horizon is built when it is within this many chunk sizes of coming over
    // it, and let go again further behind (on its unbuilt bounding sphere, which comes over the
    // horizon long before the ground in it does).
    const double PrefetchMargin = 0.1, ReleaseMargin = 0.25;

    readonly List<Node> ancestors = new();
    readonly List<Node> scratch = new();
    readonly Action<Node> unload;
    double3 camera;
    double3 view;
    double viewHalfAngle;
    double cameraRadius, horizon;
    double now;
    bool standsIn;

    /// <param name="unload">Releases a dropped chunk's mesh; may be null.</param>
    public TerrainChunkSelector(Action<Node> unload = null) => this.unload = unload;

    /// <summary>
    /// The camera in body axes. <paramref name="viewDirection"/> (unit, body axes) and
    /// <paramref name="halfAngle"/> (radians) give the cone whose chunks are built first; a zero
    /// direction means no cone.
    /// </summary>
    public void SetCamera(double3 position, double3 viewDirection, double halfAngle)
    {
        camera = position;
        view = viewDirection;
        viewHalfAngle = halfAngle;
        cameraRadius = math.length(position);
        double r0 = MinSurfaceRadius;
        horizon = cameraRadius > r0 ? Math.Sqrt(cameraRadius * cameraRadius - r0 * r0) : -1;
    }

    public void Clear()
    {
        Loaded.Clear();
        Drawn.Clear();
        Requests.Clear();
        ancestors.Clear();
        scratch.Clear();
        Array.Clear(Roots, 0, Roots.Length);
        KeptAncestors = 0;
        HiddenChunks = 0;
        StandInChunks = 0;
    }

    // ---- selection --------------------------------------------------------------------

    /// <summary>Fill <see cref="Drawn"/> and <see cref="Requests"/> for the camera.</summary>
    public void Select(double time)
    {
        now = time;
        Requests.Clear();
        Drawn.Clear();
        ancestors.Clear();
        HiddenChunks = 0;
        StandInChunks = 0;
        foreach (Node root in Roots)
            if (root != null)
                Select(root);
    }

    /// <summary>Is a chunk wholly behind the horizon, seen from the camera over the lowest ground?</summary>
    public bool Hidden(Node n) => BehindHorizon(n.centre, n.boundRadius, 0);

    /// <summary>
    /// Is a chunk behind the horizon by more than so many chunk sizes? Taken on the sphere an
    /// unbuilt chunk has, so the answer does not change when the chunk is built or dropped.
    /// </summary>
    bool HiddenBy(Node n, double sizes) => BehindHorizon(n.pivot, UnbuiltRadius(n.size, Radius), sizes * n.size);

    bool BehindHorizon(double3 centre, double boundRadius, double margin)
    {
        if (horizon < 0)
            return false;
        double r0 = MinSurfaceRadius;
        double top = math.length(centre) + boundRadius;
        double beyond = Math.Sqrt(Math.Max(0, top * top - r0 * r0));
        return math.distance(camera, centre) - boundRadius - margin > horizon + beyond;
    }

    /// <summary>A sphere around an unbuilt chunk and its relief.</summary>
    static double UnbuiltRadius(double size, double radius) => size * 0.75 + 0.02 * radius;

    public double Distance(Node n) => Math.Max(0, math.distance(camera, n.centre) - n.boundRadius);

    /// <summary>Does a chunk's bounding sphere reach into the view cone?</summary>
    public bool InView(Node n)
    {
        if (math.lengthsq(view) == 0)
            return true;
        double3 to = n.centre - camera;
        double distance = math.length(to);
        if (distance <= n.boundRadius)
            return true;
        double angle = Math.Acos(math.clamp(math.dot(to, view) / distance, -1.0, 1.0));
        return angle <= viewHalfAngle + Math.Asin(n.boundRadius / distance);
    }

    void Select(Node n)
    {
        if (Hidden(n))
        {
            bool parentStandsIn = standInBehindHorizon && n.parent != null && n.parent.state == Node.State.Ready;
            if (n.state == Node.State.Ready)
            {
                n.split = false;
                // Well behind the horizon it is let go (idle) if its parent can stand in.
                if (parentStandsIn && HiddenBy(n, ReleaseMargin))
                    return;
                n.lastUsed = now;
                HiddenChunks++;
                return;
            }
            if (parentStandsIn)
            {
                n.split = false;
                return;
            }
            // Its parent was dropped as an ancestor before this chunk went behind the horizon:
            // the parent's children must stay drawable. Keep what covers this one, and ask for
            // the one chunk that replaces them.
            if (n.state == Node.State.Empty)
                Request(n, 2);
            if (n.children != null && ChildrenReady(n, false))
                Descend(n);
            else
                n.split = false;
            return;
        }
        double factor = n.split ? splitDistance * mergeHysteresis : splitDistance;
        if (n.level < maxLevel && Distance(n) < factor * n.size)
        {
            n.children ??= CreateChildren(n);
            if (ChildrenReady(n, true))
            {
                Descend(n);
                return;
            }
        }
        if (n.state == Node.State.Ready)
        {
            n.split = false;
            n.lastUsed = now;
            Drawn.Add(n);
            return;
        }
        // An ancestor dropped while its children were drawn: rebuild it, and draw them meanwhile.
        if (n.state == Node.State.Empty)
            Request(n, InView(n) ? 0 : 1);
        if (n.children != null && ChildrenReady(n, false))
            Descend(n);
        else
            n.split = false;
    }

    /// <summary>
    /// Can the children take over from a node: each built, or dropped with children that can be
    /// drawn instead, or behind the horizon (nothing is drawn there) while the node is built
    /// and can stand in when the child comes into sight? If not, the built ones wait for the
    /// others (in use). Missing children are requested if asked: those behind the horizon only
    /// when they are about to come over it, and last.
    /// </summary>
    bool ChildrenReady(Node n, bool request)
    {
        bool ready = true;
        standsIn = false;
        bool built = standInBehindHorizon && n.state == Node.State.Ready;
        foreach (Node c in n.children)
        {
            if (Covered(c))
            {
                if (built && Hidden(c))
                    standsIn = true;
                continue;
            }
            if (built && Hidden(c))
            {
                standsIn = true;
                if (request && c.state == Node.State.Empty && !HiddenBy(c, PrefetchMargin))
                    Request(c, 2);
                continue;
            }
            ready = false;
            if (request && c.state == Node.State.Empty)
                Request(c, InView(c) ? 0 : 1);
        }
        if (ready)
            return true;
        foreach (Node c in n.children)
            c.lastUsed = now;
        return false;
    }

    static bool Covered(Node n)
    {
        if (n.state == Node.State.Ready)
            return true;
        if (n.children == null)
            return false;
        foreach (Node c in n.children)
            if (!Covered(c))
                return false;
        return true;
    }

    /// <summary>Select a node's children in its place. Call right after <see cref="ChildrenReady"/> said yes.</summary>
    void Descend(Node n)
    {
        n.split = true;
        if (n.state == Node.State.Ready)
        {
            // Standing in for a child behind the horizon is being in use.
            if (standsIn)
            {
                n.lastUsed = now;
                if (n.level > 0)
                    StandInChunks++;
            }
            else if (n.level > 0)
                ancestors.Add(n);
        }
        foreach (Node c in n.children)
            Select(c);
    }

    void Request(Node n, int tier)
    {
        n.sortKey = tier * TierStep + n.level * LevelStep + Distance(n);
        Requests.Add(n);
    }

    /// <summary>Put <see cref="Requests"/> in build order.</summary>
    public void SortRequests() => SortByKey(Requests);

    Node[] CreateChildren(Node n)
    {
        var children = new Node[4];
        for (int c = 0; c < 4; c++)
        {
            var child = new Node(n.face, n.level + 1, 2 * n.i + (c & 1), 2 * n.j + (c >> 1), n);
            InitialiseNode(child, Radius);
            children[c] = child;
        }
        return children;
    }

    /// <summary>A node's size and pivot, and until it is built a sphere around it and its relief.</summary>
    public static void InitialiseNode(Node n, double radius)
    {
        var grid = new TerrainTileGrid(1 << n.level, TerrainQuadtree.QuadsPerChunk);
        n.size = grid.TileSize(radius);
        n.pivot = grid.Pivot(new TileKey(n.face, n.i, n.j), radius);
        n.centre = n.pivot;
        n.boundRadius = UnbuiltRadius(n.size, radius);
    }

    // ---- retention --------------------------------------------------------------------

    /// <summary>Drop what the rule in the class comment does not keep. Call after <see cref="Select"/>.</summary>
    public void Evict(double time)
    {
        now = time;

        // Ancestors past the quota: those furthest from joining go.
        int dropped = 0;
        bool ranked = false;
        int excess = ancestors.Count - Math.Max(0, maxAncestors);
        if (excess > 0)
        {
            RankAncestors();
            ranked = true;
            for (; dropped < excess; dropped++)
                Unload(ancestors[dropped]);
        }
        for (int k = dropped; k < ancestors.Count; k++)
            ancestors[k].lastUsed = now;

        // Idle chunks without anything loaded below them, least recently used first.
        scratch.Clear();
        double oldest = now;
        foreach (Node n in Loaded)
            if (n.level > 0 && n.lastUsed < now && !AnyLive(n.children))
            {
                n.sortKey = n.lastUsed;
                oldest = Math.Min(oldest, n.lastUsed);
                scratch.Add(n);
            }
        if (scratch.Count > 0 && (Loaded.Count > maxChunks || now - oldest >= keepSeconds))
        {
            SortByKey(scratch);
            foreach (Node n in scratch)
            {
                if (now - n.lastUsed < keepSeconds && Loaded.Count <= maxChunks)
                    break;
                Unload(n);
                n.children = null;
                if (n.parent != null && n.parent.children != null && !AnyLive(n.parent.children))
                    n.parent.children = null;
            }
        }

        // Still over: the remaining ancestors, furthest from joining first.
        if (Loaded.Count > maxChunks && dropped < ancestors.Count)
        {
            if (!ranked)
                RankAncestors();
            for (; dropped < ancestors.Count && Loaded.Count > maxChunks; dropped++)
                Unload(ancestors[dropped]);
        }
        KeptAncestors = ancestors.Count - dropped;
    }

    /// <summary>
    /// Sort the ancestors by how far the camera is toward the distance at which their children
    /// join (1 there). The distance is signed: of the chunks around the camera the coarse ones,
    /// which join last, come first.
    /// </summary>
    void RankAncestors()
    {
        double join = splitDistance * mergeHysteresis;
        foreach (Node n in ancestors)
            n.sortKey = (math.distance(camera, n.centre) - n.boundRadius) / (join * n.size);
        SortByKey(ancestors);
    }

    /// <summary>Is any node below built or building?</summary>
    static bool AnyLive(Node[] children)
    {
        if (children == null)
            return false;
        foreach (Node c in children)
            if (c.state != Node.State.Empty || AnyLive(c.children))
                return true;
        return false;
    }

    void Unload(Node n)
    {
        unload?.Invoke(n);
        n.state = Node.State.Empty;
        Loaded.Remove(n);
        ChunksDropped++;
    }

    /// <summary>Heap sort by <c>sortKey</c>, ascending: List.Sort with a delegate allocates.</summary>
    static void SortByKey(List<Node> list)
    {
        int count = list.Count;
        for (int k = count / 2 - 1; k >= 0; k--)
            Sift(list, k, count);
        for (int end = count - 1; end > 0; end--)
        {
            (list[0], list[end]) = (list[end], list[0]);
            Sift(list, 0, end);
        }
    }

    static void Sift(List<Node> list, int root, int count)
    {
        Node moved = list[root];
        while (true)
        {
            int child = 2 * root + 1;
            if (child >= count)
                break;
            if (child + 1 < count && list[child + 1].sortKey > list[child].sortKey)
                child++;
            if (list[child].sortKey <= moved.sortKey)
                break;
            list[root] = list[child];
            root = child;
        }
        list[root] = moved;
    }
}
