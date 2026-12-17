using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Renders the main light's cascaded shadow map when URP cannot.
/// Unity computes directional cascades from the camera's projection, and with this project's far plane
/// (about 1.9e11 m, one camera from 0.1 m to the Sun) that computation fails above a far plane of about 2e6 m:
/// it returns false or 0.17 m cascades, and URP falls back to an empty shadow map. This pass builds the cascades
/// in C# from the camera position, field of view and URP's split distances (the far plane plays no part),
/// culls the light's casters for them, draws the atlas and sets the same globals and keywords as URP's
/// MainLightShadowCasterPass, so every URP-compatible shader receives the shadows unchanged.
/// </summary>
public class SunShadowFeature : ScriptableRendererFeature
{
    [Tooltip("Cameras whose far plane is at most this use URP's own cascades, which work there.")]
    public float minFarPlane = 1e6f;

    [Tooltip("Extra depth (m) in front of each cascade's sphere before casters are flattened onto the near plane.")]
    public float casterMargin = 100f;

    SunShadowPass pass;

    public override void Create()
    {
        pass = new SunShadowPass { renderPassEvent = RenderPassEvent.AfterRenderingShadows };
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        var camera = renderingData.cameraData.camera;
        // Every camera gets the pass: where the cascades are not drawn it still clears
        // _SunShadowReach, which the terrain shader reads.
        pass.active = camera.farClipPlane > minFarPlane && !camera.orthographic &&
                      (camera.cameraType == CameraType.Game || camera.cameraType == CameraType.SceneView);
        pass.casterMargin = casterMargin;
        renderer.EnqueuePass(pass);
    }

    /// <summary>The cascade sphere (centre along the view axis, radius) that encloses the view frustum between near and far.</summary>
    public static Vector2 SliceSphere(float near, float far, float tanHalfDiagonalSq)
    {
        float centre = 0.5f * (far + near) * (1f + tanHalfDiagonalSq);
        if (centre >= far)
            return new Vector2(far, far * Mathf.Sqrt(tanHalfDiagonalSq));
        float dz = far - centre;
        return new Vector2(centre, Mathf.Sqrt(dz * dz + far * far * tanHalfDiagonalSq));
    }

    class SunShadowPass : ScriptableRenderPass
    {
        public float casterMargin;
        public bool active;
        static readonly int ReachId = Shader.PropertyToID("_SunShadowReach");

        class ReachData { public float reach; }

        void RecordReach(RenderGraph renderGraph, float reach)
        {
            using var builder = renderGraph.AddUnsafePass<ReachData>("Sun Shadow Reach", out var data);
            data.reach = reach;
            builder.AllowGlobalStateModification(true);
            builder.AllowPassCulling(false);
            builder.SetRenderFunc(static (ReachData d, UnsafeGraphContext ctx) => ctx.cmd.SetGlobalFloat(ReachId, d.reach));
        }

        const int MaxCascades = 4;
        static readonly int WorldToShadowId = Shader.PropertyToID("_MainLightWorldToShadow");
        static readonly int ShadowParamsId = Shader.PropertyToID("_MainLightShadowParams");
        static readonly int[] SplitSphereIds =
        {
            Shader.PropertyToID("_CascadeShadowSplitSpheres0"), Shader.PropertyToID("_CascadeShadowSplitSpheres1"),
            Shader.PropertyToID("_CascadeShadowSplitSpheres2"), Shader.PropertyToID("_CascadeShadowSplitSpheres3"),
        };
        static readonly int SplitRadiiId = Shader.PropertyToID("_CascadeShadowSplitSphereRadii");
        static readonly int Offset0Id = Shader.PropertyToID("_MainLightShadowOffset0");
        static readonly int Offset1Id = Shader.PropertyToID("_MainLightShadowOffset1");
        static readonly int ShadowmapSizeId = Shader.PropertyToID("_MainLightShadowmapSize");
        static readonly int ShadowmapId = Shader.PropertyToID("_MainLightShadowmapTexture");
        static readonly int ShadowBiasId = Shader.PropertyToID("_ShadowBias");
        static readonly int LightDirectionId = Shader.PropertyToID("_LightDirection");
        static readonly int LightPositionId = Shader.PropertyToID("_LightPosition");

