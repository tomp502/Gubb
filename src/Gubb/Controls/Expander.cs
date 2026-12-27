using Gubb.Layout;
using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Ui;
using Gubb.Assets;

namespace Gubb.Controls;

/// <summary>A drawn, collapsible section with a stable root for application content.</summary>
/// <remarks>
/// The header row, disclosure marker, header button, visibility body, content root, and header text are framework-owned. Applications
/// may style and configure <see cref="HeaderButton"/>, but must not remove, reparent, dispose, or alter
/// its text children. Add application content through <see cref="Content"/>. Collapsing hides the body
/// while retaining its children and values. It does not redirect or restore focus; normal hidden-content
/// reconciliation cancels input on a later update. Disabling the header prevents user activation only;
/// programmatic changes and content remain independent.
/// </remarks>
public class Expander : UiElement
{
    internal override string TestingControlKind => "Expander";
    private readonly Button _headerButton;
    private readonly UiElement _header;
    private readonly MarkerElement _marker;
    private readonly UiElement _body;
    private readonly UiElement _content;
    private readonly UiText _headerText;
    private readonly IDisposable _beforeDispose;
    private string _caption;
    private bool _isExpanded = true;
    private bool _disposing;
    private long _presentationRevision;
    private long _expansionSerial;
    private EventHandler<ExpanderExpandedChangedEventArgs>? _expandedChanged;

    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, _header))
        {
            contribution.Add(FrameworkStyleDefaults.ExpanderHeaderPosition);
        }
        else if (ReferenceEquals(element, _headerButton))
        {
            contribution.Add(FrameworkStyleDefaults.ExpanderHeaderButtonDisplay);
            contribution.Add(FrameworkStyleDefaults.ExpanderHeaderButtonWidth);
            contribution.Add(FrameworkStyleDefaults.ExpanderHeaderButtonMinHeight);
            contribution.Add(FrameworkStyleDefaults.ExpanderHeaderButtonBoxSizing);
            contribution.Add(FrameworkStyleDefaults.ExpanderHeaderButtonPaddingLeft);
            contribution.Add(FrameworkStyleDefaults.ExpanderHeaderButtonMarginLeft);
            contribution.Add(FrameworkStyleDefaults.ExpanderHeaderButtonMarginRight);
            contribution.Add(FrameworkStyleDefaults.ExpanderHeaderButtonMarginTop);
            contribution.Add(FrameworkStyleDefaults.ExpanderHeaderButtonMarginBottom);
        }
        else if (ReferenceEquals(element, _marker))
        {
            contribution.Add(FrameworkStyleDefaults.ExpanderMarkerPosition);
            contribution.Add(FrameworkStyleDefaults.ExpanderMarkerTop);
            contribution.Add(FrameworkStyleDefaults.ExpanderMarkerLeft);
            contribution.Add(FrameworkStyleDefaults.ExpanderMarkerWidth);
            contribution.Add(FrameworkStyleDefaults.ExpanderMarkerHeight);
            contribution.Add(FrameworkStyleDefaults.TreeDisclosureForeground);
            contribution.Add(_isExpanded ? FrameworkStyleDefaults.TreeDisclosureExpandedImage : FrameworkStyleDefaults.TreeDisclosureImage);
        }
        return false;
    }

    /// <summary>Creates an expanded section with the supplied header caption.</summary>
    /// <param name="caption">Header text; an empty caption is allowed.</param>
    public Expander(string caption)
    {
        ArgumentNullException.ThrowIfNull(caption);
        _caption = caption;

        LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _header = new UiElement { Tag = "div" };
        _header.AddClass("expander-header");
        _marker = new MarkerElement();
        _marker.AddClass("expander-marker");
        _marker.AddClass("expander-marker-expanded");
        _headerButton = new Button(string.Empty);
        _headerText = new UiText(caption);
        _headerButton.AddChild(_headerText);
        _headerButton.AddClass("expander-header-caption");
        _headerButton.SetFrameworkThemeFace(false);
        _header.AddChild(_headerButton);
        _header.AddChild(_marker);

        _body = new UiElement { Tag = "div" };
        _body.AddClass("expander-body");
        _body.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _content = new UiElement { Tag = "div" };
        _content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _body.AddChild(_content);

        AddChild(_header);
        AddChild(_body);
        _headerButton.OwnerClick += OnHeaderClick;
        _beforeDispose = RegisterBeforeDisposeCallback(BeginDisposal);
    }

    /// <summary>Gets or sets the header caption.</summary>
    public string Caption
    {
        get { VerifyUsable(); return _caption; }
        set
        {
            VerifyUsable();
            ArgumentNullException.ThrowIfNull(value);
            if (string.Equals(_caption, value, StringComparison.Ordinal)) return;
            _caption = value;
            ++_presentationRevision;
            UpdatePresentation();
        }
    }

    /// <summary>Gets or sets whether the content body is visible. The initial value is true.</summary>
    public bool IsExpanded
    {
        get { VerifyUsable(); return _isExpanded; }
        set
        {
            VerifyUsable();
            if (_isExpanded == value) return;
            _isExpanded = value;
            long serial = ++_expansionSerial;
            ++_presentationRevision;
            long ownerAttachment = AttachmentVersion;
            long markerAttachment = _marker.AttachmentVersion;
            long headerAttachment = _headerButton.AttachmentVersion;
            long bodyAttachment = _body.AttachmentVersion;
            long contentAttachment = _content.AttachmentVersion;
            long textAttachment = _headerText.AttachmentVersion;
            UpdatePresentation();

            if (!IsCurrentExpansion(serial, value, ownerAttachment, markerAttachment, headerAttachment, bodyAttachment,
                    contentAttachment, textAttachment)) return;
            OnExpandedChanged(new ExpanderExpandedChangedEventArgs(!value, value));
        }
    }

    /// <summary>The stable element to which application content is added.</summary>
    public UiElement Content { get { VerifyUsable(); return _content; } }

    /// <summary>The stable header button, available for styling and ordinary button configuration.</summary>
    public Button HeaderButton { get { VerifyUsable(); return _headerButton; } }

    /// <summary>Raised after an expansion change has updated the body and header presentation.</summary>
    public event EventHandler<ExpanderExpandedChangedEventArgs> ExpandedChanged
    {
        add { VerifyUsable(); _expandedChanged += value; }
        remove { VerifyUsable(); _expandedChanged -= value; }
    }

    /// <summary>Raises <see cref="ExpandedChanged"/> after the body and header reflect a new expansion state.</summary>
    /// <param name="args">The previous and new expansion values.</param>
    /// <remarks>Override this method to observe state changes in a derived expander. Call the base implementation to deliver the event to registered handlers.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <see langword="null"/>.</exception>
    protected virtual void OnExpandedChanged(ExpanderExpandedChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _expandedChanged?.Invoke(this, args);
    }

    internal override void OnAttached()
    {
        base.OnAttached();
        if (_disposing || IsDisposed) return;
        ++_presentationRevision;
        UpdatePresentation(allowUnattachedParts: true);
    }

    internal bool HasOriginalPartsForCompiledLoading() => IsPartsCurrent();

    internal bool MatchesCompiledPresentation(string caption, bool expanded, bool requireDefaultDisplays = false)
    {
        if (!HasOriginalPartsForCompiledLoading() || !string.Equals(_caption, caption, StringComparison.Ordinal) ||
            _isExpanded != expanded) return false;

        string expectedMarker = expanded ? "expander-marker-expanded" : "expander-marker-collapsed";
        bool presentationMatches = InternalChildren.Count == 2 && ReferenceEquals(InternalChildren[0], _header) &&
            ReferenceEquals(InternalChildren[1], _body) && _header.InternalChildren.Count == 2 &&
            ReferenceEquals(_header.InternalChildren[0], _headerButton) && ReferenceEquals(_header.InternalChildren[1], _marker) &&
            _marker.HasClass("expander-marker") && _marker.HasClass(expectedMarker) &&
            !_marker.HasClass(expanded ? "expander-marker-collapsed" : "expander-marker-expanded") &&
            _headerButton.InternalChildren.Count == 1 &&
            ReferenceEquals(_headerButton.InternalChildren[0], _headerText) && _body.InternalChildren.Count == 1 &&
            ReferenceEquals(_body.InternalChildren[0], _content) && _headerText.Text == caption &&
            _headerButton.Caption == caption &&
            _body.LocalStyle.TryGet(LayoutProperties.Display, out LayoutDisplay bodyDisplay) &&
                bodyDisplay == (expanded ? LayoutDisplay.Block : LayoutDisplay.None);
        return presentationMatches && (!requireDefaultDisplays ||
            (LocalStyle.TryGet(LayoutProperties.Display, out LayoutDisplay expanderDisplay) && expanderDisplay == LayoutDisplay.Block &&
             _content.LocalStyle.TryGet(LayoutProperties.Display, out LayoutDisplay contentDisplay) && contentDisplay == LayoutDisplay.Block));
    }

    internal override void ReleaseOwnedResources()
    {
        _expandedChanged = null;
        _beforeDispose.Dispose();
    }

    private void OnHeaderClick(object? sender, EventArgs args)
    {
        if (!IsPartsCurrent()) return;
        IsExpanded = !_isExpanded;
    }

    private void BeginDisposal()
    {
        _disposing = true;
        _expandedChanged = null;
        if (!_headerButton.IsDisposed &&
            (!_headerButton.OwnerThreadId.HasValue || _headerButton.OwnerThreadId == Environment.CurrentManagedThreadId))
            _headerButton.OwnerClick -= OnHeaderClick;
    }

    private void UpdatePresentation(bool allowUnattachedParts = false)
    {
        long revision = _presentationRevision;
        long ownerAttachment = AttachmentVersion;
        long markerAttachment = _marker.AttachmentVersion;
        long headerAttachment = _headerButton.AttachmentVersion;
        long bodyAttachment = _body.AttachmentVersion;
        long contentAttachment = _content.AttachmentVersion;
        long textAttachment = _headerText.AttachmentVersion;

        if (!IsPartsCurrent(allowUnattachedParts)) return;
        _body.LocalStyle.Set(LayoutProperties.Display, _isExpanded ? LayoutDisplay.Block : LayoutDisplay.None);
        if (!IsCurrentPresentation(revision, ownerAttachment, markerAttachment, headerAttachment, bodyAttachment, contentAttachment, textAttachment, allowUnattachedParts)) return;
        _headerText.Text = _caption;
        if (!IsCurrentPresentation(revision, ownerAttachment, markerAttachment, headerAttachment, bodyAttachment, contentAttachment, textAttachment, allowUnattachedParts)) return;
        if (_isExpanded)
        {
            _marker.RemoveClass("expander-marker-collapsed");
            if (!IsCurrentPresentation(revision, ownerAttachment, markerAttachment, headerAttachment, bodyAttachment, contentAttachment, textAttachment, allowUnattachedParts)) return;
            _marker.AddClass("expander-marker-expanded");
            if (!IsCurrentPresentation(revision, ownerAttachment, markerAttachment, headerAttachment, bodyAttachment, contentAttachment, textAttachment, allowUnattachedParts)) return;
        }
        else
        {
            _marker.RemoveClass("expander-marker-expanded");
            if (!IsCurrentPresentation(revision, ownerAttachment, markerAttachment, headerAttachment, bodyAttachment, contentAttachment, textAttachment, allowUnattachedParts)) return;
            _marker.AddClass("expander-marker-collapsed");
            if (!IsCurrentPresentation(revision, ownerAttachment, markerAttachment, headerAttachment, bodyAttachment, contentAttachment, textAttachment, allowUnattachedParts)) return;
        }
    }

    private bool IsCurrentPresentation(long revision, long ownerAttachment, long markerAttachment, long headerAttachment, long bodyAttachment,
        long contentAttachment, long textAttachment, bool allowUnattachedParts = false) =>
        _presentationRevision == revision && !_disposing && !IsDisposed && AttachmentVersion == ownerAttachment &&
        _marker.AttachmentVersion == markerAttachment &&
        _headerButton.AttachmentVersion == headerAttachment && _body.AttachmentVersion == bodyAttachment &&
        _content.AttachmentVersion == contentAttachment && _headerText.AttachmentVersion == textAttachment && IsPartsCurrent(allowUnattachedParts);

    private bool IsCurrentExpansion(long serial, bool value, long ownerAttachment, long markerAttachment, long headerAttachment,
        long bodyAttachment, long contentAttachment, long textAttachment) =>
        _expansionSerial == serial && _isExpanded == value && !_disposing && !IsDisposed &&
        AttachmentVersion == ownerAttachment && _marker.AttachmentVersion == markerAttachment &&
        _headerButton.AttachmentVersion == headerAttachment &&
        _body.AttachmentVersion == bodyAttachment && _content.AttachmentVersion == contentAttachment &&
        _headerText.AttachmentVersion == textAttachment && IsPartsCurrent();

    private bool IsPartsCurrent(bool allowUnattached = false)
    {
        if (_disposing || IsDisposed || _header.IsDisposed || _marker.IsDisposed || _headerButton.IsDisposed ||
            _body.IsDisposed || _content.IsDisposed || _headerText.IsDisposed)
            return false;
        int? ownerThread = OwnerThreadId;
        bool threadsMatch = _header.OwnerThreadId == ownerThread && _marker.OwnerThreadId == ownerThread &&
            _headerButton.OwnerThreadId == ownerThread && _body.OwnerThreadId == ownerThread &&
            _content.OwnerThreadId == ownerThread && _headerText.OwnerThreadId == ownerThread;
        bool childrenNotAttachedYet = allowUnattached && ownerThread.HasValue && !_header.OwnerThreadId.HasValue &&
            !_marker.OwnerThreadId.HasValue && !_headerButton.OwnerThreadId.HasValue &&
            !_body.OwnerThreadId.HasValue && !_content.OwnerThreadId.HasValue && !_headerText.OwnerThreadId.HasValue;
        return (threadsMatch || childrenNotAttachedYet) &&
            ReferenceEquals(_header.Parent, this) && ReferenceEquals(_headerButton.Parent, _header) &&
            ReferenceEquals(_marker.Parent, _header) && ReferenceEquals(_body.Parent, this) &&
            ReferenceEquals(_content.Parent, _body) && ReferenceEquals(_headerText.Parent, _headerButton);
    }

    private sealed class MarkerElement : UiElement
    {
        internal MarkerElement() => Tag = "div";

        internal override ControlDrawing? CaptureCompletedLayoutDrawing(BlockLayoutResult layout, LogicalBounds contentBounds,
            out LogicalBounds clip)
        {
            if (!layout.TryGetDisplayBounds(this, out LayoutBox box))
            {
                clip = default;
                return null;
            }
            clip = layout.TryGetClip(this, out LogicalBounds ancestorClip) ? ancestorClip : box.BorderBox;
            if (!TryGetEffectiveStyle(StyleProperties.ButtonArtworkImage, out EffectiveStyle<CssArtworkImage?> artworkStyle) ||
                artworkStyle.Value is not { } artwork)
                return null;
            RgbaColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> colourStyle)
                ? colourStyle.Value : FrameworkStyleDefaults.Foreground;
            return new ImageDrawing(artwork.Capture(foreground));
        }
    }

    private void VerifyUsable()
    {
        VerifyOwnerThread();
        if (_disposing) throw new ObjectDisposedException(nameof(Expander));
    }

}

/// <summary>Describes a change to an <see cref="Expander"/>'s expanded state.</summary>
public sealed class ExpanderExpandedChangedEventArgs : EventArgs
{
    internal ExpanderExpandedChangedEventArgs(bool oldValue, bool newValue)
    {
        OldValue = oldValue;
        NewValue = newValue;
    }

    /// <summary>The expanded state before the change.</summary>
    public bool OldValue { get; }

    /// <summary>The expanded state after the change.</summary>
    public bool NewValue { get; }
}
