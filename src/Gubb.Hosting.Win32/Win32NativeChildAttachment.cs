using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Platform.Win32;

namespace Gubb.Hosting.Win32;

internal readonly record struct Win32NativeChildGeometry(
    LogicalBounds Bounds, int PixelWidth, int PixelHeight, double Scale, bool IsDrawable);

internal sealed class Win32NativeChildAttachment
{
    private const uint WsChild = 0x40000000;
    private const uint WsDisabled = 0x08000000;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpHideWindow = 0x0080;
    private const uint SwpShowWindow = 0x0040;

    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly UiContext _context;
    private readonly UiWindow _window;
    private readonly Win32NativeWindow _parent;
    private readonly NativeMethods.WindowProcedure _childWindowProcedure;
    private readonly string _childClassName;
    private readonly Func<LogicalBounds, LogicalBounds> _arrange;
    private readonly Action<Win32NativeChildGeometry> _changed;
    private readonly Action _requestWorkerStop;
    private readonly EventHandler<System.ComponentModel.CancelEventArgs> _closeRequested;
    private readonly Action _nativeClosing;
    private nint _handle;
    private Win32NativeChildGeometry _geometry;
    private double _placementOffsetX;
    private double _placementOffsetY;
    private bool _closePending;
    private bool _stopRequested;
    private bool _retired;
    private bool _destroyed;
    private bool _childClassRegistered;

    private Win32NativeChildAttachment(UiContext context, UiWindow window,
        Func<LogicalBounds, LogicalBounds> arrange, Action<Win32NativeChildGeometry> changed,
        Action requestWorkerStop)
    {
        _context = context;
        _window = window;
        _parent = window.GetOpenNativeWindow<Win32NativeWindow>();
        window.ValidateOwner(context);
        _childWindowProcedure = ChildWindowProcedure;
        _childClassName = $"Gubb.Hosting.Win32.Child.{Guid.NewGuid():N}";
        _arrange = arrange;
        _changed = changed;
        _requestWorkerStop = requestWorkerStop;
        _closeRequested = OnCloseRequested;
        _nativeClosing = OnNativeClosing;

        var windowClass = new NativeMethods.WindowClassEx
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.WindowClassEx>(),
            WindowProcedure = _childWindowProcedure,
            Instance = _parent.Instance,
            ClassName = _childClassName
        };
        if (NativeMethods.RegisterClassExW(ref windowClass) == 0)
            throw Win32NativeContext.LastError("RegisterClassExW failed for the Vulkan child surface.");
        _childClassRegistered = true;

        _handle = NativeMethods.CreateWindowExW(0, _childClassName, string.Empty,
            WsChild | WsDisabled, 0, 0, 0, 0, _parent.Handle, 0, _parent.Instance, 0);
        if (_handle == 0)
        {
            Exception createError = Win32NativeContext.LastError("CreateWindowExW failed for the Vulkan child surface.");
            if (!NativeMethods.UnregisterClassW(_childClassName, _parent.Instance))
            {
                var cleanupError = Win32NativeContext.LastError("UnregisterClassW failed after child-surface creation failed.");
                _context.RetainUntilProcessExit(this, new AggregateException(createError, cleanupError));
                throw new AggregateException("Child-surface creation and class cleanup both failed.", createError, cleanupError);
            }
            _childClassRegistered = false;
            throw createError;
        }

