using System.Buffers;
using System.Globalization;
using System.Text;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A drawn frame with a caption and an application content root.</summary>
/// <remarks>
/// The frame and its caption are framework-owned children. Applications add and remove content through
/// <see cref="Content"/>; do not remove or reorder the composed children. Caption and content remain
/// available when this control is detached. This control does not assign native fieldset semantics.
/// </remarks>
public class GroupBox : UiElement
{
    internal override string TestingControlKind => "GroupBox";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (element.Parent is UiElement frame && ReferenceEquals(frame.Parent, this) && OwnsFrame(frame) && OwnsCaption(element))
        {
            contribution.Add(FrameworkStyleDefaults.GroupBoxCaptionMarginBottom);
            contribution.Add(FrameworkStyleDefaults.GroupBoxCaptionWhiteSpace);
        }
        else if (ReferenceEquals(element.Parent, this) && OwnsFrame(element))
        {
            contribution.Add(FrameworkStyleDefaults.GroupBoxFramePaddingTop);
            contribution.Add(FrameworkStyleDefaults.GroupBoxFramePaddingRight);
            contribution.Add(FrameworkStyleDefaults.GroupBoxFramePaddingBottom);
            contribution.Add(FrameworkStyleDefaults.GroupBoxFramePaddingLeft);
            contribution.Add(FrameworkStyleDefaults.GroupBoxFrameBorderTopWidth);
            contribution.Add(FrameworkStyleDefaults.GroupBoxFrameBorderRightWidth);
            contribution.Add(FrameworkStyleDefaults.GroupBoxFrameBorderBottomWidth);
            contribution.Add(FrameworkStyleDefaults.GroupBoxFrameBorderLeftWidth);
            contribution.Add(FrameworkStyleDefaults.GroupBoxFrameBorderTopStyle);
            contribution.Add(FrameworkStyleDefaults.GroupBoxFrameBorderRightStyle);
            contribution.Add(FrameworkStyleDefaults.GroupBoxFrameBorderBottomStyle);
            contribution.Add(FrameworkStyleDefaults.GroupBoxFrameBorderLeftStyle);
        }
        if (ReferenceEquals(element, this)) contribution.DiscoverLayoutProperties();
        return false;
    }

    private readonly UiText _captionText = new(string.Empty);
    private readonly UiElement _content = new();
    private readonly UiElement _frame;
    private readonly Label _caption;

    /// <summary>Creates a drawn frame with an empty caption and a stable content root.</summary>
    public GroupBox()
    {
        _frame = new UiElement { Tag = "div" };
        UiElement frame = _frame;
        frame.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);

        _caption = new Label();
        Label caption = _caption;
        caption.AddClass("group-box-caption");
        caption.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        caption.AddChild(_captionText);

        var host = new UiElement { Tag = "div" };
        host.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        host.AddChild(_content);

        frame.AddChild(caption);
        frame.AddChild(host);
        AddChild(frame);
    }

    internal bool OwnsFrame(UiElement element) => ReferenceEquals(_frame, element);
    internal bool OwnsCaption(UiElement element) => ReferenceEquals(_caption, element);

    /// <summary>The caption drawn inside the frame. Empty captions retain the six-pixel gap above content.</summary>
    public string Caption
    {
        get { VerifyOwnerThread(); return _captionText.Text; }
        set
        {
            VerifyOwnerThread();
            ArgumentNullException.ThrowIfNull(value);
            if (string.Equals(_captionText.Text, value, StringComparison.Ordinal)) return;
            _captionText.Text = value;
        }
    }

    /// <summary>The stable root for application content. Add and remove application children through this element.</summary>
    public UiElement Content { get { VerifyOwnerThread(); return _content; } }

    internal static bool IsValidCompiledCaption(string value)
    {
        if (!IsValidCaptionText(value)) return false;
        return HasValidWhitespaceGraphemeBoundaries(value) &&
            HasValidWhitespaceGraphemeBoundaries(CollapseHtmlWhitespace(value));
    }

    private static bool IsValidCaptionText(string value)
    {
        ReadOnlySpan<char> remaining = value.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out Rune rune, out int consumed) != OperationStatus.Done)
                return false;
            int scalar = rune.Value;
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category == UnicodeCategory.Control && scalar is not ('\t' or '\n' or '\f') ||
                scalar is 0x2028 or 0x2029 or >= 0xFDD0 and <= 0xFDEF || (scalar & 0xFFFE) == 0xFFFE)
                return false;
            remaining = remaining[consumed..];
        }
        return true;
    }

    private static bool HasValidWhitespaceGraphemeBoundaries(string value)
    {
        int position = 0;
        while (position < value.Length)
        {
            int length = StringInfo.GetNextTextElementLength(value, position);
            bool hasSeparator = false;
            bool hasOther = false;
            for (int i = position; i < position + length; i++)
            {
                if (value[i] is ' ' or '\t' or '\r' or '\n' or '\f') hasSeparator = true;
                else hasOther = true;
            }
            if (hasSeparator && hasOther) return false;
            position += length;
        }
        return true;
    }

    private static string CollapseHtmlWhitespace(string value)
    {
        var result = new StringBuilder(value.Length);
        bool pendingSpace = false;
        foreach (char character in value)
        {
            if (character is ' ' or '\t' or '\r' or '\n' or '\f')
            {
                pendingSpace = result.Length > 0;
                continue;
            }
            if (pendingSpace) result.Append(' ');
            result.Append(character);
            pendingSpace = false;
        }
        return result.ToString();
    }

}