        static readonly GlobalKeyword MainLightShadows = GlobalKeyword.Create(ShaderKeywordStrings.MainLightShadows);
        static readonly GlobalKeyword MainLightShadowCascades = GlobalKeyword.Create(ShaderKeywordStrings.MainLightShadowCascades);
        static readonly GlobalKeyword MainLightShadowScreen = GlobalKeyword.Create(ShaderKeywordStrings.MainLightShadowScreen);
        static readonly GlobalKeyword CastingPunctual = GlobalKeyword.Create(ShaderKeywordStrings.CastingPunctualLightShadow);
        static readonly GlobalKeyword SoftShadows = GlobalKeyword.Create(ShaderKeywordStrings.SoftShadows);
        static readonly GlobalKeyword SoftShadowsLow = GlobalKeyword.Create(ShaderKeywordStrings.SoftShadowsLow);
        static readonly GlobalKeyword SoftShadowsMedium = GlobalKeyword.Create(ShaderKeywordStrings.SoftShadowsMedium);
        static readonly GlobalKeyword SoftShadowsHigh = GlobalKeyword.Create(ShaderKeywordStrings.SoftShadowsHigh);

        readonly ShadowSliceData[] slices = new ShadowSliceData[MaxCascades];
        readonly Vector4[] spheres = new Vector4[MaxCascades];
        readonly Matrix4x4[] worldToShadow = new Matrix4x4[MaxCascades + 1];

        class PassData
        {
            public ShadowSliceData[] slices;
            public Vector4[] biases = new Vector4[MaxCascades];
            public int cascades;
            public RendererListHandle[] casters = new RendererListHandle[MaxCascades];
            public Vector3 lightDirection, lightPosition;
            public Matrix4x4[] worldToShadow;
            public Vector4[] spheres;
            public Vector4 shadowParams, offset0, offset1, mapSize;
            public bool soft;
            public Matrix4x4 cameraView, cameraProjection;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var renderingData = frameData.Get<UniversalRenderingData>();
            var cameraData = frameData.Get<UniversalCameraData>();
            var lightData = frameData.Get<UniversalLightData>();
            var shadowData = frameData.Get<UniversalShadowData>();
            var resourceData = frameData.Get<UniversalResourceData>();

            int lightIndex = lightData.mainLightIndex;
            Light light = lightIndex < 0 ? null : lightData.visibleLights[lightIndex].light;
            float shadowDistance = cameraData.maxShadowDistance;
            if (!active || lightIndex < 0 || !shadowData.supportsMainLightShadows || light == null ||
                light.shadows == LightShadows.None || lightData.visibleLights[lightIndex].lightType != LightType.Directional ||
                shadowDistance <= 0f)
            {
                RecordReach(renderGraph, 0f);
                return;
            }
            RecordReach(renderGraph, casterMargin);
            VisibleLight visibleLight = lightData.visibleLights[lightIndex];

            int cascades = Mathf.Clamp(shadowData.mainLightShadowCascadesCount, 1, MaxCascades);
            int width = shadowData.mainLightShadowmapWidth, height = shadowData.mainLightShadowmapHeight;
            int tiles = cascades == 1 ? 1 : 2;
            int resolution = Mathf.Min(width, height) / tiles;

            // Light basis from the visible light (z towards where the light travels).
            Matrix4x4 l2w = visibleLight.localToWorldMatrix;
            Vector3 right = ((Vector3)l2w.GetColumn(0)).normalized;
            Vector3 up = ((Vector3)l2w.GetColumn(1)).normalized;
            Vector3 forward = ((Vector3)l2w.GetColumn(2)).normalized;
            Quaternion lightRotation = Quaternion.LookRotation(forward, up);

