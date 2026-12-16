using Gubb.Assets;
using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Hosting;

internal sealed class DesignerFramePreview : Control
{
    internal sealed class PreparedConfiguration
    {
        internal readonly DesignerFramePreview Owner;
        internal readonly UiFrameMode Mode;
        internal readonly LogicalBounds SurfaceBounds;
        internal readonly LogicalBounds ClientBounds;
        internal readonly UiGeometrySnapshot? Geometry;
        internal readonly UiFrameSnapshot? Frame;
        internal readonly int HorizontalInsetPixels;
        internal readonly int VerticalInsetPixels;

        internal PreparedConfiguration(DesignerFramePreview owner, UiFrameMode mode, LogicalBounds surfaceBounds,
            LogicalBounds clientBounds, UiGeometrySnapshot? geometry, UiFrameSnapshot? frame)
        {
            (Owner, Mode, SurfaceBounds, ClientBounds, Geometry, Frame) =
                (owner, mode, surfaceBounds, clientBounds, geometry, frame);
            HorizontalInsetPixels = geometry is null ? 0 : checked((int)(geometry.PixelWidth - geometry.ContentPixelWidth));
            VerticalInsetPixels = geometry is null ? 0 : checked((int)(geometry.PixelHeight - geometry.ContentPixelHeight));
        }
    }

    private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;
    private readonly FrameThemeSampler _sampler = new();
    private readonly FrameCaptionLayoutResolver _captionLayoutResolver = new();
    private UiFrameMode _mode = UiFrameMode.Native;
    private LogicalBounds _surfaceBounds;
    private LogicalBounds _clientBounds;
    private UiGeometrySnapshot? _geometry;
    private UiFrameSnapshot? _frame;

    internal DesignerFramePreview()
    {
        IsTabStop = false;
    }

    internal UiFrameMode Mode
    {
        get
        {
            VerifyAdapterThread();
            return _mode;
        }
    }

    internal LogicalBounds SurfaceBounds
    {
        get
        {
            VerifyAdapterThread();
            return _surfaceBounds;
        }
    }

    internal LogicalBounds ClientBounds
    {
        get
        {
            VerifyAdapterThread();
            return _clientBounds;
        }
    }

    internal LogicalBounds Configure(UiFrameMode mode, IReadOnlyList<StyleSheet> appThemeStyleSheets,
        IReadOnlyList<StyleSheet>? frameStyleSheets, LogicalBounds clientBounds, double scale, string title,
        bool active, int hoveredButton, int pressedButton, bool maximised = false)
    {
        PreparedConfiguration candidate = PrepareConfiguration(mode, appThemeStyleSheets, frameStyleSheets,
            clientBounds, scale, title, active, hoveredButton, pressedButton, maximised);
        PublishConfiguration(candidate);
        return _clientBounds;
    }

    internal PreparedConfiguration PrepareConfiguration(UiFrameMode mode, IReadOnlyList<StyleSheet> appThemeStyleSheets,
        IReadOnlyList<StyleSheet>? frameStyleSheets, LogicalBounds clientBounds, double scale, string title,
        bool active, int hoveredButton, int pressedButton, bool maximised = false)
        => PrepareConfigurationCore(mode, appThemeStyleSheets, frameStyleSheets, clientBounds, scale, title,
            active, hoveredButton, pressedButton, maximised, null, null);

    internal PreparedConfiguration PrepareConfigurationWithClientPixels(UiFrameMode mode,
        IReadOnlyList<StyleSheet> appThemeStyleSheets, IReadOnlyList<StyleSheet>? frameStyleSheets,
        int clientPixelWidth, int clientPixelHeight, double scale, string title, bool active,
        int hoveredButton, int pressedButton, bool maximised = false)
    {
        if (clientPixelWidth <= 0) throw new ArgumentOutOfRangeException(nameof(clientPixelWidth));
        if (clientPixelHeight <= 0) throw new ArgumentOutOfRangeException(nameof(clientPixelHeight));
        if (!double.IsFinite(scale) || scale <= 0) throw new ArgumentOutOfRangeException(nameof(scale));
        var clientBounds = new LogicalBounds(0, 0, clientPixelWidth / scale, clientPixelHeight / scale);
        return PrepareConfigurationCore(mode, appThemeStyleSheets, frameStyleSheets, clientBounds, scale,
            title, active, hoveredButton, pressedButton, maximised, clientPixelWidth, clientPixelHeight);
    }

