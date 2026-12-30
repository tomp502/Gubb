using System.Numerics;
using System.Runtime.InteropServices;
using Gubb.Assets;
using Gubb.Contracts.Hosting;
using DisplayTransform = Gubb.Controls.DisplayTransform;
using LogicalBounds = Gubb.Controls.LogicalBounds;
using Gubb.Drawing;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.Rendering.Text;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Gubb.Rendering.Vulkan;

internal sealed unsafe partial class VulkanPaintResources
{
    private const int GlyphInstanceCapacity = 16_384;
    private const float LinearGradientMode = 5;
    private const float RadialGradientMode = 6;
    private const float RoundedLinearGradientMode = 7;
    private const float RoundedRadialGradientMode = 8;

    private static Vector4 ToTint(RgbaColor colour) => new(colour.R / 255f, colour.G / 255f,
        colour.B / 255f, colour.A / 255f);

    private readonly Vk _vk;
    private Device _device;
    private PhysicalDevice _physicalDevice;
    private CommandBuffer _recordingCommandBuffer;
    private Extent2D _recordingExtent;
    private Extent2D _recordingTargetExtent;
    private PipelineLayout _recordingPipelineLayout;
    private PipelineLayout _recordingBackdropPipelineLayout;
    private Pipeline _recordingRectanglePipeline;
    private Pipeline _recordingGlyphPipeline;
    private bool _collectFrameMetrics;
    private RoundedBoxContour? _activeRoundedClip;
    private DisplayTransform _activeDisplayTransform = DisplayTransform.Identity;
    private float _recordingOriginX;
    private float _recordingOriginY;
    private PixelBounds? _recordingClipBounds;
    private int _frameDrawCommands;
    private int _framePreparedGlyphQuads;
    private readonly string _traceOwner;
    private readonly List<StagingPair> _recordedStaging = [];
    private readonly List<StagingPair> _submittedStaging = [];
    private readonly VulkanRasterTextureCache<DecodedRasterImage, VulkanImageTexture> _rasterCache = new();
    private long _atlasGeneration;

    private readonly record struct StagingPair(Buffer Buffer, DeviceMemory Memory, ulong Bytes,
        VulkanImageTexture? Texture, long AtlasGeneration);

    internal ITextProvider? TextProvider => _textProvider;
    internal ITextProvider? EditorTextProvider => _editorTextProvider;
    internal DescriptorSetLayout AtlasSetLayout => _atlasSetLayout;
    internal DescriptorSetLayout BackdropSetLayout => _backdropSetLayout;

    internal VulkanPaintResources(Vk vk, ITextProvider? textProvider, ITextProvider? editorTextProvider,
        bool borrowed = false)
    {
        _vk = vk;
        _textProvider = textProvider;
        _editorTextProvider = editorTextProvider;
        _traceOwner = borrowed ? "borrowed" : "ordinary";
        _wasImageUploadRecorded = _recordedImageUploads.Contains;
    }

    internal void InitializeDeviceResources(PhysicalDevice physicalDevice, Device device, uint maximumDimension)
    {
        _physicalDevice = physicalDevice;
        _device = device;
        InitializeTextResources(maximumDimension);
    }

    internal void BeginDrawing(CommandBuffer commandBuffer, Extent2D extent, VulkanDrawPipelines pipelines, bool collectMetrics)
    {
        // Discarded recordings leave their textures pending for the next recording.
        _recordedImageUploads.Clear();
        _recordingCommandBuffer = commandBuffer;
        _recordingExtent = extent;
        _recordingTargetExtent = extent;
        _recordingPipelineLayout = pipelines.PipelineLayout;
        _recordingBackdropPipelineLayout = pipelines.BackdropPipelineLayout;
        _recordingRectanglePipeline = pipelines.RectanglePipeline;
        _recordingGlyphPipeline = pipelines.GlyphPipeline;
        _recordingPremultipliedRectanglePipeline = pipelines.PremultipliedRectanglePipeline;
        _recordingBlurPipeline = pipelines.BlurPipeline;
        _recordingBackdropGroupPipeline = pipelines.BackdropGroupPipeline;
        _recordingShapeClipPipeline = pipelines.ShapeClipPipeline;
        _recordingShapeClipPipelineLayout = pipelines.ShapeClipPipelineLayout;
        _collectFrameMetrics = collectMetrics;
        _glyphInstanceCursor = 0;
    }

    internal void ResetDrawCounters()
    {
        _frameDrawCommands = 0;
        _framePreparedGlyphQuads = 0;
    }

    internal int FrameDrawCommands => _frameDrawCommands;
    internal int FramePreparedGlyphQuads => _framePreparedGlyphQuads;
    internal void Prepare(IReadOnlyList<VulkanDrawOperation> operations)
    {
        PrepareText(operations);
        PrepareImages(operations);
    }

    internal void RecordUploads()
    {
        _recordedStaging.Clear();
        _recordedStaging.EnsureCapacity(_pendingImageUploads.Count + (_atlasNeedsUpload ? 1 : 0));
        _submittedStaging.EnsureCapacity(_submittedStaging.Count + _pendingImageUploads.Count + (_atlasNeedsUpload ? 1 : 0));
        RecordAtlasUpload();
        RecordImageUploads();
        foreach (VulkanOpacityTarget target in _opacityTargets)
        {
            if (target.IsShapeMask)
                RecordImageUpload(target.Image, target.MaskStaging, target.Extent.Width, target.Extent.Height);
        }
        WriteStagingReceipt("record");
    }

    internal void SubmitRecordedUploads()
    {
        foreach (StagingPair pair in _recordedStaging)
        {
            _submittedStaging.Add(pair);
            if (pair.Texture is null && pair.AtlasGeneration == _atlasGeneration &&
                _atlasStaging.Handle == pair.Buffer.Handle && _atlasStagingMemory.Handle == pair.Memory.Handle)
                _atlasNeedsUpload = false;
        }
        _pendingImageUploads.RemoveAll(_wasImageUploadRecorded);
        _recordedStaging.Clear();
        _recordedImageUploads.Clear();
        DestroyEvictedTextures(_rasterCache.SubmitRecorded());
        WriteStagingReceipt("submitted");
    }

    internal void RetireCompletedUploads()
    {
        DestroyOpacityTargets();
        VulkanStagingTraceSource trace = VulkanStagingTraceSource.Log;
        bool traceEnabled = trace.IsEnabled();
        int completedRasterUploads = traceEnabled
            ? _submittedStaging.Count(pair => pair.Texture is not null)
            : 0;
        foreach (StagingPair pair in _submittedStaging)
            DestroyStagingPair(pair);
        bool hadCompletedRasterUploads = _submittedStaging.Any(pair => pair.Texture is not null);
        _submittedStaging.Clear();
        if (hadCompletedRasterUploads)
            DestroyEvictedTextures(_rasterCache.TrimSpares());
        if (traceEnabled) WriteStagingReceipt("completed", completedRasterUploads);
    }

    internal void TraceDiscardedUploads()
    {
        DiscardOpacityTargets();
        int recordedRasterUploads = _recordedImageUploads.Count;
        DestroyEvictedTextures(_rasterCache.DiscardRecording());
        _rasterCache.CopyPendingUploadsTo(_pendingImageUploads);
        _recordedImageUploads.Clear();
        _recordedStaging.Clear();
        WriteStagingReceipt("discarded", recordedRasterUploads: recordedRasterUploads);
    }
    internal void TraceUnknownSubmission() => WriteStagingReceipt("submit-unknown");
    internal void TraceDeviceLostSubmission() => WriteStagingReceipt("submit-device-lost");

    // The borrowed recorder's Completed release is caller-attested GPU completion.
    internal void CommitRecordedUploads()
    {
        SubmitRecordedUploads();
        RetireCompletedUploads();
    }

    private void WriteStagingReceipt(string checkpoint, int completedRasterUploads = 0, int? recordedRasterUploads = null)
    {
        VulkanStagingTraceSource trace = VulkanStagingTraceSource.Log;
        if (!trace.IsEnabled()) return;

        VulkanRasterTextureCache<DecodedRasterImage, VulkanImageTexture>.CacheTotals totals = _rasterCache.GetTotals();
        int livePairs = checked(_submittedStaging.Count + totals.UnsubmittedStagingEntries);
        ulong nativeAllocationBytes = 0;
        int submittedRasterUploads = 0;
        foreach (StagingPair pair in _submittedStaging)
        {
            nativeAllocationBytes = checked(nativeAllocationBytes + pair.Bytes);
            if (pair.Texture is not null) submittedRasterUploads++;
        }
        nativeAllocationBytes = checked(nativeAllocationBytes + (ulong)totals.UnsubmittedStagingBytes);
        if (_atlasNeedsUpload && _atlasStaging.Handle != 0)
        {
            livePairs++;
            nativeAllocationBytes = checked(nativeAllocationBytes + _atlasStagingMemorySize);
        }
        trace.Receipt(_traceOwner, checkpoint, livePairs, nativeAllocationBytes,
            recordedRasterUploads ?? _recordedImageUploads.Count, submittedRasterUploads, completedRasterUploads);
    }

    private void DestroyStagingPair(StagingPair pair)
    {
        if (pair.Buffer.Handle != 0) _vk.DestroyBuffer(_device, pair.Buffer, null);
        if (pair.Memory.Handle != 0) _vk.FreeMemory(_device, pair.Memory, null);
        if (pair.Texture is { } texture && texture.Staging.Handle == pair.Buffer.Handle &&
            texture.StagingMemory.Handle == pair.Memory.Handle)
        {
            texture.Staging = default;
            texture.StagingMemory = default;
            texture.StagingMemorySize = 0;
            _rasterCache.RetireStaging(texture, checked((long)pair.Bytes));
        }
        else if (pair.Texture is null && pair.AtlasGeneration == _atlasGeneration &&
            _atlasStaging.Handle == pair.Buffer.Handle && _atlasStagingMemory.Handle == pair.Memory.Handle)
        {
            _atlasStaging = default;
            _atlasStagingMemory = default;
            _atlasStagingMemorySize = 0;
        }
    }