            Camera camera = cameraData.camera;
            Vector3 cameraPosition = cameraData.worldSpaceCameraPos;
            Vector3 viewAxis = camera.transform.forward;
            float tanV = Mathf.Tan(0.5f * camera.fieldOfView * Mathf.Deg2Rad);
            float tanH = tanV * camera.aspect;
            float tanDiagSq = tanV * tanV + tanH * tanH;

            Vector3 split = shadowData.mainLightShadowCascadesSplit;
            float near = camera.nearClipPlane;
            var splitBuffer = new NativeArray<ShadowSplitData>(cascades, Allocator.Temp);
            for (int i = 0; i < cascades; i++)
            {
                float end = shadowDistance * (i == cascades - 1 ? 1f : split[i]);
                Vector2 s = SliceSphere(near, end, tanDiagSq);
                near = end;
                float r = s.y;
                Vector3 centre = cameraPosition + viewAxis * s.x;

                // Snap the centre to whole shadow texels in light space so the map does not shimmer as the camera moves.
                float texel = 2f * r / resolution;
                float x = Mathf.Floor(Vector3.Dot(centre, right) / texel) * texel;
                float y = Mathf.Floor(Vector3.Dot(centre, up) / texel) * texel;
                float z = Vector3.Dot(centre, forward);
                Vector3 snapped = right * x + up * y + forward * z;

                Matrix4x4 view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * Matrix4x4.TRS(snapped, lightRotation, Vector3.one).inverse;
                Matrix4x4 proj = Matrix4x4.Ortho(-r, r, -r, r, -(r + casterMargin), r);

                var slice = new ShadowSliceData
                {
                    viewMatrix = view,
                    projectionMatrix = proj,
                    offsetX = (i % 2) * resolution,
                    offsetY = (i / 2) * resolution,
                    resolution = resolution,
                    shadowTransform = ShadowTransform(proj, view),
                };
                if (cascades > 1) ShadowUtils.ApplySliceTransform(ref slice, width, height);

                // Cull with the four sides of the box and its far side: no near plane, so sunward casters stay.
                var splitData = new ShadowSplitData
                {
                    cullingSphere = new Vector4(snapped.x, snapped.y, snapped.z, r),
                    shadowCascadeBlendCullingFactor = 1f,
                    cullingPlaneCount = 5,
                };
                splitData.SetCullingPlane(0, new Plane(right, snapped - right * r));
                splitData.SetCullingPlane(1, new Plane(-right, snapped + right * r));
                splitData.SetCullingPlane(2, new Plane(up, snapped - up * r));
                splitData.SetCullingPlane(3, new Plane(-up, snapped + up * r));
                splitData.SetCullingPlane(4, new Plane(-forward, snapped + forward * r));
                slice.splitData = splitData;
                splitBuffer[i] = splitData;

                slices[i] = slice;
                spheres[i] = new Vector4(centre.x, centre.y, centre.z, r);
            }

            var perLight = new NativeArray<LightShadowCasterCullingInfo>(lightData.visibleLights.Length, Allocator.Temp);
            perLight[lightIndex] = new LightShadowCasterCullingInfo
            {
                splitRange = new RangeInt(0, cascades),
                projectionType = BatchCullingProjectionType.Orthographic,
            };
            frameData.Get<CullContextData>().CullShadowCasters(renderingData.cullResults,
                new ShadowCastersCullingInfos { splitBuffer = splitBuffer, perLightInfos = perLight });

            using var builder = renderGraph.AddRasterRenderPass<PassData>("Sun Shadow Cascades", out var data);

            data.slices = slices;
            data.cascades = cascades;
            data.lightDirection = -forward;
            data.lightPosition = l2w.GetColumn(3);
            for (int i = 0; i < cascades; i++)
                data.biases[i] = ShadowUtils.GetShadowBias(ref visibleLight, lightIndex, shadowData, slices[i].projectionMatrix, resolution);

