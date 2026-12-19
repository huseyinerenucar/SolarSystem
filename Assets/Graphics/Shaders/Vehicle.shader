// Vehicles and base structures on the Moon, for URP: URP's own metallic/roughness lighting
// with the sunlight the ground has. URP/Lit knows only the shadow map, so it lit vehicles
// through the Moon when the Sun was below the horizon and inside the shadows of far hills;
// SunlitShare (LunarLighting.hlsl) takes both away, as on the regolith and the rocks.
//
// No reflection probe: the sky is black, and the ground's bounce light is in the ambient probe
// (LunarSurfaceLighting). Earthshine is taken out of that probe and added as a light. Metals reflect that probe in the mirror direction; without it a
// metal part in shade had no light at all, since a metal has no diffuse colour.
//
// Baked props (Tools/Blender/props.py) add an albedo map, a tangent-space normal map and a mask
// (R metallic, G ambient occlusion, A smoothness) that scale the colour, metallic and smoothness
// values. The default textures are white and flat, so a material without maps looks as before.
// Ambient occlusion darkens only the ambient light: the Sun is a point source with hard shadows.
Shader "SolarSystem/Vehicle"
{
    Properties
    {
        [MainColor] _BaseColor("Colour", Color) = (0.5, 0.5, 0.5, 1)
        _Metallic("Metallic", Range(0, 1)) = 0
        _Smoothness("Smoothness", Range(0, 1)) = 0.3
        _BaseMap("Albedo", 2D) = "white" {}
        [Normal] _BumpMap("Normal Map", 2D) = "bump" {}
        _BumpScale("Normal Scale", Float) = 1
        _MaskMap("Mask (R metallic, G occlusion, A smoothness)", 2D) = "white" {}
        _OcclusionStrength("Occlusion", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor;
            half _Metallic;
            half _Smoothness;
            half _BumpScale;
            half _OcclusionStrength;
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
            #pragma shader_feature_local _NORMALMAP

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "LunarLighting.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);
            TEXTURE2D(_MaskMap); SAMPLER(sampler_MaskMap);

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
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.tangentWS = float4(TransformObjectToWorldDir(input.tangentOS.xyz), input.tangentOS.w * GetOddNegativeScale());
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return output;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 n = normalize(i.normalWS);
                #if defined(_NORMALMAP)
                half3 nTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, i.uv), _BumpScale);
                float3 bitangent = i.tangentWS.w * cross(i.normalWS, i.tangentWS.xyz);
                n = normalize(TransformTangentToWorld(nTS, half3x3(i.tangentWS.xyz, bitangent, i.normalWS)));
                #endif
                half3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb * _BaseColor.rgb;
                half4 mask = SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, i.uv);
                half occlusion = lerp(1, mask.g, _OcclusionStrength);
                float3 v = normalize(_WorldSpaceCameraPos.xyz - i.positionWS);
                half alpha = 1;
                BRDFData brdf;
                InitializeBRDFData(albedo, _Metallic * mask.r, half3(0, 0, 0), _Smoothness * mask.a, alpha, brdf);

                Light sun = GetMainLight(TransformWorldToShadowCoord(i.positionWS));
                sun.shadowAttenuation = SunlitShare(i.positionWS, sun, saturate(dot(n, sun.direction)));
                float3 colour = LightingPhysicallyBased(brdf, sun, n, v);
                // Earthshine is a light of its own, as on the regolith: the probe's two-band
                // fit of it is far too wide, and lit flat tops and grazing faces several times
                // too brightly when the Earth stood low. Only the body's curve shadows it (on the
                // far side the Earth is below the horizon).
                Light earth = (Light)0;
                earth.direction = _EarthshineDirection;
                earth.color = _EarthshineColor;
                earth.distanceAttenuation = 1;
                earth.shadowAttenuation = BodyShadow(i.positionWS, _EarthshineDirection);
                colour += LightingPhysicallyBased(brdf, earth, n, v);
                float3 r = reflect(-v, n);
                half3 bounce = max(SampleSH(n) - EarthshineInProbe(n), 0);
                half3 bounceMirror = max(SampleSH(r) - EarthshineInProbe(r), 0);
                colour += brdf.diffuse * bounce * occlusion;
                half fresnel = Pow4(1 - saturate(dot(n, v)));
                colour += EnvironmentBRDFSpecular(brdf, fresnel) * bounceMirror * occlusion;
                return half4(colour, 1);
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