    private PreparedConfiguration PrepareConfigurationCore(UiFrameMode mode,
        IReadOnlyList<StyleSheet> appThemeStyleSheets, IReadOnlyList<StyleSheet>? frameStyleSheets,
        LogicalBounds clientBounds, double scale, string title, bool active, int hoveredButton,
        int pressedButton, bool maximised, int? clientPixelWidth, int? clientPixelHeight)
    {
        VerifyAdapterThread();
        ArgumentNullException.ThrowIfNull(appThemeStyleSheets);
        ArgumentNullException.ThrowIfNull(title);
        if (mode is not (UiFrameMode.Native or UiFrameMode.GubbDrawn or UiFrameMode.Frameless))
            throw new ArgumentOutOfRangeException(nameof(mode));
        if (!double.IsFinite(scale) || scale <= 0)
            throw new ArgumentOutOfRangeException(nameof(scale));
        if (!double.IsFinite(clientBounds.Width) || !double.IsFinite(clientBounds.Height) ||
            clientBounds.Width < 0 || clientBounds.Height < 0)
            throw new ArgumentOutOfRangeException(nameof(clientBounds));
        if (hoveredButton is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(hoveredButton));
        if (pressedButton is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(pressedButton));

        LogicalBounds candidateSurfaceBounds = new(0, 0, clientBounds.Width, clientBounds.Height);
        LogicalBounds candidateClientBounds = candidateSurfaceBounds;
        UiGeometrySnapshot? candidateGeometry = null;
        UiFrameSnapshot? candidateFrame = null;

        if (mode == UiFrameMode.GubbDrawn)
        {
            IReadOnlyList<StyleSheet> selectedSheets = (frameStyleSheets ?? appThemeStyleSheets)
                .Select(sheet => sheet ?? throw new ArgumentException("Frame theme sheets cannot contain null."))
                .ToArray();
            CaptionLayout captionLayout = _captionLayoutResolver.Resolve(selectedSheets);
            double border = maximised ? 0 : UiFrameChromeLayout.DrawnFrameBorder;
            FrameThemePalette palette = _sampler.Sample(selectedSheets, UiNativeTargetKind.Win32, active,
                hoveredButton, pressedButton, clientBounds.Width, clientBounds.Height, captionLayout, maximised);

            (candidateGeometry, candidateFrame, candidateSurfaceBounds, candidateClientBounds) =
                CreateFrameSnapshot(clientBounds, scale, title, active, maximised, hoveredButton,
                        pressedButton, border, captionLayout, palette, clientPixelWidth, clientPixelHeight);
        }

        return new PreparedConfiguration(this, mode, candidateSurfaceBounds, candidateClientBounds,
            candidateGeometry, candidateFrame);
    }

    internal void PublishConfiguration(PreparedConfiguration candidate)
    {
        VerifyAdapterThread();
        ArgumentNullException.ThrowIfNull(candidate);
        if (!ReferenceEquals(candidate.Owner, this))
            throw new ArgumentException("A prepared frame belongs to a different Designer preview.", nameof(candidate));
        _mode = candidate.Mode;
        _surfaceBounds = candidate.SurfaceBounds;
        _clientBounds = candidate.ClientBounds;
        _geometry = candidate.Geometry;
        _frame = candidate.Frame;
        NotifyChanged(UiChangeKind.Paint);
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyAdapterThread();
        return _geometry is { } geometry && _frame is { } frame
            ? new DesignerFrameDrawing(geometry, frame)
            : EmptyDesignerFrameDrawing.Instance;
    }

