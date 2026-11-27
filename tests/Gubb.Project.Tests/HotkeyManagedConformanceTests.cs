using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Shortcuts;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class HotkeyManagedConformanceTests
{
    [Test]
    public void Hotkey_registration_validates_chords_and_tracks_lifetime_on_a_dormant_window()
    {
        var factory = new FailFastRenderFactory();
        var native = new FailFastNativeContext();
        var rendering = new UiRendering(factory);
        var context = new UiContext(native, rendering, new UiContextOptions(UiExitMode.Explicit));
        using var root = new UiRoot();
        var window = new UiWindow(context, rendering, UiContent.Automatic(root), new UiWindowOptions("test", 100, 100), new EmptyContentBinding());
        int invoked = 0;

        try
        {
            Assert.Throws<ArgumentException>(() => Hotkeys.Register(window, new KeyChord(Hotkey.F10), () => invoked++));
            Assert.Throws<ArgumentException>(() => Hotkeys.Register(window, new KeyChord(Hotkey.F), () => invoked++));
            Assert.Throws<ArgumentOutOfRangeException>(() => Hotkeys.RegisterCharacter(window, ' ', () => invoked++));
            IDisposable registration = Hotkeys.Register(window, new KeyChord(Hotkey.F, KeyModifiers.Control), () => invoked++);

            Assert.That(window.HasFunctionKey((int)Hotkey.F, UiKeyModifiers.Control), Is.True);
            Assert.That(window.DispatchFunctionKey((int)Hotkey.F, UiKeyModifiers.Control, repeat: false), Is.False);
            Assert.That(invoked, Is.Zero);
            registration.Dispose();
            Assert.That(window.HasFunctionKey((int)Hotkey.F, UiKeyModifiers.Control), Is.False);
            using (Hotkeys.RegisterCharacter(window, '?', () => invoked++))
            {
                Assert.That(window.HasCharacterShortcut('?'), Is.True);
                Assert.That(window.DispatchCharacterShortcut('?', UiKeyModifiers.None, repeat: false), Is.False);
            }
            Assert.That(window.HasCharacterShortcut('?'), Is.False);
            Assert.That(factory.CallCount, Is.Zero);
            Assert.That((native.OpenCalls, native.RunCalls, native.WakeCalls), Is.EqualTo((0, 0, 0)));
        }
        finally
        {
            window.StopFunctionKeys();
            context.Dispose();
        }
        Assert.That(native.DisposeCalls, Is.EqualTo(1));
    }

    private sealed class FailFastNativeContext : IUiNativeContext
    {
        internal int OpenCalls { get; private set; }
        internal int RunCalls { get; private set; }
        internal int WakeCalls { get; private set; }
        internal int DisposeCalls { get; private set; }
        public void Open(IUiNativeWindowClient window) { OpenCalls++; throw new InvalidOperationException("Native Open must not be called by this dormant-window test."); }
        public void Run(IUiNativeLoopClient context) { RunCalls++; throw new InvalidOperationException("Native Run must not be called by this dormant-window test."); }
        public bool Wake() { WakeCalls++; throw new InvalidOperationException("Native Wake must not be called by this dormant-window test."); }
        public void RetainUntilProcessExit() => throw new InvalidOperationException("Retain must not be called by this test.");
        public void Dispose() => DisposeCalls++;
    }

    private sealed class FailFastRenderFactory : IUiRenderFactory
    {
        internal int CallCount { get; private set; }
        private InvalidOperationException Unexpected() { CallCount++; return new("Rendering must not be invoked by this dormant-window test."); }
        public void Validate(UiNativeTargetKind kind, UiFrameMode frame) => throw Unexpected();
        public void ValidatePreview(UiNativeTargetKind kind) => throw Unexpected();
        public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind) => throw Unexpected();
        public IUiContentBinding PrepareContent(UiRoot root) => throw Unexpected();
        public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding) => throw Unexpected();
        public IUiDirectRenderSession CreateDirect(UiNativeTarget target) => throw Unexpected();
        public IUiPreviewRenderSession CreatePreviewSession() => throw Unexpected();
    }

    private sealed class EmptyContentBinding : IUiContentBinding
    {
        public void ValidateAttachment(Control control) => throw new InvalidOperationException("No content attachment is expected.");
        public Control? ContinuousControl => null;
        public void ReleaseReservation() { }
    }
}
