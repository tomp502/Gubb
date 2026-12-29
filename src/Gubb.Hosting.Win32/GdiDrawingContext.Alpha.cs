using System.ComponentModel;
using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Platform.Win32;
using Gubb.Styling;

namespace Gubb.Hosting.Win32;

internal delegate nint CreateAlphaDibSectionOperation(nint compatibleDc, int width, int height, out nint bits);

internal sealed class GdiAlphaNativeOperations
{
    internal Func<nint, nint> CreateCompatibleDC { get; init; } = NativeMethods.CreateCompatibleDC;
    internal CreateAlphaDibSectionOperation CreateAlphaDibSection { get; init; } = GdiDrawingContext.GdiAlphaSurface.CreateAlphaDibSection;
    internal Func<nint, nint, nint> SelectObject { get; init; } = NativeMethods.SelectObject;
    internal Func<bool> GdiFlush { get; init; } = NativeMethods.GdiFlush;
    internal Func<nint, bool> DeleteDC { get; init; } = NativeMethods.DeleteDC;
    internal Func<nint, bool> DeleteObject { get; init; } = NativeMethods.DeleteObject;
}

internal sealed partial class GdiDrawingContext
{
    private delegate void AlphaTextReplay(nint target, ReadOnlySpan<PreparedGlyph> glyphs);

    private GdiAlphaSurface? _solidAlphaSurface;

    public void DrawOpacityGroup(LogicalBounds bounds, double opacity, Action replay)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(replay);
        if (_insideControl)
            throw new InvalidOperationException("Opacity groups must wrap complete control replays.");
        if (!double.IsFinite(opacity) || opacity < 0 || opacity > 1)
            throw new ArgumentOutOfRangeException(nameof(opacity));
        if (opacity == 0) return;
        if (opacity == 1)
        {
            replay();
            return;
        }

