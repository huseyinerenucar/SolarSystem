// Point stars with physical brightness.
//
// Each star is a camera-facing quad at infinity, a few pixels wide, drawn additively
// behind everything else (depth at the far plane, so planets and terrain hide it).
// A star of visual magnitude m gives an illuminance of 2.54e-6 * 10^(-0.4 m) lux.
// Spread over the pixels of its image, the summed scene value is that illuminance times
// the camera exposure divided by the solid angle of one pixel, the same units as a lit
// surface (luminance times exposure). So stars vanish at a sunlit exposure and appear
// when the camera opens up for a dark sky, as in real photographs.
Shader "Celestial/StarURP"
{
    Properties
    {
        [NoScaleOffset] _Spectrum("Colour by spectrum position", 2D) = "white" {}
        _PointSigma("Image width, sigma in pixels", Range(0.3, 3)) = 0.7
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" }

        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            ZWrite Off
            ZTest LEqual
            Blend One One
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _PointSigma;
            CBUFFER_END

            TEXTURE2D(_Spectrum);
            SAMPLER(sampler_Spectrum);
            TEXTURE2D(_OceanMask);
            SAMPLER(sampler_OceanMask);

            // 1 / (1.2 * 2^EV100), set by SunShadowCaster.
            float _StarExposure; // adapted exposure without the night key, set by SunShadowCaster

            struct Attributes
            {
                float3 direction : POSITION;  // unit direction to the star
                float2 corner : TEXCOORD0;    // quad corner, -1..1
                float2 star : TEXCOORD1;      // visual magnitude, spectrum position
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 corner : TEXCOORD0;
                float4 screenPos : TEXCOORD1;
                float3 color : TEXCOORD2;
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                // A direction (w = 0) projects to a point at infinity: no camera translation.
                float3 direction = mul((float3x3)UNITY_MATRIX_M, input.direction); // world to scene axes
                float4 clip = mul(UNITY_MATRIX_VP, float4(direction, 0));
                if (clip.w <= 0)
                {
                    output.positionCS = float4(0, 0, -1, 1); // behind the camera: clipped
                    output.corner = 0;
                    output.screenPos = 0;
                    output.color = 0;
                    return output;
                }
                float radiusPixels = 3 * _PointSigma;
                clip.xy += input.corner * radiusPixels * 2 / _ScreenParams.xy * clip.w;
                clip.z = UNITY_RAW_FAR_CLIP_VALUE * clip.w;
                output.positionCS = clip;
                output.corner = input.corner;
                output.screenPos = ComputeScreenPos(clip);

                float illuminance = 2.54e-6 * pow(10, -0.4 * input.star.x);
                float pixelAngle = 2 / (UNITY_MATRIX_P[1][1] * _ScreenParams.y);
                float summedValue = illuminance * _StarExposure / (pixelAngle * pixelAngle);
                float peak = summedValue / (TWO_PI * _PointSigma * _PointSigma);

                float3 tint = SAMPLE_TEXTURE2D_LOD(_Spectrum, sampler_Spectrum, float2(input.star.y, 0.5), 0).rgb;
                tint /= max(dot(tint, float3(0.2126, 0.7152, 0.0722)), 0.05);
                output.color = tint * peak;
                return output;
            }

            float4 frag(Varyings input) : SV_Target
            {
                float r = length(input.corner) * 3; // in sigmas
                float profile = exp(-0.5 * r * r);
                float ocean = SAMPLE_TEXTURE2D(_OceanMask, sampler_OceanMask, input.screenPos.xy / input.screenPos.w).r;
                return float4(input.color * profile * (1 - ocean), 0);
            }
            ENDHLSL
        }
    }
}
