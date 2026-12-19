// Lighting shared by the lunar surface shaders (Moon.shader, LunarRock.shader); Vehicle.shader
// takes its sunlight from SunlitShare.
// Mirrored in LunarPhotometry.cs: change both together.
//
// Include after URP's Lighting.hlsl.
#ifndef SOLARSYSTEM_LUNAR_LIGHTING_INCLUDED
#define SOLARSYSTEM_LUNAR_LIGHTING_INCLUDED

// Earthshine, set by LunarSurfaceLighting: direction to the Earth, its light in the
// same units as the main light, and how much of it the ambient probe already holds
// (as the two-band fit 1/4 + n.d/2), which is replaced here by the lunar-Lambert
// response.
float3 _EarthshineDirection;
float3 _EarthshineColor;
float _EarthshineInSH;

// The earthshine LunarSurfaceLighting put into the ambient probe, seen along n (its two-band
// fit of a cosine lobe). Shaders that light with earthshine directly take it off SampleSH.
float3 EarthshineInProbe(float3 n)
{
    return _EarthshineColor * (_EarthshineInSH * (0.25 + 0.5 * dot(n, _EarthshineDirection)));
}

// Lunar-Lambert reflectance (McEwen 1991) relative to a Lambert surface of the same
// albedo lit at normal incidence: multiply by albedo and light colour. B0 and h are
// the opposition surge amplitude and width, decay the phase decay per radian.
float LunarLambert(float mu0, float mu, float phase, float B0, float h, float decay)
{
    float g = degrees(phase);
    float L = saturate(1 + g * (-0.019 + g * (2.42e-4 - g * 1.46e-6)));
    float lommelSeeliger = 2 * mu0 / max(mu0 + mu, 1e-4);
    float surge = 1 + B0 / (1 + tan(phase * 0.5) / h);
    float phaseFunction = surge / (1 + B0) * exp(-decay * phase);
    return phaseFunction * (L * lommelSeeliger + (1 - L) * mu0);
}

// The body's own shadow, set by TerrainQuadtree: centre (world) and the radius of its lowest
// ground; w = 0 turns it off. Shadow maps reach only tens of metres, so without this, slopes
// facing a Sun below the horizon stayed lit far into the night side.
float4 _BodyShadowSphere;

// Sunlight left at a point once a sphere has blocked the ray toward the Sun, softened over
// the Sun's disc (0.53 degrees). The sphere is the point's own radius less 0.05 %, at least the
// lowest ground: a Sun more than about 1.8 degrees below the point's horizon is hidden by the
// curve of the body. The lowest-ground sphere alone hid it only some 20 degrees below.
float BodyShadow(float3 positionWS, float3 l)
{
    if (_BodyShadowSphere.w <= 0)
        return 1;
    float3 p = positionWS - _BodyShadowSphere.xyz;
    float t = -dot(p, l);
    if (t <= 0)
        return 1;
    float pp = dot(p, p);
    float r0 = max(_BodyShadowSphere.w, sqrt(pp) * 0.9995);
    float miss = sqrt(max(pp - t * t, 0)) - r0;
    return saturate(miss / (t * 0.0093) + 0.5);
}

// The Moon's heights in a cube map in Moon axes, set by TerrainQuadtree (TerrainHeightCube):
// ground radius = x + y * sample; z is a texel at a face centre in metres, w = 0 turns it off.
// Mips 1 and up are bounds for the hierarchical march; _TerrainHeightParams2 holds the cell
// step (metres) and the coarsest bound mip. _WorldToBody turns world directions into Moon axes.
TEXTURECUBE(_TerrainHeightCube);
SAMPLER(sampler_TerrainHeightCube);
SamplerState sampler_terrain_bound_point_clamp;
float4 _TerrainHeightParams;
float4 _TerrainHeightParams2;
float4x4 _WorldToBody;
// How far toward the Sun the shadow maps hold every caster (SunShadowFeature's caster margin),
// or 0 where the camera has none.
float _SunShadowReach;

