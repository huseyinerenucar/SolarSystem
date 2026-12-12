// Lunar rock shader for URP, drawn with GPU instancing by RockField.
//
// Rocks are lit with the same lunar-Lambert model as the regolith (LunarLighting.hlsl):
// boulders carry a coating of dust and impact glass, and on LROC images they show the
// same flat, limb-bright look as the ground around them. Plain Lambert shading made
// their sunward-oblique faces far darker than the ground at the same angle.
//
// Albedo: boulders are brighter than mature regolith. Their surfaces weather more
// slowly than soil, so fresh blocks around young craters stand out as bright points on
// LROC NAC images and fade as micrometeorites round and darken them. _RockAlbedo is the
// normal albedo of this variant, set from LunarPhotometry.RockAlbedo by the rock
// library builder. The texture only gives the pattern: its luminance is divided by its
// mean (_AlbedoTextureMean), so the variant's mean albedo is _RockAlbedo. The colour is
// the regolith's spectral tint, less red on fresh rock, like fresh crater ejecta.
Shader "SolarSystem/Lunar Rock"
{
    Properties
    {
        [NoScaleOffset] _BaseMap("Albedo pattern", 2D) = "white" {}
        [Normal][NoScaleOffset] _BumpMap("Normal map", 2D) = "bump" {}
        [NoScaleOffset] _OcclusionMap("Ambient occlusion", 2D) = "white" {}
        _RockAlbedo("Normal albedo (set from LunarPhotometry)", Range(0, 1)) = 0.2
        _AlbedoTextureMean("Mean linear luminance of the albedo map", Float) = 0.1
        _PatternContrast("Albedo pattern contrast", Range(0, 2)) = 1
        _SpectralTint("Spectral tint (linear, luminance 1)", Vector) = (1.106, 0.987, 0.815, 0)
        _TintLoss("Loss of red slope", Range(0, 1)) = 0
        _GroundAlbedoScale("Ground albedo relative to highland (set per draw by RockField)", Range(0, 2)) = 1
        _OppositionAmplitude("Opposition surge amplitude B0", Range(0, 2)) = 1
        _OppositionWidth("Opposition surge width h", Range(0.01, 0.5)) = 0.07
        _PhaseDecay("Phase decay per radian", Range(0, 2)) = 0.5
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float _RockAlbedo;
            float _AlbedoTextureMean;
            float _PatternContrast;
            float4 _SpectralTint;
            float _TintLoss;
            float _GroundAlbedoScale;
            float _OppositionAmplitude;
            float _OppositionWidth;
            float _PhaseDecay;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _LIGHT_LAYERS

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "LunarLighting.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            TEXTURE2D(_BumpMap);
            SAMPLER(sampler_BumpMap);
            TEXTURE2D(_OcclusionMap);
            SAMPLER(sampler_OcclusionMap);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 tangentOS : TANGENT;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 tangentWS : TEXCOORD2;
                float2 uv : TEXCOORD3;
            };

            Varyings vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output;
                VertexNormalInputs normals = GetVertexNormalInputs(input.normalOS, input.tangentOS);
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = normals.normalWS;
                output.tangentWS = float4(normals.tangentWS, input.tangentOS.w * GetOddNegativeScale());
                output.uv = input.uv;
                return output;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 pattern = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb;
                float luminance = dot(pattern, float3(0.2126, 0.7152, 0.0722)) / max(_AlbedoTextureMean, 1e-4);
                float albedo = _RockAlbedo * _GroundAlbedoScale * pow(max(luminance, 0), _PatternContrast);
                float3 tint = lerp(_SpectralTint.rgb, 1, _TintLoss);

                float3 tangentNormal = UnpackNormal(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, i.uv));
                float3 normalWS = normalize(i.normalWS);
                float3 tangentWS = normalize(i.tangentWS.xyz);
                float3 bitangentWS = cross(normalWS, tangentWS) * i.tangentWS.w;
                float3 n = normalize(TransformTangentToWorld(tangentNormal, float3x3(tangentWS, bitangentWS, normalWS)));

                float occlusion = SAMPLE_TEXTURE2D(_OcclusionMap, sampler_OcclusionMap, i.uv).r;
                float3 light = LunarLight(i.positionWS, n, occlusion, _OppositionAmplitude, _OppositionWidth, _PhaseDecay);
                return half4(albedo * tint * light, 1);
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
            #pragma multi_compile_instancing
            #pragma multi_compile_shadowcaster

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            float4 vert(Attributes input) : SV_POSITION
            {
                UNITY_SETUP_INSTANCE_ID(input);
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
            #pragma multi_compile_instancing

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            float4 vert(Attributes input) : SV_POSITION
            {
                UNITY_SETUP_INSTANCE_ID(input);
                return TransformObjectToHClip(input.positionOS.xyz);
            }

            half frag() : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
