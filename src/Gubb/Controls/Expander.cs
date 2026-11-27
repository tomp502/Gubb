using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A drawn, collapsible section with a stable root for application content.</summary>
/// <remarks>
/// The header button, visibility body, content root, and header text are framework-owned. Applications
/// may style and configure <see cref="HeaderButton"/>, but must not remove, reparent, dispose, or alter
/// its text children. Add application content through <see cref="Content"/>. Collapsing hides the body
/// while retaining its children and values. It does not redirect or restore focus; normal hidden-content
/// reconciliation cancels input on a later update. Disabling the header prevents user activation only;
/// programmatic changes and content remain independent.
/// </remarks>
public sealed class Expander : UiElement
{
    private readonly Button _headerButton;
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

    /// <summary>Creates an expanded section with the supplied header caption.</summary>
    /// <param name="caption">Header text; an empty caption is allowed.</param>
    public Expander(string caption)
    {
        ArgumentNullException.ThrowIfNull(caption);
        _caption = caption;

        LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _headerButton = new Button(HeaderCaption(caption, expanded: true));
        _headerButton.SetFrameworkThemeFace(false);
        _headerButton.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _headerText = (UiText)_headerButton.InternalChildren[0];

        _body = new UiElement { Tag = "div" };
        _body.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _content = new UiElement { Tag = "div" };
        _content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _body.Add(_content);

        Add(_headerButton);
        Add(_body);
        _headerButton.Click += OnHeaderClick;
        _beforeDispose = RegisterBeforeDispose(BeginDisposal);
    }

    /// <summary>Gets or sets the caption shown with the current expansion marker.</summary>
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
            long headerAttachment = _headerButton.AttachmentVersion;
            long bodyAttachment = _body.AttachmentVersion;
            long contentAttachment = _content.AttachmentVersion;
            long textAttachment = _headerText.AttachmentVersion;
            UpdatePresentation();

            if (!IsCurrentExpansion(serial, value, ownerAttachment, headerAttachment, bodyAttachment,
                    contentAttachment, textAttachment)) return;
            _expandedChanged?.Invoke(this, new ExpanderExpandedChangedEventArgs(!value, value));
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

    internal override void OnAttached()
    {
        base.OnAttached();
        if (_disposing || IsDisposed) return;
        ++_presentationRevision;
        UpdatePresentation(allowUnattachedParts: true);
    }

    internal bool HasOriginalPartsForCompiledLoading() => IsPartsCurrent();

    protected override void DisposeCore()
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
            _headerButton.Click -= OnHeaderClick;
    }

    private void UpdatePresentation(bool allowUnattachedParts = false)
    {
        long revision = _presentationRevision;
        long ownerAttachment = AttachmentVersion;
        long headerAttachment = _headerButton.AttachmentVersion;
        long bodyAttachment = _body.AttachmentVersion;
        long contentAttachment = _content.AttachmentVersion;
        long textAttachment = _headerText.AttachmentVersion;

        if (!IsPartsCurrent(allowUnattachedParts)) return;
        _body.LocalStyle.Set(LayoutProperties.Display, _isExpanded ? LayoutDisplay.Block : LayoutDisplay.None);
        if (!IsCurrentPresentation(revision, ownerAttachment, headerAttachment, bodyAttachment, contentAttachment, textAttachment, allowUnattachedParts)) return;
        _headerText.Text = HeaderCaption(_caption, _isExpanded);
        if (!IsCurrentPresentation(revision, ownerAttachment, headerAttachment, bodyAttachment, contentAttachment, textAttachment, allowUnattachedParts)) return;
    }

    private bool IsCurrentPresentation(long revision, long ownerAttachment, long headerAttachment, long bodyAttachment,
        long contentAttachment, long textAttachment, bool allowUnattachedParts = false) =>
        _presentationRevision == revision && !_disposing && !IsDisposed && AttachmentVersion == ownerAttachment &&
        _headerButton.AttachmentVersion == headerAttachment && _body.AttachmentVersion == bodyAttachment &&
        _content.AttachmentVersion == contentAttachment && _headerText.AttachmentVersion == textAttachment && IsPartsCurrent(allowUnattachedParts);

    private bool IsCurrentExpansion(long serial, bool value, long ownerAttachment, long headerAttachment,
        long bodyAttachment, long contentAttachment, long textAttachment) =>
        _expansionSerial == serial && _isExpanded == value && !_disposing && !IsDisposed &&
        AttachmentVersion == ownerAttachment && _headerButton.AttachmentVersion == headerAttachment &&
        _body.AttachmentVersion == bodyAttachment && _content.AttachmentVersion == contentAttachment &&
        _headerText.AttachmentVersion == textAttachment && IsPartsCurrent();

    private bool IsPartsCurrent(bool allowUnattached = false)
    {
        if (_disposing || IsDisposed || _headerButton.IsDisposed || _body.IsDisposed || _content.IsDisposed || _headerText.IsDisposed)
            return false;
        int? ownerThread = OwnerThreadId;
        bool threadsMatch = _headerButton.OwnerThreadId == ownerThread && _body.OwnerThreadId == ownerThread &&
            _content.OwnerThreadId == ownerThread && _headerText.OwnerThreadId == ownerThread;
        bool childrenNotAttachedYet = allowUnattached && ownerThread.HasValue && !_headerButton.OwnerThreadId.HasValue &&
            !_body.OwnerThreadId.HasValue && !_content.OwnerThreadId.HasValue && !_headerText.OwnerThreadId.HasValue;
        return (threadsMatch || childrenNotAttachedYet) &&
            ReferenceEquals(_headerButton.Parent, this) && ReferenceEquals(_body.Parent, this) &&
            ReferenceEquals(_content.Parent, _body) && ReferenceEquals(_headerText.Parent, _headerButton);
    }

    private void VerifyUsable()
    {
        VerifyOwnerThread();
        if (_disposing) throw new ObjectDisposedException(nameof(Expander));
    }

    private static string HeaderCaption(string caption, bool expanded) => (expanded ? "[-] " : "[+] ") + caption;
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
