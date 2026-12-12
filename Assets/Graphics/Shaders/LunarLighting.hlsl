// Lighting shared by the lunar surface shaders (Moon.shader, LunarRock.shader).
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
    float3 direct = mainLight.color * (LunarLambert(mu0, mu, phase, B0, h, decay) * mainLight.shadowAttenuation);
#ifdef _LIGHT_LAYERS
    // LunarSurfaceLighting takes the rocks off the Sun's layers when it is below the
    // horizon (compile the pass with multi_compile_fragment _ _LIGHT_LAYERS).
    if (!IsMatchingLightLayer(mainLight.layerMask, GetMeshRenderingLayer()))
        direct = 0;
#endif

    float3 e = _EarthshineDirection;
    float earthMu0 = saturate(dot(n, e));
    float earthPhase = acos(clamp(dot(e, v), -1, 1));
    float3 earthshine = _EarthshineColor * LunarLambert(earthMu0, mu, earthPhase, B0, h, decay);

    // Ground bounce light, set by LunarSurfaceLighting, without its earthshine part.
    float3 ambient = SampleSH(n) - _EarthshineColor * (_EarthshineInSH * (0.25 + 0.5 * dot(n, e)));
    ambient = max(ambient, 0) + earthshine;

    return direct + ambient * occlusion;
}

#endif
