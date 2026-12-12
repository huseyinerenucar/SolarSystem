Shader "SolarSystem/Sun Photosphere"
{
    // The Sun's disc at its real luminance. The mean luminance of the disc is about
    // 1.6e9 cd/m^2 (128 klx spread over a disc of angular radius 0.2666 deg); the centre
    // is brighter and the limb darker, I(mu) = 1 - u (1 - mu) with u = 0.6 in visible
    // light, so the centre is 1 / (1 - u / 3) = 1.25 times the mean. The colour is a
    // 5772 K black body, normalised to unit luminance.
    //
    // Scene values are luminance times _CameraExposure (set by SunShadowCaster), the
    // same units every lit surface uses, so the disc always clips to white and blooms,
    // as it does in a real camera. The output is clamped below the half-float limit.
    Properties
    {
        _Luminance("Mean luminance cd per m2", Float) = 1600000000
        _LimbDarkening("Limb darkening u", Range(0, 1)) = 0.6
        _Tint("Colour at unit luminance", Color) = (1.06, 0.99, 0.93, 1)
        _MaximumOutput("Maximum scene value", Float) = 1000
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" "RenderType" = "Opaque" }

        Pass
        {
            Name "Photosphere"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Luminance;
                float _LimbDarkening;
                float4 _Tint;
                float _MaximumOutput;
            CBUFFER_END

            float _CameraExposure;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 v = normalize(_WorldSpaceCameraPos.xyz - i.positionWS);
                float mu = saturate(dot(normalize(i.normalWS), v));
                float u = _LimbDarkening;
                float profile = (1 - u * (1 - mu)) / (1 - u / 3);
                float3 value = _Tint.rgb * (_Luminance * profile * _CameraExposure);
                return half4(min(value, _MaximumOutput), 1);
            }
            ENDHLSL
        }
    }
}
