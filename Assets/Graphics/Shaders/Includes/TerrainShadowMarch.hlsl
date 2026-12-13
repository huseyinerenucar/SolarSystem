#ifndef TERRAIN_SHADOW_MARCH_INCLUDED
#define TERRAIN_SHADOW_MARCH_INCLUDED

// March toward the Sun through the Moon's height cube (TerrainHeightCube), shared by the lunar
// shaders (LunarLighting.hlsl) and the cube's test kernel (MoonHeightCube.compute).
// The including file defines:
//   TS_HEIGHT(q)        bilinear height value (0..1) at direction q, mip 0;
//   TS_BOUND(q, level)  point-sampled value at mip level (1..): an upper bound of the bilinear
//                       heights everywhere within one level cell of q's cell (3x3 cells), see
//                       TerrainHeightCube.

#define TERRAIN_SHADOW_ITERATIONS 128
#define TERRAIN_SHADOW_TAIL_STEPS 16
// Half the Sun's angular diameter (0.53 degrees): the ray clears the ground by more than this
// angle, the whole disc is up.
#define TERRAIN_SHADOW_HALF_DISC 0.00465

// The smallest angle (radians) by which the ray from p (Moon axes, metres from the centre)
// along unit d passes over the ground, plus the shader's height bias; 1e9 when it clears it all.
// iterations is negative when the march finished (cleared the ground or hid the whole disc).
// base + scale * value is the ground radius; texel is a mip 0 texel at a face centre (metres);
// cellStep is a mip 0 texel at a face centre, at the lowest ground radius (metres); maxLevel is
// the coarsest bound mip used.
//
// Hierarchical: the ray skips a whole cell of level L while its lowest point along that stretch
// stays above the cell's bound by more than the angle that could still change the result (the
// lowest clearance so far, at most half the Sun's disc, so a skipped stretch cannot darken the
// penumbra either) and climbs a level; otherwise it descends. At level 0 it samples the bilinear
// heights every texel and climbs again once it has room over the ground. Unlike a fixed geometric
// march it never steps over a ridge, near or far.
float TerrainShadowLowest(float3 p, float3 d, float base, float scale, float texel, float cellStep,
                          int maxLevel, float start, out int iterations)
{
    float top = base + scale;
    float bias = texel * (1.0 / 6.0);
    float pd = dot(p, d);
    float pp = dot(p, p);
    // The first sample is one texel out, or further where something else (the shadow maps)
    // already covers the ground nearer the point.
    float t = max(texel, start);
    float lowest = 1e9;
    int level = 0;
    iterations = 0;
    [loop]
    for (int i = 0; i < TERRAIN_SHADOW_ITERATIONS; i++)
    {
        iterations = i + 1;
        float3 q = p + d * t;
        float r = length(q);
        // Only clearance angles below this can still change the result: the lowest so far, or
        // half the disc (everything above that is full sunlight).
        float limit = min(lowest, TERRAIN_SHADOW_HALF_DISC);
        // Above the highest ground by more than the limit and still climbing: nothing further
        // can change the result.
        if (r - top > limit * t && dot(q, d) > 0)
        {
            iterations = -iterations;
            break;
        }
        if (level > 0)
        {
            // Longest stretch that stays inside the bound's 3 x 3 cells, less one texel for the
            // bilinear footprint: (2^L - 1) texels at the local texel size, which shrinks toward
            // face corners to sqrt(1 + v^2) / (1 + u^2 + v^2) of a face-centre texel across u.
            float3 aq = abs(q);
            float major = max(aq.x, max(aq.y, aq.z));
            float2 uv = (aq.x == major ? aq.yz : (aq.y == major ? aq.xz : aq.xy)) / major;
            float n2 = 1 + dot(uv, uv);
            float local = sqrt(1 + min(uv.x * uv.x, uv.y * uv.y)) / n2;
            float te = t + cellStep * local * 0.9 * (exp2((float)level) - 1);
            // Lowest point of the stretch [t, te]: the closest approach to the centre, clamped.
            float tc = clamp(-pd, t, te);
            float rmin = sqrt(max(pp + tc * (2 * pd + tc), 0));
            float bound = base + scale * TS_BOUND(q, level);
            if (rmin - bound + bias > limit * (limit > 0 ? te : t))
            {
                t = te;
                level = min(level + 1, maxLevel);
            }
            else
                level--;
        }
        else
        {
            float ground = base + scale * TS_HEIGHT(q);
            lowest = min(lowest, (r - ground + bias) / t);
            // The whole disc is hidden: nothing further can change the result.
            if (lowest <= -TERRAIN_SHADOW_HALF_DISC)
            {
                iterations = -iterations;
                break;
            }
            t += texel;
            // Try a cell again only once the ray has some room over the ground, else the
            // attempt would fail and cost a step.
            if (r - ground > min(lowest, TERRAIN_SHADOW_HALF_DISC) * t + texel)
                level = 1;
        }
    }
    // Out of iterations (a ray hugging the ground for kilometres, such as up a crater wall):
    // finish with a few growing steps, which catch most of the far ground that could still hide
    // the Sun.
    if (iterations > 0)
    {
        [loop]
        for (int j = 0; j < TERRAIN_SHADOW_TAIL_STEPS; j++)
        {
            t *= 1.25;
            float3 q = p + d * t;
            float r = length(q);
            if (r > top)
                break;
            float ground = base + scale * TS_HEIGHT(q);
            lowest = min(lowest, (r - ground + bias) / t);
        }
    }
    return lowest;
}

// Sunlight left (0..1) from the lowest clearance angle, softened over the Sun's disc.
float TerrainShadowFromLowest(float lowest)
{
    return saturate(lowest / (2 * TERRAIN_SHADOW_HALF_DISC) + 0.5);
}

#endif