            for (int i = 0; i < cascades; i++) worldToShadow[i] = slices[i].shadowTransform;
            Matrix4x4 noOp = Matrix4x4.zero;
            noOp.m22 = SystemInfo.usesReversedZBuffer ? 1f : 0f;
            for (int i = cascades; i <= MaxCascades; i++) worldToShadow[i] = noOp;
            data.worldToShadow = worldToShadow;
            for (int i = cascades; i < MaxCascades; i++) spheres[i] = Vector4.zero;
            data.spheres = spheres;

            data.soft = light.shadows == LightShadows.Soft && shadowData.supportsSoftShadows;
            float softProp = data.soft ? SoftQuality(light) : 0f;
            FadeScaleBias(shadowDistance * shadowDistance, shadowData.mainLightShadowCascadeBorder, out float fadeScale, out float fadeBias);
            data.shadowParams = new Vector4(light.shadowStrength, softProp, fadeScale, fadeBias);
            float invW = 1f / width, invH = 1f / height;
            data.offset0 = new Vector4(-0.5f * invW, -0.5f * invH, 0.5f * invW, -0.5f * invH);
            data.offset1 = new Vector4(-0.5f * invW, 0.5f * invH, 0.5f * invW, 0.5f * invH);
            data.mapSize = new Vector4(invW, invH, width, height);
            data.cameraView = cameraData.GetViewMatrix();
            data.cameraProjection = cameraData.GetProjectionMatrix();

            var settings = new ShadowDrawingSettings(renderingData.cullResults, lightIndex)
            {
                useRenderingLayerMaskTest = UniversalRenderPipeline.asset != null && UniversalRenderPipeline.asset.useRenderingLayers,
            };
            // One list per cascade, as URP does: the engine hands out the culled splits in creation order.
            // With no caster in the light's culling volume (in space, or a camera looking away from every
            // shadowed object) the engine logs "No valid shadow casters" for each list: the map is only cleared.
            bool anyCasters = renderingData.cullResults.GetShadowCasterBounds(lightIndex, out _);
            for (int i = 0; i < MaxCascades; i++)
            {
                data.casters[i] = default;
                if (!anyCasters || i >= cascades)
                    continue;
                data.casters[i] = renderGraph.CreateShadowRendererList(ref settings);
                builder.UseRendererList(data.casters[i]);
            }

            var descriptor = new RenderTextureDescriptor(width, height, GraphicsFormat.None,
                GraphicsFormatUtility.GetDepthStencilFormat(16, 0))
            {
                shadowSamplingMode = ShadowSamplingMode.CompareDepths,
            };
            var desc = new TextureDesc(descriptor)
            {
                name = "_SunShadowmapTexture",
                clearBuffer = true,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            TextureHandle map = renderGraph.CreateTexture(desc);
            builder.SetRenderAttachmentDepth(map, AccessFlags.Write);
            builder.SetGlobalTextureAfterPass(map, ShadowmapId);
            builder.AllowGlobalStateModification(true);
            builder.AllowPassCulling(false);
            resourceData.mainShadowsTexture = map;

            builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) => Execute(d, ctx.cmd));
        }

