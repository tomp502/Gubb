using System.Reflection;
using System.Threading;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.Ui;

namespace Gubb.Project.Tests;

public sealed partial class ShippingBillingBindingAcceptanceTests
{
    internal static void RunActualForm(UiForm form, Action<UiWindow> exercise,
        Action<UiWindow>? nativeShowObserved = null, bool prepareTextGeometry = false)
        => RunActualForm(form, (window, _) => exercise(window), nativeShowObserved: nativeShowObserved,
            prepareTextGeometry: prepareTextGeometry);

    internal static void RunActualForm(UiForm form, Action<UiWindow, Func<int>> exercise,
        Exception? independentLoopFailure = null, bool captureNativeFailures = false,
        Action<UiWindow>? nativeShowObserved = null, bool clipboardNative = false, bool fileDropNative = false,
        bool prepareTextGeometry = false)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(exercise);
        var native = new TestNativeContext(exercise, independentLoopFailure, captureNativeFailures,
            nativeShowObserved, clipboardNative, fileDropNative);
        var rendering = new UiRendering(new TestRenderFactory(prepareTextGeometry));
        MethodInfo run = typeof(UiForm).GetMethod("Run", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            run.Invoke(form, [new Func<UiContext>(() => new UiContext(native, rendering, new UiContextOptions(UiExitMode.Explicit)))]);
        }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }

    internal static void ResizeHostedTestWindow(UiWindow window, double width, double height)
    {
        TestNativeWindow native = window.GetOpenNativeWindow<TestNativeWindow>();
        native.Resize(width, height);
        window.OnGeometryChanged();
    }

    private static Exception? CaptureFailure(Action action)
    {
        try { action(); return null; }
        catch (Exception error) { return error; }
    }

    private sealed class TestNativeContext(Action<UiWindow, Func<int>> exercise,
        Exception? independentLoopFailure, bool captureNativeFailures, Action<UiWindow>? nativeShowObserved,
        bool clipboardNative, bool fileDropNative) : IUiNativeContext
    {
        private UiWindow? _window;
        private readonly List<UiWindow> _windows = [];
        private readonly Dictionary<UiWindow, TestNativeWindow> _nativeWindows = new(ReferenceEqualityComparer.Instance);
        public void Open(IUiNativeWindowClient client)
        {
            UiWindow? observedWindow = null;
            Action showObserved = () => nativeShowObserved?.Invoke(observedWindow ??
                throw new InvalidOperationException("Native Show ran before the ordinary form window was available."));
            Action<Exception>? captureFailure = captureNativeFailures ? client.CaptureNativeFailure : null;
            TestNativeWindow nativeWindow = clipboardNative
                ? new ClipboardTestNativeWindow(client.CreationOptions, client.RunPosted, captureFailure, showObserved)
                : fileDropNative
                    ? new FileDropTestNativeWindow(client.CreationOptions, client.RunPosted, captureFailure, showObserved)
                    : new TestNativeWindow(client.CreationOptions, client.RunPosted, captureFailure, showObserved);
            client.Initialise(nativeWindow);
            UiWindow window = client.OrdinaryWindow ?? throw new InvalidOperationException("Form did not open an ordinary window.");
            observedWindow = window;
            _window ??= window;
            _windows.Add(window);
            _nativeWindows.Add(window, nativeWindow);
            client.Show();
        }
        public void Run(IUiNativeLoopClient context)
        {
            UiWindow window = _window ?? throw new InvalidOperationException("No form window was opened.");
            try
            {
                exercise(window, () => _nativeWindows[window].WaitAndDrainPosted());
                if (captureNativeFailures) _ = CaptureFailure(context.ThrowIfCallbackFailed);
            }
            finally
            {
                foreach (UiWindow open in _windows.AsEnumerable().Reverse())
                    if (open.State == UiWindowState.Open) open.RequestClose();
            }
            if (independentLoopFailure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(independentLoopFailure).Throw();
        }
        public bool Wake() => true;
        public void RetainUntilProcessExit() => throw new NotSupportedException();
        public void Dispose() { }
    }

    private class TestNativeWindow : IUiNativeWindow
    {
        private readonly ManualResetEventSlim _postReady;
        public WindowPostQueue Posts { get; }
        public UiNativeTarget Target { get; } = new(UiNativeTargetKind.Win32, 0, 1);
        public List<bool> MenuPointerCaptureChanges { get; } = [];
        public bool IsMenuPointerCaptureHeld { get; private set; }
        public UiNativeInputFacts InputFacts { get; set; } = new(true, true, true, false, false);
        public Action<bool>? MenuPointerCaptureCallback { get; set; }
        public Action? EndMenuNativeOwnershipCallback { get; set; }
        public int EndMenuNativeOwnershipCount { get; private set; }
        public int DestroyCount { get; private set; }
        public Exception? NextInvalidateFailure { get; set; }

        private readonly Action<Exception>? _captureNativeFailure;
        private readonly Action _showObserved;
        private readonly UiFrameSnapshot? _minimumContentFrame;
        public TestNativeWindow(UiWindowOptions options, Action<Action> runPosted,
            Action<Exception>? captureNativeFailure, Action showObserved)
        {
            _postReady = new ManualResetEventSlim();
            Posts = new WindowPostQueue(() => { _postReady.Set(); return true; });
            _width = Math.Max(options.Width, options.MinimumContentWidth ?? 0);
            _height = Math.Max(options.Height, options.MinimumContentHeight ?? 0);
            if (options.Frame == UiFrameMode.GubbDrawn &&
                (options.MinimumContentWidth is not null || options.MinimumContentHeight is not null))
            {
                double border = UiFrameChromeLayout.DrawnFrameBorder;
                double titleHeight = UiFrameChromeLayout.TitleHeight(options);
                _minimumContentFrame = new UiFrameSnapshot(UiNativeTargetKind.Win32, options.Title,
                    false, false, 0, 0, border, titleHeight, CaptionPolicy: options.CaptionPolicy);
            }
            _runPosted = runPosted;
            _captureNativeFailure = captureNativeFailure;
            _showObserved = showObserved;
        }

        private double _width;
        private double _height;
        private readonly Action<Action> _runPosted;
        public void Resize(double width, double height) { _width = width; _height = height; }
        public UiGeometrySnapshot? ReadGeometry()
        {
            if (_minimumContentFrame is not { } frame)
                return new(new WindowGeometry(new LogicalBounds(0, 0, _width, _height), 1),
                    checked((uint)_width), checked((uint)_height),
                    ContentPixelWidth: checked((uint)_width), ContentPixelHeight: checked((uint)_height));

            uint contentPixelWidth = checked((uint)Math.Ceiling(_width));
            uint contentPixelHeight = checked((uint)Math.Ceiling(_height));
            uint borderPixels = checked((uint)Math.Round(frame.Border, MidpointRounding.AwayFromZero));
            uint titlePixels = checked((uint)Math.Round(frame.TitleHeight, MidpointRounding.AwayFromZero));
            return new(new WindowGeometry(new LogicalBounds(0, 0, contentPixelWidth, contentPixelHeight), 1),
                checked(contentPixelWidth + borderPixels * 2),
                checked(contentPixelHeight + titlePixels + borderPixels),
                borderPixels, titlePixels, frame, contentPixelWidth, contentPixelHeight);
        }
        public void SetTitle(string title) { }
        public UiNativeInputFacts ReadInputFacts() => InputFacts;
        public void Show() => _showObserved();
        public void Invalidate()
        {
            Exception? failure = NextInvalidateFailure;
            NextInvalidateFailure = null;
            if (failure is not null) throw failure;
        }
        public void SetMenuPointerCapture(bool required)
        {
            MenuPointerCaptureChanges.Add(required);
            IsMenuPointerCaptureHeld = required;
            MenuPointerCaptureCallback?.Invoke(required);
        }
        public void EndMenuNativeOwnership()
        {
            EndMenuNativeOwnershipCount++;
            IsMenuPointerCaptureHeld = false;
            EndMenuNativeOwnershipCallback?.Invoke();
        }
        public void SetContinuousRendering(bool enabled) { }
        public void Destroy() { DestroyCount++; _postReady.Dispose(); }
        public void CaptureCallbackError(Exception error)
        {
            if (_captureNativeFailure is { } capture) capture(error);
            else throw error;
        }

        private int _postedCallbackCount;
        public int WaitAndDrainPosted()
        {
            if (!_postReady.Wait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("The sample did not post its asynchronous result within five seconds.");
            _postReady.Reset();
            try
            {
                Posts.AcknowledgeWake(() => Posts.RunBatch(action =>
                {
                    _runPosted(action);
                    Interlocked.Increment(ref _postedCallbackCount);
                }));
            }
            catch (Exception error) when (_captureNativeFailure is not null)
            {
                _captureNativeFailure(error);
            }
            return Interlocked.Exchange(ref _postedCallbackCount, 0);
        }
    }

    private sealed class ClipboardTestNativeWindow(UiWindowOptions options, Action<Action> runPosted,
        Action<Exception>? captureNativeFailure, Action showObserved)
        : TestNativeWindow(options, runPosted, captureNativeFailure, showObserved), IUiNativeClipboard
    {
        private readonly List<Action<ClipboardReadResult>> _callbacks = [];
        public int ClipboardReadCount => _callbacks.Count;
        public int ClipboardCancelCount { get; private set; }
        ClipboardWriteResult IUiNativeClipboard.WriteClipboardText(string text) => new(ClipboardStatus.Success);
        void IUiNativeClipboard.ReadClipboardText(Action<ClipboardReadResult> completed) => _callbacks.Add(completed);
        void IUiNativeClipboard.CancelClipboardRead(Action<ClipboardReadResult> completed) => ClipboardCancelCount++;
        internal void CompleteClipboardRead(int index, ClipboardReadResult result) => _callbacks[index](result);
    }

    private sealed class FileDropTestNativeWindow(UiWindowOptions options, Action<Action> runPosted,
        Action<Exception>? captureNativeFailure, Action showObserved)
        : TestNativeWindow(options, runPosted, captureNativeFailure, showObserved), IUiNativeFileDrop
    {
        private Func<double, double, bool>? _canAccept;
        private Action<IReadOnlyList<string>, double, double>? _deliver;
        void IUiNativeFileDrop.SetFileDropHandler(Func<double, double, bool>? canAccept,
            Action<IReadOnlyList<string>, double, double>? handler)
        {
            _canAccept = canAccept;
            _deliver = handler;
        }

        internal Action<IReadOnlyList<string>, double, double> CaptureDelivery() =>
            _deliver ?? throw new InvalidOperationException("No file-drop callback is installed.");

        internal bool Offer(IReadOnlyList<string> paths, double x, double y)
        {
            if (_canAccept?.Invoke(x, y) != true || _deliver is not { } deliver) return false;
            deliver(paths, x, y);
            return true;
        }
    }

    private sealed class TestRenderFactory(bool prepareTextGeometry = false) : IUiRenderFactory
    {
        public void Validate(UiNativeTargetKind kind, UiFrameMode frame) { }
        public void ValidatePreview(UiNativeTargetKind kind) { }
        public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind) { }
        public IUiContentBinding PrepareContent(UiRoot root) => new EmptyBinding();
        public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding) => new TestRenderSession(prepareTextGeometry);
        public IUiDirectRenderSession CreateDirect(UiNativeTarget target) => throw new NotSupportedException();
        public IUiPreviewRenderSession CreatePreviewSession() => throw new NotSupportedException();
    }

    private sealed class EmptyBinding : IUiContentBinding
    {
        public void ValidateAttachment(Control control) { }
        public Control? ContinuousControl => null;
        public void ReleaseReservation() { }
    }

    private sealed class PrivateDerivedTextEditor : TextEditor { }

    private sealed class TestRenderSession : IUiRenderSession
    {
        private readonly TextPreparation _text = new(new DeterministicTextShaper());
        private readonly bool _prepareTextGeometry;
        internal TestRenderSession(bool prepareTextGeometry) => _prepareTextGeometry = prepareTextGeometry;
        public PlainTextPreparer? PrepareText => _text.Prepare;
        public InlineTextPreparer? PrepareInline => _text.PrepareInline;
        public TextEditorGeometryPreparer? PrepareEditor => _prepareTextGeometry ? _text.PrepareEditor : null;
        public TextBoxGeometryPreparer? PrepareTextBox => _prepareTextGeometry ? _text.PrepareTextBox : null;
        public TextContentMeasurer? MeasureText => (text, family, size, wrap, weight, _, includeBaseline) =>
            _text.MeasureText(text, family, size, wrap, weight, includeBaseline: includeBaseline);
        public InlineTextMaxContentMeasurer? MeasureInlineMaxContent => _text.MeasureInlineMaxContent;
        public InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic => _text.MeasureInlineIntrinsic;
        public Exception? NextDrawFailure { get; set; }
        public Exception? NextRetireFailure { get; set; }
        public bool Draw(ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay, UiGeometrySnapshot geometry,
            UiNativePaintTarget? paintTarget)
        {
            Exception? failure = NextDrawFailure;
            NextDrawFailure = null;
            if (failure is not null) throw failure;
            return true;
        }
        public UiRetirementResult Retire()
        {
            Exception? failure = NextRetireFailure;
            NextRetireFailure = null;
            return new(UiRetirementState.Retired, failure);
        }
        public void Dispose() => _text.Dispose();
    }

    private sealed class DeterministicTextShaper : ITextShapingProvider
    {
        public ShapedText Shape(string text, int size26Dot6, string? fontFamily = null, FontWeight weight = FontWeight.Normal) => Make(text, size26Dot6, weight);
        public ShapedText ShapeResolved(string text, int size26Dot6, int faceId) => Make(text, size26Dot6, faceId == 2 ? FontWeight.Bold : FontWeight.Normal);
        public ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "fixture", FontWeight weight = FontWeight.Normal) => Make(text, size26Dot6, weight);
        public int ResolveFaceId(string? fontFamily, FontWeight weight = FontWeight.Normal) => weight == FontWeight.Bold ? 2 : 1;
        public void Dispose() { }

        private static ShapedText Make(string text, int size26Dot6, FontWeight weight)
        {
            float size = size26Dot6 / 64f;
            float advance = size * (weight == FontWeight.Bold ? .3f : .2f);
            var glyphs = new ShapedGlyph[text.Length];
            for (int index = 0; index < text.Length; index++)
                glyphs[index] = new ShapedGlyph(text[index], text[index] == ' ' ? size * .1f : advance, 0, 0, 0, index,
                    weight == FontWeight.Bold ? 2 : 1);
            return new ShapedText(size * .4f, -size * .1f, size * .1f, glyphs);
        }
    }
}
