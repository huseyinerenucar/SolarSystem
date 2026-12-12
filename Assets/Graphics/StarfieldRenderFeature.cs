using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.RenderGraphModule;

/// <summary>
/// Draws the point stars after the skybox, depth-tested against the opaque scene so
/// planets and terrain hide them. Their brightness follows the camera exposure.
/// </summary>
public class StarfieldRenderFeature : ScriptableRendererFeature
{
    private StarfieldRenderPass starfieldPass;

    public override void Create()
    {
        starfieldPass = new StarfieldRenderPass
        {
            renderPassEvent = RenderPassEvent.AfterRenderingSkybox
        };
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        if (StarFieldRenderer.Instances.Count == 0)
            return;

        renderer.EnqueuePass(starfieldPass);
    }

    class StarfieldRenderPass : ScriptableRenderPass
    {
        private class PassData { }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resourceData = frameData.Get<UniversalResourceData>();
            if (resourceData.isActiveTargetBackBuffer) return;


            using (var builder = renderGraph.AddRasterRenderPass<PassData>("Starfield", out var passData))
            {
                builder.AllowPassCulling(false);
                builder.SetRenderAttachment(resourceData.activeColorTexture, 0, AccessFlags.ReadWrite);
                builder.SetRenderAttachmentDepth(resourceData.activeDepthTexture, AccessFlags.Read);

                builder.SetRenderFunc<PassData>((data, ctx) =>
                {
                    foreach (var starfield in StarFieldRenderer.Instances)
                    {
                        if (starfield.StarMesh != null && starfield.StarMaterial != null)
                        {
                            // Positions are directions at infinity: the model matrix only turns
                            // them from world into scene axes.
                            ctx.cmd.DrawMesh(starfield.StarMesh, StarFieldRenderer.SkyRotation, starfield.StarMaterial, 0, 0);
                        }
                    }
                });
            }
        }
    }
}