    internal void BindDrawState()
    {
        _vk.CmdBindPipeline(_recordingCommandBuffer, PipelineBindPoint.Graphics, _recordingRectanglePipeline);
        var viewport = new Viewport(0, 0,
            _recordingTargetExtent.Width, _recordingTargetExtent.Height, 0, 1);
        _vk.CmdSetViewport(_recordingCommandBuffer, 0, 1, &viewport);
        DescriptorSet set = _atlasSet;
        _vk.CmdBindDescriptorSets(_recordingCommandBuffer, PipelineBindPoint.Graphics, _recordingPipelineLayout, 0, 1, &set, 0, null);
    }

    internal bool TryGetFramebufferRect(PixelBounds clip, out Rect2D rect)
    {
        if (_recordingClipBounds is { } recordingClip)
            clip = PixelBounds.Intersect(clip, recordingClip);
        double localLeft = clip.X - _recordingOriginX;
        double localTop = clip.Y - _recordingOriginY;
        int left = GetFramebufferPixelIndex(localLeft, _recordingTargetExtent.Width);
        int top = GetFramebufferPixelIndex(localTop, _recordingTargetExtent.Height);
        int right = GetFramebufferPixelIndex(localLeft + clip.Width, _recordingTargetExtent.Width);
        int bottom = GetFramebufferPixelIndex(localTop + clip.Height, _recordingTargetExtent.Height);
        if (right <= left || bottom <= top)
        {
            rect = default;
            return false;
        }
        rect = new Rect2D(new Offset2D(left, top), new Extent2D((uint)(right - left), (uint)(bottom - top)));
        return true;
    }

    internal static int GetFramebufferPixelIndex(double edge, uint targetExtent) =>
        (int)Math.Clamp(Math.Ceiling(edge - 0.5), 0, targetExtent);

    internal void RecordOperation(VulkanDrawOperation operation)
    {
        PixelBounds projectedClip = GetProjectedClip(operation);
        if (operation.RoundedClipBands is { } bands)
        {
            foreach (var band in bands)
            {
                var bandBounds = new PixelBounds((float)band.X, (float)band.Y, (float)band.Width, (float)band.Height);
                PixelBounds projectedBand = MapPixelBounds(bandBounds, operation.DisplayTransform);
                RecordOperationCore(operation, PixelBounds.Intersect(projectedClip, projectedBand), null);
            }

            return;
        }

        RecordOperationCore(operation, projectedClip, operation.RoundedClip);
    }

    private void RecordOperationCore(VulkanDrawOperation operation, PixelBounds clip, RoundedBoxContour? roundedClip)
    {
        if (!SetClip(clip, out _)) return;
        RoundedBoxContour? previousClip = _activeRoundedClip;
        DisplayTransform previousTransform = _activeDisplayTransform;
        _activeRoundedClip = roundedClip;
        _activeDisplayTransform = operation.DisplayTransform;
        try
        {
            if (operation.Kind == VulkanDrawKind.Fill)
                DrawQuad(operation.Bounds, ToTint(operation.Colour), default, false);
            else if (operation.PreparedLayout is { } layout)
                DrawPreparedText(operation, layout);
            else if (operation.Payload is VulkanRoundedBox rounded)
            {
                Vector4 background = rounded.Background is { } bg ? new(bg.R / 255f, bg.G / 255f, bg.B / 255f, bg.A / 255f) : default;
                Vector4 border = rounded.BorderColour is { } edge ? new(edge.R / 255f, edge.G / 255f, edge.B / 255f, rounded.BorderWidth) : default;
                Vector4 bottom = rounded.BottomBorderColour is { } bottomEdge ? new(bottomEdge.R / 255f, bottomEdge.G / 255f, bottomEdge.B / 255f, 1) : default;
                float? mode = rounded.Radius == 0 && rounded.BorderWidth > 0 && rounded.BorderColour.HasValue ? 2f : null;
                DrawQuad(operation.Bounds, background, border, false, rounded.Radius, bottom, mode);
            }
            else if (operation.Payload is VulkanImageDraw image)
            {
                if (!_rasterCache.TryGet(image.Source, out VulkanImageTexture texture))
                    throw new InvalidOperationException("The raster image was not retained by frame preparation.");
                DescriptorSet set = texture.DescriptorSet;
                _vk.CmdBindDescriptorSets(_recordingCommandBuffer, PipelineBindPoint.Graphics, _recordingPipelineLayout, 0, 1, &set, 0, null);
                DrawQuad(operation.Bounds, Vector4.One, new Vector4(0, 0, 1, 1), true, modeOverride: 3);
                DescriptorSet atlas = _atlasSet;
                _vk.CmdBindDescriptorSets(_recordingCommandBuffer, PipelineBindPoint.Graphics, _recordingPipelineLayout, 0, 1, &atlas, 0, null);
            }
            else if (operation.Payload is VulkanGradientDraw gradient)
            {
                DrawGradient(operation.Bounds, gradient.Paint);
            }
            else if (operation.Payload is VulkanText text)
                DrawTextLine(text.Text, text.FontSize, text.Colour, operation.Bounds, operation.Clip, showCaret: false, editable: false,
                    text.FontFamily, text.Alignment, text.Weight, text.VerticalCenter, italic: text.Italic, spacing: text.Spacing);
            else if (operation.Payload is VulkanPreparedInlineText inline)
                DrawPreparedInlineText(inline, operation.Bounds);
            else if (operation.Payload is VulkanEditableLine line)
                DrawTextLine(line.Text, line.FontSize, line.Colour, operation.Bounds, operation.Clip, line.ShowCaret, editable: true,
                    line.FontFamily, weight: line.Weight, caretColour: line.CaretColour ?? line.Colour, caretWidth: line.CaretWidth,
                    spacing: line.Spacing);
            else if (operation.Payload is VulkanTextEditor editor)
            {
                DrawTextEditor(editor, operation.Bounds, operation.Clip, CreateSourceScissor(operation.Clip));
            }
        }
        finally
        {
            _activeRoundedClip = previousClip;
            _activeDisplayTransform = previousTransform;
        }
    }

