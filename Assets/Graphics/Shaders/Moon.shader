// Lunar regolith shader for URP.
//
// Reflectance follows the lunar-Lambert function of McEwen (1991): a mix of the
// Lommel-Seeliger law, which gives the Moon its flat, limb-bright full disk, and a
// Lambert term, weighted by a phase-angle polynomial L(g). The coefficients
// (-0.019, 2.42e-4, -1.46e-6, g in degrees) are the lunar values used by the USGS
// ISIS LunarLambertMcEwen model.
//
// Brightness falls with phase angle: a shadow-hiding opposition surge (Hapke form,
// B0 = 1, h = 0.07) times exp(-0.5 g). This roughly follows the integrated lunar
// phase curve, and makes the ground around the observer's own shadow glow.
//
// Albedo is a normal albedo (g = 0): highlands 0.14, maria 0.075, so with 16% maria
// the mean is close to the Moon's geometric albedo of 0.12. The tint comes from the
// Moon's B-V colour index of 0.92 against the Sun's 0.656: lunar reflectance rises
// with wavelength, so the surface is a slightly warm grey under white sunlight.
//
// There is no specular highlight: regolith is a porous powder with no glossy lobe.
//
// Fresh craters: space weathering darkens and reddens exposed regolith over time, so
// the ejecta of young craters is brighter and less red than the mature surface, and
// the youngest have ray systems. Optical maturity of ejecta approaches the background
// in about a billion years (Grier et al. 2001), so only Copernican craters have rays.
// MoonShading lists the young craters with an immaturity exp(-age / 250 Myr); their
// ejecta albedo rises by up to 1 + _FreshAlbedoGain (fresh ejecta about twice the
// mature albedo). The continuous blanket falls as r^-3 beyond the rim; rays reach
// 4 to 30 crater radii depending on immaturity (Tycho's reach about 35 radii).
//
// Steep slopes are brighter: downslope movement keeps exposing immature regolith.
//
// Small craters saturate the whole surface below the mesh resolution. A tiled
// crater normal map, projected triplanar at two scales in metres, adds them.
Shader "SolarSystem/Lunar Regolith"
{
    Properties
    {
        _HighlandAlbedo("Highland normal albedo", Range(0, 1)) = 0.14
        _MareAlbedo("Mare normal albedo", Range(0, 1)) = 0.075
        _SpectralTint("Spectral tint (linear, luminance 1)", Vector) = (1.106, 0.987, 0.815, 0)
        _DetailAlbedoSpread("Detail albedo spread per sigma", Range(0, 0.5)) = 0.12
        _MareEdgeWidth("Mare edge width", Range(0.001, 0.5)) = 0.08
        _MareThreshold("Mare threshold (set from MoonShading)", Float) = 0.5
        _DetailNoiseStats("Detail noise mean, std (set from MoonShading)", Vector) = (0, 1, 0, 0)
        _OppositionAmplitude("Opposition surge amplitude B0", Range(0, 2)) = 1
        _OppositionWidth("Opposition surge width h", Range(0.01, 0.5)) = 0.07
        _PhaseDecay("Phase decay per radian", Range(0, 2)) = 0.5
        _FreshAlbedoGain("Fresh ejecta albedo gain", Range(0, 3)) = 1.2
        _FreshTintLoss("Fresh ejecta loss of red slope", Range(0, 1)) = 0.4
        _SlopeBrightening("Albedo gain on steep slopes", Range(0, 1)) = 0.25
        _FreshCraterCount("Fresh crater count (set from MoonShading)", Integer) = 0
        [Normal][NoScaleOffset] _DetailNormalMap("Small crater normal map", 2D) = "bump" {}
        _DetailNormalTiles("Normal map tile size in metres (large, small)", Vector) = (420, 37, 0, 0)
        _DetailNormalStrength("Normal map strength (large, small)", Vector) = (0.4, 0.3, 0, 0)
        bodyScale("Body radius in metres (set from MoonShading)", Float) = 1
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float _HighlandAlbedo;
            float _MareAlbedo;
            float4 _SpectralTint;
            float _DetailAlbedoSpread;
            float _MareEdgeWidth;
            float _MareThreshold;
            float4 _DetailNoiseStats;
            float _OppositionAmplitude;
            float _OppositionWidth;
            float _PhaseDecay;
            float _FreshAlbedoGain;
            float _FreshTintLoss;
            float _SlopeBrightening;
            int _FreshCraterCount;
            float4 _DetailNormalTiles;
            float4 _DetailNormalStrength;
            float bodyScale;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 shadingData : TEXCOORD0; // ejecta uv, detail noise, biome distance
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 positionOS : TEXCOORD1;
                float3 normalOS : TEXCOORD2;
                float2 albedoData : TEXCOORD3;
            };

            StructuredBuffer<float4> _FreshCraters;
            TEXTURE2D(_DetailNormalMap);
            SAMPLER(sampler_DetailNormalMap);

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionOS = input.positionOS.xyz;
                output.normalOS = input.normalOS;
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.albedoData = input.shadingData.zw;
                return output;
            }

            float Hash13(float3 p)
            {
                p = frac(p * 0.1031);
                p += dot(p, p.zyx + 31.32);
                return frac((p.x + p.y) * p.z);
            }

            float ValueNoise(float3 p)
            {
                float3 i = floor(p);
                float3 f = frac(p);
                f = f * f * (3 - 2 * f);
                float a = lerp(Hash13(i), Hash13(i + float3(1, 0, 0)), f.x);
                float b = lerp(Hash13(i + float3(0, 1, 0)), Hash13(i + float3(1, 1, 0)), f.x);
                float c = lerp(Hash13(i + float3(0, 0, 1)), Hash13(i + float3(1, 0, 1)), f.x);
                float d = lerp(Hash13(i + float3(0, 1, 1)), Hash13(i + float3(1, 1, 1)), f.x);
                return lerp(lerp(a, b, f.y), lerp(c, d, f.y), f.z);
            }

            // Immaturity pattern of one crater. q is the position in crater radii from
            // the centre, footprint the pixel size in crater radii.
            float CraterImmaturity(float2 q, float footprint, float immaturity, float seed)
            {
                float r = length(q);
                float rayLength = 4 + 26 * sqrt(immaturity);

                // Bright walls and floor inside, continuous ejecta blanket outside.
                float blanket = r < 1 ? lerp(0.6, 1, smoothstep(0.4, 1, r)) : 1 / (r * r * r);

                // Rays: radial streaks from angular noise. Sampling the noise on a circle
                // keeps it periodic; the log-radius coordinate breaks streaks into
                // feathery segments along their length.
                float2 dir = q / max(r, 1e-5);
                float along = log(max(r, 1)) * 0.8;
                float noise = 0, weight = 0;
                float frequency = 7;
                float amplitude = 1;
                [unroll] for (int o = 0; o < 3; o++)
                {
                    // An octave fades to its mean once its streak spacing nears a pixel.
                    float resolved = saturate(r / frequency / (3 * footprint) - 0.5);
                    float n = ValueNoise(float3(dir * frequency, seed + 13.1 * o + along * (o + 1)));
                    noise += amplitude * lerp(0.5, n, resolved);
                    weight += amplitude;
                    frequency *= 2.6;
                    amplitude *= 0.6;
                }
                noise /= weight;
                float rays = saturate((noise - 0.56) * 5);
                rays *= rays;
                rays *= smoothstep(1, 1.5, r) * (1 - smoothstep(0.35 * rayLength, rayLength, r)) * min(1, 2.5 / sqrt(r));

                return immaturity * max(blanket, 0.8 * rays);
            }

            float FreshEjecta(float3 direction, float footprintAngle)
            {
                float fresh = 0;
                for (int k = 0; k < _FreshCraterCount; k++)
                {
                    float4 a = _FreshCraters[3 * k];     // centre, angular radius
                    float4 b = _FreshCraters[3 * k + 1]; // tangent, immaturity
                    float reach = a.w * (4 + 26 * sqrt(b.w));
                    float3 v = direction - a.xyz;
                    if (dot(v, v) > reach * reach)
                        continue;
                    float4 c = _FreshCraters[3 * k + 2]; // bitangent, seed
                    float2 q = float2(dot(v, b.xyz), dot(v, c.xyz)) / a.w;
                    fresh = max(fresh, CraterImmaturity(q, footprintAngle / a.w, b.w, c.w));
                }
                return fresh;
            }

            // Two-scale triplanar crater normals with whiteout blending (object space).
            float3 DetailNormal(float3 positionMetres, float3 n)
            {
                float3 blend = pow(abs(n), 4);
                blend /= dot(blend, 1);
                float3 axisSign = sign(n);

                float3 result = 0;
                [unroll] for (int s = 0; s < 2; s++)
                {
                    float3 p = positionMetres / _DetailNormalTiles[s];
                    float strength = _DetailNormalStrength[s];
                    float2 uvX = p.zy + 0.37 * s;
                    float2 uvY = p.xz + 0.61 * s;
                    float2 uvZ = p.xy + 0.13 * s;
                    uvX.x *= axisSign.x;
                    uvY.x *= axisSign.y;
                    uvZ.x *= -axisSign.z;
                    float3 tX = UnpackNormal(SAMPLE_TEXTURE2D(_DetailNormalMap, sampler_DetailNormalMap, uvX));
                    float3 tY = UnpackNormal(SAMPLE_TEXTURE2D(_DetailNormalMap, sampler_DetailNormalMap, uvY));
                    float3 tZ = UnpackNormal(SAMPLE_TEXTURE2D(_DetailNormalMap, sampler_DetailNormalMap, uvZ));
                    tX.x *= axisSign.x;
                    tY.x *= axisSign.y;
                    tZ.x *= -axisSign.z;
                    result += float3(tX.xy * strength, 0).zyx * blend.x
                            + float3(tY.xy * strength, 0).xzy * blend.y
                            + float3(tZ.xy * strength, 0).xyz * blend.z;
                }
                // Whiteout: add the tangent slopes to the surface normal.
                return normalize(n + result);
            }

            float3 RegolithAlbedo(float2 albedoData, float fresh, float slopeCos)
            {
                float detail = (albedoData.x - _DetailNoiseStats.x) / max(_DetailNoiseStats.y, 1e-6);
                float mare = 1 - smoothstep(_MareThreshold * (1 - _MareEdgeWidth), _MareThreshold * (1 + _MareEdgeWidth), albedoData.y);
                float albedo = lerp(_HighlandAlbedo, _MareAlbedo, mare);
                albedo *= exp(_DetailAlbedoSpread * clamp(detail, -2.5, 2.5));
                // Slopes of 15 to 35 degrees keep exposing immature material.
                albedo *= 1 + _SlopeBrightening * (1 - smoothstep(0.819, 0.966, slopeCos));
                albedo *= 1 + _FreshAlbedoGain * fresh;
                float3 tint = lerp(_SpectralTint.rgb, 1, _FreshTintLoss * saturate(fresh));
                return albedo * tint;
            }

            // Lunar-Lambert reflectance relative to a Lambert surface of the same albedo
            // lit at normal incidence: multiply by albedo and light colour.
            // Earthshine, set by LunarSurfaceLighting: direction to the Earth, its light
            // in the same units as the main light, and how much of it the ambient probe
            // already holds (as the two-band fit 1/4 + n.d/2), which is replaced here by
            // the lunar-Lambert response.
            float3 _EarthshineDirection;
            float3 _EarthshineColor;
            float _EarthshineInSH;

            float LunarLambert(float mu0, float mu, float phase)
            {
                float g = degrees(phase);
                float L = saturate(1 + g * (-0.019 + g * (2.42e-4 - g * 1.46e-6)));
                float lommelSeeliger = 2 * mu0 / max(mu0 + mu, 1e-4);
                float surge = 1 + _OppositionAmplitude / (1 + tan(phase * 0.5) / _OppositionWidth);
                float phaseFunction = surge / (1 + _OppositionAmplitude) * exp(-_PhaseDecay * phase);
                return phaseFunction * (L * lommelSeeliger + (1 - L) * mu0);
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 direction = normalize(i.positionOS);
                float3 meshNormal = normalize(i.normalOS);
                float footprint = length(fwidth(direction));
                float fresh = FreshEjecta(direction, footprint);
                float3 albedo = RegolithAlbedo(i.albedoData, fresh, dot(meshNormal, direction));

                float3 n = TransformObjectToWorldNormal(DetailNormal(i.positionOS * bodyScale, meshNormal));
                float3 v = normalize(_WorldSpaceCameraPos.xyz - i.positionWS);

                float4 shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                float3 l = mainLight.direction;

                float mu0 = saturate(dot(n, l));
                float mu = saturate(dot(n, v));
                float phase = acos(clamp(dot(l, v), -1, 1));

                float3 direct = mainLight.color * (LunarLambert(mu0, mu, phase) * mainLight.shadowAttenuation);

                float3 e = _EarthshineDirection;
                float earthMu0 = saturate(dot(n, e));
                float earthPhase = acos(clamp(dot(e, v), -1, 1));
                float3 earthshine = _EarthshineColor * LunarLambert(earthMu0, mu, earthPhase);

                // Ground bounce light, set by LunarSurfaceLighting, without its earthshine part.
                float3 ambient = SampleSH(n) - _EarthshineColor * (_EarthshineInSH * (0.25 + 0.5 * dot(n, e)));
                ambient = max(ambient, 0) + earthshine;

                return half4(albedo * (direct + ambient), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_shadowcaster

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
            };

            float4 vert(Attributes input) : SV_POSITION
            {
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, _LightDirection));
                #if UNITY_REVERSED_Z
                positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                return positionCS;
            }

            half4 frag() : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            float4 vert(float4 positionOS : POSITION) : SV_POSITION
            {
                return TransformObjectToHClip(positionOS.xyz);
            }

            half frag() : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