        bool closeSubscribed = false;
        bool nativeClosingRegistered = false;
        bool geometrySubscribed = false;
        try
        {
            _window.CloseRequested += _closeRequested;
            closeSubscribed = true;
            _window.RegisterNativeClosing(_nativeClosing);
            nativeClosingRegistered = true;
            _parent.ChildGeometryChanged += UpdateGeometry;
            geometrySubscribed = true;
            UpdateGeometry();
        }
        catch (Exception setupError)
        {
            if (geometrySubscribed) _parent.ChildGeometryChanged -= UpdateGeometry;
            if (nativeClosingRegistered) _window.UnregisterNativeClosing(_nativeClosing);
            if (closeSubscribed) _window.CloseRequested -= _closeRequested;
            if (!NativeMethods.DestroyWindow(_handle))
            {
                var cleanupError = new Win32Exception(Marshal.GetLastWin32Error(), "DestroyWindow failed while rolling back the Vulkan child surface.");
                _context.RetainUntilProcessExit(this, new AggregateException(setupError, cleanupError));
                throw new AggregateException("Vulkan child attachment setup and cleanup both failed.", setupError, cleanupError);
            }
            _handle = 0;
            if (!NativeMethods.UnregisterClassW(_childClassName, _parent.Instance))
            {
                var unregisterError = Win32NativeContext.LastError("UnregisterClassW failed while rolling back the Vulkan child surface.");
                _context.RetainUntilProcessExit(this, new AggregateException(setupError, unregisterError));
                throw new AggregateException("Child attachment setup and class cleanup both failed.", setupError, unregisterError);
            }
            _childClassRegistered = false;
            _destroyed = true;
            throw;
        }
    }

    internal static Win32NativeChildAttachment Attach(UiContext context, UiWindow window,
        Func<LogicalBounds, LogicalBounds> arrange, Action<Win32NativeChildGeometry> changed,
        Action requestWorkerStop)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(arrange);
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(requestWorkerStop);
        return new(context, window, arrange, changed, requestWorkerStop);
    }

    internal nint HInstance { get { VerifyOwner(); return _parent.Instance; } }
    internal nint Hwnd { get { VerifyOwner(); return _handle; } }
    internal Win32NativeChildGeometry Geometry { get { VerifyOwner(); return _geometry; } }

    internal void CompleteRetirement()
    {
        VerifyOwner();
        if (_destroyed) return;
        _retired = true;
        DestroyAfterRetirement();
        if (_closePending)
        {
            _closePending = false;
            _window.RequestClose();
        }
    }

    internal void DestroyAfterRetirement()
    {
        VerifyOwner();
        if (!_retired) throw new InvalidOperationException("The Vulkan worker has not confirmed retirement.");
        if (_destroyed) return;
        if (_handle != 0 && !NativeMethods.DestroyWindow(_handle))
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error(), "DestroyWindow failed for the Vulkan child surface.");
            RetainIfNotRetired(error);
            throw error;
        }
        _handle = 0;
        if (_childClassRegistered && !NativeMethods.UnregisterClassW(_childClassName, _parent.Instance))
        {
            var error = Win32NativeContext.LastError("UnregisterClassW failed for the Vulkan child surface.");
            RetainIfNotRetired(error);
            throw error;
        }
        _childClassRegistered = false;
        _destroyed = true;
        _parent.ChildGeometryChanged -= UpdateGeometry;
        _window.CloseRequested -= _closeRequested;
        _window.UnregisterNativeClosing(_nativeClosing);
    }

    internal void RetainIfNotRetired(Exception? error = null)
    {
        VerifyOwner();
        if (!_destroyed) _context.RetainUntilProcessExit(this, error);
    }

    private void OnCloseRequested(object? sender, CancelEventArgs args)
    {
        if (_destroyed) return;
        args.Cancel = true;
        _closePending = true;
        if (_stopRequested) return;
        _stopRequested = true;
        try { _requestWorkerStop(); }
        catch (Exception error)
        {
            _context.RetainUntilProcessExit(this, error);
        }
    }

    private void OnNativeClosing()
    {
        if (!_destroyed)
            _context.RetainUntilProcessExit(this,
                new InvalidOperationException("The parent window is closing before Vulkan child retirement."));
    }

    private void UpdateGeometry()
    {
        if (_destroyed || _handle == 0) return;
        LogicalBounds viewport = _window.Geometry?.ContentBounds ?? default;
        UiGeometrySnapshot? parentGeometry = _parent.ReadGeometry();
        (double placementOffsetX, double placementOffsetY) = parentGeometry is null
            ? (0, 0)
            : _window.ContentSurfaceOrigin(parentGeometry);
        double scale = _parent.Scale;
        LogicalBounds bounds = _arrange(viewport);
        int x = checked((int)Math.Round((bounds.X + placementOffsetX) * scale));
        int y = checked((int)Math.Round((bounds.Y + placementOffsetY) * scale));
        int width = Math.Max(0, checked((int)Math.Round(bounds.Width * scale)));
        int height = Math.Max(0, checked((int)Math.Round(bounds.Height * scale)));
        bool drawable = _parent.IsChildDrawable && width > 0 && height > 0;
        bool wasDrawable = _geometry.IsDrawable;
        if (_geometry.Bounds != bounds || _geometry.Scale != scale || _geometry.PixelWidth != width ||
            _placementOffsetX != placementOffsetX || _placementOffsetY != placementOffsetY ||
            _geometry.PixelHeight != height || wasDrawable != drawable)
        {
            uint flags = SwpNoActivate | SwpNoZOrder | (drawable ? SwpShowWindow : SwpHideWindow);
            if (!NativeMethods.SetWindowPos(_handle, 0, x, y, width, height, flags))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetWindowPos failed for the Vulkan child surface.");
        }
        _placementOffsetX = placementOffsetX;
        _placementOffsetY = placementOffsetY;
        _geometry = new(bounds, width, height, scale, drawable);
        if (_geometry == _lastPublishedGeometry) return;
        _lastPublishedGeometry = _geometry;
        _changed(_geometry);
    }

    private Win32NativeChildGeometry _lastPublishedGeometry;

    private void VerifyOwner()
    {
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("The Win32 child attachment is owner-thread-only.");
    }

    private nint ChildWindowProcedure(nint window, uint message, nuint wParam, nint lParam)
    {
        if (message == NativeMethods.WmEraseBkgnd) return 1;
        return NativeMethods.DefWindowProcW(window, message, wParam, lParam);
    }

}
