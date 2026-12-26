using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using Gubb.Assets;
using Gubb.Hosting;
using Gubb.Hosting.Win32;
using Gubb.Proofs.Win32;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class NativeCleanupLifetimeTests
{
    private sealed class FakeWaylandCpuBuffer(int width, int height) : Gubb.Hosting.Wayland.IWaylandCpuBuffer
    {
        private readonly byte[] _pixels = new byte[checked(width * height * 4)];
        public int Width { get; } = width;
        public int Height { get; } = height;
        public nint Proxy => 1;
        public Memory<byte> Pixels => _pixels;
        public bool IsReleased { get; private set; } = true;
        public bool IsDisposed { get; private set; }
        public void MarkSubmitted() => IsReleased = false;
        public void Release() => IsReleased = true;
        public void Dispose() => IsDisposed = true;
    }

    [TestCase(0u, "NoPreference")]
    [TestCase(1u, "Dark")]
    [TestCase(2u, "Light")]
    [TestCase(3u, "NoPreference")]
    public void WaylandPortalColourSchemeMapsToSystemAppearance(uint value, string expected)
    {
        Assert.That(Gubb.Hosting.Wayland.WaylandSystemAppearance.Map(value).ToString(), Is.EqualTo(expected));
    }

    [Test]
    public void WaylandFrameCallbackPublishesOnlyAfterListenerRegistration()
    {
        nint callback = 0, listener = 0;
        var calls = new List<string>();
        Gubb.Hosting.Wayland.WaylandNativeWindow.EnsureFrameCallback(ref callback, ref listener,
            () => { calls.Add("request"); return (nint)11; },
            candidate =>
            {
                calls.Add($"listen:{candidate}");
                Assert.That((callback, listener), Is.EqualTo(((nint)0, (nint)0)),
                    "Neither slot is published while the listener is being acquired.");
                return (nint)22;
            },
            (candidate, candidateListener) => { calls.Add($"register:{candidate}:{candidateListener}"); return 0; },
            (ref nint candidate) => { calls.Add($"destroy:{candidate}"); candidate = 0; });

        Assert.That(calls, Is.EqualTo(new[] { "request", "listen:11" }));
        Assert.That(callback, Is.EqualTo((nint)11));
        Assert.That(listener, Is.EqualTo((nint)22));

        Gubb.Hosting.Wayland.WaylandNativeWindow.EnsureFrameCallback(ref callback, ref listener,
            () => throw new AssertionException("An outstanding callback must be reused."),
            _ => throw new AssertionException("An outstanding callback must be reused."),
            (_, _) => throw new AssertionException("An outstanding callback must be reused."),
            (ref nint _) => throw new AssertionException("An outstanding callback must be reused."));
    }

    [Test]
    public void WaylandFrameCallbackFailedRegistrationDestroysCandidateAndKeepsExistingListener()
    {
        nint callback = 0, listener = 31;
        var calls = new List<string>();

        InvalidOperationException actual = Assert.Throws<InvalidOperationException>(() =>
            Gubb.Hosting.Wayland.WaylandNativeWindow.EnsureFrameCallback(ref callback, ref listener,
                () => { calls.Add("request"); return (nint)41; },
                _ => throw new AssertionException("Existing listener should be registered."),
                (candidate, candidateListener) =>
                {
                    calls.Add($"register:{candidate}:{candidateListener}");
                    return 1;
                },
                (ref nint candidate) => { calls.Add($"destroy:{candidate}"); candidate = 0; }))!;

        Assert.That(actual.Message, Is.EqualTo("wl_callback listener registration failed."));
        Assert.That(calls, Is.EqualTo(new[] { "request", "register:41:31", "destroy:41" }));
        Assert.That(callback, Is.EqualTo((nint)0));
        Assert.That(listener, Is.EqualTo((nint)31));
    }

    [Test]
    public void WaylandFrameCallbackNullAcquisitionDoesNotRegisterOrPublish()
    {
        nint callback = 0, listener = 0;
        int listens = 0, registrations = 0, destroys = 0;
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            Gubb.Hosting.Wayland.WaylandNativeWindow.EnsureFrameCallback(ref callback, ref listener,
                () => 0,
                _ => { listens++; return (nint)5; },
                (_, _) => { registrations++; return 0; },
                (ref nint _) => destroys++))!;

        Assert.That(error.Message, Is.EqualTo("wl_surface frame callback creation failed."));
        Assert.That((listens, registrations, destroys), Is.EqualTo((0, 0, 0)));
        Assert.That((callback, listener), Is.EqualTo(((nint)0, (nint)0)));
    }

    [Test]
    public void WaylandFrameCallbackListenerFailureDestroysOnlyCandidateAndPreservesError()
    {
        nint callback = 0, listener = 0;
        var failure = new InvalidOperationException("listener allocation");
        var calls = new List<string>();
        InvalidOperationException actual = Assert.Throws<InvalidOperationException>(() =>
            Gubb.Hosting.Wayland.WaylandNativeWindow.EnsureFrameCallback(ref callback, ref listener,
                () => { calls.Add("request"); return (nint)15; },
                _ => { calls.Add("listen:15"); throw failure; },
                (_, _) => throw new AssertionException("Registration is not reached after listen fails."),
                (ref nint candidate) => { calls.Add($"destroy:{candidate}"); candidate = 0; }))!;

        Assert.That(actual, Is.SameAs(failure));
        Assert.That(calls, Is.EqualTo(new[] { "request", "listen:15", "destroy:15" }));
        Assert.That((callback, listener), Is.EqualTo(((nint)0, (nint)0)));
    }

    [Test]
    public void WaylandCpuPresenterNeverReusesAnInFlightBufferAndKeepsAtMostTwoSlots()
    {
        var buffers = new List<FakeWaylandCpuBuffer>();
        var presenter = new Gubb.Hosting.Wayland.WaylandCpuPresenter((width, height) =>
        {
            var buffer = new FakeWaylandCpuBuffer(width, height);
            buffers.Add(buffer);
            return buffer;
        }, static (_, _, _) => { });

        Assert.That(presenter.TryAcquire(2, 2, null, out Memory<byte> firstPixels), Is.True);
        firstPixels.Span[0] = 42;
        presenter.Present(2, 2, null);
        Assert.That(presenter.TryAcquire(2, 2, null, out _), Is.True);
        presenter.Present(2, 2, null);
        Assert.That(buffers, Has.Count.EqualTo(2));
        Assert.That(presenter.TryAcquire(2, 2, null, out _), Is.False, "both buffers remain owned by the compositor");

        buffers[0].Release();
        Assert.That(presenter.TryAcquire(2, 2, null, out Memory<byte> releasedPixels), Is.True);
        Assert.That(releasedPixels.Span[0], Is.EqualTo(42), "the released buffer keeps its contents until the next frame writes it");
        presenter.Dispose();
        Assert.That(buffers, Has.All.Property(nameof(FakeWaylandCpuBuffer.IsDisposed)).True);
    }

    [Test]
    public void WaylandCpuPresenterReplacesOnlyReleasedBuffersAfterResize()
    {
        var buffers = new List<FakeWaylandCpuBuffer>();
        var presenter = new Gubb.Hosting.Wayland.WaylandCpuPresenter((width, height) =>
        {
            var buffer = new FakeWaylandCpuBuffer(width, height);
            buffers.Add(buffer);
            return buffer;
        }, static (_, _, _) => { });

        Assert.That(presenter.TryAcquire(2, 2, null, out _), Is.True);
        presenter.Present(2, 2, null);
        Assert.That(presenter.TryAcquire(3, 2, null, out _), Is.True);
        presenter.Present(3, 2, null);
        Assert.That(presenter.TryAcquire(4, 2, null, out _), Is.False);

        buffers[0].Release();
        Assert.That(presenter.TryAcquire(4, 2, null, out _), Is.True);
        Assert.That(buffers[0].IsDisposed, Is.True, "the released old-size slot is retired before replacement");
        Assert.That(buffers[1].IsDisposed, Is.False, "the compositor-owned slot remains mapped and untouched");
        presenter.Dispose();
    }

    [Test]
    public void WaylandCpuPresenterCanRetryAfterBufferAllocationOrListenerFailureAndRetiresBusyBuffers()
    {
        int attempts = 0;
        FakeWaylandCpuBuffer? allocated = null;
        var presenter = new Gubb.Hosting.Wayland.WaylandCpuPresenter((width, height) =>
        {
            if (attempts++ == 0) throw new InvalidOperationException("wl_buffer listener registration failed.");
            return allocated = new FakeWaylandCpuBuffer(width, height);
        }, static (_, _, _) => { });

        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() =>
            presenter.TryAcquire(2, 2, null, out _))!;
        Assert.That(failure.Message, Is.EqualTo("wl_buffer listener registration failed."));
        Assert.That(presenter.TryAcquire(2, 2, null, out _), Is.True, "failed creation does not occupy either slot");
        presenter.Present(2, 2, null);
        presenter.Dispose();
        Assert.That(allocated!.IsDisposed, Is.True, "closing retires a buffer still awaiting compositor release");
    }

    [Test]
    public void WaylandFrameCallbackPublishesReusedListenerAfterSuccessfulRegistration()
    {
        nint callback = 0, listener = 25;
        var calls = new List<string>();
        Gubb.Hosting.Wayland.WaylandNativeWindow.EnsureFrameCallback(ref callback, ref listener,
            () => { calls.Add("request"); return (nint)35; },
            _ => throw new AssertionException("The existing listener is reused."),
            (candidate, candidateListener) =>
            {
                calls.Add($"register:{candidate}:{candidateListener}");
                Assert.That(callback, Is.EqualTo((nint)0), "The callback is not published during registration.");
                return 0;
            },
            (ref nint _) => throw new AssertionException("No cleanup is needed."));

        Assert.That(calls, Is.EqualTo(new[] { "request", "register:35:25" }));
        Assert.That((callback, listener), Is.EqualTo(((nint)35, (nint)25)));
    }

    [Test]
    public void WaylandToplevelRejectsNullBeforeResolvingParent()
    {
        nint toplevel = 0, owner = 99;
        int parentResolutions = 0, parentAssignments = 0;
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            Gubb.Hosting.Wayland.WaylandNativeWindow.CreateToplevel(ref toplevel,
                () => 0,
                () => { parentResolutions++; return owner; },
                (_, _) => parentAssignments++))!;

        Assert.That(error.Message, Is.EqualTo("xdg_toplevel creation failed."));
        Assert.That(toplevel, Is.EqualTo((nint)0));
        Assert.That(owner, Is.EqualTo((nint)99));
        Assert.That((parentResolutions, parentAssignments), Is.EqualTo((0, 0)));
    }

    [Test]
    public void WaylandToplevelSetsBorrowedParentOnlyAfterSuccessfulCreation()
    {
        nint toplevel = 0;
        var calls = new List<string>();
        Gubb.Hosting.Wayland.WaylandNativeWindow.CreateToplevel(ref toplevel,
            () => { calls.Add("create"); return (nint)51; },
            () => { calls.Add("resolve-parent"); return (nint)63; },
            (child, parent) => calls.Add($"parent:{child}:{parent}"));

        Assert.That(toplevel, Is.EqualTo((nint)51));
        Assert.That(calls, Is.EqualTo(new[] { "create", "resolve-parent", "parent:51:63" }));
    }

    [TestCase(2u, false)]
    [TestCase(3u, true)]
    public void WaylandSeatRetirementUsesVersionedDestroyBeforeListenerRelease(uint version, bool opcodeDestroy)
    {
        nint proxySlot = 71, listenerSlot = 81;
        var calls = new List<string>();
        Gubb.Hosting.Wayland.WaylandNativeContext.RetireSeatInput(ref proxySlot, ref listenerSlot, 71, 81, 9,
            proxy => { calls.Add($"version:{proxy}"); return version; },
            (ref nint proxy, uint opcode) => { calls.Add($"opcode-destroy:{proxy}:{opcode}"); proxy = 0; },
            (ref nint proxy) => { calls.Add($"destroy:{proxy}"); proxy = 0; },
            listener =>
            {
                calls.Add($"release-listener:{listener}:{proxySlot}");
                Assert.That(proxySlot, Is.EqualTo((nint)0), "The proxy must be destroyed before releasing its listener.");
            });

        Assert.That(calls, Is.EqualTo(opcodeDestroy
            ? new[] { "version:71", "opcode-destroy:71:9", "release-listener:81:0" }
            : new[] { "version:71", "destroy:71", "release-listener:81:0" }));
        Assert.That((proxySlot, listenerSlot), Is.EqualTo(((nint)0, (nint)0)));
    }

    [Test]
    public void WaylandSeatRetirementRetainsListenerWhenProxyDestroyFails()
    {
        nint proxySlot = 91, listenerSlot = 101;
        int releases = 0;
        var failure = new InvalidOperationException("destroy refused");
        InvalidOperationException actual = Assert.Throws<InvalidOperationException>(() =>
            Gubb.Hosting.Wayland.WaylandNativeContext.RetireSeatInput(ref proxySlot,
            ref listenerSlot, 91, 101, 4, _ => 2,
            (ref nint proxy, uint opcode) => throw new AssertionException("Old protocol destroy is not selected."),
            (ref nint _) => throw failure,
            _ => releases++))!;

        Assert.That(actual, Is.SameAs(failure));
        Assert.That(proxySlot, Is.EqualTo((nint)91));
        Assert.That(listenerSlot, Is.EqualTo((nint)101));
        Assert.That(releases, Is.Zero);
    }

    [Test]
    public void WaylandSeatRetirementReleasesDepartingListenerAndPreservesSuccessorSlots()
    {
        nint proxySlot = 111, listenerSlot = 121;
        var calls = new List<string>();
        var callbacks = new Dictionary<nint, Action>
        {
            [121] = () => calls.Add("invoke-old"),
            [221] = () => calls.Add("invoke-current")
        };
        Gubb.Hosting.Wayland.WaylandNativeContext.RetireSeatInput(ref proxySlot, ref listenerSlot, 111, 121, 5,
            _ => 3,
            (ref nint proxy, uint opcode) =>
            {
                calls.Add($"destroy-old:{proxy}:{opcode}");
                proxySlot = 211;
                listenerSlot = 221;
                proxy = 0;
            },
            (ref nint _) => throw new AssertionException("Protocol destroy is selected."),
            listener =>
            {
                calls.Add($"release-old-listener:{listener}");
                callbacks.Remove(listener);
            });

        Assert.That(calls, Is.EqualTo(new[] { "destroy-old:111:5", "release-old-listener:121" }));
        Assert.That((proxySlot, listenerSlot), Is.EqualTo(((nint)211, (nint)221)));
        Assert.That(callbacks.ContainsKey(121), Is.False);
        Assert.That(callbacks.ContainsKey(221), Is.True);
        callbacks[221]();
        Assert.That(calls[^1], Is.EqualTo("invoke-current"));

        Gubb.Hosting.Wayland.WaylandNativeContext.RetireSeatInput(ref proxySlot, ref listenerSlot,
            proxySlot, listenerSlot, 5,
            _ => 2,
            (ref nint proxy, uint opcode) => throw new AssertionException("Local destroy is selected."),
            (ref nint proxy) => { calls.Add($"destroy-current:{proxy}"); proxy = 0; },
            listener =>
            {
                calls.Add($"release-current-listener:{listener}");
                callbacks.Remove(listener);
            });

        Assert.That(calls.TakeLast(2), Is.EqualTo(new[] { "destroy-current:211", "release-current-listener:221" }));
        Assert.That((proxySlot, listenerSlot), Is.EqualTo(((nint)0, (nint)0)));
        Assert.That(callbacks, Is.Empty);
    }

    [Test]
    public void WaylandClipboardPipeSetupFailureAttemptsBothClosesAndPreservesErrorOrder()
    {
        var setup = new InvalidOperationException("setup");
        var readClose = new InvalidOperationException("read close");
        var writeClose = new InvalidOperationException("write close");
        var calls = new List<string>();

        AggregateException error = Assert.Throws<AggregateException>(() =>
            Gubb.Platform.Wayland.WaylandClipboardPipe.Create(
                () => { calls.Add("acquire"); return (41, 73); },
                descriptor => { calls.Add($"set-nonblocking:{descriptor}"); throw setup; },
                descriptor =>
                {
                    calls.Add($"close:{descriptor}");
                    throw descriptor == 41 ? readClose : writeClose;
                }))!;

        Assert.That(calls, Is.EqualTo(new[] { "acquire", "set-nonblocking:41", "close:41", "close:73" }));
        Assert.That(error.InnerExceptions, Is.EqualTo(new Exception[] { setup, readClose, writeClose }));
        Assert.That(error.InnerExceptions[0], Is.SameAs(setup));
        Assert.That(error.InnerExceptions[1], Is.SameAs(readClose));
        Assert.That(error.InnerExceptions[2], Is.SameAs(writeClose));
    }

    [Test]
    public void WaylandClipboardPipeSuccessReturnsDescriptorsAndAcquisitionFailureDoesNotClose()
    {
        var calls = new List<string>();
        (int Read, int Write) result = Gubb.Platform.Wayland.WaylandClipboardPipe.Create(
            () => { calls.Add("acquire"); return (41, 73); },
            descriptor => calls.Add($"set-nonblocking:{descriptor}"),
            descriptor => calls.Add($"close:{descriptor}"));
        Assert.That(result, Is.EqualTo((41, 73)));
        Assert.That(calls, Is.EqualTo(new[] { "acquire", "set-nonblocking:41" }));

        calls.Clear();
        var failure = new InvalidOperationException("acquire");
        InvalidOperationException actual = Assert.Throws<InvalidOperationException>(() =>
            Gubb.Platform.Wayland.WaylandClipboardPipe.Create(
                () => { calls.Add("acquire"); throw failure; },
                _ => calls.Add("set-nonblocking"),
                descriptor => calls.Add($"close:{descriptor}")))!;
        Assert.That(actual, Is.SameAs(failure));
        Assert.That(calls, Is.EqualTo(new[] { "acquire" }));
    }

    [Test]
    public void WindowCleanupRetriesRetainedHandle() => Assert.That(NativeCleanupLifetimeCheck.RunWindowRetry(), Is.GreaterThan(0));

    [Test]
    public void ClassCleanupRetriesRetainedRegistration() => Assert.That(NativeCleanupLifetimeCheck.RunClassRetry(), Is.GreaterThan(0));

    [Test]
    public void FailedCleanupOwnerTrackingRetainsOnlyUnresolvedOwners() => Assert.That(NativeCleanupLifetimeCheck.RunFailedOwnerTracking(), Is.GreaterThan(0));

    [Test]
    public void UiContextCleanupRetryIsIdempotentAndOwnerThreadBound() => Assert.That(NativeCleanupLifetimeCheck.RunUiContextRetry(), Is.GreaterThan(0));

    [Test]
    public void GdiTextResourcesRetryWithoutReleasingTwice() => Assert.That(NativeCleanupLifetimeCheck.RunTextResourceRetries(), Is.GreaterThan(0));

    [Test]
    [Platform("Win")]
    public void Win32GameWindowDisposeRetriesRetainedWakeWindowCleanup() => AssertGameWindowCleanupRetry(retryClass: false);

    [Test]
    [Platform("Win")]
    public void Win32GameWindowDisposeRetriesRetainedWakeClassCleanup() => AssertGameWindowCleanupRetry(retryClass: true);

    [Test]
    [TestCase(false)]
    [TestCase(true)]
    [Platform("Win")]
    public void GdiAlphaCreationRetainsPartialSurfaceUntilCleanupRetry(bool image)
    {
        using var proofSurface = new GdiTextProofSurface("Arial", 12, FontWeight.Normal, 96, 40, 40);
        var defaults = new GdiAlphaNativeOperations();
        nint alphaDc = 0;
        nint alphaBitmap = 0;
        bool failNextFlush = true;
        int deleteDcCalls = 0;
        int alphaBitmapDeleteCalls = 0;
        bool failNextDeleteDc = true;
        bool restoredOriginalBitmap = false;
        bool deletedBitmapWhileDcLive = false;
        var native = new GdiAlphaNativeOperations
        {
            CreateCompatibleDC = compatibleDc =>
            {
                alphaDc = defaults.CreateCompatibleDC(compatibleDc);
                return alphaDc;
            },
            CreateAlphaDibSection = (nint compatibleDc, int width, int height, out nint bits) =>
            {
                alphaBitmap = defaults.CreateAlphaDibSection(compatibleDc, width, height, out bits);
                return alphaBitmap;
            },
            SelectObject = (dc, value) =>
            {
                nint previous = defaults.SelectObject(dc, value);
                if (dc == alphaDc && alphaBitmap != 0 && value != alphaBitmap && previous == alphaBitmap)
                    restoredOriginalBitmap = true;
                return previous;
            },
            GdiFlush = () =>
            {
                if (failNextFlush)
                {
                    failNextFlush = false;
                    Marshal.SetLastPInvokeError(5);
                    return false;
                }
                return defaults.GdiFlush();
            },
            DeleteDC = dc =>
            {
                deleteDcCalls++;
                if (failNextDeleteDc)
                {
                    failNextDeleteDc = false;
                    Marshal.SetLastPInvokeError(6);
                    return false;
                }
                bool deleted = defaults.DeleteDC(dc);
                if (deleted && dc == alphaDc) alphaDc = 0;
                return deleted;
            },
            DeleteObject = bitmap =>
            {
                if (bitmap == alphaBitmap)
                {
                    alphaBitmapDeleteCalls++;
                    deletedBitmapWhileDcLive |= alphaDc != 0;
                }
                return defaults.DeleteObject(bitmap);
            }
        };
        GdiRenderSession? owner = null;
        try
        {
            var createdOwner = new GdiRenderSession(0, native);
            owner = createdOwner;

            AggregateException failure = Assert.Throws<AggregateException>(() =>
            {
                if (image)
                    GdiDrawingContext.GdiAlphaSurface.CreateImage(proofSurface.DeviceContext,
                        new DecodedRasterImage(1, 1, [0, 0, 0, 0]), createdOwner);
                else
                    GdiDrawingContext.GdiAlphaSurface.Create(proofSurface.DeviceContext, [0, 0, 0, 0], createdOwner);
            })!;
            Assert.That(failure.InnerExceptions, Has.Count.EqualTo(2));
            Assert.That(((Win32Exception)failure.InnerExceptions[0]).NativeErrorCode, Is.EqualTo(5));
            Assert.That(((Win32Exception)failure.InnerExceptions[1]).NativeErrorCode, Is.EqualTo(6));
            Assert.That(alphaDc, Is.Not.EqualTo(IntPtr.Zero));
            Assert.That(alphaBitmap, Is.Not.EqualTo(IntPtr.Zero));
            Assert.That(createdOwner.PendingAlphaSurfaceCount, Is.EqualTo(1));
            Assert.That(alphaBitmapDeleteCalls, Is.Zero, "A selected bitmap must remain allocated while its DC is retained.");
            Assert.That(deleteDcCalls, Is.EqualTo(1));
            Assert.That(restoredOriginalBitmap, Is.True);
            Assert.That(deletedBitmapWhileDcLive, Is.False);

            UiRetirementResult retired = createdOwner.Retire();
            Assert.That(retired.State, Is.EqualTo(UiRetirementState.Retired));
            Assert.That(retired.Error, Is.Null);
            Assert.That(createdOwner.PendingAlphaSurfaceCount, Is.Zero);
            Assert.That(alphaDc, Is.EqualTo(IntPtr.Zero));
            Assert.That(alphaBitmapDeleteCalls, Is.EqualTo(1));
            Assert.That(deletedBitmapWhileDcLive, Is.False);

            Assert.That(createdOwner.Retire(), Is.EqualTo(retired));
            createdOwner.Dispose();
            Assert.That(deleteDcCalls, Is.EqualTo(2));
            Assert.That(alphaBitmapDeleteCalls, Is.EqualTo(1));
        }
        finally
        {
            failNextFlush = false;
            failNextDeleteDc = false;
            try { owner?.Retire(); }
            finally { proofSurface.Dispose(); }
        }
    }

    [Test]
    [Platform("Win")]
    public void ShellIconSurfaceRetriesBitmapRestoreAndDcBeforeDeletingBitmap()
    {
        Assert.That(Win32ShellIcon.RetryPendingSurfaces(), Is.Null);
        var defaults = new GdiAlphaNativeOperations();
        int selectCalls = 0, deleteDcCalls = 0, deleteBitmapCalls = 0;
        bool failRestore = true, failDeleteDc = true;
        var calls = new List<string>();
        var selectedObjects = new List<(nint Dc, nint Object)>();
        var deletedDcs = new List<nint>();
        var deletedBitmaps = new List<nint>();
        var surface = new Win32ShellIcon.DibSurface(2, 2, 0,
            (dc, value) =>
            {
                calls.Add("select");
                selectCalls++;
                selectedObjects.Add((dc, value));
                if (failRestore)
                {
                    failRestore = false;
                    Marshal.SetLastPInvokeError(5);
                    return 0;
                }
                return defaults.SelectObject(dc, value);
            },
            dc =>
            {
                calls.Add("delete-dc");
                deleteDcCalls++;
                deletedDcs.Add(dc);
                if (failDeleteDc)
                {
                    failDeleteDc = false;
                    Marshal.SetLastPInvokeError(6);
                    return false;
                }
                return defaults.DeleteDC(dc);
            },
            bitmap =>
            {
                calls.Add("delete-bitmap");
                deleteBitmapCalls++;
                deletedBitmaps.Add(bitmap);
                return defaults.DeleteObject(bitmap);
            });
        try
        {
            Assert.That(surface.IsValid, Is.True);
            nint dc = surface.Dc;
            nint bitmap = surface.Handle;

            AggregateException failure = Assert.Throws<AggregateException>(() => surface.Dispose())!;
            Assert.That(failure.InnerExceptions, Has.Count.EqualTo(2));
            Assert.That(((Win32Exception)failure.InnerExceptions[0]).NativeErrorCode, Is.EqualTo(5));
            Assert.That(((Win32Exception)failure.InnerExceptions[1]).NativeErrorCode, Is.EqualTo(6));
            Assert.That(surface.Dc, Is.EqualTo(dc));
            Assert.That(surface.Handle, Is.EqualTo(bitmap));
            Assert.That(surface.IsReleased, Is.False);
            Assert.That(calls, Is.EqualTo(new[] { "select", "delete-dc" }));
            Assert.That(deleteBitmapCalls, Is.Zero, "The bitmap must remain allocated while its DC is retained.");

            Assert.That(Win32ShellIcon.RetryPendingSurfaces(), Is.Null);
            Assert.That(surface.IsReleased, Is.True);
            Assert.That(surface.Dc, Is.EqualTo(IntPtr.Zero));
            Assert.That(surface.Handle, Is.EqualTo(IntPtr.Zero));
            Assert.That(calls, Is.EqualTo(new[] { "select", "delete-dc", "select", "delete-dc", "delete-bitmap" }));
            Assert.That(selectCalls, Is.EqualTo(2));
            Assert.That(deleteDcCalls, Is.EqualTo(2));
            Assert.That(deleteBitmapCalls, Is.EqualTo(1));
            Assert.That(selectedObjects, Has.Count.EqualTo(2));
            Assert.That(selectedObjects.All(item => item.Dc == dc && item.Object != bitmap), Is.True);
            Assert.That(deletedDcs, Is.All.EqualTo(dc));
            Assert.That(deletedBitmaps, Is.EqualTo(new[] { bitmap }));

            surface.Dispose();
            Assert.That(Win32ShellIcon.RetryPendingSurfaces(), Is.Null);
            Assert.That(calls, Has.Count.EqualTo(5), "Completed native handles must not be released twice.");
        }
        finally
        {
            failRestore = false;
            failDeleteDc = false;
            try { surface.Dispose(); }
            finally
            {
                if (Win32ShellIcon.RetryPendingSurfaces() is { } cleanupError) throw cleanupError;
            }
        }
    }

    [Test]
    [Platform("Win")]
    public void ShellIconSurfaceRetriesOnlyBitmapAfterDcRelease()
    {
        Assert.That(Win32ShellIcon.RetryPendingSurfaces(), Is.Null);
        var defaults = new GdiAlphaNativeOperations();
        int selectCalls = 0, deleteDcCalls = 0, deleteBitmapCalls = 0;
        bool failDeleteBitmap = true;
        var calls = new List<string>();
        var selectedObjects = new List<(nint Dc, nint Object)>();
        var deletedDcs = new List<nint>();
        var deletedBitmaps = new List<nint>();
        var surface = new Win32ShellIcon.DibSurface(2, 2, 255,
            (dc, value) =>
            {
                calls.Add("select");
                selectCalls++;
                selectedObjects.Add((dc, value));
                return defaults.SelectObject(dc, value);
            },
            dc =>
            {
                calls.Add("delete-dc");
                deleteDcCalls++;
                deletedDcs.Add(dc);
                return defaults.DeleteDC(dc);
            },
            bitmap =>
            {
                calls.Add("delete-bitmap");
                deleteBitmapCalls++;
                deletedBitmaps.Add(bitmap);
                if (failDeleteBitmap)
                {
                    failDeleteBitmap = false;
                    Marshal.SetLastPInvokeError(7);
                    return false;
                }
                return defaults.DeleteObject(bitmap);
            });
        try
        {
            Assert.That(surface.IsValid, Is.True);
            nint dc = surface.Dc;
            nint bitmap = surface.Handle;

            Win32Exception failure = Assert.Throws<Win32Exception>(() => surface.Dispose())!;
            Assert.That(failure.NativeErrorCode, Is.EqualTo(7));
            Assert.That(surface.Dc, Is.EqualTo(IntPtr.Zero), "The DC should be released before bitmap deletion is attempted.");
            Assert.That(surface.Handle, Is.EqualTo(bitmap));
            Assert.That(surface.IsReleased, Is.False);
            Assert.That(calls, Is.EqualTo(new[] { "select", "delete-dc", "delete-bitmap" }));
            Assert.That(selectCalls, Is.EqualTo(1));
            Assert.That(deleteDcCalls, Is.EqualTo(1));
            Assert.That(deleteBitmapCalls, Is.EqualTo(1));

            Assert.That(Win32ShellIcon.RetryPendingSurfaces(), Is.Null);
            Assert.That(surface.IsReleased, Is.True);
            Assert.That(calls, Is.EqualTo(new[] { "select", "delete-dc", "delete-bitmap", "delete-bitmap" }));
            Assert.That(selectCalls, Is.EqualTo(1), "A released DC must not be restored again.");
            Assert.That(deleteDcCalls, Is.EqualTo(1), "A released DC must not be deleted again.");
            Assert.That(deleteBitmapCalls, Is.EqualTo(2));
            Assert.That(selectedObjects, Has.Count.EqualTo(1));
            Assert.That(selectedObjects[0].Dc, Is.EqualTo(dc));
            Assert.That(selectedObjects[0].Object, Is.Not.EqualTo(bitmap));
            Assert.That(deletedDcs, Is.EqualTo(new[] { dc }));
            Assert.That(deletedBitmaps, Is.EqualTo(new[] { bitmap, bitmap }));

            surface.Dispose();
            Assert.That(Win32ShellIcon.RetryPendingSurfaces(), Is.Null);
            Assert.That(calls, Has.Count.EqualTo(4), "Completed native handles must not be released twice.");
        }
        finally
        {
            failDeleteBitmap = false;
            try { surface.Dispose(); }
            finally
            {
                if (Win32ShellIcon.RetryPendingSurfaces() is { } cleanupError) throw cleanupError;
            }
        }
    }

    [Test]
    public unsafe void VulkanEnumerationReturnsOnlyReportedEntriesAndCallsOnce()
    {
        int calls = 0;
        const int expected = 0x13579;

        int[] values = Gubb.Rendering.Vulkan.VulkanRenderer.ReadEnumeration<int>(3,
            (uint* count, int* entries) =>
            {
                calls++;
                Assert.That(*count, Is.EqualTo(3));
                entries[0] = expected;
                entries[1] = -101;
                entries[2] = -202;
                *count = 1;
                return Silk.NET.Vulkan.Result.Success;
            }, "enumerate test values");

        Assert.That(calls, Is.EqualTo(1));
        Assert.That(values, Is.EqualTo(new[] { expected }));
    }

    [Test]
    public unsafe void VulkanEnumerationAllowsAnEmptyFinalResult()
    {
        int calls = 0;

        int[] values = Gubb.Rendering.Vulkan.VulkanRenderer.ReadEnumeration<int>(2,
            (uint* count, int* entries) =>
            {
                calls++;
                Assert.That(*count, Is.EqualTo(2));
                entries[0] = 11;
                entries[1] = 22;
                *count = 0;
                return Silk.NET.Vulkan.Result.Success;
            }, "enumerate empty test values");

        Assert.That(calls, Is.EqualTo(1));
        Assert.That(values, Is.Empty);
    }

    [Test]
    public unsafe void VulkanEnumerationReportsIncompleteWithoutRetrying()
    {
        int calls = 0;

        Gubb.Rendering.Vulkan.VulkanRenderer.VulkanFailure thrown = Assert.Throws<Gubb.Rendering.Vulkan.VulkanRenderer.VulkanFailure>(() =>
            Gubb.Rendering.Vulkan.VulkanRenderer.ReadEnumeration<int>(2,
                (uint* count, int* entries) =>
                {
                    calls++;
                    Assert.That(*count, Is.EqualTo(2));
                    entries[0] = 7;
                    *count = 1;
                    return Silk.NET.Vulkan.Result.Incomplete;
                }, "enumerate incomplete test values"))!;

        Assert.That(calls, Is.EqualTo(1));
        Assert.That(thrown.Result, Is.EqualTo(Silk.NET.Vulkan.Result.Incomplete));
        Assert.That(thrown.Operation, Is.EqualTo("enumerate incomplete test values"));
    }

    [Test]
    public void GameWindowOpeningReturnsOpenedResultWithoutDisposingContext()
    {
        var state = new object();
        var result = new object();
        var calls = new List<string>();

        object opened = Gubb.Hosting.OwnedWindowOpening.CreateAndOpen(
            () => { calls.Add("create"); return state; },
            created => { calls.Add("open"); Assert.That(created, Is.SameAs(state)); return result; },
            _ => calls.Add("dispose"),
            "unused cleanup failure message");

        Assert.That(opened, Is.SameAs(result));
        Assert.That(calls, Is.EqualTo(new[] { "create", "open" }));
    }

    [Test]
    public void GameWindowOpeningCreateFailureDoesNotOpenOrDisposeUncreatedState()
    {
        var creationFailure = new InvalidOperationException("context creation failed");
        var calls = new List<string>();

        Exception thrown = Assert.Throws<InvalidOperationException>(() =>
            Gubb.Hosting.OwnedWindowOpening.CreateAndOpen<object, object>(
                () => { calls.Add("create"); throw creationFailure; },
                _ => { calls.Add("open"); return new object(); },
                _ => calls.Add("dispose"),
                "unused cleanup failure message"))!;

        Assert.That(thrown, Is.SameAs(creationFailure));
        Assert.That(calls, Is.EqualTo(new[] { "create" }));
    }

    [Test]
    public void GameWindowOpeningFailureDisposesCreatedStateAndRethrowsOriginal()
    {
        var state = new object();
        var openFailure = new InvalidOperationException("window open failed");
        var calls = new List<string>();

        Exception thrown = Assert.Throws<InvalidOperationException>(() =>
            Gubb.Hosting.OwnedWindowOpening.CreateAndOpen<object, object>(
                () => { calls.Add("create"); return state; },
                created => { calls.Add("open"); Assert.That(created, Is.SameAs(state)); throw openFailure; },
                created => { calls.Add("dispose"); Assert.That(created, Is.SameAs(state)); },
                "unused cleanup failure message"))!;

        Assert.That(thrown, Is.SameAs(openFailure));
        Assert.That(calls, Is.EqualTo(new[] { "create", "open", "dispose" }));
    }

    [TestCase("Opening the Win32 game window and disposing its context both failed.")]
    [TestCase("Opening the Wayland game window and disposing its context both failed.")]
    public void GameWindowOpeningAndContextCleanupFailuresAreRetainedInOrder(string cleanupFailureMessage)
    {
        var state = new object();
        var openFailure = new InvalidOperationException("window open failed");
        var cleanupFailure = new ApplicationException("context cleanup failed");
        var calls = new List<string>();

        AggregateException thrown = Assert.Throws<AggregateException>(() =>
            Gubb.Hosting.OwnedWindowOpening.CreateAndOpen<object, object>(
                () => { calls.Add("create"); return state; },
                created => { calls.Add("open"); Assert.That(created, Is.SameAs(state)); throw openFailure; },
                created => { calls.Add("dispose"); Assert.That(created, Is.SameAs(state)); throw cleanupFailure; },
                cleanupFailureMessage))!;

        Assert.That(thrown.Message, Is.EqualTo($"{cleanupFailureMessage} (window open failed) (context cleanup failed)"));
        Assert.That(thrown.InnerExceptions, Has.Count.EqualTo(2));
        Assert.That(thrown.InnerExceptions[0], Is.SameAs(openFailure));
        Assert.That(thrown.InnerExceptions[1], Is.SameAs(cleanupFailure));
        Assert.That(calls, Is.EqualTo(new[] { "create", "open", "dispose" }));
    }

    private static void AssertGameWindowCleanupRetry(bool retryClass)
    {
        // Gubb.Project.Tests targets Windows. The real context owns only its hidden HWND_MESSAGE wake window here.
        var context = new Win32NativeContext();
        Func<nint, bool> destroyWindow = context.DestroyWindowOperation;
        Func<nint, bool> isWindow = context.IsWindowOperation;
        Func<string, nint, bool> unregisterClass = context.UnregisterClassOperation;
        Win32GameWindow? window = null;
        int destroyCalls = 0;
        int unregisterCalls = 0;
        try
        {
            var client = new Win32GameWindowClient("cleanup retry", 100, 80);
            ConstructorInfo constructor = typeof(Win32GameWindow).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic, binder: null,
                [typeof(Win32NativeContext), typeof(Win32GameWindowClient)], modifiers: null)!;
            Win32GameWindow ownedWindow = (Win32GameWindow)constructor.Invoke(new object[] { context, client });
            window = ownedWindow;

            context.DestroyWindowOperation = handle =>
            {
                destroyCalls++;
                if (!retryClass && destroyCalls == 1)
                {
                    Marshal.SetLastPInvokeError(5);
                    return false;
                }
                return destroyWindow(handle);
            };
            context.IsWindowOperation = isWindow;
            context.UnregisterClassOperation = (className, instance) =>
            {
                unregisterCalls++;
                if (retryClass && unregisterCalls == 1)
                {
                    Marshal.SetLastPInvokeError(5);
                    return false;
                }
                return unregisterClass(className, instance);
            };

            Win32Exception firstFailure = Assert.Throws<Win32Exception>(() => ownedWindow.Dispose())!;
            Assert.That(firstFailure.NativeErrorCode, Is.EqualTo(5));
            Assert.That(context.HasPendingCleanup, Is.True);
            Assert.Throws<ObjectDisposedException>(() => _ = ownedWindow.Hwnd);

            Assert.DoesNotThrow(() => ownedWindow.Dispose());
            Assert.That(context.HasPendingCleanup, Is.False);
            Assert.That(destroyCalls, Is.EqualTo(retryClass ? 1 : 2));
            Assert.That(unregisterCalls, Is.EqualTo(retryClass ? 2 : 1));

            ownedWindow.Dispose();
            Assert.That(destroyCalls, Is.EqualTo(retryClass ? 1 : 2), "A completed wake window must not be destroyed again.");
            Assert.That(unregisterCalls, Is.EqualTo(retryClass ? 2 : 1), "A completed class must not be unregistered again.");
        }
        finally
        {
            context.DestroyWindowOperation = destroyWindow;
            context.IsWindowOperation = isWindow;
            context.UnregisterClassOperation = unregisterClass;
            try { window?.Dispose(); }
            finally { context.Dispose(); }
        }
    }
}
