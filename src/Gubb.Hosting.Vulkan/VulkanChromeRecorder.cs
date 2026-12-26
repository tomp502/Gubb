using System.Runtime.ExceptionServices;
using Gubb.Drawing;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Rendering.Vulkan;
using Gubb.Rendering.Text;
using Silk.NET.Vulkan;

namespace Gubb.Hosting.Vulkan;

/// <summary>Records Gubb drawn frame chrome into an application's Vulkan command buffer.</summary>
/// <remarks>
/// The borrowed render pass must be inline, with one blend-capable colour attachment in subpass 0,
/// using the declared optimal-tiling format at one sample, and no depth/stencil attachment. The recorder
/// cannot inspect a render pass, framebuffer or queue family, so the caller must ensure compatibility
/// and use one graphics queue family. Uploads belong before the pass; chrome commands belong inside it,
/// after the application's drawing.
/// Calls must stay on the creating thread and only one frame token may be outstanding. Skip preparation
/// when the framebuffer or window snapshot has zero extent; both extents must fit within 2^24 pixels.
/// </remarks>
public sealed class VulkanChromeRecorder : IDisposable
{
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly VulkanPaintResources _paintResources;
    private readonly VulkanDrawPipelines _pipelines;
    private Frame? _outstanding;
    private bool _disposed;

    private VulkanChromeRecorder(VulkanPaintResources paintResources, VulkanDrawPipelines pipelines)
    {
        _paintResources = paintResources;
        _pipelines = pipelines;
    }

    /// <summary>Creates a recorder that borrows the Vulkan handles and owns only its painter resources.</summary>
    public static VulkanChromeRecorder Create(Vk vk, PhysicalDevice physicalDevice, Device device,
        RenderPass renderPass, Format colourFormat)
    {
        ArgumentNullException.ThrowIfNull(vk);
        if (physicalDevice.Handle == 0) throw new ArgumentException("A valid physical device is required.", nameof(physicalDevice));
        if (device.Handle == 0) throw new ArgumentException("A valid device is required.", nameof(device));
        if (renderPass.Handle == 0) throw new ArgumentException("A valid render pass is required.", nameof(renderPass));
        if (colourFormat == Format.Undefined || !Enum.IsDefined(colourFormat))
            throw new ArgumentOutOfRangeException(nameof(colourFormat), "A defined colour format is required.");

        vk.GetPhysicalDeviceFormatProperties(physicalDevice, colourFormat, out FormatProperties formatProperties);
        FormatFeatureFlags required = FormatFeatureFlags.ColorAttachmentBit | FormatFeatureFlags.ColorAttachmentBlendBit;
        if ((formatProperties.OptimalTilingFeatures & required) != required)
            throw new NotSupportedException($"Vulkan format {colourFormat} does not support optimal-tiling colour attachments with blending.");

        var paint = new VulkanPaintResources(vk, null, null, borrowed: true);
        VulkanDrawPipelines? pipelines = null;
        try
        {
            vk.GetPhysicalDeviceProperties(physicalDevice, out PhysicalDeviceProperties properties);
            if (properties.Limits.MaxImageDimension2D == 0)
                throw new NotSupportedException("The Vulkan device reports no usable 2D image size.");
            paint.InitializeDeviceResources(physicalDevice, device, properties.Limits.MaxImageDimension2D);
            pipelines = new VulkanDrawPipelines(vk, device, renderPass, paint.AtlasSetLayout);
            return new VulkanChromeRecorder(paint, pipelines);
        }
        catch (Exception creationError)
        {
            Exception? cleanupError = Cleanup(paint, pipelines);
            if (cleanupError is not null)
                throw new AggregateException("Vulkan chrome recorder creation and cleanup both failed.", creationError, cleanupError);
            throw;
        }
    }

    /// <summary>An opaque, single-use token containing the prepared chrome operations.</summary>
    public sealed class Frame
    {
        internal Frame(Extent2D extent, IReadOnlyList<VulkanDrawOperation> operations)
        {
            Extent = extent;
            Operations = operations;
        }

        internal Extent2D Extent { get; }
        internal IReadOnlyList<VulkanDrawOperation> Operations { get; }
        internal CommandBuffer CommandBuffer { get; set; }
        internal RecordingPhase Phase { get; set; }
    }

    internal enum RecordingPhase { Prepared, UploadsRecorded, Recorded, Failed }

