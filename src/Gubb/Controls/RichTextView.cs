using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A read-only, vertically scrollable view of one formatted paragraph.</summary>
public class RichTextView : UiElement
{
    internal override string TestingControlKind => "RichTextView";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.RichTextViewWidth);
            contribution.Add(FrameworkStyleDefaults.RichTextViewHeight);
            contribution.Add(FrameworkStyleDefaults.RichTextViewMinHeight);
        }
        else if (OwnsScrollPanel(element))
            contribution.Add(FrameworkStyleDefaults.RichTextViewScrollWidth);
        return false;
    }

    private readonly ScrollPanel _scrollPanel = new(FrameworkStyleDefaults.RichTextViewViewportHeight);
    private IReadOnlyList<RichTextRun> _runs = Array.AsReadOnly(Array.Empty<RichTextRun>());
    private UiElement _paragraph;
    private long _runsRevision;

    /// <summary>Creates a view from a copied snapshot of the supplied runs.</summary>
    public RichTextView(IEnumerable<RichTextRun> runs)
    {
        Tag = "div";
        _scrollPanel.VerticalScrollBar.IsTabStop = false;
        AddChild(_scrollPanel);

        RichTextRun[] snapshot = SnapshotAndValidate(runs);
        _runs = Array.AsReadOnly(snapshot);
        _paragraph = CreateParagraph(snapshot);
        _scrollPanel.Content.AddChild(_paragraph);
    }

    internal bool OwnsScrollPanel(UiElement element) => ReferenceEquals(_scrollPanel, element);

    internal override UiElement? GetLayoutChildHeightOwner(double? definiteContentHeight) =>
        definiteContentHeight is double height && double.IsFinite(height) && height >= 0 && HasExactLayoutScaffold()
            ? this
            : null;

    internal override bool TryGetOwnedChildContentHeight(UiElement parent, UiElement child,
        double parentContentHeight, double childVerticalEdges, double childVerticalMargins, out double contentHeight)
    {
        if (!HasExactLayoutScaffold())
        {
            contentHeight = 0;
            return false;
        }

        if (ReferenceEquals(parent, this) && ReferenceEquals(child, _scrollPanel))
        {
            return TryGetContentHeight(parentContentHeight, childVerticalEdges, childVerticalMargins, out contentHeight);
        }

        return _scrollPanel.TryGetOwnedVerticalChildContentHeight(parent, child, parentContentHeight,
            childVerticalEdges, childVerticalMargins, out contentHeight);
    }

    private bool HasExactLayoutScaffold()
    {
        ScrollPanel panel = _scrollPanel;
        if (IsDisposed || panel.IsDisposed || !ReferenceEquals(panel.Parent, this) || !panel.HasExactVerticalComposition()) return false;
        UiElement content = panel.Content;
        return !content.IsDisposed && content.InternalChildren.Count == 1 &&
            ReferenceEquals(content.InternalChildren[0], _paragraph) && ReferenceEquals(_paragraph.Parent, content) &&
            !_paragraph.IsDisposed;
    }

    private static bool TryGetContentHeight(double parentContentHeight, double childVerticalEdges, double childVerticalMargins,
        out double contentHeight)
    {
        if (!double.IsFinite(parentContentHeight) || parentContentHeight < 0 ||
            !double.IsFinite(childVerticalEdges) || childVerticalEdges < 0 || !double.IsFinite(childVerticalMargins))
        {
            contentHeight = 0;
            return false;
        }

        contentHeight = Math.Max(0, parentContentHeight - childVerticalEdges - childVerticalMargins);
        return true;
    }

    /// <summary>Gets the immutable snapshot currently displayed by this view.</summary>
    public IReadOnlyList<RichTextRun> Runs
    {
        get { VerifyOwnerThread(); return _runs; }
    }

    /// <summary>Replaces the paragraph with a copied and validated snapshot of the supplied runs.</summary>
    public void SetRuns(IEnumerable<RichTextRun> runs)
    {
        VerifyOwnerThread();
        long revision = _runsRevision;
        UiElement? viewParent = Parent;
        long viewParentLinkRevision = ParentLinkRevision;
        long viewAttachmentVersion = AttachmentVersion;
        ScrollPanel panel = _scrollPanel;
        ScrollViewport viewport = panel.Viewport;
        UiElement? wrapper = viewport.Parent;
        UiElement content = panel.Content;
        UiElement previous = _paragraph;
        long panelParentLinkRevision = panel.ParentLinkRevision;
        long panelAttachmentVersion = panel.AttachmentVersion;
        long viewportParentLinkRevision = viewport.ParentLinkRevision;
        long viewportAttachmentVersion = viewport.AttachmentVersion;
        long wrapperParentLinkRevision = wrapper?.ParentLinkRevision ?? -1;
        long wrapperAttachmentVersion = wrapper?.AttachmentVersion ?? -1;
        long contentParentLinkRevision = content.ParentLinkRevision;
        long contentAttachmentVersion = content.AttachmentVersion;
        long contentStructureRevision = content.ChildStructureRevision;
        long previousParentLinkRevision = previous.ParentLinkRevision;
        long previousAttachmentVersion = previous.AttachmentVersion;
        bool scaffoldOwnedAtEntry = HasExactScaffold();

        RichTextRun[] snapshot = SnapshotAndValidate(runs);
        if (!scaffoldOwnedAtEntry)
            throw new InvalidOperationException("RichTextView no longer owns its current paragraph scaffold.");
        if (!CanPublish()) return;
        IReadOnlyList<RichTextRun> readOnlySnapshot = Array.AsReadOnly(snapshot);
        UiElement replacement = CreateParagraph(snapshot);
        long replacementLinkRevision = replacement.ParentLinkRevision;
        bool published = false;
        bool replaced;
        try
        {
            replaced = content.ReplaceChild(previous, replacement, CanPublish,
                () =>
                {
                    _paragraph = replacement;
                    _runs = readOnlySnapshot;
                    _runsRevision = unchecked(revision + 1);
                    published = true;
                });
        }
        catch (Exception error)
        {
            if (published) throw;
            try { DisposeStagedParagraph(replacement, replacementLinkRevision); }
            catch (Exception cleanupError)
            { throw new AggregateException("RichTextView run replacement and candidate cleanup both failed.", error, cleanupError); }
            throw;
        }
        if (!replaced) DisposeStagedParagraph(replacement, replacementLinkRevision);

        bool CanPublish() => revision == _runsRevision && HasExactScaffold();

        bool HasExactScaffold() => wrapper is not null && !IsDisposed && !panel.IsDisposed && !viewport.IsDisposed &&
            !wrapper.IsDisposed && !content.IsDisposed && !previous.IsDisposed &&
            ReferenceEquals(Parent, viewParent) && ParentLinkRevision == viewParentLinkRevision &&
            AttachmentVersion == viewAttachmentVersion && ReferenceEquals(_scrollPanel, panel) &&
            ReferenceEquals(panel.Parent, this) && panel.ParentLinkRevision == panelParentLinkRevision &&
            panel.AttachmentVersion == panelAttachmentVersion && ReferenceEquals(panel.Viewport, viewport) &&
            ReferenceEquals(panel.Content, content) && panel.InternalChildren.Any(child => ReferenceEquals(child, wrapper)) &&
            ReferenceEquals(wrapper.Parent, panel) && ReferenceEquals(viewport.Parent, wrapper) &&
            viewport.ParentLinkRevision == viewportParentLinkRevision &&
            viewport.AttachmentVersion == viewportAttachmentVersion && wrapper.ParentLinkRevision == wrapperParentLinkRevision &&
            wrapper.AttachmentVersion == wrapperAttachmentVersion && wrapper.InternalChildren.Count == 1 &&
            wrapper.InternalChildren.Any(child => ReferenceEquals(child, viewport)) &&
            viewport.InternalChildren.Count == 1 && viewport.InternalChildren.Any(child => ReferenceEquals(child, content)) &&
            ReferenceEquals(content.Parent, viewport) && content.ParentLinkRevision == contentParentLinkRevision &&
            content.AttachmentVersion == contentAttachmentVersion && content.ChildStructureRevision == contentStructureRevision &&
            ReferenceEquals(_paragraph, previous) && ReferenceEquals(previous.Parent, content) &&
            previous.ParentLinkRevision == previousParentLinkRevision && previous.AttachmentVersion == previousAttachmentVersion &&
            content.InternalChildren.Any(child => ReferenceEquals(child, previous));
    }

    private static void DisposeStagedParagraph(UiElement paragraph, long linkRevision)
    {
        if (paragraph.IsDisposed || paragraph.OwnerThreadId.HasValue || paragraph.Parent is not null ||
            paragraph.ParentLinkRevision != linkRevision) return;
        paragraph.Dispose();
    }

    private static RichTextRun[] SnapshotAndValidate(IEnumerable<RichTextRun> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        RichTextRun[] snapshot = runs.ToArray();
        foreach (RichTextRun? run in snapshot)
        {
            ArgumentNullException.ThrowIfNull(run);
            ValidateSingleLineText(run.Text);
            if (run.FontSize is double size && (!double.IsFinite(size) || size <= 0))
                throw new ArgumentOutOfRangeException(nameof(runs), "Run font sizes must be finite and positive.");
        }
        return snapshot;
    }

    private static void ValidateSingleLineText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[++i]))
                    throw new ArgumentException("Run text must contain well-formed UTF-16.", nameof(value));
            }
            else if (char.IsLowSurrogate(c))
                throw new ArgumentException("Run text must contain well-formed UTF-16.", nameof(value));
            else if (char.IsControl(c) || c is '\u2028' or '\u2029')
                throw new ArgumentException("Run text must be single-line and contain no control characters.", nameof(value));
        }
    }

    private static UiElement CreateParagraph(IEnumerable<RichTextRun> runs)
    {
        var paragraph = new UiElement { Tag = "p" };
        foreach (RichTextRun run in runs)
        {
            var span = new UiElement { Tag = "span" };
            span.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Inline);
            if (run.Foreground is RgbColor foreground)
                span.LocalStyle.Set(StyleProperties.Color, foreground);
            if (run.FontSize is double fontSize)
                span.LocalStyle.Set(StyleProperties.FontSize, fontSize);
            span.AddChild(new UiText(run.Text));
            paragraph.AddChild(span);
        }
        return paragraph;
    }
}

/// <summary>An immutable run of single-line text with optional foreground and font size.</summary>
public sealed record RichTextRun(string Text, RgbColor? Foreground = null, double? FontSize = null);