        static void Execute(PassData d, RasterCommandBuffer cmd)
        {
            cmd.SetGlobalVector(LightDirectionId, new Vector4(d.lightDirection.x, d.lightDirection.y, d.lightDirection.z, 0f));
            cmd.SetGlobalVector(LightPositionId, new Vector4(d.lightPosition.x, d.lightPosition.y, d.lightPosition.z, 1f));
            cmd.SetKeyword(CastingPunctual, false);
            for (int i = 0; i < d.cascades; i++)
            {
                ref ShadowSliceData s = ref d.slices[i];
                cmd.SetGlobalVector(ShadowBiasId, d.biases[i]);
                cmd.SetGlobalDepthBias(1f, 2.5f);
                cmd.SetViewport(new Rect(s.offsetX, s.offsetY, s.resolution, s.resolution));
                cmd.SetViewProjectionMatrices(s.viewMatrix, s.projectionMatrix);
                if (d.casters[i].IsValid()) cmd.DrawRendererList(d.casters[i]);
                cmd.SetGlobalDepthBias(0f, 0f);
            }
            // Later passes in this frame expect the camera's matrices; the camera setup pass already ran.
            cmd.SetViewProjectionMatrices(d.cameraView, d.cameraProjection);

            cmd.SetKeyword(MainLightShadows, d.cascades == 1);
            cmd.SetKeyword(MainLightShadowCascades, d.cascades > 1);
            cmd.SetKeyword(MainLightShadowScreen, false);
            cmd.SetKeyword(SoftShadows, d.soft);
            cmd.SetKeyword(SoftShadowsLow, false);
            cmd.SetKeyword(SoftShadowsMedium, false);
            cmd.SetKeyword(SoftShadowsHigh, false);

            cmd.SetGlobalMatrixArray(WorldToShadowId, d.worldToShadow);
            cmd.SetGlobalVector(ShadowParamsId, d.shadowParams);
            if (d.cascades > 1)
            {
                for (int i = 0; i < MaxCascades; i++) cmd.SetGlobalVector(SplitSphereIds[i], d.spheres[i]);
                cmd.SetGlobalVector(SplitRadiiId, new Vector4(
                    d.spheres[0].w * d.spheres[0].w, d.spheres[1].w * d.spheres[1].w,
                    d.spheres[2].w * d.spheres[2].w, d.spheres[3].w * d.spheres[3].w));
            }
            cmd.SetGlobalVector(Offset0Id, d.offset0);
            cmd.SetGlobalVector(Offset1Id, d.offset1);
            cmd.SetGlobalVector(ShadowmapSizeId, d.mapSize);
        }

        static Matrix4x4 ShadowTransform(Matrix4x4 proj, Matrix4x4 view)
        {
            if (SystemInfo.usesReversedZBuffer)
            {
                proj.m20 = -proj.m20; proj.m21 = -proj.m21; proj.m22 = -proj.m22; proj.m23 = -proj.m23;
            }
            var scaleBias = Matrix4x4.identity;
            scaleBias.m00 = 0.5f; scaleBias.m11 = 0.5f; scaleBias.m22 = 0.5f;
            scaleBias.m03 = 0.5f; scaleBias.m13 = 0.5f; scaleBias.m23 = 0.5f;
            return scaleBias * proj * view;
        }

        // Copies of URP's internal ShadowUtils.SoftShadowQualityToShaderProperty and GetScaleAndBiasForLinearDistanceFade.
        static float SoftQuality(Light light)
        {
            var quality = PipelineSoftQuality();
            if (light.TryGetComponent(out UniversalAdditionalLightData extra) && extra.softShadowQuality != SoftShadowQuality.UsePipelineSettings)
                quality = extra.softShadowQuality;
            return Mathf.Max((int)quality, (int)SoftShadowQuality.Low);
        }

        static System.Reflection.PropertyInfo softQualityProperty;

        // URP keeps the asset's soft shadow quality internal.
        static SoftShadowQuality PipelineSoftQuality()
        {
            var asset = UniversalRenderPipeline.asset;
            if (asset == null) return SoftShadowQuality.Medium;
            softQualityProperty ??= typeof(UniversalRenderPipelineAsset).GetProperty("softShadowQuality",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            return softQualityProperty != null ? (SoftShadowQuality)softQualityProperty.GetValue(asset) : SoftShadowQuality.Medium;
        }

        static void FadeScaleBias(float fadeDistance, float border, out float scale, out float bias)
        {
            if (border < 0.0001f)
            {
                scale = 1000f;
                bias = -fadeDistance * 1000f;
                return;
            }
            border = 1 - border;
            border *= border;
            float fadeNear = border * fadeDistance;
            scale = 1f / (fadeDistance - fadeNear);
            bias = -fadeNear / (fadeDistance - fadeNear);
        }
    }
}
