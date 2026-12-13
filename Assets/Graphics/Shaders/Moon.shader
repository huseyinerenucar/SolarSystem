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
            // Quadtree chunks (TerrainQuadtree): vertices in metres from each chunk's pivot,
            // object axes along the body's, uv0.xy = (detail noise, biome distance).
            #pragma multi_compile_local _ _TERRAIN_CHUNKS

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "LunarLighting.hlsl"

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

            // Origin of the detail normal coordinates, set by CelestialBodyGenerator for
            // each camera: a lattice point near the camera in world space, and the
            // fractional tile position of that point for each scale. Measuring from the
            // Moon's centre put the coordinates near 5e4 tiles, where a float step is
            // several texels and the map turned into blocks.
            float3 _DetailOriginWS;
            float4 _DetailOriginTiles[2];
            // Body centre in world space, for the direction of chunk vertices (set by TerrainQuadtree).
            float3 _BodyCentreWS;
            float4 _DetailNormalMap_TexelSize;

            // Cubic B-spline filtering from four bilinear taps (Sigg and Hadwiger 2005).
            // Near the camera the large-scale map is magnified to tens of pixels per texel;
            // bilinear normals have kinks at texel edges, so where the slope turns away from
            // a low Sun the shadowed area came out as square-edged black blocks.
            float3 SampleDetailNormal(float2 uv)
            {
                float2 texel = uv * _DetailNormalMap_TexelSize.zw - 0.5;
                float2 f = frac(texel);
                float2 f2 = f * f;
                float2 f3 = f2 * f;
                float2 w0 = (1 - 3 * f + 3 * f2 - f3) / 6;
                float2 w1 = (4 - 6 * f2 + 3 * f3) / 6;
                float2 w2 = (1 + 3 * f + 3 * f2 - 3 * f3) / 6;
                float2 w3 = f3 / 6;
                float2 g0 = w0 + w1;
                float2 g1 = w2 + w3;
                float2 h0 = w1 / g0 - 1 - f;
                float2 h1 = (w3 / g1 + 1 - f);
                // The tap offsets jump at texel edges: take the mip level from uv itself.
                float2 dx = ddx(uv), dy = ddy(uv);
                float2 base = uv;
                float2 size = _DetailNormalMap_TexelSize.xy;
                float2 uv00 = base + float2(h0.x, h0.y) * size;
                float2 uv10 = base + float2(h1.x, h0.y) * size;
                float2 uv01 = base + float2(h0.x, h1.y) * size;
                float2 uv11 = base + float2(h1.x, h1.y) * size;
                float4 t00 = SAMPLE_TEXTURE2D_GRAD(_DetailNormalMap, sampler_DetailNormalMap, uv00, dx, dy);
                float4 t10 = SAMPLE_TEXTURE2D_GRAD(_DetailNormalMap, sampler_DetailNormalMap, uv10, dx, dy);
                float4 t01 = SAMPLE_TEXTURE2D_GRAD(_DetailNormalMap, sampler_DetailNormalMap, uv01, dx, dy);
                float4 t11 = SAMPLE_TEXTURE2D_GRAD(_DetailNormalMap, sampler_DetailNormalMap, uv11, dx, dy);
                float4 t = g0.y * (g0.x * t00 + g1.x * t10) + g1.y * (g0.x * t01 + g1.x * t11);
                return UnpackNormal(t);
            }

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.normalOS = input.normalOS;
                output.positionCS = TransformWorldToHClip(output.positionWS);
            #if defined(_TERRAIN_CHUNKS)
                // Body-centred position in the body's axes: only its direction is used.
                output.positionOS = mul((float3x3)GetWorldToObjectMatrix(), output.positionWS - _BodyCentreWS);
                output.albedoData = input.shadingData.xy;
            #else
                output.positionOS = input.positionOS.xyz;
                output.albedoData = input.shadingData.zw;
            #endif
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
            // offsetMetres: object-space metres from _DetailOriginWS.
            float3 DetailNormal(float3 offsetMetres, float3 n)
            {
                float3 blend = pow(abs(n), 4);
                blend /= dot(blend, 1);
                float3 axisSign = sign(n);

                float3 result = 0;
                [unroll] for (int s = 0; s < 2; s++)
                {
                    float3 p = offsetMetres / _DetailNormalTiles[s] + _DetailOriginTiles[s].xyz;
                    float strength = _DetailNormalStrength[s];
                    float2 uvX = p.zy + 0.37 * s;
                    float2 uvY = p.xz + 0.61 * s;
                    float2 uvZ = p.xy + 0.13 * s;
                    uvX.x *= axisSign.x;
                    uvY.x *= axisSign.y;
                    uvZ.x *= -axisSign.z;
                    float3 tX = SampleDetailNormal(uvX);
                    float3 tY = SampleDetailNormal(uvY);
                    float3 tZ = SampleDetailNormal(uvZ);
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

            half4 frag(Varyings i) : SV_Target
            {
                float3 direction = normalize(i.positionOS);
                float3 meshNormal = normalize(i.normalOS);
                float footprint = length(fwidth(direction));
                float fresh = FreshEjecta(direction, footprint);
                float3 albedo = RegolithAlbedo(i.albedoData, fresh, dot(meshNormal, direction));

            #if defined(_TERRAIN_CHUNKS)
                float3 offsetMetres = mul((float3x3)GetWorldToObjectMatrix(), i.positionWS - _DetailOriginWS);
            #else
                float3 offsetMetres = mul((float3x3)GetWorldToObjectMatrix(), i.positionWS - _DetailOriginWS) * bodyScale;
            #endif
                float3 n = TransformObjectToWorldNormal(DetailNormal(offsetMetres, meshNormal));
                float3 light = LunarLight(i.positionWS, n, 1, _OppositionAmplitude, _OppositionWidth, _PhaseDecay);
                return half4(albedo * light, 1);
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
