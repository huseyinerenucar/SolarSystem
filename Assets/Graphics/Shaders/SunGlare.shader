Shader "SolarSystem/Sun Glare"
{
    // Veiling glare around the Sun: the stray light that scatters inside the eye. CIE
    // 146:2002 (Vos and van den Berg) gives the equivalent veiling luminance at angle
    // theta from a glare source that puts illuminance E on the pupil:
    //     L/E = 10/theta^3 + (5/theta^2 + 0.1 p/theta) (1 + (age/62.5)^4) + 0.0025 p
    // in cd/m^2 per lux with theta in degrees (valid 0.1 to 100 degrees). The default eye
    // is 30 years old with average pigmentation (p = 0.5: 0 for very dark eyes, 1 for
    // light blue). Between 5 and 15 degrees this is about 7/theta^2, roughly 6 per cent
    // of the Sun's light.
    //
    // Only the near field is drawn as light: the halo is weighted by
    // exp(-(theta/_FalloffAngle)^2), 20 degrees by default, and leaves out the constant
    // 0.0025 p term. A smoothstep cut at 25 to 35 degrees showed as a ring. The
    // CIE equation describes contrast loss. A broad, nearly uniform veil far from the
    // source is discounted by local adaptation and lightness constancy: the sky still
    // looks black, only faint stars vanish. That far field (out to the 100 degree limit of
    // the formula) only raises the adaptation, through SunGlare.MeanVeilLuminance and
    // SunShadowCaster's exposure floor (Spencer et al. 1995; Ritschel et al. 2009). The brow and eyelids shade the pupil from a Sun far off the line of sight;
    // SunGlare folds that into E rather than cutting the halo per pixel.
    //
    // Drawn as one full-screen triangle (SunGlare's mesh; positions are ignored), added
    // on top of the scene. Values are luminance times _CameraExposure like every other
    // surface. SunGlare sets the direction, pupil illuminance and visibility of the Sun
    // each frame.
    Properties
    {
        _Age("Observer age, years", Float) = 30
        _Pigmentation("Eye pigmentation p", Range(0, 1)) = 0.5
        _Gain("Gain", Float) = 1
        _InnerAngle("Inner angle, degrees", Float) = 0.5
        _FalloffAngle("Falloff angle, degrees", Float) = 20
        _Tint("Colour at unit luminance", Color) = (1.06, 0.99, 0.93, 1)
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent+100" "RenderType" = "Transparent" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Glare"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            ZTest Always
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Age;
                float _Pigmentation;
                float _Gain;
                float _InnerAngle;
                float _FalloffAngle;
                float4 _Tint;
            CBUFFER_END

            float _CameraExposure;
            float3 _SunGlareDirection;   // unit vector from the camera to the Sun
            float _SunGlareIlluminance;  // lux on the pupil times the visible fraction of the disc

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 directionWS : TEXCOORD0;
            };

            Varyings vert(float3 positionOS : POSITION, uint id : SV_VertexID)
            {
                Varyings o;
                float2 ndc = float2((id << 1) & 2, id & 2) * 2 - 1;
                o.positionCS = float4(ndc, 0.5, 1);
                // The point on the near plane under this vertex; the camera sits near the
                // floating origin, so this is precise even with a very far far plane.
                float4 nearWS = mul(UNITY_MATRIX_I_VP, float4(ndc, UNITY_NEAR_CLIP_VALUE, 1));
                o.directionWS = nearWS.xyz / nearWS.w - _WorldSpaceCameraPos.xyz;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 direction = normalize(i.directionWS);
                float theta = degrees(acos(clamp(dot(direction, _SunGlareDirection), -1, 1)));
                float t = max(theta, _InnerAngle);
                float ageFactor = 1 + pow(_Age / 62.5, 4);
                float glare = 10 / (t * t * t)
                    + (5 / (t * t) + 0.1 * _Pigmentation / t) * ageFactor;
                float luminance = _Gain * glare * _SunGlareIlluminance;
                float falloff = theta / _FalloffAngle;
                luminance *= exp(-falloff * falloff);
                return half4(_Tint.rgb * (luminance * _CameraExposure), 0);
            }
            ENDHLSL
        }
    }
}
