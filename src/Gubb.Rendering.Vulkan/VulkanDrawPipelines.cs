using System.Numerics;
using Silk.NET.Vulkan;

namespace Gubb.Rendering.Vulkan;

internal sealed unsafe class VulkanDrawPipelines : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly RenderPass _renderPass;
    private readonly DescriptorSetLayout _atlasLayout;

    internal VulkanDrawPipelines(Vk vk, Device device, RenderPass renderPass, DescriptorSetLayout atlasLayout)
    {
        _vk = vk;
        _device = device;
        _renderPass = renderPass;
        _atlasLayout = atlasLayout;
        try
        {
            Create();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal PipelineLayout PipelineLayout { get; private set; }
    internal Pipeline RectanglePipeline { get; private set; }
    internal Pipeline GlyphPipeline { get; private set; }

    private void Create()
    {
        var pushConstants = new PushConstantRange(ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
            0, (uint)sizeof(VulkanPaintResources.RectangleConstants));
        DescriptorSetLayout atlasLayout = _atlasLayout;
        var layout = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &atlasLayout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &pushConstants
        };
        Result layoutResult = _vk.CreatePipelineLayout(_device, &layout, null, out PipelineLayout pipelineLayout);
        PipelineLayout = pipelineLayout;
        VulkanRenderer.Check(layoutResult, "create rectangle pipeline layout");

        ShaderModule vertex = default;
        ShaderModule glyphVertex = default;
        ShaderModule fragment = default;
        try
        {
            vertex = LoadShader("rectangle.vert.spv");
            glyphVertex = LoadShader("glyph.vert.spv");
            fragment = LoadShader("rectangle.frag.spv");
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
            var input = new PipelineVertexInputStateCreateInfo { SType = StructureType.PipelineVertexInputStateCreateInfo };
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
            var rasterization = new PipelineRasterizationStateCreateInfo
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo,
                PolygonMode = PolygonMode.Fill,
                CullMode = CullModeFlags.None,
                FrontFace = FrontFace.CounterClockwise,
                LineWidth = 1
            };
            var multisampling = new PipelineMultisampleStateCreateInfo
            {
                SType = StructureType.PipelineMultisampleStateCreateInfo,
                RasterizationSamples = SampleCountFlags.Count1Bit
            };
            var blendAttachment = new PipelineColorBlendAttachmentState
            {
                BlendEnable = true,
                SrcColorBlendFactor = BlendFactor.SrcAlpha,
                DstColorBlendFactor = BlendFactor.OneMinusSrcAlpha,
                ColorBlendOp = BlendOp.Add,
                SrcAlphaBlendFactor = BlendFactor.One,
                DstAlphaBlendFactor = BlendFactor.OneMinusSrcAlpha,
                AlphaBlendOp = BlendOp.Add,
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit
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
            var pipeline = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                StageCount = 2,
                PStages = stages,
                PVertexInputState = &input,
                PInputAssemblyState = &assembly,
                PViewportState = &viewport,
                PRasterizationState = &rasterization,
                PMultisampleState = &multisampling,
                PColorBlendState = &blend,
                PDynamicState = &dynamic,
                Layout = PipelineLayout,
                RenderPass = _renderPass,
                Subpass = 0,
                BasePipelineIndex = -1
            };
            Result rectangleResult = _vk.CreateGraphicsPipelines(_device, default, 1, &pipeline, null, out Pipeline rectanglePipeline);
            RectanglePipeline = rectanglePipeline;
            VulkanRenderer.Check(rectangleResult, "create rectangle graphics pipeline");

            var binding = new VertexInputBindingDescription
            {
                Binding = 0,
                Stride = (uint)(sizeof(Vector4) * 4),
                InputRate = VertexInputRate.Instance
            };
            VertexInputAttributeDescription* attributes = stackalloc VertexInputAttributeDescription[4];
            attributes[0] = new() { Location = 0, Binding = 0, Format = Format.R32G32B32A32Sfloat, Offset = 0 };
            attributes[1] = new() { Location = 1, Binding = 0, Format = Format.R32G32B32A32Sfloat, Offset = 16 };
            attributes[2] = new() { Location = 2, Binding = 0, Format = Format.R32G32B32A32Sfloat, Offset = 32 };
            attributes[3] = new() { Location = 3, Binding = 0, Format = Format.R32G32B32A32Sfloat, Offset = 48 };
            input = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = 1,
                PVertexBindingDescriptions = &binding,
                VertexAttributeDescriptionCount = 4,
                PVertexAttributeDescriptions = attributes
            };
            stages[0].Module = glyphVertex;
            Result glyphResult = _vk.CreateGraphicsPipelines(_device, default, 1, &pipeline, null, out Pipeline glyphPipeline);
            GlyphPipeline = glyphPipeline;
            VulkanRenderer.Check(glyphResult, "create prepared glyph graphics pipeline");
        }
        finally
        {
            if (fragment.Handle != 0) _vk.DestroyShaderModule(_device, fragment, null);
            if (glyphVertex.Handle != 0) _vk.DestroyShaderModule(_device, glyphVertex, null);
            if (vertex.Handle != 0) _vk.DestroyShaderModule(_device, vertex, null);
        }
    }

    private ShaderModule LoadShader(string name)
    {
        using Stream stream = typeof(VulkanRenderer).Assembly.GetManifestResourceStream($"Gubb.Rendering.Vulkan.{name}")
            ?? throw new InvalidOperationException($"The compiled shader resource {name} is missing.");
        if (stream.Length == 0 || stream.Length % sizeof(uint) != 0)
            throw new InvalidOperationException($"The compiled shader resource {name} has an invalid byte length.");
        var words = new uint[checked((int)stream.Length / sizeof(uint))];
        stream.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(words.AsSpan()));
        fixed (uint* code = words)
        {
            var create = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)stream.Length,
                PCode = code
            };
            VulkanRenderer.Check(_vk.CreateShaderModule(_device, &create, null, out ShaderModule shader), $"create shader {name}");
            return shader;
        }
    }

    public void Dispose()
    {
        if (RectanglePipeline.Handle != 0) _vk.DestroyPipeline(_device, RectanglePipeline, null);
        RectanglePipeline = default;
        if (GlyphPipeline.Handle != 0) _vk.DestroyPipeline(_device, GlyphPipeline, null);
        GlyphPipeline = default;
        if (PipelineLayout.Handle != 0) _vk.DestroyPipelineLayout(_device, PipelineLayout, null);
        PipelineLayout = default;
    }
}