    /// <summary>Captures and prepares the frame chrome once for the supplied framebuffer extent.</summary>
    public Frame Prepare(GameWindowFrame frame, Extent2D actualExtent)
    {
        VerifyReady();
        ArgumentNullException.ThrowIfNull(frame);
        if (_outstanding is not null) throw new InvalidOperationException("Release the outstanding chrome frame before preparing another.");
        ValidateGeometry(frame, actualExtent);

        try
        {
            UiGeometrySnapshot geometry = frame.Geometry;
            UiFrameSnapshot chrome = geometry.Frame! with { Palette = null };
            var clip = new PixelBounds(0, 0, actualExtent.Width, actualExtent.Height);
            using var drawing = new VulkanDrawingContext(frame.Scale, 0, 0, geometry.SurfaceBounds, clip);
            UiFrameDrawing.DrawFrame(drawing, geometry, chrome, clipTitleToCaption: true);
            _paintResources.Prepare(drawing.Operations);
            var token = new Frame(actualExtent, drawing.Operations.ToArray());
            _outstanding = token;
            return token;
        }
        catch (Exception prepareError)
        {
            Exception? cleanupError = CleanupOwnedResources();
            if (cleanupError is not null)
                throw new AggregateException("Chrome preparation and cleanup both failed.", prepareError, cleanupError);
            throw;
        }
    }

    /// <summary>Records painter uploads before the caller begins its compatible render pass.</summary>
    public void RecordUploads(CommandBuffer commands, Frame frame)
    {
        VerifyFrame(frame);
        if (frame.Phase != RecordingPhase.Prepared)
            throw new InvalidOperationException("This chrome frame has already attempted Vulkan recording.");
        if (commands.Handle == 0) throw new ArgumentException("A valid command buffer is required.", nameof(commands));
        frame.CommandBuffer = commands;
        frame.Phase = RecordingPhase.Failed;
        _paintResources.BeginDrawing(commands, frame.Extent, _pipelines, collectMetrics: false);
        _paintResources.RecordUploads();
        frame.Phase = RecordingPhase.UploadsRecorded;
    }

    /// <summary>Records chrome after game drawing while the caller's compatible render pass is active.</summary>
    /// <remarks>This changes the command buffer's bound graphics pipeline, descriptor sets, viewport, scissor and push constants.</remarks>
    public void Record(CommandBuffer commands, Frame frame)
    {
        VerifyFrame(frame);
        if (frame.Phase != RecordingPhase.UploadsRecorded)
            throw new InvalidOperationException("RecordUploads must complete before Record, and failed recording cannot be retried.");
        if (commands.Handle == 0 || commands.Handle != frame.CommandBuffer.Handle)
            throw new ArgumentException("Chrome drawing must use the command buffer used for its uploads.", nameof(commands));
        frame.Phase = RecordingPhase.Failed;
        _paintResources.BindDrawState();
        foreach (VulkanDrawOperation operation in frame.Operations)
            _paintResources.RecordOperation(operation);
        frame.Phase = RecordingPhase.Recorded;
    }

    /// <summary>Releases a frame after completion, safe pre-submit discard, or confirmed device loss.</summary>
    public void ReleaseFrame(Frame frame, VulkanChromeFrameRelease reason)
    {
        VerifyOwner();
        if (!Enum.IsDefined(reason)) throw new ArgumentOutOfRangeException(nameof(reason));
        VerifyFrame(frame);
        switch (reason)
        {
            case VulkanChromeFrameRelease.Completed:
                if (frame.Phase != RecordingPhase.Recorded)
                    throw new InvalidOperationException("Completed requires successful upload and chrome recording plus caller-attested GPU completion.");
                _paintResources.CommitRecordedUploads();
                _outstanding = null;
                break;
            case VulkanChromeFrameRelease.DiscardedBeforeSubmission:
                _paintResources.TraceDiscardedUploads();
                _outstanding = null;
                break;
            case VulkanChromeFrameRelease.DeviceLost:
                _outstanding = null;
                ThrowCleanupError(CleanupOwnedResources());
                break;
        }
    }

    /// <summary>Destroys owned painter resources. Borrowed Vulkan handles remain caller-owned.</summary>
    public void Dispose()
    {
        VerifyOwner();
        if (_disposed) return;
        if (_outstanding is not null)
            throw new InvalidOperationException("Release the outstanding frame before disposing the recorder.");
        ThrowCleanupError(CleanupOwnedResources());
    }

