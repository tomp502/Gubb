using Gubb.Contracts.Hosting;
using Gubb.Hosting;
using Gubb.Ui;

namespace Gubb.Rendering.Gpu;

internal sealed class GpuRenderFactory : IUiRenderFactory
{
    private readonly UiNativeTargetKind _targetKind;
    private readonly Func<UiNativeTarget, IGpuSurface> _createSurface;

    internal GpuRenderFactory(string diagnosticsName, UiNativeTargetKind targetKind,
        Func<UiNativeTarget, IGpuSurface> createSurface)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticsName);
        if (!Enum.IsDefined(targetKind))
            throw new ArgumentOutOfRangeException(nameof(targetKind));
        ArgumentNullException.ThrowIfNull(createSurface);

        DiagnosticsName = diagnosticsName;
        _targetKind = targetKind;
        _createSurface = createSurface;
    }

    public string DiagnosticsName { get; }
    public bool SupportsRasterImages => true;

    public void ValidatePreview(UiNativeTargetKind kind) =>
        throw new NotSupportedException($"{DiagnosticsName} rendering does not support UI previews.");

    public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind) =>
        throw new NotSupportedException($"{DiagnosticsName} rendering does not support UI previews.");

    public IUiPreviewRenderSession CreatePreviewSession() =>
        throw new NotSupportedException($"{DiagnosticsName} rendering does not support UI previews.");

    public void Validate(UiNativeTargetKind kind, UiFrameMode frame)
    {
        ValidateTargetKind(kind);
        if (!Enum.IsDefined(frame))
            throw new ArgumentOutOfRangeException(nameof(frame), frame, $"Unknown {DiagnosticsName} window-frame mode.");
        throw new NotSupportedException($"{DiagnosticsName} rendering does not support direct rendering.");
    }

    public void ValidateOrdinaryFrame(UiNativeTargetKind kind, UiFrameMode frame)
    {
        ValidateTargetKind(kind);
        if (frame is not (UiFrameMode.Native or UiFrameMode.GubbDrawn or UiFrameMode.Frameless))
            throw new ArgumentOutOfRangeException(nameof(frame), frame, $"Unknown {DiagnosticsName} window-frame mode.");
    }

    public IUiContentBinding PrepareContent(UiRoot root)
    {
        return EmptyUiContentBinding.Prepare(root, DiagnosticsName);
    }

    public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding)
    {
        ValidateOrdinaryFrame(target.Kind, UiFrameMode.Native);
        if (target.Window == 0)
            throw new ArgumentException($"{DiagnosticsName} rendering requires a valid {_targetKind} window target.", nameof(target));
        return new GpuRenderSession(DiagnosticsName, _createSurface(target));
    }

    public IUiDirectRenderSession CreateDirect(UiNativeTarget target) =>
        throw new NotSupportedException($"{DiagnosticsName} rendering does not support direct rendering.");

    private void ValidateTargetKind(UiNativeTargetKind kind)
    {
        if (kind != _targetKind)
            throw new ArgumentOutOfRangeException(nameof(kind), kind,
                $"{DiagnosticsName} rendering requires a {_targetKind} native target.");
    }
}
