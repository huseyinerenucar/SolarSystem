Shader "SolarSystem/Atmosphere"
{
    // A planet's air, drawn on a shell at the top of the atmosphere after the opaque
    // scene and the stars. PlanetAtmosphere draws the shell twice: one material
    // multiplies what is behind by the air's transmittance along the view ray
    // (_ATMOSPHERE_TRANSMITTANCE, read from the table), the next adds the light scattered
    // towards the camera (marched) and, through its alpha (Blend One SrcAlpha), dims what
    // is behind by the clouds' transmittance, which is grey: the clouds are marched once.
    // Two blends instead of one keep the air's transmittance in colour: a low Sun and
    // the ground at the limb redden.
    //
    // From outside, the shell's front faces are depth tested, so nearer things (lunar
    // hills, vehicles, the Moon) hide the air; the ray ends at the ground sphere or leaves
    // the air. From inside, the back faces are drawn without a depth test. Near the planet
    // (_ATMOSPHERE_DEPTH, PlanetAtmosphere asks URP for the depth texture there) the ray
    // also ends at the scene's depth, so mountains and craft inside the air get only the
    // air in front of them. Far away no depth texture is read: most quality levels have
    // none and it is dear with MSAA.
    //
    // The cloud layer (CloudLayer.cs) is marched as a volume where the ray is inside it.
    //
    // Far away the air is thinner than a pixel (0.3 px with Earth 36 px wide), so near
    // the limb each pixel averages several rays spread across it along the planet's
    // radius, and the shell grows by a pixel and a half so the limb's pixels are covered.
    Properties
    {
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull", Float) = 2
        [Enum(UnityEngine.Rendering.CompareFunction)] _ZTest("Depth test", Float) = 4
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend("Source blend", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend("Destination blend", Float) = 1
        _Steps("Samples per ray", Range(4, 64)) = 24
        _LimbSteps("Samples per ray at a far limb", Range(4, 32)) = 12
        _LimbRays("Rays per pixel at a far limb", Range(1, 8)) = 5
        _LimbFootprint("Pixel size in km where limb rays start", Float) = 2
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-20" "RenderType" = "Transparent" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Atmosphere"
            Blend [_SrcBlend] [_DstBlend]
            ZWrite Off
            ZTest [_ZTest]
            Cull [_Cull]
            ColorMask RGB

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_local _ _ATMOSPHERE_TRANSMITTANCE
            #pragma multi_compile_local _ _ATMOSPHERE_DEPTH

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Includes/AtmosphereScattering.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Cull, _ZTest, _SrcBlend, _DstBlend;
                float _Steps, _LimbSteps, _LimbRays, _LimbFootprint;
            CBUFFER_END

            float4 _AtmosphereView; // x: angle of one pixel, radians; y: shell radius of the mesh, scene metres

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 ray : TEXCOORD0; // from the camera, scene metres
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                // The mesh only gives directions: the shell is placed from the planet's
                // camera-relative centre, a pixel and a half larger than the air.
                float3 normal = normalize(mul((float3x3)UNITY_MATRIX_M, input.positionOS.xyz));
                float margin = 1.5 * _AtmosphereView.x * length(_AtmosphereCentre.xyz);
                float3 ray = _AtmosphereCentre.xyz + normal * (_AtmosphereView.y + margin);
                output.ray = ray;
                output.positionCS = TransformWorldToHClip(ray + _WorldSpaceCameraPos);
                return output;
            }

            float4 frag(Varyings input) : SV_Target
            {
                float3 direction = normalize(input.ray);
                float3 origin = -_AtmosphereCentre.xyz * _AtmosphereCentre.w;
                float3 sun = _AtmosphereSunDirection.xyz;

                // Size of a pixel at the ray's closest point to the centre, and whether
                // that point is near the limb.
                float along = dot(origin, direction);
                float3 across = origin - direction * along;
                float miss = length(across);
                float footprint = _AtmosphereView.x * abs(along);
                bool limb = footprint > _LimbFootprint && miss > ATMOSPHERE_GROUND - 3.0 * footprint;
                int rays = limb ? (int)_LimbRays : 1;
                int steps = limb ? (int)_LimbSteps : (int)_Steps;
                float3 outward = across / max(miss, 1e-6);

                // Near the planet the ray also ends at whatever the scene has in front
                // of the ground sphere: mountains, a craft in the air.
                float reach = 1e30;
                #ifdef _ATMOSPHERE_DEPTH
                    float rawDepth = SampleSceneDepth(input.positionCS.xy / _ScaledScreenParams.xy);
                    #if UNITY_REVERSED_Z
                        bool covered = rawDepth > 0.0;
                    #else
                        bool covered = rawDepth < 1.0;
                    #endif
                    if (covered)
                        reach = LinearEyeDepth(rawDepth, _ZBufferParams) / max(dot(direction, -UNITY_MATRIX_V[2].xyz), 1e-4) * _AtmosphereCentre.w;
                #endif

                // rgb: the air's transmittance, or the light of air and clouds; a: the clouds' transmittance.
                float4 sum = 0.0;
                for (int i = 0; i < rays; i++)
                {
                    float offset = ((i + 0.5) / rays - 0.5) * _AtmosphereView.x;
                    float3 rayDirection = normalize(direction + outward * offset);
                    float3 closest;
                    float d2, sStart, sEnd;
                    bool hitsGround;
                    bool inside = AtmosphereInterval(origin, rayDirection, closest, d2, sStart, sEnd, hitsGround);
                    float sCamera = dot(origin, rayDirection);
                    sEnd = min(sEnd, sCamera + reach);
                    inside = inside && sEnd > sStart;
                    #ifdef _ATMOSPHERE_TRANSMITTANCE
                        sum.rgb += inside ? AtmosphereTransmittanceBetween(d2, sStart, sEnd) : 1.0;
                    #else
                        float2 cloudThrough = 1.0;
                        if (inside)
                        {
                            float4 cloudStretches;
                            sum.rgb += AtmosphereClouds(closest, rayDirection, d2, sStart, sEnd, sCamera, _AtmosphereView.x, sun, true, cloudStretches, cloudThrough);
                            // From outside down to the ground the path is short and the air
                            // along it changes evenly: two thirds of the samples do.
                            int raySteps = hitsGround && sCamera < sStart ? max(steps * 2 / 3, 6) : steps;
                            sum.rgb += AtmosphereInscatter(closest, rayDirection, d2, sStart, sEnd, sun, raySteps, cloudStretches, cloudThrough);
                        }
                        sum.a += cloudThrough.y;
                    #endif
                }
                sum /= rays;

                #ifdef _ATMOSPHERE_TRANSMITTANCE
                    return float4(sum.rgb, 1.0);
                #else
                    // The light's colour is illuminance times exposure over pi.
                    return float4(sum.rgb * _MainLightColor.rgb * PI, sum.a);
                #endif
            }
            ENDHLSL
        }
    }
}