    private static void ValidateGeometry(GameWindowFrame frame, Extent2D extent)
    {
        if (extent.Width == 0 || extent.Height == 0)
            throw new ArgumentOutOfRangeException(nameof(extent), "Skip chrome preparation for a zero-sized framebuffer.");
        if (extent.Width > 1u << 24 || extent.Height > 1u << 24)
            throw new ArgumentOutOfRangeException(nameof(extent), "Framebuffer dimensions exceed the chrome painter range.");
        UiGeometrySnapshot geometry = frame.Geometry;
        if (geometry.PixelWidth > 1u << 24 || geometry.PixelHeight > 1u << 24)
            throw new ArgumentException("Snapshot framebuffer dimensions exceed the chrome painter range.", nameof(frame));
        if (geometry.PixelWidth == 0 || geometry.PixelHeight == 0)
            throw new ArgumentException("Skip chrome preparation for a zero-sized window snapshot.", nameof(frame));
        if (geometry.Frame is not { } chrome)
            throw new ArgumentException("The supplied game window frame contains no Gubb drawn chrome.", nameof(frame));
        if (!double.IsFinite(frame.Scale) || frame.Scale <= 0 || frame.Scale > 1_000_000)
            throw new ArgumentException("Frame scale must be finite and within the painter range.", nameof(frame));
        LogicalBounds surface = geometry.SurfaceBounds;
        if (!double.IsFinite(surface.Width) || !double.IsFinite(surface.Height) || surface.Width <= 0 || surface.Height <= 0 ||
            surface.Width > 1_000_000 || surface.Height > 1_000_000)
            throw new ArgumentException("Frame surface dimensions are outside the supported logical range.", nameof(frame));
        if (!double.IsFinite(chrome.Border) || chrome.Border < 0 || chrome.Border > 1_000_000 ||
            !double.IsFinite(chrome.TitleHeight) || chrome.TitleHeight < 0 || chrome.TitleHeight > 1_000_000 ||
            chrome.HoveredButton is < 0 or > 3 || chrome.PressedButton is < 0 or > 3 || !Enum.IsDefined(chrome.Kind))
            throw new ArgumentException("Frame chrome geometry or button state is outside the supported range.", nameof(frame));
    }

    private void VerifyFrame(Frame frame)
    {
        VerifyReady();
        ArgumentNullException.ThrowIfNull(frame);
        if (!ReferenceEquals(_outstanding, frame))
            throw new InvalidOperationException("The chrome frame is foreign, stale, or already released.");
    }

    private void VerifyReady()
    {
        VerifyOwner();
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private void VerifyOwner()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("The Vulkan chrome recorder is owner-thread-only.");
    }

    private static Exception? Cleanup(VulkanPaintResources paint, VulkanDrawPipelines? pipelines)
    {
        List<Exception>? errors = null;
        if (pipelines is not null) Try(pipelines.Dispose);
        Try(paint.DestroyDeviceResources);
        ITextProvider? textProvider = paint.TextProvider;
        ITextProvider? editorTextProvider = paint.EditorTextProvider;
        if (textProvider is not null) Try(textProvider.Dispose);
        if (editorTextProvider is not null && !ReferenceEquals(textProvider, editorTextProvider))
            Try(editorTextProvider.Dispose);
        return errors switch
        {
            null => null,
            { Count: 1 } => errors[0],
            _ => new AggregateException("Vulkan chrome recorder cleanup failed.", errors)
        };

        void Try(Action action)
        {
            try { action(); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
    }

    private Exception? CleanupOwnedResources()
    {
        if (_disposed) return null;
        _disposed = true;
        return Cleanup(_paintResources, _pipelines);
    }

    private void ThrowCleanupError(Exception? error)
    {
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}

/// <summary>Describes why a prepared chrome frame is being released.</summary>
public enum VulkanChromeFrameRelease
{
    /// <summary>Caller confirms GPU completion and confirms that the recorded commands will never be resubmitted.</summary>
    Completed,
    /// <summary>Caller confirms commands were not submitted and their command buffer was abandoned or reset.</summary>
    DiscardedBeforeSubmission,
    /// <summary>Caller confirms device loss; the recorder becomes terminal and tears down owned resources.</summary>
    DeviceLost
}
