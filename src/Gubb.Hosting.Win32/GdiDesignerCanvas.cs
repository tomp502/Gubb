using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Platform.Win32;
using Gubb.Ui;

namespace Gubb.Hosting.Win32;

internal sealed class GdiDesignerCanvas : IDisposable
{
    private readonly double _scale;
    private readonly int _pixelWidth;
    private readonly int _pixelHeight;
    private readonly GdiRenderSession _renderer;
    private readonly ControlCoordinator _coordinator;
    private IReadOnlyDictionary<UiElement, (LogicalBounds Bounds, LogicalBounds Clip)>? _placements;
    private bool _disposed;

    internal IReadOnlyDictionary<UiElement, (LogicalBounds Bounds, LogicalBounds Clip)> Placements =>
        _placements ?? throw new InvalidOperationException("Canvas layout has not completed.");

    internal bool TryGetLayoutBox(UiElement element, out LayoutBox box) =>
        _coordinator.TryGetLayoutPlacementForOwner(element, null, out box, out _);

    internal bool TryHitTest(double x, double y, double width, double height, out UiElement? target)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _coordinator.TryHitTestPreviewElement(x, y, new LogicalBounds(0, 0, width, height), out target);
    }

    internal GdiDesignerCanvas(UiRoot root, int pixelWidth, int pixelHeight, double width, double height, double scale)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0 || !double.IsFinite(width) || width <= 0 ||
            !double.IsFinite(height) || height <= 0 || !double.IsFinite(scale) || scale <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        _scale = scale;
        _pixelWidth = pixelWidth;
        _pixelHeight = pixelHeight;
        _renderer = new GdiRenderSession(0);
        try
        {
            _coordinator = new ControlCoordinator(root, static () => { }, _renderer.PrepareText,
                _renderer.PrepareInline, _renderer.PrepareEditor, _renderer.MeasureText,
                _renderer.MeasureInlineMaxContent, _renderer.MeasureInlineIntrinsic, _renderer.PrepareTextBox);
        }
        catch
        {
            _renderer.Dispose();
            throw;
        }
    }

    internal byte[] Render(double width, double height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var viewport = new LogicalBounds(0, 0, width, height);
        _coordinator.Update(viewport);
        using ControlFrame frame = _coordinator.Capture();
        _placements = _coordinator.GetPreviewPlacements() ??
            throw new InvalidOperationException("Gubb layout did not produce current canvas placements.");
        return Draw(frame, viewport);
    }

    private byte[] Draw(ControlFrame frame, LogicalBounds viewport)
    {
        nint dc = NativeMethods.CreateCompatibleDC(0);
        if (dc == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateCompatibleDC failed.");
        nint bitmap = 0, previous = 0, pixels = 0;
        byte[]? result = null;
        Exception? drawingError = null;
        try
        {
            NativeMethods.BitmapInfo info = new()
            {
                Header = new NativeMethods.BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<NativeMethods.BitmapInfoHeader>(), Width = _pixelWidth, Height = -_pixelHeight,
                    Planes = 1, BitCount = 32, Compression = 0, SizeImage = checked((uint)(_pixelWidth * _pixelHeight * 4))
                }
            };
            bitmap = NativeMethods.CreateDIBSection(dc, in info, NativeMethods.DibRgbColors, out pixels, 0, 0);
            if (bitmap == 0 || pixels == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateDIBSection failed.");
            previous = NativeMethods.SelectObject(dc, bitmap);
            if (previous == 0 || previous == new nint(-1)) throw new Win32Exception(Marshal.GetLastPInvokeError(), "SelectObject failed.");
            var geometry = new UiGeometrySnapshot(new WindowGeometry(viewport, _scale),
                checked((uint)_pixelWidth), checked((uint)_pixelHeight), ContentPixelWidth: checked((uint)_pixelWidth),
                ContentPixelHeight: checked((uint)_pixelHeight));
            if (!_renderer.Draw(frame, null, geometry, new UiNativePaintTarget(dc)))
                throw new InvalidOperationException("GDI did not complete the canvas frame.");
            if (!NativeMethods.GdiFlush()) throw new Win32Exception(Marshal.GetLastPInvokeError(), "GdiFlush failed.");
            result = new byte[checked(_pixelWidth * _pixelHeight * 4)];
            Marshal.Copy(pixels, result, 0, result.Length);
        }
        catch (Exception error) { drawingError = error; }

        Exception? cleanupError = null;
        if (previous != 0 && previous != new nint(-1) && NativeMethods.SelectObject(dc, previous) is 0 or -1)
            cleanupError = new Win32Exception(Marshal.GetLastPInvokeError(), "SelectObject failed while restoring the memory canvas bitmap.");
        bool dcReleased = NativeMethods.DeleteDC(dc);
        if (!dcReleased)
        {
            Exception error = new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteDC failed for the memory canvas.");
            cleanupError = cleanupError is null ? error : new AggregateException(cleanupError, error);
        }
        else dc = 0;
        if (bitmap != 0 && dc == 0 && !NativeMethods.DeleteObject(bitmap))
        {
            Exception error = new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for the memory canvas bitmap.");
            cleanupError = cleanupError is null ? error : new AggregateException(cleanupError, error);
        }
        if (drawingError is not null && cleanupError is not null) throw new AggregateException(drawingError, cleanupError);
        if (drawingError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(drawingError).Throw();
        if (cleanupError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cleanupError).Throw();
        return result!;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Exception? error = null;
        try { _coordinator.Dispose(); } catch (Exception caught) { error = caught; }
        try { _renderer.Dispose(); } catch (Exception caught) { error = error is null ? caught : new AggregateException(error, caught); }
        if (error is not null) throw error;
    }

}
