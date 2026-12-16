using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Hosting.Win32;
using Gubb.Layout;
using Gubb.Ui;

internal sealed class HostedLabelWindow : IDisposable
{
    private readonly UiContext _context;
    private readonly UiRoot _root;
    private readonly Label _label;
    private readonly UiWindow _window;
    private readonly ProbeRenderFactory _factory;
    private bool _closed;
    private bool _cleaned;

    private HostedLabelWindow(UiContext context, UiRoot root, Label label, UiWindow window, ProbeRenderFactory factory)
    { _context = context; _root = root; _label = label; _window = window; _factory = factory; }

    internal nint Handle => _factory.CapturedWindow != 0 && IsWindow(_factory.CapturedWindow) ? _factory.CapturedWindow : 0;
    internal bool IsNativeWindow => Handle != 0;

    internal static HostedLabelWindow Create(Label label, Action<ControlFrame>? probe = null)
    {
        var factory = new ProbeRenderFactory(Win32Hosting.CreateGdiRendering().Factory, probe);
        var context = Win32Hosting.CreateContext(new UiRendering(factory), new());
        var root = new UiRoot();
        var button = new Button();
        try
        {
            root.AddChild(label);
            root.AddChild(button);
            var window = context.OpenWindow(UiContent.Manual(root, bounds =>
                [new(label, new LogicalBounds(24, 24, 752, 452)), new(button, default)]), new("Gubb PlatformHarness", 800, 500, Frame: UiFrameMode.Native));
            var host = new HostedLabelWindow(context, root, label, window, factory);
            window.Closed += (_, _) => host._closed = true;
            return host;
        }
        catch (Exception primary)
        {
            Exception? cleanup = null;
            try { context.Dispose(); }
            catch (Exception error) { cleanup = WithoutRecordedFailure(error, primary); }
            try
            {
                if (root.OwnerThreadId.HasValue) throw new InvalidOperationException("Failed opening left the supplied root attached to a native window.");
                root.RemoveChild(label);
                root.Dispose();
            }
            catch (Exception error) { cleanup = Combine(cleanup, error); }
            if (cleanup is not null) throw new AggregateException("Hosted label opening and cleanup both failed.", primary, cleanup);
            throw;
        }
    }

    internal void ThrowIfCallbackFailed()
    {
        Exception? failure = null;
        try { _context.ThrowIfCallbackFailed(); } catch (Exception error) { failure = error; }
        if (_closed)
            try { Cleanup(); } catch (Exception error) { failure = Combine(failure, error); }
        if (failure is not null) throw failure;
    }

    public void Dispose()
    {
        if (_cleaned) return;
        Exception? failure = null;
        if (!_closed && _window.State == UiWindowState.Open)
            try { _window.Dispose(); } catch (Exception error) { failure = error; }
        if (_closed)
            try { Cleanup(); } catch (Exception error) { failure = Combine(failure, error); }
        if (failure is not null) throw failure;
    }

    private void Cleanup()
    {
        if (_cleaned) return;
        _cleaned = true;
        Exception? failure = null;
        try { _root.RemoveChild(_label); } catch (Exception error) { failure = error; }
        try { _root.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        try { _context.Dispose(); } catch (Exception error) { failure = Combine(failure, error); }
        if (failure is not null) throw failure;
    }

    private static Exception Combine(Exception? first, Exception next) => first is null ? next : new AggregateException(first, next);

    private static Exception? WithoutRecordedFailure(Exception cleanup, Exception primary)
    {
        if (ReferenceEquals(cleanup, primary)) return null;
        if (cleanup is not AggregateException aggregate) return cleanup;
        Exception[] remaining = aggregate.InnerExceptions
            .Select(error => WithoutRecordedFailure(error, primary))
            .Where(error => error is not null)
            .Cast<Exception>()
            .ToArray();
        return remaining.Length switch
        {
            0 => null,
            1 => remaining[0],
            _ => new AggregateException(aggregate.Message, remaining)
        };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);

    private sealed class ProbeRenderFactory(IUiRenderFactory inner, Action<ControlFrame>? probe) : IUiRenderFactory
    {
        internal nint CapturedWindow { get; private set; }
        public void Validate(UiNativeTargetKind kind, UiFrameMode frame) => inner.Validate(kind, frame);
        public void ValidatePreview(UiNativeTargetKind kind) => inner.ValidatePreview(kind);
        public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind) => inner.ValidatePreviewCompatible(parentFactory, kind);
        public IUiContentBinding PrepareContent(UiRoot root) => inner.PrepareContent(root);
        public IUiDirectRenderSession CreateDirect(UiNativeTarget target) => inner.CreateDirect(target);
        public IUiPreviewRenderSession CreatePreviewSession() => inner.CreatePreviewSession();
        public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding)
        {
            CapturedWindow = target.Window;
            return new ProbeRenderSession(inner.Create(target, binding), probe);
        }
    }

    private sealed class ProbeRenderSession(IUiRenderSession inner, Action<ControlFrame>? probe) : IUiRenderSession
    {
        public PlainTextPreparer? PrepareText => inner.PrepareText;
        public InlineTextPreparer? PrepareInline => inner.PrepareInline;
        public TextEditorGeometryPreparer? PrepareEditor => inner.PrepareEditor;
        public TextBoxGeometryPreparer? PrepareTextBox => inner.PrepareTextBox;
        public TextContentMeasurer? MeasureText => inner.MeasureText;
        public InlineTextMaxContentMeasurer? MeasureInlineMaxContent => inner.MeasureInlineMaxContent;
        public InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic => inner.MeasureInlineIntrinsic;
        public bool Draw(ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay, UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget)
        {
            if (probe is not null)
                probe(frame as ControlFrame ?? throw new InvalidOperationException("The hosting probe requires a captured Core frame."));
            return inner.Draw(frame, overlay, geometry, paintTarget);
        }
        public UiRetirementResult Retire() => inner.Retire();
        public void Dispose() => inner.Dispose();
    }
}
