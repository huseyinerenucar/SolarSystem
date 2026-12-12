// Colour vision at low light, applied to the HDR image before tonemapping by a URP
// Full Screen Pass renderer feature (Before Rendering Post Processing).
//
// Cones stop working below a few cd/m^2 and rods, which see no colour, take over: the
// mesopic range runs from about 0.005 to 5 cd/m^2 (CIE 17-21-035). A moonlit landscape
// therefore looks grey, while city lights (about 1 cd/m^2) keep most of their colour.
// The pass works per pixel on the scene luminance, the pixel value divided by
// _CameraExposure, so it follows real light levels and not the exposure. The colour
// kept is a smoothstep over log10 luminance across that range. The grey that replaces
// it is weighted by the rods' spectral sensitivity (the Purkinje shift: blue looks
// brighter, red darker, at night), normalised so white stays white, with a slight cool
// tint inside the transition only; fully scotopic vision is achromatic.
Shader "SolarSystem/Mesopic Vision"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off ZTest Always Blend Off Cull Off

        Pass
        {
            Name "MesopicVision"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            float _CameraExposure;

            // Mesopic range, log10 cd/m^2 (CIE: 0.005 to 5 cd/m^2).
            static const float LogScotopicLimit = -2.30103;
            static const float LogPhotopicLimit = 0.69897;
            // Rod (scotopic) response to linear sRGB primaries, summing to one.
            static const float3 RodWeights = float3(0.062, 0.608, 0.330);
            // Slight cool tint of the transition, luminance normalised.
            static const float3 MesopicTint = float3(0.90, 1.00, 1.10) / 0.986;

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 color = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, input.texcoord.xy).rgb;

                float photopic = dot(color, float3(0.2126, 0.7152, 0.0722));
                float sceneLuminance = photopic / max(_CameraExposure, 1e-12);
                float logL = log10(max(sceneLuminance, 1e-9));
                float colorKept = smoothstep(LogScotopicLimit, LogPhotopicLimit, logL);

                float rod = dot(color, RodWeights);
                float3 grey = rod * lerp(1.0, MesopicTint, 4.0 * colorKept * (1.0 - colorKept));
                return half4(lerp(grey, color, colorKept), 1.0);
            }
            ENDHLSL
        }
    }
}
