using System.Diagnostics;
using Gubb.Controls;
using Gubb.Hosting.Vulkan;
using Gubb.Styling;
using Silk.NET.Vulkan;

namespace Gubb.Playground.Shared;

internal sealed class HostedVulkanSample
{
    private readonly TriangleResources _triangle = new();
    private readonly Rectangle _overlay = new() { Colour = new RgbColor(40, 100, 180) };

    internal Label Label { get; } = new() { Text = "Gubb controls over a hosted Vulkan triangle", FontSize = 18 };
    internal HostedVulkanControl VulkanControl { get; }

    internal IReadOnlyList<ControlPlacement> InitialPlacements => Layout(new LogicalBounds(0, 0, 800, 500));

    internal HostedVulkanSample()
    {
        VulkanControl = new HostedVulkanControl(_triangle.Create, _triangle.Draw, _triangle.Release)
        { ContinuousRendering = true };
    }

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport)
    {
        const double margin = 24;
        double hostedWidth = Math.Max(480, viewport.Width - margin * 2);
        double hostedHeight = Math.Max(320, viewport.Height - margin * 2);
        double labelWidth = Math.Max(0, viewport.Width - 40 - margin);

        // The triangle may extend past a narrow viewport; Gubb clips it before drawing later controls.
        return
        [
            new ControlPlacement(VulkanControl, new LogicalBounds(margin, margin, hostedWidth, hostedHeight)),
            new ControlPlacement(_overlay, new LogicalBounds(40, 104, 160, 96)),
            new ControlPlacement(Label, new LogicalBounds(40, 40, labelWidth, 44))
        ];
    }

    internal sealed unsafe class TriangleResources
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private PipelineBundle _bundle;

        internal void Create(VulkanResourceContext resources)
        {
            Create(resources.Api, resources.Device, resources.RenderPass);
        }

        internal void Create(Vk vk, Device device, RenderPass renderPass)
        {
            if (_bundle.Pipeline.Handle != 0 || _bundle.Layout.Handle != 0)
                throw new InvalidOperationException("The hosted triangle pipeline has already been created.");

            ShaderModule vertex = default, fragment = default;
            PipelineLayout layout = default;
            Pipeline pipeline = default;
            try
            {
                vertex = LoadShader(vk, device, "hosted-triangle.vert.spv");
                fragment = LoadShader(vk, device, "hosted-triangle.frag.spv");

                var pushRange = new PushConstantRange(ShaderStageFlags.VertexBit, 0, sizeof(float) * 2);
                var layoutInfo = new PipelineLayoutCreateInfo
                {
                    SType = StructureType.PipelineLayoutCreateInfo,
                    PushConstantRangeCount = 1,
                    PPushConstantRanges = &pushRange
                };
                Ensure(vk.CreatePipelineLayout(device, &layoutInfo, null, out layout), "create hosted triangle pipeline layout");

                byte* entry = stackalloc byte[] { (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0 };
                PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[2];
                stages[0] = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.VertexBit,
                    Module = vertex,
                    PName = entry
                };
                stages[1] = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.FragmentBit,
                    Module = fragment,
                    PName = entry
                };
                var vertexInput = new PipelineVertexInputStateCreateInfo
                {
                    SType = StructureType.PipelineVertexInputStateCreateInfo
                };
                var assembly = new PipelineInputAssemblyStateCreateInfo
                {
                    SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                    Topology = PrimitiveTopology.TriangleList
                };
                var viewport = new PipelineViewportStateCreateInfo
                {
                    SType = StructureType.PipelineViewportStateCreateInfo,
                    ViewportCount = 1,
                    ScissorCount = 1
                };
                var raster = new PipelineRasterizationStateCreateInfo
                {
                    SType = StructureType.PipelineRasterizationStateCreateInfo,
                    PolygonMode = PolygonMode.Fill,
                    CullMode = CullModeFlags.None,
                    FrontFace = FrontFace.CounterClockwise,
                    LineWidth = 1
                };
                var multisample = new PipelineMultisampleStateCreateInfo
                {
                    SType = StructureType.PipelineMultisampleStateCreateInfo,
                    RasterizationSamples = SampleCountFlags.Count1Bit
                };
                var blendAttachment = new PipelineColorBlendAttachmentState
                {
                    BlendEnable = false,
                    ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit |
                        ColorComponentFlags.BBit | ColorComponentFlags.ABit
                };
                var blend = new PipelineColorBlendStateCreateInfo
                {
                    SType = StructureType.PipelineColorBlendStateCreateInfo,
                    AttachmentCount = 1,
                    PAttachments = &blendAttachment
                };
                DynamicState* dynamicStates = stackalloc DynamicState[] { DynamicState.Viewport, DynamicState.Scissor };
                var dynamic = new PipelineDynamicStateCreateInfo
                {
                    SType = StructureType.PipelineDynamicStateCreateInfo,
                    DynamicStateCount = 2,
                    PDynamicStates = dynamicStates
                };
                var pipelineInfo = new GraphicsPipelineCreateInfo
                {
                    SType = StructureType.GraphicsPipelineCreateInfo,
                    StageCount = 2,
                    PStages = stages,
                    PVertexInputState = &vertexInput,
                    PInputAssemblyState = &assembly,
                    PViewportState = &viewport,
                    PRasterizationState = &raster,
                    PMultisampleState = &multisample,
                    PColorBlendState = &blend,
                    PDynamicState = &dynamic,
                    Layout = layout,
                    RenderPass = renderPass,
                    Subpass = 0,
                    BasePipelineIndex = -1
                };
                Ensure(vk.CreateGraphicsPipelines(device, default, 1, &pipelineInfo, null, out pipeline),
                    "create hosted triangle graphics pipeline");

                _bundle = new PipelineBundle(layout, pipeline);
                layout = default;
                pipeline = default;
            }
            finally
            {
                if (fragment.Handle != 0) vk.DestroyShaderModule(device, fragment, null);
                if (vertex.Handle != 0) vk.DestroyShaderModule(device, vertex, null);
                if (pipeline.Handle != 0) vk.DestroyPipeline(device, pipeline, null);
                if (layout.Handle != 0) vk.DestroyPipelineLayout(device, layout, null);
            }
        }

        internal void Draw(VulkanDrawContext context)
        {
            Vk vk = context.Resources.Api; CommandBuffer commandBuffer = context.CommandBuffer;
            Rect2D visiblePixelBounds = context.Scissor;
            if (context.Viewport.Width <= 0 || context.Viewport.Height <= 0 ||
                visiblePixelBounds.Extent.Width == 0 || visiblePixelBounds.Extent.Height == 0)
                return;

            Draw(vk, commandBuffer, context.Viewport.Height > 0 ? context.Viewport.Width / context.Viewport.Height : 1);
        }

        internal void Draw(Vk vk, CommandBuffer commandBuffer, double aspect)
        {
            PipelineBundle bundle = _bundle;
            if (bundle.Pipeline.Handle == 0 || bundle.Layout.Handle == 0)
                throw new InvalidOperationException("The hosted triangle pipeline has not been created.");
            float* constants = stackalloc float[2];
            constants[0] = (float)(_clock.Elapsed.TotalSeconds * 0.7);
            constants[1] = (float)aspect;
            vk.CmdBindPipeline(commandBuffer, PipelineBindPoint.Graphics, bundle.Pipeline);
            vk.CmdPushConstants(commandBuffer, bundle.Layout, ShaderStageFlags.VertexBit, 0,
                sizeof(float) * 2, constants);
            vk.CmdDraw(commandBuffer, 3, 1, 0, 0);
        }

        internal void Release(VulkanReleaseContext context)
        {
            Release(context.Resources.Api, context.Resources.Device);
        }

        internal void Release(Vk vk, Device device)
        {
            PipelineBundle bundle = _bundle;
            _bundle = default;
            if (bundle.Pipeline.Handle != 0) vk.DestroyPipeline(device, bundle.Pipeline, null);
            if (bundle.Layout.Handle != 0) vk.DestroyPipelineLayout(device, bundle.Layout, null);
        }

        private static ShaderModule LoadShader(Vk vk, Device device, string name)
        {
            string resourceName = $"Gubb.Playground.HostedVulkan.{name}";
            using Stream stream = typeof(HostedVulkanSample).Assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"The compiled shader resource {resourceName} is missing.");
            if (stream.Length == 0 || stream.Length % sizeof(uint) != 0)
                throw new InvalidOperationException($"The compiled shader resource {resourceName} has an invalid byte length.");

            var code = new uint[checked((int)(stream.Length / sizeof(uint)))];
            stream.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(code.AsSpan()));
            fixed (uint* pointer = code)
            {
                var create = new ShaderModuleCreateInfo
                {
                    SType = StructureType.ShaderModuleCreateInfo,
                    CodeSize = (nuint)stream.Length,
                    PCode = pointer
                };
                Ensure(vk.CreateShaderModule(device, &create, null, out ShaderModule shader), $"create shader {name}");
                return shader;
            }
        }

        private static void Ensure(Result result, string operation)
        {
            if (result != Result.Success)
                throw new InvalidOperationException($"Vulkan failed to {operation}: {result}.");
        }

        private readonly record struct PipelineBundle(PipelineLayout Layout, Pipeline Pipeline);
    }
}