    internal void RecordCanvas(VulkanCanvasImageLease? lease, PixelBounds bounds, PixelBounds clip,
        DisplayTransform transform, RoundedBoxContour? roundedClip)
    {
        if (!SetClip(clip, out _) || bounds.IsEmpty) return;
        DisplayTransform previousTransform = _activeDisplayTransform;
        RoundedBoxContour? previousRoundedClip = _activeRoundedClip;
        _activeDisplayTransform = transform;
        _activeRoundedClip = roundedClip;
        try
        {
            if (lease is not { } image)
            {
                DrawQuad(bounds, new Vector4(0.08f, 0.08f, 0.08f, 1f), default, false);
                return;
            }

            int slot = image.Slot;
            if (!_canvasResourcesInitialized || (uint)slot >= (uint)_canvasSets.Length || image.View.Handle == 0)
                throw new InvalidOperationException("The Vulkan canvas image lease is invalid.");
            if (_canvasGenerations[slot] != image.Generation || _canvasViews[slot].Handle != image.View.Handle)
            {
                var imageInfo = new DescriptorImageInfo
                {
                    Sampler = _atlasSampler,
                    ImageView = image.View,
                    ImageLayout = ImageLayout.ShaderReadOnlyOptimal
                };
                var write = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = _canvasSets[slot],
                    DstBinding = 0,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    PImageInfo = &imageInfo
                };
                _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
                _canvasGenerations[slot] = image.Generation;
                _canvasViews[slot] = image.View;
            }

            DescriptorSet set = _canvasSets[slot];
            _vk.CmdBindDescriptorSets(_recordingCommandBuffer, PipelineBindPoint.Graphics,
                _recordingPipelineLayout, 0, 1, &set, 0, null);
            DrawQuad(bounds, Vector4.One, new Vector4(0, 0, 1, 1), true, modeOverride: 3);
            DescriptorSet atlas = _atlasSet;
            _vk.CmdBindDescriptorSets(_recordingCommandBuffer, PipelineBindPoint.Graphics,
                _recordingPipelineLayout, 0, 1, &atlas, 0, null);
        }
        finally
        {
            _activeDisplayTransform = previousTransform;
            _activeRoundedClip = previousRoundedClip;
        }
    }

    private void DrawQuad(PixelBounds bounds, Vector4 colour, Vector4 uv, bool textured, float radius = 0,
        Vector4 bottomBorder = default, float? modeOverride = null, PipelineLayout? pipelineLayout = null)
    {
        if (bounds.IsEmpty) return;
        RectangleConstants constants = CreateRectangleConstants(bounds, colour, uv, textured, radius, bottomBorder, modeOverride);
        IssueQuadDraw(constants, pipelineLayout);
    }

    private void IssueQuadDraw(RectangleConstants constants, PipelineLayout? pipelineLayout = null)
    {
        _vk.CmdPushConstants(_recordingCommandBuffer, pipelineLayout ?? _recordingPipelineLayout,
            ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
            0, (uint)sizeof(RectangleConstants), &constants);
        if (_collectFrameMetrics) _frameDrawCommands++;
        _vk.CmdDraw(_recordingCommandBuffer, 6, 1, 0, 0);
    }

    private void DrawGradient(PixelBounds bounds, GpuGradient paint)
    {
        if (bounds.IsEmpty) return;

        float mode;
        if (paint.IsRounded)
            mode = paint.IsRadial ? RoundedRadialGradientMode : RoundedLinearGradientMode;
        else
            mode = paint.IsRadial ? RadialGradientMode : LinearGradientMode;
        RectangleConstants constants = CreateRectangleConstants(bounds, paint.Colours, paint.Offsets,
            textured: false, radius: paint.StopCount, bottomBorder: paint.Geometry, modeOverride: mode);
        if (paint.IsRounded)
        {
            constants.ClipBounds = paint.RoundedBounds;
            constants.ClipTopRadii = new Vector4(paint.RoundedRadius, 0, 0, 0);
            constants.ClipBottomRadii = default;
        }
        IssueQuadDraw(constants);
    }

    private RectangleConstants CreateRectangleConstants(PixelBounds bounds, Vector4 colour, Vector4 uv,
        bool textured, float radius, Vector4 bottomBorder, float? modeOverride)
    {
        Vector4 clipBounds = new(0, 0, -1, 0), topRadii = default, bottomRadii = default;
        if (_activeRoundedClip is { } clip)
        {
            RoundedBoxContour projected = clip.Map(_activeDisplayTransform);
            clipBounds = new Vector4((float)projected.Bounds.X, (float)projected.Bounds.Y,
                (float)projected.Bounds.Width, (float)projected.Bounds.Height);
            topRadii = new Vector4((float)projected.TopLeft.Horizontal, (float)projected.TopLeft.Vertical,
                (float)projected.TopRight.Horizontal, (float)projected.TopRight.Vertical);
            bottomRadii = new Vector4((float)projected.BottomRight.Horizontal, (float)projected.BottomRight.Vertical,
                (float)projected.BottomLeft.Horizontal, (float)projected.BottomLeft.Vertical);
        }
        clipBounds.X -= _recordingOriginX;
        clipBounds.Y -= _recordingOriginY;
        double sourceOffsetX = (_activeDisplayTransform.TranslateX - _recordingOriginX) /
            _activeDisplayTransform.ScaleX;
        double sourceOffsetY = (_activeDisplayTransform.TranslateY - _recordingOriginY) /
            _activeDisplayTransform.ScaleY;
        return new RectangleConstants
        {
            Bounds = new Vector4((float)(bounds.X + sourceOffsetX), (float)(bounds.Y + sourceOffsetY),
                bounds.Width, bounds.Height), Colour = colour,
            Viewport = new Vector4((float)(_recordingTargetExtent.Width / _activeDisplayTransform.ScaleX),
                (float)(_recordingTargetExtent.Height / _activeDisplayTransform.ScaleY),
                modeOverride ?? (radius > 0 ? 2 : textured ? 1 : 0), radius),
            Texture = uv, BottomBorder = bottomBorder,
            ClipBounds = clipBounds, ClipTopRadii = topRadii, ClipBottomRadii = bottomRadii
        };
    }

    private void PushRoundedClipConstants()
    {
        RectangleConstants constants = CreateRectangleConstants(default, default, default,
            textured: false, radius: 0, default, modeOverride: 0);
        _vk.CmdPushConstants(_recordingCommandBuffer, _recordingPipelineLayout,
            ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
            0, (uint)sizeof(RectangleConstants), &constants);
    }

    private bool SetClip(PixelBounds clip, out Rect2D scissor)
    {
        if (!TryGetFramebufferRect(clip, out scissor)) return false;
        Rect2D rect = scissor;
        _vk.CmdSetScissor(_recordingCommandBuffer, 0, 1, &rect);
        return true;
    }

    private static Rect2D CreateSourceScissor(PixelBounds clip)
    {
        int left = checked((int)Math.Floor(clip.X));
        int top = checked((int)Math.Floor(clip.Y));
        int right = checked((int)Math.Ceiling(clip.X + clip.Width));
        int bottom = checked((int)Math.Ceiling(clip.Y + clip.Height));
        return new Rect2D(new Offset2D(left, top),
            new Extent2D((uint)Math.Max(0, right - left), (uint)Math.Max(0, bottom - top)));
    }

    internal static PixelBounds MapPixelBounds(PixelBounds bounds, DisplayTransform transform)
    {
        (double left, double right) = MapAxis(bounds.X, bounds.X + bounds.Width, transform.ScaleX, transform.TranslateX);
        (double top, double bottom) = MapAxis(bounds.Y, bounds.Y + bounds.Height, transform.ScaleY, transform.TranslateY);
        return new PixelBounds((float)left, (float)top, (float)(right - left), (float)(bottom - top));

        static (double Minimum, double Maximum) MapAxis(double first, double second, double scale, double translate)
        {
            double mappedFirst = first * scale + translate;
            double mappedSecond = second * scale + translate;
            return (Math.Min(mappedFirst, mappedSecond), Math.Max(mappedFirst, mappedSecond));
        }
    }

    internal static PixelBounds GetProjectedClip(VulkanDrawOperation operation)
    {
        PixelBounds projected = MapPixelBounds(operation.Clip, operation.DisplayTransform);
        return operation.ProjectedClip is { } hostClip
            ? PixelBounds.Intersect(projected, hostClip)
            : projected;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GlyphInstance(Vector4 bounds, Vector4 uv, Vector4 colour, Vector4 viewport)
    {
        internal Vector4 Bounds = bounds;
        internal Vector4 Uv = uv;
        internal Vector4 Colour = colour;
        internal Vector4 Viewport = viewport;
    }

    private readonly record struct ShapedTextRun(ShapedText Shape, PreparedTextLine? SpacedLine);

    private ITextProvider? _textProvider;
    private ITextProvider? _editorTextProvider;
    private TextAtlas? _textAtlas;
    private ITextProvider? _shapedRunProvider;
    private readonly Dictionary<TextKey, ShapedTextRun> _shapedRuns = [];
    private int _maxAtlasDimension;
    private DescriptorSetLayout _atlasSetLayout;
    private DescriptorSetLayout _backdropSetLayout;
    private DescriptorPool _atlasPool;
    private DescriptorSet _atlasSet;
    private Sampler _atlasSampler;
    private DescriptorPool _canvasPool;
    private DescriptorSet[] _canvasSets = new DescriptorSet[3];
    private ImageView[] _canvasViews = new ImageView[3];
    private long[] _canvasGenerations = new long[3];
    private bool _canvasResourcesInitialized;
    private Image _atlasImage;
    private DeviceMemory _atlasMemory;
    private ImageView _atlasView;
    private Buffer _atlasStaging;
    private DeviceMemory _atlasStagingMemory;
    private ulong _atlasStagingMemorySize;
    private bool _atlasNeedsUpload;
    private Buffer _glyphInstanceBuffer;
    private DeviceMemory _glyphInstanceMemory;
    private void* _glyphInstanceMapped;
    private int _glyphInstanceCursor;
    private readonly List<VulkanImageTexture> _pendingImageUploads = [];
    private readonly HashSet<VulkanImageTexture> _recordedImageUploads = new(ReferenceEqualityComparer.Instance);
    private readonly Predicate<VulkanImageTexture> _wasImageUploadRecorded;

    private sealed class VulkanImageTexture(DecodedRasterImage source)
    {
        internal DecodedRasterImage Source { get; } = source;
        internal Image Image;
        internal DeviceMemory Memory;
        internal ulong ImageMemorySize;
        internal ImageView View;
        internal Buffer Staging;
        internal DeviceMemory StagingMemory;
        internal ulong StagingMemorySize;
        internal DescriptorPool DescriptorPool;
        internal DescriptorSet DescriptorSet;
    }

    private void InitializeTextResources(uint maximumDimension)
    {
        _maxAtlasDimension = checked((int)maximumDimension);
        var binding = new DescriptorSetLayoutBinding(0, DescriptorType.CombinedImageSampler, 1, ShaderStageFlags.FragmentBit);
        var layout = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 1, PBindings = &binding
        };
        VulkanRenderer.Check(_vk.CreateDescriptorSetLayout(_device, &layout, null, out _atlasSetLayout), "create atlas descriptor layout");
        DescriptorSetLayoutBinding* backdropBindings = stackalloc DescriptorSetLayoutBinding[3];
        for (uint index = 0; index < 3; index++)
            backdropBindings[index] = new DescriptorSetLayoutBinding(index, DescriptorType.CombinedImageSampler,
                1, ShaderStageFlags.FragmentBit);
        var backdropLayout = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 3,
            PBindings = backdropBindings
        };
        VulkanRenderer.Check(_vk.CreateDescriptorSetLayout(_device, &backdropLayout, null, out _backdropSetLayout),
            "create backdrop group descriptor layout");
        var poolSize = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, 1);
        var pool = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PoolSizeCount = 1, PPoolSizes = &poolSize
        };
        VulkanRenderer.Check(_vk.CreateDescriptorPool(_device, &pool, null, out _atlasPool), "create atlas descriptor pool");
        DescriptorSetLayout setLayout = _atlasSetLayout;
        var allocation = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _atlasPool, DescriptorSetCount = 1, PSetLayouts = &setLayout
        };
        VulkanRenderer.Check(_vk.AllocateDescriptorSets(_device, &allocation, out _atlasSet), "allocate atlas descriptor");
        var sampler = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Nearest, MinFilter = Filter.Nearest,
            MipmapMode = SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge, AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge, MaxLod = 0
        };
        VulkanRenderer.Check(_vk.CreateSampler(_device, &sampler, null, out _atlasSampler), "create atlas sampler");
        InitializeGlyphInstanceBuffer();
    }

    internal void InitializeCanvasDescriptors()
    {
        if (_canvasResourcesInitialized) return;
        var poolSize = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, 3);
        var pool = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = 3,
            PoolSizeCount = 1,
            PPoolSizes = &poolSize
        };
        VulkanRenderer.Check(_vk.CreateDescriptorPool(_device, &pool, null, out _canvasPool), "create canvas descriptor pool");
        DescriptorSetLayout layout = _atlasSetLayout;
        DescriptorSetLayout* layouts = stackalloc DescriptorSetLayout[3] { layout, layout, layout };
        var allocation = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _canvasPool,
            DescriptorSetCount = 3,
            PSetLayouts = layouts
        };
        fixed (DescriptorSet* sets = _canvasSets)
            VulkanRenderer.Check(_vk.AllocateDescriptorSets(_device, &allocation, sets), "allocate canvas descriptor sets");
        _canvasResourcesInitialized = true;
    }

    private void InitializeGlyphInstanceBuffer()
    {
        var buffer = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = (ulong)GlyphInstanceCapacity * (ulong)sizeof(GlyphInstance),
            Usage = BufferUsageFlags.VertexBufferBit,
            SharingMode = SharingMode.Exclusive
        };
        VulkanRenderer.Check(_vk.CreateBuffer(_device, &buffer, null, out _glyphInstanceBuffer), "create prepared glyph instance buffer");
        _vk.GetBufferMemoryRequirements(_device, _glyphInstanceBuffer, out MemoryRequirements requirements);
        _glyphInstanceMemory = AllocateMemory(requirements, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        VulkanRenderer.Check(_vk.BindBufferMemory(_device, _glyphInstanceBuffer, _glyphInstanceMemory, 0), "bind prepared glyph instance buffer");
        void* mapped;
        VulkanRenderer.Check(_vk.MapMemory(_device, _glyphInstanceMemory, 0, buffer.Size, 0, &mapped), "map prepared glyph instance buffer");
        _glyphInstanceMapped = mapped;
    }

    private void PrepareText(IReadOnlyList<VulkanDrawOperation> operations)
    {
        var keys = new List<TextKey>();
        var keySet = new HashSet<TextKey>();
        List<VulkanEditableLine>? editableLines = null;
        var preparedGlyphs = new PreparedGlyphRequirements(_textAtlas);
        for (int operationIndex = 0; operationIndex < operations.Count; operationIndex++)
        {
            VulkanDrawOperation operation = operations[operationIndex];
            switch (operation)
            {
                case { Payload: VulkanText text }:
                    AddTextKey(TextKey.From(text));
                    break;
                case { Payload: VulkanEditableLine editable }:
                    (editableLines ??= []).Add(editable);
                    break;
                case { PreparedLayout: { } layout }:
                    preparedGlyphs.Visit(layout, operation.Scale);
                    break;
                case { Payload: VulkanPreparedInlineText inline }:
                    preparedGlyphs.Visit(inline.Layout, inline.Scale, inline);
                    break;
                case { Payload: VulkanTextEditor editor }:
                    preparedGlyphs.Visit(editor, operation.Bounds, operation.Clip);
                    break;
            }
        }
        if (editableLines is not null)
            foreach (VulkanEditableLine line in editableLines)
                AddTextKey(TextKey.From(line));

        if (keys.Count > 0 || preparedGlyphs.HasOtherGlyph)
            _textProvider ??= new HarfBuzzFreeTypeTextProvider();
        bool needsBundledFace = false;
        foreach (TextKey key in keys)
            if (HarfBuzzFreeTypeTextProvider.IsJetBrainsMonoFaceId(_textProvider!.ResolveFaceId(key.FontFamily, key.Weight)))
            {
                needsBundledFace = true;
                break;
            }
        if (needsBundledFace || preparedGlyphs.HasJetBrainsGlyph)
            _editorTextProvider ??= new HarfBuzzFreeTypeTextProvider(1, "Gubb.Rendering.Text.JetBrainsMonoNL-Regular.ttf");
        if (!ReferenceEquals(_shapedRunProvider, _textProvider))
        {
            _shapedRuns.Clear();
            _shapedRunProvider = _textProvider;
        }

        List<TextKey>? staleKeys = null;
        foreach (TextKey key in _shapedRuns.Keys)
            if (!keySet.Contains(key)) (staleKeys ??= []).Add(key);
        if (staleKeys is not null)
            foreach (TextKey staleKey in staleKeys) _shapedRuns.Remove(staleKey);
        foreach (TextKey key in keys)
            if (!_shapedRuns.ContainsKey(key))
            {
                ShapedText shaped = _textProvider!.Shape(key.Text, key.Size, key.FontFamily, key.Weight);
                PreparedTextLine? spacedLine = key.Spacing == default
                    ? null
                    : TextPreparation.ApplySpacing(shaped, key.Size / 64d, key.Spacing);
                _shapedRuns.Add(key, new ShapedTextRun(shaped, spacedLine));
            }

        bool atlasIncompatible = _textAtlas is null ||
            !ReferenceEquals(_textAtlas.Provider, _textProvider) ||
            !ReferenceEquals(_textAtlas.EditorProvider, _editorTextProvider) ||
            _textAtlas.MaximumDimension != _maxAtlasDimension;
        bool missingGlyph = preparedGlyphs.Missing || atlasIncompatible;
        if (!missingGlyph)
        {
            foreach (var pair in _shapedRuns)
            {
                foreach (ShapedGlyph glyph in pair.Value.Shape.Glyphs)
                    if (!_textAtlas!.Glyphs.ContainsKey(new GlyphKey(glyph.FaceId, glyph.Index, pair.Key.Size, pair.Key.Italic)))
                    {
                        missingGlyph = true;
                        break;
                    }
                if (missingGlyph) break;
            }
        }
        if (!missingGlyph && _atlasImage.Handle != 0) return;

        var requiredGlyphs = new TextAtlas.RequiredGlyphs(_textAtlas, _maxAtlasDimension, _textProvider,
            _editorTextProvider);

        foreach (var pair in _shapedRuns)
            foreach (ShapedGlyph glyph in pair.Value.Shape.Glyphs)
                requiredGlyphs.Add(new GlyphKey(glyph.FaceId, glyph.Index, pair.Key.Size, pair.Key.Italic));

        var rebuildingGlyphs = new PreparedGlyphRequirements(null, requiredGlyphs);
        // Preserve first occurrence order by source; atlas packing follows dictionary insertion order.
        for (int operationIndex = 0; operationIndex < operations.Count; operationIndex++)
        {
            VulkanDrawOperation operation = operations[operationIndex];
            if (operation.PreparedLayout is { } layout)
                rebuildingGlyphs.Visit(layout, operation.Scale);
        }

        for (int operationIndex = 0; operationIndex < operations.Count; operationIndex++)
            if (operations[operationIndex].Payload is VulkanPreparedInlineText inline)
                rebuildingGlyphs.Visit(inline.Layout, inline.Scale, inline);

        for (int operationIndex = 0; operationIndex < operations.Count; operationIndex++)
        {
            VulkanDrawOperation operation = operations[operationIndex];
            if (operation.Payload is VulkanTextEditor editor)
                rebuildingGlyphs.Visit(editor, operation.Bounds, operation.Clip);
        }

        TextAtlas atlas = requiredGlyphs.Build();
        byte[] pixels = atlas.PackPixels();
        DestroyAtlasImage();
        _textAtlas = atlas;
        _vk.GetPhysicalDeviceFormatProperties(_physicalDevice, Format.R8Unorm, out FormatProperties format);
        if ((format.OptimalTilingFeatures & FormatFeatureFlags.SampledImageBit) == 0)
            throw new NotSupportedException("This Vulkan device cannot sample R8 glyph coverage images.");
        var image = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo, ImageType = ImageType.Type2D, Format = Format.R8Unorm,
            Extent = new Extent3D((uint)atlas.Width, (uint)atlas.Height, 1), MipLevels = 1, ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit, Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
            SharingMode = SharingMode.Exclusive, InitialLayout = ImageLayout.Undefined
        };
        VulkanRenderer.Check(_vk.CreateImage(_device, &image, null, out _atlasImage), "create glyph atlas image");
        _atlasGeneration++;
        _vk.GetImageMemoryRequirements(_device, _atlasImage, out MemoryRequirements imageMemory);
        _atlasMemory = AllocateMemory(imageMemory, MemoryPropertyFlags.DeviceLocalBit);
        VulkanRenderer.Check(_vk.BindImageMemory(_device, _atlasImage, _atlasMemory, 0), "bind glyph atlas memory");
        var view = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo, Image = _atlasImage, ViewType = ImageViewType.Type2D,
            Format = Format.R8Unorm, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };
        VulkanRenderer.Check(_vk.CreateImageView(_device, &view, null, out _atlasView), "create glyph atlas view");
        var staging = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo, Size = (ulong)pixels.Length,
            Usage = BufferUsageFlags.TransferSrcBit, SharingMode = SharingMode.Exclusive
        };
        VulkanRenderer.Check(_vk.CreateBuffer(_device, &staging, null, out _atlasStaging), "create glyph upload buffer");
        _vk.GetBufferMemoryRequirements(_device, _atlasStaging, out MemoryRequirements stagingMemory);
        _atlasStagingMemory = AllocateMemory(stagingMemory, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        _atlasStagingMemorySize = stagingMemory.Size;
        VulkanRenderer.Check(_vk.BindBufferMemory(_device, _atlasStaging, _atlasStagingMemory, 0), "bind glyph upload memory");
        void* mapped;
        VulkanRenderer.Check(_vk.MapMemory(_device, _atlasStagingMemory, 0, (ulong)pixels.Length, 0, &mapped), "map glyph upload memory");
        try { pixels.CopyTo(new Span<byte>(mapped, pixels.Length)); }
        finally { _vk.UnmapMemory(_device, _atlasStagingMemory); }
        var descriptor = new DescriptorImageInfo(_atlasSampler, _atlasView, ImageLayout.ShaderReadOnlyOptimal);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstSet = _atlasSet, DstBinding = 0,
            DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &descriptor
        };
        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
        _atlasNeedsUpload = true;

        void AddTextKey(TextKey key)
        {
            if (keySet.Add(key)) keys.Add(key);
        }
    }

    private static bool IsVisibleInlineGlyph(VulkanPreparedInlineText text, PreparedGlyph glyph)
    {
        if ((uint)glyph.OwnerSlot >= (uint)text.Palette.Count)
            throw new InvalidOperationException("Prepared text refers to an invalid colour owner slot.");
        if ((uint)glyph.OwnerSlot >= (uint)text.VisibleOwners.Count)
            throw new InvalidOperationException("Prepared text refers to an invalid visibility owner slot.");
        return glyph.HasGlyph && text.VisibleOwners[glyph.OwnerSlot];
    }

    private static bool TryGetPreparedGlyphKey(PreparedGlyph glyph, float scale,
        VulkanPreparedInlineText? inline, out GlyphKey key)
    {
        bool shouldPrepare = inline is null ? glyph.HasGlyph : IsVisibleInlineGlyph(inline, glyph);
        if (!shouldPrepare)
        {
            key = default;
            return false;
        }

        key = new GlyphKey(glyph.FaceId, glyph.Index, PhysicalSize(glyph.LogicalFontSize, scale));
        return true;
    }

    internal struct PreparedGlyphRequirements
    {
        private readonly TextAtlas? _atlas;
        private readonly TextAtlas.RequiredGlyphs? _requiredGlyphs;
        internal PreparedGlyphRequirements(TextAtlas? atlas, TextAtlas.RequiredGlyphs? requiredGlyphs = null)
        {
            _atlas = atlas;
            _requiredGlyphs = requiredGlyphs;
        }
        internal bool Missing { get; private set; }
        internal bool HasJetBrainsGlyph { get; private set; }
        internal bool HasOtherGlyph { get; private set; }

        internal void Visit(PreparedTextLayout layout, float scale, VulkanPreparedInlineText? inline = null)
        {
            for (int lineIndex = 0; lineIndex < layout.Lines.Count; lineIndex++)
                foreach (PreparedGlyph glyph in layout.Lines[lineIndex].GlyphSpan)
                    if (TryGetPreparedGlyphKey(glyph, scale, inline, out GlyphKey key)) Visit(key);
        }

        internal void Visit(VulkanTextEditor editor, PixelBounds bounds, PixelBounds clip)
        {
            (int firstLine, int endLine) = VisibleEditorRows(editor, bounds, clip);
            int size = PhysicalSize(editor.Geometry.FontSize, editor.Scale);
            for (int lineIndex = firstLine; lineIndex < endLine; lineIndex++)
            {
                TextEditorLineGeometry line = editor.Geometry.Lines[lineIndex];
                var range = VisibleEditorGlyphRange(editor, line, bounds, clip);
                for (int glyphIndex = range.FirstGlyph; glyphIndex < range.EndGlyph; glyphIndex++)
                {
                    PreparedGlyph glyph = line.Glyphs[glyphIndex];
                    Visit(new GlyphKey(glyph.FaceId, glyph.Index, size));
                }
            }
        }

        private void Visit(GlyphKey key)
        {
            if (_requiredGlyphs is not null)
            {
                _requiredGlyphs.Add(key);
                return;
            }

            if (HarfBuzzFreeTypeTextProvider.IsJetBrainsMonoFaceId(key.FaceId)) HasJetBrainsGlyph = true;
            else HasOtherGlyph = true;

            if (!Missing && (_atlas is null || !_atlas.Glyphs.ContainsKey(key))) Missing = true;
        }
    }

    private void PrepareImages(IReadOnlyList<VulkanDrawOperation> operations)
    {
        _rasterCache.BeginCandidate();
        try
        {
            for (int index = 0; index < operations.Count; index++)
            {
                if (operations[index].Payload is not VulkanImageDraw image) continue;
                DecodedRasterImage source = image.Source;
                // New textures are registered at their actual operation position before LRU touch.
                if (!_rasterCache.TryGet(source, out _))
                {
                    _rasterCache.EnsureCapacity(checked(_rasterCache.Count + 1));
                    VulkanImageTexture texture = CreateImageTexture(source);
                    try
                    {
                        _rasterCache.Add(source, texture, checked((long)source.Width * source.Height * 4),
                            checked((long)texture.ImageMemorySize), checked((long)texture.StagingMemorySize));
                    }
                    catch
                    {
                        DestroyImageTexture(texture);
                        throw;
                    }
                }
                _rasterCache.TouchCandidate(source);
            }
            DestroyEvictedTextures(_rasterCache.FinishCandidate());
            int pendingCount = _rasterCache.PendingUploadCount;
            _pendingImageUploads.EnsureCapacity(pendingCount);
            _recordedImageUploads.EnsureCapacity(pendingCount);
            _rasterCache.CopyPendingUploadsTo(_pendingImageUploads);
        }
        catch
        {
            DestroyEvictedTextures(_rasterCache.DiscardRecording());
            _rasterCache.CopyPendingUploadsTo(_pendingImageUploads);
            throw;
        }
    }

    private VulkanImageTexture CreateImageTexture(DecodedRasterImage source)
    {
        if (source.Width > _maxAtlasDimension || source.Height > _maxAtlasDimension)
            throw new NotSupportedException("The raster image exceeds the Vulkan device image dimension limit.");
        _vk.GetPhysicalDeviceFormatProperties(_physicalDevice, Format.R8G8B8A8Unorm, out FormatProperties format);
        if ((format.OptimalTilingFeatures & FormatFeatureFlags.SampledImageBit) == 0)
            throw new NotSupportedException("This Vulkan device cannot sample RGBA8 UNORM images.");
        Result imageFormatResult = _vk.GetPhysicalDeviceImageFormatProperties(_physicalDevice,
            Format.R8G8B8A8Unorm, ImageType.Type2D, ImageTiling.Optimal,
            ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit, 0, out ImageFormatProperties imageFormat);
        if (imageFormatResult == Result.ErrorFormatNotSupported)
            throw new NotSupportedException("This Vulkan device cannot create the requested RGBA8 transfer-destination and sampled image.");
        VulkanRenderer.Check(imageFormatResult, "query RGBA8 image format support");
        if (source.Width > imageFormat.MaxExtent.Width || source.Height > imageFormat.MaxExtent.Height)
            throw new NotSupportedException("The raster image exceeds the Vulkan format's maximum image extent.");

        var texture = new VulkanImageTexture(source);
        try
        {
            var image = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo, ImageType = ImageType.Type2D, Format = Format.R8G8B8A8Unorm,
                Extent = new Extent3D((uint)source.Width, (uint)source.Height, 1), MipLevels = 1, ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit, Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
                SharingMode = SharingMode.Exclusive, InitialLayout = ImageLayout.Undefined
            };
            VulkanRenderer.Check(_vk.CreateImage(_device, &image, null, out texture.Image), "create raster image");
            _vk.GetImageMemoryRequirements(_device, texture.Image, out MemoryRequirements imageMemory);
            texture.ImageMemorySize = imageMemory.Size;
            texture.Memory = AllocateMemory(imageMemory, MemoryPropertyFlags.DeviceLocalBit);
            VulkanRenderer.Check(_vk.BindImageMemory(_device, texture.Image, texture.Memory, 0), "bind raster image memory");
            var view = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo, Image = texture.Image, ViewType = ImageViewType.Type2D,
                Format = Format.R8G8B8A8Unorm,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            VulkanRenderer.Check(_vk.CreateImageView(_device, &view, null, out texture.View), "create raster image view");
            int byteLength = checked(source.Width * source.Height * 4);
            var staging = new BufferCreateInfo
            {
                SType = StructureType.BufferCreateInfo, Size = (ulong)byteLength,
                Usage = BufferUsageFlags.TransferSrcBit, SharingMode = SharingMode.Exclusive
            };
            VulkanRenderer.Check(_vk.CreateBuffer(_device, &staging, null, out texture.Staging), "create raster upload buffer");
            _vk.GetBufferMemoryRequirements(_device, texture.Staging, out MemoryRequirements stagingMemory);
            texture.StagingMemory = AllocateMemory(stagingMemory,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            texture.StagingMemorySize = stagingMemory.Size;
            VulkanRenderer.Check(_vk.BindBufferMemory(_device, texture.Staging, texture.StagingMemory, 0), "bind raster upload memory");
            void* mapped;
            VulkanRenderer.Check(_vk.MapMemory(_device, texture.StagingMemory, 0, (ulong)byteLength, 0, &mapped), "map raster upload memory");
            try { source.RgbaPixels.CopyTo(new Span<byte>(mapped, byteLength)); }
            finally { _vk.UnmapMemory(_device, texture.StagingMemory); }

            var poolSize = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, 1);
            var pool = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1,
                PoolSizeCount = 1, PPoolSizes = &poolSize
            };
            VulkanRenderer.Check(_vk.CreateDescriptorPool(_device, &pool, null, out texture.DescriptorPool), "create raster descriptor pool");
            DescriptorSetLayout layout = _atlasSetLayout;
            var allocation = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = texture.DescriptorPool,
                DescriptorSetCount = 1, PSetLayouts = &layout
            };
            VulkanRenderer.Check(_vk.AllocateDescriptorSets(_device, &allocation, out texture.DescriptorSet), "allocate raster descriptor");
            var descriptor = new DescriptorImageInfo(_atlasSampler, texture.View, ImageLayout.ShaderReadOnlyOptimal);
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet, DstSet = texture.DescriptorSet, DstBinding = 0,
                DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &descriptor
            };
            _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
            return texture;
        }
        catch
        {
            DestroyImageTexture(texture);
            throw;
        }
    }

    private void RecordImageUploads()
    {
        foreach (VulkanImageTexture texture in _pendingImageUploads)
        {
            RecordImageUpload(texture.Image, texture.Staging, (uint)texture.Source.Width, (uint)texture.Source.Height);
            _recordedImageUploads.Add(texture);
            _rasterCache.MarkRecorded(texture);
            _recordedStaging.Add(new StagingPair(texture.Staging, texture.StagingMemory,
                texture.StagingMemorySize, texture, 0));
        }
    }

    private void DestroyImageTexture(VulkanImageTexture texture)
    {
        if (texture.DescriptorPool.Handle != 0)
        {
            _vk.DestroyDescriptorPool(_device, texture.DescriptorPool, null);
            texture.DescriptorPool = default;
            texture.DescriptorSet = default;
        }
        if (texture.View.Handle != 0)
        {
            _vk.DestroyImageView(_device, texture.View, null);
            texture.View = default;
        }
        if (texture.Image.Handle != 0)
        {
            _vk.DestroyImage(_device, texture.Image, null);
            texture.Image = default;
        }
        if (texture.Memory.Handle != 0)
        {
            _vk.FreeMemory(_device, texture.Memory, null);
            texture.Memory = default;
            texture.ImageMemorySize = 0;
        }
        if (texture.Staging.Handle != 0)
        {
            _vk.DestroyBuffer(_device, texture.Staging, null);
            texture.Staging = default;
        }
        if (texture.StagingMemory.Handle != 0)
        {
            _vk.FreeMemory(_device, texture.StagingMemory, null);
            texture.StagingMemory = default;
            texture.StagingMemorySize = 0;
        }
    }

    private void DestroyEvictedTextures(List<VulkanImageTexture> batch, bool rendererRetirement = false)
    {
        if (batch.Count == 0 && !rendererRetirement) return;

        var batchMembership = new HashSet<VulkanImageTexture>(batch, ReferenceEqualityComparer.Instance);
        foreach (StagingPair pair in _submittedStaging)
        {
            if (pair.Texture is not null && batchMembership.Contains(pair.Texture) && !rendererRetirement)
                throw new InvalidOperationException("A raster texture cannot be evicted while its submitted upload staging is retained.");
        }

        Predicate<VulkanImageTexture> removePending = batchMembership.Contains;
        Predicate<StagingPair> removeStaging = pair => pair.Texture is not null && batchMembership.Contains(pair.Texture);
        _rasterCache.RemoveEvictions(batch, clear: rendererRetirement);

        _pendingImageUploads.RemoveAll(removePending);
        for (int index = 0; index < batch.Count; index++)
            _recordedImageUploads.Remove(batch[index]);
        _recordedStaging.RemoveAll(removeStaging);
        if (rendererRetirement) _submittedStaging.RemoveAll(removeStaging);
        for (int index = 0; index < batch.Count; index++)
        {
            DestroyImageTexture(batch[index]);
        }
    }

    private void DestroyImageTextures()
    {
        DestroyEvictedTextures(_rasterCache.PrepareClear(), rendererRetirement: true);
        _pendingImageUploads.Clear();
        _recordedImageUploads.Clear();
    }

    private DeviceMemory AllocateMemory(MemoryRequirements requirements, MemoryPropertyFlags properties)
    {
        _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out PhysicalDeviceMemoryProperties memory);
        for (uint i = 0; i < memory.MemoryTypeCount; i++)
        {
            if ((requirements.MemoryTypeBits & (1u << (int)i)) == 0 ||
                (memory.MemoryTypes[(int)i].PropertyFlags & properties) != properties) continue;
            var allocation = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo, AllocationSize = requirements.Size, MemoryTypeIndex = i
            };
            VulkanRenderer.Check(_vk.AllocateMemory(_device, &allocation, null, out DeviceMemory result), "allocate device memory");
            return result;
        }
        throw new NotSupportedException($"No Vulkan memory type supplies glyph resource properties {properties}.");
    }

    private void RecordAtlasUpload()
    {
        if (!_atlasNeedsUpload) return;
        RecordImageUpload(_atlasImage, _atlasStaging, (uint)_textAtlas!.Width, (uint)_textAtlas.Height);
        _recordedStaging.Add(new StagingPair(_atlasStaging, _atlasStagingMemory,
            _atlasStagingMemorySize, null, _atlasGeneration));
    }

    private void RecordImageUpload(Image image, Buffer staging, uint width, uint height)
    {
        var barrier = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier, OldLayout = ImageLayout.Undefined,
            NewLayout = ImageLayout.TransferDstOptimal, DstAccessMask = AccessFlags.TransferWriteBit,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };
        _vk.CmdPipelineBarrier(_recordingCommandBuffer, PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.TransferBit,
            0, 0, null, 0, null, 1, &barrier);
        var copy = new BufferImageCopy
        {
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageExtent = new Extent3D(width, height, 1)
        };
        _vk.CmdCopyBufferToImage(_recordingCommandBuffer, staging, image, ImageLayout.TransferDstOptimal, 1, &copy);
        barrier.OldLayout = ImageLayout.TransferDstOptimal;
        barrier.NewLayout = ImageLayout.ShaderReadOnlyOptimal;
        barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
        barrier.DstAccessMask = AccessFlags.ShaderReadBit;
        _vk.CmdPipelineBarrier(_recordingCommandBuffer, PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit,
            0, 0, null, 0, null, 1, &barrier);
    }

    private void DrawPreparedText(VulkanDrawOperation text, PreparedTextLayout layout)
    {
        if (text.Colour.A == 0) return;

        int remaining = GlyphInstanceCapacity - _glyphInstanceCursor;
        GlyphInstance* destination = (GlyphInstance*)_glyphInstanceMapped + _glyphInstanceCursor;
        int written = 0;
        bool overflow = false;
        float scale = text.Scale;
        Vector4 colour = ToTint(text.Colour);
        for (int lineIndex = 0; lineIndex < layout.Lines.Count; lineIndex++)
        {
            PreparedTextLine line = layout.Lines[lineIndex];
            ReadOnlySpan<PreparedGlyph> glyphs = line.GlyphSpan;
            double x = text.Bounds.X + PreparedLineAlignmentOffset(text, line);
            double baseline = text.Bounds.Y + line.Baseline * scale;
            foreach (PreparedGlyph shaped in glyphs)
            {
                if (!shaped.HasGlyph)
                {
                    x += shaped.XAdvance * scale;
                    continue;
                }
                if (TryCreatePreparedGlyphInstance(scale, colour, shaped, x, baseline, out GlyphInstance instance))
                {
                    if (written == remaining)
                    {
                        overflow = true;
                        break;
                    }
                    destination[written++] = instance;
                }
                x += shaped.XAdvance * scale;
                baseline -= shaped.YAdvance * scale;
            }
            if (overflow) break;
        }

        if (written == 0 && !overflow)
        {
            return;
        }
        // The cursor is committed only when the complete label fits; an overflow tail is reusable.
        if (overflow || written == 1)
        {
            DrawPreparedTextQuads(text, layout, colour);
            return;
        }
        DrawPreparedGlyphInstances(written);
    }

    private bool TryCreatePreparedGlyphInstance(float scale, Vector4 colour, PreparedGlyph shaped,
        double x, double baseline, out GlyphInstance instance)
    {
        instance = default;
        AtlasGlyph glyph = _textAtlas!.Glyphs[new GlyphKey(shaped.FaceId, shaped.Index, PhysicalSize(shaped.LogicalFontSize, scale))];
        GlyphBitmap bitmap = glyph.Bitmap;
        if (bitmap.Width <= 0 || bitmap.Height <= 0) return false;

        var bounds = new PixelBounds((float)Math.Round(x + shaped.XOffset * scale + bitmap.Left),
            (float)Math.Round(baseline - shaped.YOffset * scale - bitmap.Top), bitmap.Width, bitmap.Height);
        if (bounds.IsEmpty) return false;
        var uv = new Vector4(glyph.X / (float)_textAtlas.Width, glyph.Y / (float)_textAtlas.Height,
            bitmap.Width / (float)_textAtlas.Width, bitmap.Height / (float)_textAtlas.Height);
        instance = new(new(bounds.X, bounds.Y, bounds.Width, bounds.Height), uv, colour,
            new((float)(_recordingTargetExtent.Width / _activeDisplayTransform.ScaleX),
                (float)(_recordingTargetExtent.Height / _activeDisplayTransform.ScaleY), 0, 0));
        instance.Bounds.X += (float)((_activeDisplayTransform.TranslateX - _recordingOriginX) /
            _activeDisplayTransform.ScaleX);
        instance.Bounds.Y += (float)((_activeDisplayTransform.TranslateY - _recordingOriginY) /
            _activeDisplayTransform.ScaleY);
        return true;
    }

    private void DrawPreparedGlyphInstances(int count)
    {
        PushRoundedClipConstants();
        _vk.CmdBindPipeline(_recordingCommandBuffer, PipelineBindPoint.Graphics, _recordingGlyphPipeline);
        Buffer buffer = _glyphInstanceBuffer;
        ulong offset = (ulong)_glyphInstanceCursor * (ulong)sizeof(GlyphInstance);
        _vk.CmdBindVertexBuffers(_recordingCommandBuffer, 0, 1, &buffer, &offset);
        if (_collectFrameMetrics)
        {
            _frameDrawCommands++;
            _framePreparedGlyphQuads += count;
        }
        _vk.CmdDraw(_recordingCommandBuffer, 6, (uint)count, 0, 0);
        _glyphInstanceCursor += count;
        _vk.CmdBindPipeline(_recordingCommandBuffer, PipelineBindPoint.Graphics, _recordingRectanglePipeline);
    }

    private void DrawPreparedTextQuads(VulkanDrawOperation text, PreparedTextLayout layout, Vector4 colour)
    {
        float scale = text.Scale;
        for (int lineIndex = 0; lineIndex < layout.Lines.Count; lineIndex++)
        {
            PreparedTextLine line = layout.Lines[lineIndex];
            ReadOnlySpan<PreparedGlyph> glyphs = line.GlyphSpan;
            double x = text.Bounds.X + PreparedLineAlignmentOffset(text, line);
            double baseline = text.Bounds.Y + line.Baseline * scale;
            foreach (PreparedGlyph shaped in glyphs)
            {
                if (!shaped.HasGlyph)
                {
                    x += shaped.XAdvance * scale;
                    continue;
                }
                AtlasGlyph glyph = _textAtlas!.Glyphs[new GlyphKey(shaped.FaceId, shaped.Index, PhysicalSize(shaped.LogicalFontSize, scale))];
                GlyphBitmap bitmap = glyph.Bitmap;
                if (bitmap.Width > 0 && bitmap.Height > 0)
                {
                    var bounds = new PixelBounds((float)Math.Round(x + shaped.XOffset * scale + bitmap.Left),
                        (float)Math.Round(baseline - shaped.YOffset * scale - bitmap.Top), bitmap.Width, bitmap.Height);
                    var uv = new Vector4(glyph.X / (float)_textAtlas.Width, glyph.Y / (float)_textAtlas.Height,
                        bitmap.Width / (float)_textAtlas.Width, bitmap.Height / (float)_textAtlas.Height);
                    if (!bounds.IsEmpty)
                    {
                        if (_collectFrameMetrics) _framePreparedGlyphQuads++;
                        DrawQuad(bounds, colour, uv, true);
                    }
                }
                x += shaped.XAdvance * scale;
                baseline -= shaped.YAdvance * scale;
            }
        }
    }

    private void DrawPreparedInlineText(VulkanPreparedInlineText text, PixelBounds textBounds)
    {
        float scale = text.Scale;
        for (int lineIndex = 0; lineIndex < text.Layout.Lines.Count; lineIndex++)
        {
            PreparedTextLine line = text.Layout.Lines[lineIndex];
            ReadOnlySpan<PreparedGlyph> glyphs = line.GlyphSpan;
            double x = textBounds.X;
            double baseline = textBounds.Y + line.Baseline * scale;
            foreach (PreparedGlyph shaped in glyphs)
            {
                if (!IsVisibleInlineGlyph(text, shaped))
                {
                    x += shaped.XAdvance * scale;
                    baseline -= shaped.YAdvance * scale;
                    continue;
                }
                RgbaColor colourValue = text.Palette[shaped.OwnerSlot];
                if (colourValue.A == 0)
                {
                    x += shaped.XAdvance * scale;
                    baseline -= shaped.YAdvance * scale;
                    continue;
                }
                var colour = ToTint(colourValue);
                AtlasGlyph glyph = _textAtlas!.Glyphs[new GlyphKey(shaped.FaceId, shaped.Index, PhysicalSize(shaped.LogicalFontSize, scale))];
                GlyphBitmap bitmap = glyph.Bitmap;
                if (bitmap.Width > 0 && bitmap.Height > 0)
                {
                    var bounds = new PixelBounds((float)Math.Round(x + shaped.XOffset * scale + bitmap.Left),
                        (float)Math.Round(baseline - shaped.YOffset * scale - bitmap.Top), bitmap.Width, bitmap.Height);
                    var uv = new Vector4(glyph.X / (float)_textAtlas.Width, glyph.Y / (float)_textAtlas.Height,
                        bitmap.Width / (float)_textAtlas.Width, bitmap.Height / (float)_textAtlas.Height);
                    DrawQuad(bounds, colour, uv, true);
                }
                x += shaped.XAdvance * scale;
                baseline -= shaped.YAdvance * scale;
            }
        }
    }

    private static double PreparedLineAlignmentOffset(VulkanDrawOperation text, PreparedTextLine line) =>
        text.Alignment == TextAlignment.Left
            ? 0
            : AlignmentOffset(text.Alignment, text.Bounds.Width, line.LogicalAdvance() * text.Scale);

    private static double AlignmentOffset(TextAlignment alignment, double width, double textWidth) => alignment switch
    {
        TextAlignment.Center => (width - textWidth) / 2,
        TextAlignment.Right => width - textWidth,
        _ => 0
    };

    private static int PhysicalSize(double logicalSize, float scale)
    {
        double size = Math.Round(logicalSize * scale * 64d, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(size) || size < 1 || size > int.MaxValue)
            throw new NotSupportedException("The physical font size is outside the proof's raster range.");
        return (int)size;
    }

    private void DrawTextLine(string text, float fontSize, Gubb.Styling.RgbaColor colourValue, PixelBounds area,
        PixelBounds clip, bool showCaret, bool editable, string? fontFamily, TextAlignment alignment = TextAlignment.Left,
        Gubb.Styling.FontWeight weight = default, bool verticalCenter = false,
        Gubb.Styling.RgbaColor? caretColour = null, float caretWidth = 1, bool italic = false,
        TextSpacing spacing = default)
    {
        if (colourValue.A == 0 && (!showCaret || caretColour is null || caretColour.Value.A == 0)) return;
        var key = new TextKey(text, checked((int)Math.Round(fontSize * 64d)), fontFamily, weight, italic, spacing);
        TextAtlas atlas = _textAtlas!;
        ShapedTextRun shapedRun = _shapedRuns[key];
        ShapedText run = shapedRun.Shape;
        PreparedTextLine? spacedLine = shapedRun.SpacedLine;
        float totalAdvance = 0;
        if (showCaret || (!editable && alignment != TextAlignment.Left))
        {
            if (spacedLine is not null)
                totalAdvance = (float)spacedLine.LogicalAdvance();
            else
                foreach (var glyph in run.Glyphs) totalAdvance += glyph.XAdvance;
        }
        float alignmentOffset = editable ? 0 : (float)AlignmentOffset(alignment, area.Width, totalAdvance);
        float originX = editable ? Math.Max(area.X, clip.X) : area.X + alignmentOffset;
        float visibleWidth = Math.Max(0, Math.Min(area.X + area.Width, clip.X + clip.Width) - originX);
        float caretPixels = Math.Min(DrawingPixelEdge.PositiveWidth(caretWidth, 1), visibleWidth);
        float offset = showCaret ? Math.Max(0, totalAdvance - Math.Max(0, visibleWidth - caretPixels)) : 0;
        float baseline;
        if (spacedLine is not null)
        {
            baseline = area.Y + (float)spacedLine.Baseline;
            if (verticalCenter)
                baseline += (area.Height - (float)spacedLine.LineHeight) / 2;
        }
        else
        {
            baseline = area.Y + run.Ascender;
            if (verticalCenter)
            {
                float lineHeight = run.Ascender - run.Descender + run.LineGap;
                if (float.IsFinite(lineHeight) && lineHeight > 0)
                    baseline = area.Y + (area.Height - lineHeight) / 2 + run.Ascender + run.LineGap / 2;
            }
        }
        float x = originX - offset;
        var colour = ToTint(colourValue);
        if (colourValue.A != 0)
        {
            if (spacedLine is null)
            {
                foreach (ShapedGlyph shaped in run.Glyphs)
                {
                    DrawGlyph(shaped.FaceId, shaped.Index, shaped.XOffset, shaped.YOffset, shaped.XAdvance, shaped.YAdvance);
                }
            }
            else
            {
                foreach (PreparedGlyph shaped in spacedLine.GlyphSpan)
                    DrawGlyph(shaped.FaceId, shaped.Index, (float)shaped.XOffset, (float)shaped.YOffset,
                        (float)shaped.XAdvance, (float)shaped.YAdvance);
            }
        }
        Gubb.Styling.RgbaColor caretInk = caretColour ?? colourValue;
        if (showCaret && caretInk.A != 0 && caretPixels > 0 && visibleWidth > 0 && area.Height > 0)
        {
            float caretX = Math.Clamp(originX + totalAdvance - offset, originX,
                originX + visibleWidth - caretPixels);
            DrawQuad(new PixelBounds(caretX, area.Y, Math.Min(caretPixels, area.Width), area.Height),
                ToTint(caretInk), default, false);
        }

        void DrawGlyph(int faceId, uint index, float xOffset, float yOffset, float xAdvance, float yAdvance)
        {
            AtlasGlyph glyph = atlas.Glyphs[new GlyphKey(faceId, index, key.Size, italic)];
            GlyphBitmap bitmap = glyph.Bitmap;
            if (bitmap.Width > 0 && bitmap.Height > 0)
            {
                var glyphBounds = new PixelBounds(MathF.Round(x + xOffset + bitmap.Left),
                    MathF.Round(baseline - yOffset - bitmap.Top), bitmap.Width, bitmap.Height);
                var uv = new Vector4(glyph.X / (float)atlas.Width, glyph.Y / (float)atlas.Height,
                    bitmap.Width / (float)atlas.Width, bitmap.Height / (float)atlas.Height);
                DrawQuad(glyphBounds, colour, uv, true);
            }
            x += xAdvance;
            baseline -= yAdvance;
        }
    }

    private void DrawTextEditor(VulkanTextEditor editor, PixelBounds editorBounds, PixelBounds clip, Rect2D scissor)
    {
        float scale = editor.Scale;
        int size = PhysicalSize(editor.Geometry.FontSize, scale);
        float originX = editorBounds.X - (float)(editor.ScrollX * scale);
        float originY = editorBounds.Y - (float)(editor.ScrollY * scale);
        (int visibleFirst, int visibleEnd) = VisibleEditorRows(editor, editorBounds, clip);
        int selectionStart = Math.Min(editor.Anchor, editor.Caret), selectionEnd = Math.Max(editor.Anchor, editor.Caret);
        if (selectionStart != selectionEnd)
        {
            var selectionColour = ToTint(new RgbaColor(editor.SelectionBackground.R, editor.SelectionBackground.G,
                editor.SelectionBackground.B, byte.MaxValue));
            float rowStep = (float)(editor.Geometry.LineHeight * scale);
            float lineHeight = (float)(editor.Geometry.VisualLineHeight * scale);
            (int firstLine, int endLine) = editor.Geometry.GetLineRange(selectionStart, selectionEnd);
            for (int lineIndex = Math.Max(firstLine, visibleFirst); lineIndex < Math.Min(endLine, visibleEnd); lineIndex++)
            {
                TextEditorLineGeometry line = editor.Geometry.Lines[lineIndex];
                float y = originY + lineIndex * rowStep;
                if (IsOutsideScissorVertically(y, lineHeight, scissor)) continue;
                if (!line.TryGetSelectionBoundaryRange(selectionStart, selectionEnd,
                        out int firstBoundary, out int endBoundary, out bool includesLineBreak)) continue;

                for (int boundary = firstBoundary; boundary < endBoundary;)
                {
                    (double runLeft, double runRight) = line.GetSelectionRun(ref boundary, endBoundary, scale);
                    float x1 = originX + (float)(runLeft * scale);
                    float x2 = originX + (float)(runRight * scale);
                    var bounds = new PixelBounds(x1, y, Math.Max(1, x2 - x1), lineHeight);
                    if (!IsOutsideScissor(bounds, scissor)) DrawQuad(bounds, selectionColour, default, false);
                }
                if (includesLineBreak)
                {
                    float x = originX + (float)(line.Width * scale);
                    var bounds = new PixelBounds(x, y, (float)(editor.Geometry.CellWidth * scale), lineHeight);
                    if (!IsOutsideScissor(bounds, scissor)) DrawQuad(bounds, selectionColour, default, false);
                }
            }
        }
        for (int lineIndex = visibleFirst; lineIndex < visibleEnd; lineIndex++)
        {
            TextEditorLineGeometry line = editor.Geometry.Lines[lineIndex];
            (int firstGlyph, int endGlyph, double startingPenX) = VisibleEditorGlyphRange(editor, line, editorBounds, clip);
            double x = originX + startingPenX * scale;
            double baseline = originY + lineIndex * editor.Geometry.LineHeight * scale + line.Baseline * scale;
            int nextGlyphGroup = 0;
            double? leftCut = null;
            double? rightCut = null;
            for (int glyphIndex = firstGlyph; glyphIndex < endGlyph; glyphIndex++)
            {
                PreparedGlyph shaped = line.Glyphs[glyphIndex];
                if (selectionStart != selectionEnd && glyphIndex >= nextGlyphGroup)
                    line.GetSelectionInkCuts(glyphIndex, selectionStart, selectionEnd,
                        out nextGlyphGroup, out leftCut, out rightCut);

                AtlasGlyph glyph = _textAtlas!.Glyphs[new GlyphKey(shaped.FaceId, shaped.Index, size)];
                GlyphBitmap bitmap = glyph.Bitmap;
                if (bitmap.Width > 0 && bitmap.Height > 0)
                {
                    var bounds = new PixelBounds((float)Math.Round(x + shaped.XOffset * scale + bitmap.Left),
                        (float)Math.Round(baseline - shaped.YOffset * scale - bitmap.Top), bitmap.Width, bitmap.Height);
                    if (!IsOutsideScissor(bounds, scissor))
                    {
                        Vector4 uv = new(glyph.X / (float)_textAtlas.Width, glyph.Y / (float)_textAtlas.Height,
                            bitmap.Width / (float)_textAtlas.Width, bitmap.Height / (float)_textAtlas.Height);
                        line.GetEditorGlyphInk(shaped.SourceCluster, selectionStart, selectionEnd, editor.Colour,
                            editor.SelectedForeground, editor.HighlightingSnapshot, out bool selected,
                            out RgbaColor ordinaryColour, out RgbaColor selectedInk);

                        if (ordinaryColour.A == 0 && selectedInk.A == 0)
                        {
                            x += shaped.XAdvance * scale;
                            continue;
                        }

                        if ((leftCut is not null || rightCut is not null) && ordinaryColour != selectedInk)
                        {
                            Vector4 ordinaryTint = ToTint(ordinaryColour);
                            Vector4 selectedTint = ToTint(selectedInk);
                            float originalLeft = bounds.X;
                            float originalRight = bounds.X + bounds.Width;
                            float selectionLeft = leftCut is { } leftBoundary
                                ? Math.Clamp(originX + (float)(leftBoundary * scale), originalLeft, originalRight)
                                : originalLeft;
                            float selectionRight = rightCut is { } rightBoundary
                                ? Math.Clamp(originX + (float)(rightBoundary * scale), originalLeft, originalRight)
                                : originalRight;

                            if (leftCut is not null && ordinaryColour.A != 0)
                                DrawGlyphBand(bounds, uv, originalLeft, selectionLeft, ordinaryTint);
                            if (selectedInk.A != 0)
                                DrawGlyphBand(bounds, uv, selectionLeft, selectionRight, selectedTint);
                            if (rightCut is not null && ordinaryColour.A != 0)
                                DrawGlyphBand(bounds, uv, selectionRight, originalRight, ordinaryTint);
                        }
                        else
                        {
                            RgbaColor ink = selected ? selectedInk : ordinaryColour;
                            if (ink.A != 0)
                                DrawQuad(bounds, ToTint(ink), uv, true);
                        }
                    }
                }
                x += shaped.XAdvance * scale;
            }

            void DrawGlyphBand(PixelBounds originalBounds, Vector4 originalUv,
                float bandLeft, float bandRight, Vector4 tint)
            {
                if (!TryCropGlyphBand(originalBounds, originalUv, bandLeft, bandRight,
                        out PixelBounds bandBounds, out Vector4 bandUv)) return;
                DrawQuad(bandBounds, tint, bandUv, true);
            }
        }
        float caretWidth = Math.Min(DrawingPixelEdge.PositiveWidth(editor.CaretWidth, 1), editorBounds.Width);
        Gubb.Styling.RgbaColor caretInk = editor.CaretColour ?? editor.Colour;
        if (editor.ShowCaret && caretInk.A != 0 && caretWidth > 0 &&
            editor.Geometry.TryLocate(editor.Caret, out int caretLine, out double caretX, out _, out _, editor.CaretVisualLine))
        {
            DrawQuad(new PixelBounds(Math.Clamp(originX + (float)(caretX * scale), editorBounds.X,
                    Math.Max(editorBounds.X, editorBounds.X + editorBounds.Width - caretWidth)),
                originY + caretLine * (float)(editor.Geometry.LineHeight * scale),
                caretWidth, (float)(editor.Geometry.VisualLineHeight * scale)),
                ToTint(caretInk), default, false);
        }
    }

    internal static bool TryCropGlyphBand(PixelBounds originalBounds, Vector4 originalUv,
        float bandLeft, float bandRight, out PixelBounds bandBounds, out Vector4 bandUv)
    {
        float originalRight = originalBounds.X + originalBounds.Width;
        bandLeft = Math.Clamp(bandLeft, originalBounds.X, originalRight);
        bandRight = Math.Clamp(bandRight, bandLeft, originalRight);
        float bandWidth = bandRight - bandLeft;
        if (bandWidth <= 0 || originalBounds.Width <= 0)
        {
            bandBounds = default;
            bandUv = default;
            return false;
        }

        float uOffset = (bandLeft - originalBounds.X) / originalBounds.Width * originalUv.Z;
        float uWidth = bandWidth / originalBounds.Width * originalUv.Z;
        bandBounds = new PixelBounds(bandLeft, originalBounds.Y, bandWidth, originalBounds.Height);
        bandUv = new Vector4(originalUv.X + uOffset, originalUv.Y, uWidth, originalUv.W);
        return true;
    }

    internal static (int First, int End) VisibleEditorRows(VulkanTextEditor editor, PixelBounds bounds, PixelBounds clip)
    {
        if (editor.Geometry.Lines.Count == 0 || clip.IsEmpty ||
            !float.IsFinite(editor.Scale) || editor.Scale <= 0)
            return (0, 0);

        float originY = bounds.Y - (float)(editor.ScrollY * editor.Scale);
        double rowOverhang = double.IsFinite(editor.Geometry.LineHeight)
            ? Math.Max(0, editor.Geometry.LineHeight)
            : 0;
        double top = (clip.Y - originY) / editor.Scale - rowOverhang;
        double bottom = (clip.Y + clip.Height - originY) / editor.Scale + rowOverhang;
        return editor.Geometry.GetVisibleRows(top, bottom);
    }

    private static (int FirstGlyph, int EndGlyph, double StartingPenX) VisibleEditorGlyphRange(
        VulkanTextEditor editor, TextEditorLineGeometry line, PixelBounds bounds, PixelBounds clip)
    {
        float originX = bounds.X - (float)(editor.ScrollX * editor.Scale);
        double visibleLeft = (clip.X - originX) / editor.Scale;
        double visibleRight = (clip.X + clip.Width - originX) / editor.Scale;
        return line.GetVisibleGlyphRange(visibleLeft, visibleRight, editor.Geometry.FontSize);
    }

    private static bool IsOutsideScissor(PixelBounds bounds, in Rect2D scissor) =>
        IsOutsideScissorVertically(bounds.Y, bounds.Height, scissor) ||
        (double)(bounds.X + bounds.Width) <= scissor.Offset.X ||
        (double)bounds.X >= scissor.Offset.X + (int)scissor.Extent.Width;

    private static bool IsOutsideScissorVertically(float y, float height, in Rect2D scissor) =>
        (double)(y + height) <= scissor.Offset.Y ||
        (double)y >= scissor.Offset.Y + (int)scissor.Extent.Height;

    private void DestroyAtlasImage()
    {
        if (_atlasView.Handle != 0) _vk.DestroyImageView(_device, _atlasView, null);
        if (_atlasImage.Handle != 0) _vk.DestroyImage(_device, _atlasImage, null);
        if (_atlasMemory.Handle != 0) _vk.FreeMemory(_device, _atlasMemory, null);
        if (_atlasStaging.Handle != 0) _vk.DestroyBuffer(_device, _atlasStaging, null);
        if (_atlasStagingMemory.Handle != 0) _vk.FreeMemory(_device, _atlasStagingMemory, null);
        _atlasView = default; _atlasImage = default; _atlasMemory = default;
        _atlasStaging = default; _atlasStagingMemory = default; _atlasNeedsUpload = false;
        _atlasStagingMemorySize = 0;
    }

    internal void DestroyDeviceResources()
    {
        DestroyImageTextures();
        DestroyAtlasImage();
        DestroyOpacityTargets();
        if (_glyphInstanceMapped != null && _glyphInstanceMemory.Handle != 0)
            _vk.UnmapMemory(_device, _glyphInstanceMemory);
        if (_glyphInstanceBuffer.Handle != 0) _vk.DestroyBuffer(_device, _glyphInstanceBuffer, null);
        if (_glyphInstanceMemory.Handle != 0) _vk.FreeMemory(_device, _glyphInstanceMemory, null);
        _glyphInstanceMapped = null; _glyphInstanceBuffer = default; _glyphInstanceMemory = default; _glyphInstanceCursor = 0;
        if (_atlasSampler.Handle != 0) _vk.DestroySampler(_device, _atlasSampler, null);
        if (_atlasPool.Handle != 0) _vk.DestroyDescriptorPool(_device, _atlasPool, null);
        if (_canvasPool.Handle != 0) _vk.DestroyDescriptorPool(_device, _canvasPool, null);
        if (_atlasSetLayout.Handle != 0) _vk.DestroyDescriptorSetLayout(_device, _atlasSetLayout, null);
        if (_backdropSetLayout.Handle != 0) _vk.DestroyDescriptorSetLayout(_device, _backdropSetLayout, null);
        _atlasSampler = default; _atlasPool = default; _atlasSetLayout = default; _backdropSetLayout = default; _atlasSet = default;
        _canvasPool = default; _canvasSets = new DescriptorSet[3]; _canvasViews = new ImageView[3]; _canvasGenerations = new long[3];
        _canvasResourcesInitialized = false;
        _recordedStaging.Clear();
        _submittedStaging.Clear();
        if (_opacityRenderPass.Handle != 0) _vk.DestroyRenderPass(_device, _opacityRenderPass, null);
        _opacityRenderPass = default;
        _device = default;
        _physicalDevice = default;
        _recordingCommandBuffer = default;
        _recordingExtent = default;
        _recordingTargetExtent = default;
        _recordingPipelineLayout = default;
        _recordingBackdropPipelineLayout = default;
        _recordingRectanglePipeline = default;
        _recordingGlyphPipeline = default;
        _recordingPremultipliedRectanglePipeline = default;
        _recordingBlurPipeline = default;
        _recordingBackdropGroupPipeline = default;
        _recordingShapeClipPipeline = default;
        _recordingShapeClipPipelineLayout = default;
        _recordingOriginX = 0;
        _recordingOriginY = 0;
        _recordingClipBounds = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RectangleConstants
    {
        internal Vector4 Bounds;
        internal Vector4 Colour;
        internal Vector4 Viewport;
        internal Vector4 Texture;
        internal Vector4 BottomBorder;
        internal Vector4 ClipBounds;
        internal Vector4 ClipTopRadii;
        internal Vector4 ClipBottomRadii;
    }
}