#define TS_HEIGHT(q) SAMPLE_TEXTURECUBE_LOD(_TerrainHeightCube, sampler_TerrainHeightCube, q, 0).r
#define TS_BOUND(q, level) SAMPLE_TEXTURECUBE_LOD(_TerrainHeightCube, sampler_terrain_bound_point_clamp, q, level).r
#include "Assets/Graphics/Shaders/Includes/TerrainShadowMarch.hlsl"

// Sunlight left at a point after the terrain between it and the Sun, at any distance
// (TerrainShadowMarch.hlsl). The march starts one texel out and allows a sixth of a texel of
// height, so the coarse map does not shadow the ground it was sampled from. Inside the shadow
// distance it starts at the shadow maps' reach instead: the maps draw the ground and rocks there
// exactly, and the 35 m map would only add its stair-stepped edges.
float TerrainShadow(float3 positionWS, float3 l)
{
    if (_TerrainHeightParams.w <= 0)
        return 1;
    float3 p = mul((float3x3)_WorldToBody, positionWS - _BodyShadowSphere.xyz);
    float3 d = mul((float3x3)_WorldToBody, l);
    float start = _SunShadowReach * (1 - GetMainLightShadowFade(positionWS));
    int iterations;
    float lowest = TerrainShadowLowest(p, d, _TerrainHeightParams.x, _TerrainHeightParams.y, _TerrainHeightParams.z,
                                       _TerrainHeightParams2.x, (int)_TerrainHeightParams2.y, start, iterations);
    return TerrainShadowFromLowest(lowest);
}

// Share of the Sun's light that reaches a point: the shadow map (terrain mesh and rocks, out to
// the shadow distance) and the height-cube march see the same hills, so take the darker of the
// two rather than their product, so a hill in both does not darken its penumbra twice. Beyond
// the shadow distance the map fades to 1 and the march alone remains.
float SunlitShare(float3 positionWS, Light mainLight, float mu0)
{
    float sunlit = mainLight.shadowAttenuation;
    float body = BodyShadow(positionWS, mainLight.direction);
    if (sunlit > 0 && body > 0 && mu0 > 0)
        sunlit = min(sunlit, TerrainShadow(positionWS, mainLight.direction));
    return sunlit * body;
}

// Light reaching the eye per unit albedo from a lunar surface point: the Sun with its
// shadow, earthshine, and the ground-bounce ambient. occlusion scales the ambient only.
float3 LunarLight(float3 positionWS, float3 n, float occlusion, float B0, float h, float decay)
{
    float3 v = normalize(_WorldSpaceCameraPos.xyz - positionWS);

    float4 shadowCoord = TransformWorldToShadowCoord(positionWS);
    Light mainLight = GetMainLight(shadowCoord);
    float3 l = mainLight.direction;

    float mu0 = saturate(dot(n, l));
    float mu = saturate(dot(n, v));
    float phase = acos(clamp(dot(l, v), -1, 1));
    float sunlit = SunlitShare(positionWS, mainLight, mu0);
    float3 direct = mainLight.color * (LunarLambert(mu0, mu, phase, B0, h, decay) * sunlit);
#ifdef _LIGHT_LAYERS
    // LunarSurfaceLighting takes the rocks off the Sun's layers when it is below the
    // horizon (compile the pass with multi_compile_fragment _ _LIGHT_LAYERS).
    if (!IsMatchingLightLayer(mainLight.layerMask, GetMeshRenderingLayer()))
        direct = 0;
#endif

    float3 e = _EarthshineDirection;
    float earthMu0 = saturate(dot(n, e));
    float earthPhase = acos(clamp(dot(e, v), -1, 1));
    float3 earthshine = _EarthshineColor * (LunarLambert(earthMu0, mu, earthPhase, B0, h, decay) * BodyShadow(positionWS, e));

    // Ground bounce light, set by LunarSurfaceLighting, without its earthshine part.
    float3 ambient = SampleSH(n) - EarthshineInProbe(n);
    ambient = max(ambient, 0) + earthshine;

    return direct + ambient * occlusion;
}

#endif