    internal override void ReleaseOwnedResources()
    {
        VerifyCreationThread();
        Exception? failure = null;
        try { _sampler.Dispose(); }
        catch (Exception error) { failure = error; }
        try { _captionLayoutResolver.Dispose(); }
        catch (Exception error)
        {
            failure = failure is null ? error : new AggregateException(failure, error);
        }
        try { base.ReleaseOwnedResources(); }
        catch (Exception error)
        {
            failure = failure is null ? error : new AggregateException(failure, error);
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    protected override void DisposeCore() => base.DisposeCore();

    private void VerifyAdapterThread()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        VerifyOwnerThread();
        VerifyCreationThread();
    }

    private void VerifyCreationThread()
    {
        if (_ownerThreadId != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("The Designer frame preview can only be used from its creating thread.");
    }

    private static (UiGeometrySnapshot Geometry, UiFrameSnapshot Frame,
        LogicalBounds SurfaceBounds, LogicalBounds ClientBounds) CreateFrameSnapshot(
        LogicalBounds requestedClientBounds, double scale, string title, bool active, bool maximised,
        int hoveredButton, int pressedButton, double border, CaptionLayout captionLayout,
        FrameThemePalette palette, int? requestedPixelWidth, int? requestedPixelHeight)
    {
        int contentPixelWidth = requestedPixelWidth ?? CeilingPixels(requestedClientBounds.Width, scale, nameof(requestedClientBounds));
        int contentPixelHeight = requestedPixelHeight ?? CeilingPixels(requestedClientBounds.Height, scale, nameof(requestedClientBounds));
        int borderPixels = FramePixelEdge.Round(border, scale);
        int titlePixels = FramePixelEdge.Round(UiFrameChromeLayout.StandardTitleHeight, scale);
        int surfacePixelWidth = checked(contentPixelWidth + borderPixels * 2);
        int surfacePixelHeight = checked(contentPixelHeight + titlePixels + borderPixels);
        uint pixelWidth = checked((uint)surfacePixelWidth);
        uint pixelHeight = checked((uint)surfacePixelHeight);
        double contentWidth = contentPixelWidth / scale;
        double contentHeight = contentPixelHeight / scale;
        double logicalBorder = borderPixels / scale;
        double logicalTitleHeight = titlePixels / scale;

        var frame = new UiFrameSnapshot(UiNativeTargetKind.Win32, title, active, maximised,
            hoveredButton, pressedButton, logicalBorder, logicalTitleHeight, palette,
            CaptionLayout: captionLayout);
        var geometry = new UiGeometrySnapshot(
            new WindowGeometry(new LogicalBounds(0, 0, contentWidth, contentHeight), scale),
            pixelWidth, pixelHeight, logicalBorder, logicalTitleHeight, frame,
            checked((uint)contentPixelWidth), checked((uint)contentPixelHeight));
        return (geometry, frame, geometry.SurfaceBounds,
            new LogicalBounds(logicalBorder, logicalTitleHeight, contentWidth, contentHeight));
    }

    private static int CeilingPixels(double logicalSize, double scale, string parameterName)
    {
        double pixels = logicalSize * scale;
        if (!double.IsFinite(pixels) || pixels < 0 || pixels > int.MaxValue)
            throw new ArgumentOutOfRangeException(parameterName, "Preview dimensions exceed the frame pixel range.");
        return checked((int)Math.Ceiling(pixels));
    }

    private sealed record DesignerFrameDrawing(UiGeometrySnapshot Geometry, UiFrameSnapshot Frame) : ControlDrawing
    {
        internal override void Draw(IControlDrawingContext context, double width, double height) =>
            context.DrawPreviewFrame(new CapturedDesignerFrame(Geometry, Frame), width, height);
    }

    private sealed record CapturedDesignerFrame(UiGeometrySnapshot Geometry, UiFrameSnapshot Frame)
        : ICapturedDrawingFrame
    {
        public void Draw(IControlDrawingContext context, LogicalBounds viewport) =>
            UiFrameDrawing.DrawFrame(context, Geometry, Frame);

        public void Dispose() { }
    }

    private sealed record EmptyDesignerFrameDrawing : ControlDrawing
    {
        internal static EmptyDesignerFrameDrawing Instance { get; } = new();
        internal override void Draw(IControlDrawingContext context, double width, double height) { }
    }
}
