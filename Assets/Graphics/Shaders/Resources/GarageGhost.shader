// The garage's preview of parts (Garage.cs): a tinted, see-through copy of a part's baked prop.
// A depth pass first keeps only the nearest surface, so the part reads as one shell rather than
// a tangle of every face behind it; the colour pass shades it by the view angle and brightens
// its silhouette. Both passes are pulled a little toward the camera, so a part drawn over the
// same part on the vehicle (one being removed) wins instead of flickering, and _Grow pushes the
// shell out along its normals for selection outlines.
Shader "SolarSystem/Garage Ghost"
{
    Properties
    {
        [MainColor] _BaseColor("Colour", Color) = (0.3, 0.8, 1, 0.4)
        _Grow("Grow (m)", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            float _Grow;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 normalWS : TEXCOORD0;
            float3 positionWS : TEXCOORD1;
        };

        Varyings Vert(Attributes v)
        {
            Varyings o;
            float3 normalWS = TransformObjectToWorldNormal(v.normalOS);
            float3 positionWS = TransformObjectToWorld(v.positionOS.xyz) + normalWS * _Grow;
            o.positionWS = positionWS;
            o.normalWS = normalWS;
            o.positionCS = TransformWorldToHClip(positionWS);
            return o;
        }
        ENDHLSL

        Pass
        {
            Name "GhostDepth"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ZWrite On
            ColorMask 0
            Offset -1, -1

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(Varyings i) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "GhostColour"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite Off
            ZTest LEqual
            Offset -1, -1
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(Varyings i) : SV_Target
            {
                float3 n = normalize(i.normalWS);
                float3 toCamera = normalize(GetWorldSpaceViewDir(i.positionWS));
                half facing = saturate(abs(dot(n, toCamera)));
                half rim = pow(1 - facing, 3);
                half3 colour = _BaseColor.rgb * (0.55 + 0.45 * facing) + rim * 0.6;
                return half4(colour, saturate(_BaseColor.a * (1.1 + 1.2 * rim)));
            }
            ENDHLSL
        }
    }
}