        DrawGroupOverBackdrop(bounds, opacity, null, replay);
    }

    // GDI draws straight onto the destination. Restore the saved pixels in proportion
    // to the part of the finished group that should be transparent.
    private void DrawGroupOverBackdrop(LogicalBounds bounds, double opacity, ShapeContour? contour, Action replay)
    {
        double left = Math.Max(bounds.X, _viewport.X);
        double top = Math.Max(bounds.Y, _viewport.Y);
        double right = Math.Min(bounds.Right, _viewport.Right);
        double bottom = Math.Min(bounds.Bottom, _viewport.Bottom);
        if (right <= left || bottom <= top) return;

        NativeMethods.Rect destination = ToPixels(new LogicalBounds(
            left + _offsetX, top + _offsetY, right - left, bottom - top));
        int clipType = NativeMethods.GetClipBox(deviceContext, out NativeMethods.Rect clip);
        if (clipType == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetClipBox failed before drawing an opacity group.");
        destination.Left = Math.Max(Math.Max(destination.Left, clip.Left), client.Left);
        destination.Top = Math.Max(Math.Max(destination.Top, clip.Top), client.Top);
        destination.Right = Math.Min(Math.Min(destination.Right, clip.Right), client.Right);
        destination.Bottom = Math.Min(Math.Min(destination.Bottom, clip.Bottom), client.Bottom);
        if (destination.Right <= destination.Left || destination.Bottom <= destination.Top) return;

        int width = checked(destination.Right - destination.Left);
        int height = checked(destination.Bottom - destination.Top);
        GdiAlphaSurface backdrop = GdiAlphaSurface.CreateBlank(deviceContext, width, height, _retirementOwner);
        try
        {
            if (!NativeMethods.BitBlt(backdrop.DeviceContext, 0, 0, width, height,
                    deviceContext, destination.Left, destination.Top, NativeMethods.SrcCopy))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "BitBlt failed while saving the opacity group backdrop.");

            var blend = new NativeMethods.BlendFunction();
            if (contour is null)
            {
                replay();
                blend.SourceConstantAlpha = (byte)Math.Round((1 - opacity) * 255);
            }
            else
            {
                ReadOnlyMemory<byte> mask = contour.GetCoverageMask(destination.Left, destination.Top, width, height);
                ReplayInside(destination, replay);
                backdrop.ApplyInvertedCoverage(mask.Span);
                blend.SourceConstantAlpha = byte.MaxValue;
                blend.AlphaFormat = 1;
            }

            if (!NativeMethods.AlphaBlend(deviceContext, destination.Left, destination.Top, width, height,
                    backdrop.DeviceContext, 0, 0, width, height, blend))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "AlphaBlend failed while applying an opacity group.");
        }
        catch (Exception error)
        {
            try { backdrop.Dispose(); }
            catch (Exception cleanupError)
            {
                if (!backdrop.IsReleased) _retirementOwner.RetainAlphaSurface(backdrop, cleanupError);
                throw new AggregateException(error, cleanupError);
            }
            throw;
        }
        try { backdrop.Dispose(); }
        catch (Exception error)
        {
            if (!backdrop.IsReleased) _retirementOwner.RetainAlphaSurface(backdrop, error);
            throw;
        }
    }

    private void ReplayInside(NativeMethods.Rect area, Action replay)
    {
        int saved = NativeMethods.SaveDC(deviceContext);
        if (saved == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "SaveDC failed before drawing a clipped group.");

        Exception? failure = null;
        try
        {
            if (NativeMethods.IntersectClipRect(deviceContext, area.Left, area.Top, area.Right, area.Bottom) == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "IntersectClipRect failed for a clipped group.");
            replay();
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            if (!NativeMethods.RestoreDC(deviceContext, saved))
            {
                var restore = new Win32Exception(Marshal.GetLastPInvokeError(), "RestoreDC failed after drawing a clipped group.");
                if (failure is not null) throw new AggregateException(failure, restore);
                throw restore;
            }
        }
    }

    public void FillRectangle(LogicalBounds bounds, RgbaColor colour)
    {
        VerifyDrawing();
        if (colour.A == 0 || _emptyClip || bounds.Width <= 0 || bounds.Height <= 0) return;
        if (colour.A == byte.MaxValue)
        {
            FillRectangle(bounds, new RgbColor(colour.R, colour.G, colour.B));
            return;
        }
        NativeMethods.Rect destination = ToLocalPixels(bounds);
        if (!Intersects(destination, _activeClip)) return;
        GdiAlphaSurface surface = GetSolidAlphaSurface(colour);
        Blend(surface.DeviceContext, destination, 1, 1, (byte)255);
    }

    private void BlendRoundedFill(NativeMethods.Rect bounds, int radiusPixels, RgbaColor colour)
    {
        GdiAlphaSurface surface = GetSolidAlphaSurface(colour);
        int saved = NativeMethods.SaveDC(deviceContext);
        if (saved == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "SaveDC failed before blending a rounded fill.");
        nint region = 0;
        Exception? failure = null;
        try
        {
            int ellipse = checked(radiusPixels * 2);
            region = radiusPixels == 0
                ? NativeMethods.CreateRectRgn(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom)
                : NativeMethods.CreateRoundRectRgn(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, ellipse, ellipse);
            if (region == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not allocate the rounded-fill clip region.");
            int clipResult = NativeMethods.ExtSelectClipRgn(deviceContext, region, NativeMethods.RgnAnd);
            if (clipResult == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "ExtSelectClipRgn failed for a rounded fill.");
            Blend(surface.DeviceContext, bounds, 1, 1, (byte)255);
        }
        finally
        {
            if (!NativeMethods.RestoreDC(deviceContext, saved))
                failure = new Win32Exception(Marshal.GetLastPInvokeError(), "RestoreDC failed after blending a rounded fill.");
            if (region != 0 && !NativeMethods.DeleteObject(region))
                failure ??= new Win32Exception(Marshal.GetLastPInvokeError(), "DeleteObject failed for a rounded-fill clip region.");
            if (failure is not null) throw failure;
        }
    }

    private GdiAlphaSurface GetSolidAlphaSurface(RgbaColor colour)
    {
        _solidAlphaSurface ??= GdiAlphaSurface.Create(deviceContext, [0, 0, 0, 0], _retirementOwner);
        _solidAlphaSurface.WriteSolid(colour.R, colour.G, colour.B, colour.A);
        return _solidAlphaSurface;
    }

    private void DrawAlphaText(NativeMethods.Rect candidate, byte alpha, ReadOnlySpan<PreparedGlyph> glyphs, AlphaTextReplay draw)
    {
        int clipType = NativeMethods.GetClipBox(deviceContext, out NativeMethods.Rect clip);
        if (clipType == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetClipBox failed before drawing translucent text.");
        if (clipType == 1) return;
        clip.Left = Math.Max(clip.Left, client.Left);
        clip.Top = Math.Max(clip.Top, client.Top);
        clip.Right = Math.Min(clip.Right, client.Right);
        clip.Bottom = Math.Min(clip.Bottom, client.Bottom);
        clip.Left = Math.Max(clip.Left, candidate.Left);
        clip.Top = Math.Max(clip.Top, candidate.Top);
        clip.Right = Math.Min(clip.Right, candidate.Right);
        clip.Bottom = Math.Min(clip.Bottom, candidate.Bottom);
        if (clip.Right <= clip.Left || clip.Bottom <= clip.Top) return;
        int width = checked(clip.Right - clip.Left), height = checked(clip.Bottom - clip.Top);
        GdiAlphaSurface scratch = GdiAlphaSurface.CreateBlank(deviceContext, width, height, _retirementOwner);
        Exception? failure = null;
        try
        {
            if (!NativeMethods.BitBlt(scratch.DeviceContext, 0, 0, width, height, deviceContext, clip.Left, clip.Top, NativeMethods.SrcCopy))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "BitBlt failed while copying the destination for translucent text.");
            if (!NativeMethods.SetViewportOrgEx(scratch.DeviceContext, -clip.Left, -clip.Top, 0))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "SetViewportOrgEx failed before translucent text replay.");
            try { draw(scratch.DeviceContext, glyphs); }
            catch (Exception error) { failure = error; }
            if (!NativeMethods.SetViewportOrgEx(scratch.DeviceContext, 0, 0, 0))
            {
                var resetFailure = new Win32Exception(Marshal.GetLastPInvokeError(), "SetViewportOrgEx failed after translucent text replay.");
                failure = failure is null ? resetFailure : new AggregateException(failure, resetFailure);
            }
            if (failure is null)
            {
                var blend = new NativeMethods.BlendFunction { Operation = 0, Flags = 0, SourceConstantAlpha = alpha, AlphaFormat = 0 };
                if (!NativeMethods.AlphaBlend(deviceContext, clip.Left, clip.Top, width, height, scratch.DeviceContext, 0, 0, width, height, blend))
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "AlphaBlend failed while drawing translucent text.");
            }
        }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        try { scratch.Dispose(); }
        catch (Exception error)
        {
            if (!scratch.IsReleased) _retirementOwner.RetainAlphaSurface(scratch);
            failure = failure is null ? error : new AggregateException(failure, error);
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private void DisposeAlphaResources()
    {
        GdiAlphaSurface? surface = _solidAlphaSurface;
        if (surface is null) return;
        try { surface.Dispose(); }
        catch (Exception error)
        {
            _retirementOwner.RetainAlphaSurface(surface, error);
            _solidAlphaSurface = null;
        }
        finally { _solidAlphaSurface = null; }
    }

    internal sealed partial class GdiAlphaSurface
    {
        internal static GdiAlphaSurface Create(nint compatibleDc, byte[] pixels, GdiRenderSession retirementOwner)
        {
            GdiAlphaSurface surface = CreateBlank(compatibleDc, 1, 1, retirementOwner);
            try
            {
                if (!surface._native.GdiFlush())
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "GdiFlush failed before updating a GDI surface.");
                Marshal.Copy(pixels, 0, surface._bits, pixels.Length);
            }
            catch (Exception error)
            {
                Exception? cleanupError = null;
                try { surface.Dispose(); }
                catch (Exception failure) { cleanupError = failure; }
                if (!surface.IsReleased) retirementOwner.RetainAlphaSurface(surface);
                if (cleanupError is not null) throw new AggregateException(error, cleanupError);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
                throw;
            }
            return surface;
        }

        internal static GdiAlphaSurface CreateBlank(nint compatibleDc, int width, int height, GdiRenderSession retirementOwner)
        {
            GdiAlphaNativeOperations native = retirementOwner.AlphaNative;
            nint dc = 0, bitmap = 0, original = 0, bits = 0;
            try
            {
                dc = native.CreateCompatibleDC(compatibleDc);
                if (dc == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateCompatibleDC failed for a GDI surface.");
                bitmap = native.CreateAlphaDibSection(compatibleDc, width, height, out bits);
                if (bitmap == 0 || bits == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateDIBSection failed for a GDI surface.");
                original = native.SelectObject(dc, bitmap);
                if (original == 0 || original == -1) throw new Win32Exception(Marshal.GetLastPInvokeError(), "SelectObject failed for a GDI surface.");
                return new GdiAlphaSurface(dc, bitmap, original, bits, native);
            }
            catch (Exception error)
            {
                var surface = new GdiAlphaSurface(dc, bitmap, original, bits, native);
                Exception? cleanupError = null;
                try { surface.Dispose(); }
                catch (Exception failure) { cleanupError = failure; }
                if (!surface.IsReleased) retirementOwner.RetainAlphaSurface(surface);
                if (cleanupError is not null) throw new AggregateException(error, cleanupError);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
                throw;
            }
        }

        internal void WriteSolid(byte red, byte green, byte blue, byte alpha)
        {
            if (!_native.GdiFlush()) throw new Win32Exception(Marshal.GetLastPInvokeError(), "GdiFlush failed before updating a solid alpha pixel.");
            Marshal.WriteByte(_bits, 0, Premultiply(blue, alpha));
            Marshal.WriteByte(_bits, 1, Premultiply(green, alpha));
            Marshal.WriteByte(_bits, 2, Premultiply(red, alpha));
            Marshal.WriteByte(_bits, 3, alpha);
        }

        internal byte[] ReadPixels(int width, int height)
        {
            if (!_native.GdiFlush()) throw new Win32Exception(Marshal.GetLastPInvokeError(), "GdiFlush failed before reading a transformed drawing surface.");
            byte[] pixels = new byte[checked(width * height * 4)];
            Marshal.Copy(_bits, pixels, 0, pixels.Length);
            return pixels;
        }

        internal void WritePixels(ReadOnlySpan<byte> pixels)
        {
            if (!_native.GdiFlush()) throw new Win32Exception(Marshal.GetLastPInvokeError(), "GdiFlush failed before updating a transformed drawing surface.");
            unsafe
            {
                fixed (byte* source = pixels)
                    Buffer.MemoryCopy(source, (void*)_bits, pixels.Length, pixels.Length);
            }
        }

        internal void ApplyInvertedCoverage(ReadOnlySpan<byte> coverage)
        {
            if (!_native.GdiFlush())
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "GdiFlush failed before updating a clipped group backdrop.");
            unsafe
            {
                byte* pixel = (byte*)_bits;
                foreach (byte covered in coverage)
                {
                    byte alpha = (byte)(byte.MaxValue - covered);
                    pixel[0] = Premultiply(pixel[0], alpha);
                    pixel[1] = Premultiply(pixel[1], alpha);
                    pixel[2] = Premultiply(pixel[2], alpha);
                    pixel[3] = alpha;
                    pixel += 4;
                }
            }
        }
    }
}
