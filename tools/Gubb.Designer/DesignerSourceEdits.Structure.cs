using Gubb.Compilation;
using Gubb.Html;
using Gubb.Designer.CanvasProtocol;

namespace Gubb.Designer;

internal static partial class DesignerSourceEdits
{
    internal static string InsertSubtree(string source, CompiledUiDescription original,
        int originalParentIndex, int? originalAnchorIndex, CompiledUiDescription edited, int subtreeRootIndex,
        int? originalBeforeIndex = null, DesignerProject? project = null)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (originalAnchorIndex is not null && originalBeforeIndex is not null)
            throw Unsupported("A source insertion cannot be both before and after an anchor.");
        ArgumentNullException.ThrowIfNull(edited);
        int editedParentIndex = FindEquivalentNode(original, originalParentIndex, edited);
        ValidateSubtreeParent(edited, editedParentIndex, subtreeRootIndex);

        int insertionOffset = ResolveInsertionOffset(source, original, originalParentIndex,
            originalAnchorIndex, originalBeforeIndex);
        string markup = Program.HtmlSourceWriter.WriteSubtree(edited, subtreeRootIndex);
        CheckInsertion(project, markup);
        return Replace(source, insertionOffset, 0, markup);
    }

    internal static int ResolveInsertionOffset(string source, CompiledUiDescription original,
        int originalParentIndex, int? originalAnchorIndex = null, int? originalBeforeIndex = null)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (originalAnchorIndex is not null && originalBeforeIndex is not null)
            throw Unsupported("A source insertion cannot be both before and after an anchor.");
        RejectAuthoredMenuEdit(original, originalParentIndex);
        if (originalAnchorIndex is int menuAnchor) RejectAuthoredMenuEdit(original, menuAnchor);
        if (originalBeforeIndex is int menuBefore) RejectAuthoredMenuEdit(original, menuBefore);

        var document = Parse(source);
        int placementIndex = DesignerFormCompiler.PlacementIndex(original, originalParentIndex);
        var (_, parent) = GetNode(document, original, placementIndex);
        originalParentIndex = DesignerFormCompiler.ContentIndex(original, placementIndex);
        CompiledNodeDefinition originalParent = original.Nodes[originalParentIndex];
        if (originalAnchorIndex is int anchorIndex)
        {
            var (_, anchor) = GetNode(document, original, anchorIndex);
            if (FindParent(original, anchorIndex) != originalParentIndex ||
                !originalParent.Content.OfType<CompiledContent.Node>().Any(child => child.Index == anchorIndex) ||
                anchor.EndOffset <= anchor.Offset || !ContainsDirectChild(parent, anchor))
                throw Unsupported("The insertion anchor must be an authored direct child of its compiled parent.");

            // The compiler retains indentation as text parts; do not invent another part at the insertion point.
            return anchor.EndOffset;
        }

        if (originalBeforeIndex is int beforeIndex)
        {
            var (_, anchor) = GetNode(document, original, beforeIndex);
            if (FindParent(original, beforeIndex) != originalParentIndex ||
                !originalParent.Content.OfType<CompiledContent.Node>().Any(child => child.Index == beforeIndex) ||
                anchor.EndOffset <= anchor.Offset || !ContainsDirectChild(parent, anchor))
                throw Unsupported("The insertion anchor must be an authored direct child of its compiled parent.");

            return anchor.Offset;
        }

        if (parent.EndBoundary != HtmlUiCompiler.EndBoundaryKind.ExplicitEndTag ||
            parent.EndTagOffset is not int closeOffset || parent.EndTagLength is not int closeLength || closeLength <= 0 ||
            closeOffset < parent.StartTagEndOffset || closeOffset + closeLength != parent.EndOffset ||
            closeOffset < 0 || closeOffset > source.Length - closeLength)
            throw Unsupported("The authored parent has no unambiguous explicit close-tag range.");

        // Keep the compiled parent content aligned with the authored source around the insertion point.
        return closeOffset;
    }

    internal static string RemoveSubtree(string source, CompiledUiDescription model, int index)
    {
        ArgumentNullException.ThrowIfNull(model);
        RejectAuthoredMenuEdit(model, index);
        if (index == model.RootNodeIndex) throw Unsupported("The authored root cannot be removed as a subtree.");
        var document = Parse(source);
        var (_, element) = GetNode(document, model, index);
        int parentIndex = FindParent(model, index);
        if (parentIndex < 0 || !model.Nodes[parentIndex].Content.OfType<CompiledContent.Node>().Any(child => child.Index == index))
            throw Unsupported("The compiled node has no unique parent ownership.");
        var (_, parent) = GetNode(document, model, DesignerFormCompiler.PlacementIndex(model, parentIndex));
        if (!ContainsDirectChild(parent, element) || element.EndOffset <= element.Offset ||
            element.Offset < parent.StartTagEndOffset || element.EndOffset > parent.EndOffset ||
            element.EndBoundary == HtmlUiCompiler.EndBoundaryKind.OmittedEndTag)
            throw Unsupported("The authored subtree does not have a safe direct-child source range.");
        return Replace(source, element.Offset, element.EndOffset - element.Offset, string.Empty);
    }

    internal static string CloneSubtreeMarkup(string source, CompiledUiDescription model, int index,
        IReadOnlyDictionary<string, string> idMap, IReadOnlyDictionary<string, string> radioGroupMap)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(idMap);
        ArgumentNullException.ThrowIfNull(radioGroupMap);
        RejectAuthoredMenuEdit(model, index);
        var document = Parse(source);
        var (_, root) = GetNode(document, model, index);
        if (index == model.RootNodeIndex || root.EndOffset <= root.Offset ||
            root.EndBoundary == HtmlUiCompiler.EndBoundaryKind.OmittedEndTag)
            throw Unsupported("The selected subtree has no safe authored source range.");

        var edits = new List<(int Offset, int Length, string Text)>();
        for (int nodeIndex = 0; nodeIndex < model.Nodes.Count; nodeIndex++)
        {
            if (nodeIndex != index && !IsDescendantOf(model, index, nodeIndex)) continue;
            var (node, element) = GetNode(document, model, nodeIndex);
            if (element.Offset < root.Offset || element.EndOffset > root.EndOffset)
                throw Unsupported("A compiled descendant falls outside the selected source subtree.");
            if (element.Attributes.TryGetValue("id", out var idAttribute))
            {
                if (node.Id is not string id || !string.Equals(idAttribute.Value, id, StringComparison.Ordinal) ||
                    !idMap.TryGetValue(id, out string? clonedId))
                    throw Unsupported("An authored ID in the copied subtree cannot be remapped unambiguously.");
                edits.Add((idAttribute.RawValueOffset - root.Offset, idAttribute.RawValueLength,
                    EncodeAttribute(clonedId, idAttribute.QuoteCharacter)));
            }
            else if (node.Id is not null)
            {
                throw Unsupported("A compiled ID has no matching authored id attribute.");
            }

            if (element.Attributes.TryGetValue("for", out var labelFor) && idMap.TryGetValue(labelFor.Value, out string? clonedTarget))
                edits.Add((labelFor.RawValueOffset - root.Offset, labelFor.RawValueLength,
                    EncodeAttribute(clonedTarget, labelFor.QuoteCharacter)));
            if (element.Attributes.TryGetValue("name", out var radioGroup))
            {
                if (!radioGroupMap.TryGetValue(radioGroup.Value, out string? clonedGroup))
                    throw Unsupported("A radio group in the copied subtree cannot be remapped unambiguously.");
                edits.Add((radioGroup.RawValueOffset - root.Offset, radioGroup.RawValueLength,
                    EncodeAttribute(clonedGroup, radioGroup.QuoteCharacter)));
            }
            if (element.Attributes.TryGetValue("viewport", out var viewport) &&
                idMap.TryGetValue(viewport.Value, out string? clonedViewport))
                edits.Add((viewport.RawValueOffset - root.Offset, viewport.RawValueLength,
                    EncodeAttribute(clonedViewport, viewport.QuoteCharacter)));
        }

        string markup = source.Substring(root.Offset, root.EndOffset - root.Offset);
        foreach ((int offset, int length, string text) in edits.OrderByDescending(edit => edit.Offset))
            markup = Replace(markup, offset, length, text);
        return markup;
    }

    private static bool IsDescendantOf(CompiledUiDescription model, int ancestor, int node)
    {
        for (int parent = FindParent(model, node); parent >= 0; parent = FindParent(model, parent))
            if (parent == ancestor) return true;
        return false;
    }

    private static string EncodeAttribute(string value, char quoteCharacter)
    {
        string encoded = EncodeText(value);
        return quoteCharacter switch
        {
            '\'' => encoded.Replace("'", "&#39;", StringComparison.Ordinal),
            '"' => encoded.Replace("\"", "&quot;", StringComparison.Ordinal),
            _ => throw Unsupported("The copied source attribute has no supported quote character.")
        };
    }

    internal static string SwapAdjacentSiblings(string source, CompiledUiDescription model,
        int firstIndex, int secondIndex)
    {
        ArgumentNullException.ThrowIfNull(model);
        RejectAuthoredMenuEdit(model, firstIndex);
        RejectAuthoredMenuEdit(model, secondIndex);
        var document = Parse(source);
        int parentIndex = FindParent(model, firstIndex);
        if (parentIndex < 0 || FindParent(model, secondIndex) != parentIndex)
            throw Unsupported("Both nodes must be children of the same compiled parent.");
        var (_, parent) = GetNode(document, model, DesignerFormCompiler.PlacementIndex(model, parentIndex));
        var (_, first) = GetNode(document, model, firstIndex);
        var (_, second) = GetNode(document, model, secondIndex);
        CompiledContent.Node[] compiledChildren = model.Nodes[parentIndex].Content
            .OfType<CompiledContent.Node>().ToArray();
        int firstCompiledPosition = Array.FindIndex(compiledChildren, child => child.Index == firstIndex);
        int secondCompiledPosition = Array.FindIndex(compiledChildren, child => child.Index == secondIndex);
        HtmlUiCompiler.Element[] sourceChildren = parent.Content.OfType<HtmlUiCompiler.Element>()
            .OrderBy(child => child.Offset).ToArray();
        int firstPosition = Array.FindIndex(sourceChildren, child => ReferenceEquals(child, first));
        int secondPosition = Array.FindIndex(sourceChildren, child => ReferenceEquals(child, second));
        if (!ContainsDirectChild(parent, first) || !ContainsDirectChild(parent, second) ||
            firstCompiledPosition < 0 || secondCompiledPosition != firstCompiledPosition + 1 ||
            firstPosition < 0 || secondPosition != firstPosition + 1)
            throw Unsupported("The requested pair must be adjacent authored siblings in compiled and source order.");

        HtmlUiCompiler.Element earlier = first.Offset < second.Offset ? first : second;
        HtmlUiCompiler.Element later = ReferenceEquals(earlier, first) ? second : first;
        if (earlier.EndBoundary == HtmlUiCompiler.EndBoundaryKind.OmittedEndTag ||
            later.EndBoundary == HtmlUiCompiler.EndBoundaryKind.OmittedEndTag ||
            earlier.EndOffset <= earlier.Offset || later.EndOffset <= later.Offset ||
            earlier.EndOffset > later.Offset)
            throw Unsupported("The adjacent source sibling ranges are missing, overlapping or stale.");

        string earlierText = source.Substring(earlier.Offset, earlier.EndOffset - earlier.Offset);
        string laterText = source.Substring(later.Offset, later.EndOffset - later.Offset);
        source = Replace(source, later.Offset, later.EndOffset - later.Offset, earlierText);
        return Replace(source, earlier.Offset, earlier.EndOffset - earlier.Offset, laterText);
    }

    internal static string SwapAdjacentNodeAndText(string source, CompiledUiDescription model,
        int nodeIndex, int textContentIndex)
    {
        ArgumentNullException.ThrowIfNull(model);
        RejectAuthoredMenuEdit(model, nodeIndex);
        int parentIndex = FindParent(model, nodeIndex);
        if (parentIndex < 0 || (uint)textContentIndex >= (uint)model.Nodes[parentIndex].Content.Count ||
            model.Nodes[parentIndex].Content[textContentIndex] is not CompiledContent.Text targetText)
            throw Unsupported("Move across text requires one direct compiled Text slot beside the selected node.");
        CompiledContent[] content = model.Nodes[parentIndex].Content.ToArray();
        int nodeContentIndex = Array.FindIndex(content, item => item is CompiledContent.Node child && child.Index == nodeIndex);
        if (nodeContentIndex < 0 || Math.Abs(nodeContentIndex - textContentIndex) != 1)
            throw Unsupported("The direct text slot is not adjacent to the selected compiled node.");

        var document = Parse(source);
        var (parentNode, parent) = GetNode(document, model, parentIndex);
        var (_, element) = GetNode(document, model, nodeIndex);
        if (!ContainsDirectChild(parent, element) || element.EndBoundary == HtmlUiCompiler.EndBoundaryKind.OmittedEndTag ||
            parent.EndBoundary != HtmlUiCompiler.EndBoundaryKind.ExplicitEndTag || parent.EndTagOffset is not int parentEnd ||
            !TryFindDirectTextPart(document, model, parentNode, parent, textContentIndex, out HtmlUiCompiler.TextPart? textPart) ||
            textPart is null)
            throw Unsupported("The selected node or text slot has no unambiguous authored sibling span.");
        if (!string.Equals(textPart.Value, targetText.Value, StringComparison.Ordinal) || textPart.Length <= 0 ||
            textPart.Offset < parent.StartTagEndOffset || textPart.Offset > parentEnd - textPart.Length ||
            element.EndOffset <= element.Offset || element.EndOffset > parentEnd ||
            !IsOnlyComments(source, Math.Min(textPart.Offset + textPart.Length, element.EndOffset),
                Math.Max(textPart.Offset, element.Offset)))
            throw Unsupported("The direct text does not match one exact source span beside the selected node.");

        string rawText = source.Substring(textPart.Offset, textPart.Length);
        string rawElement = source.Substring(element.Offset, element.EndOffset - element.Offset);
        if (textPart.Offset < element.Offset)
        {
            source = Replace(source, element.Offset, element.EndOffset - element.Offset, rawText);
            source = Replace(source, textPart.Offset, textPart.Length, rawElement);
        }
        else
        {
            source = Replace(source, textPart.Offset, textPart.Length, rawElement);
            source = Replace(source, element.Offset, element.EndOffset - element.Offset, rawText);
        }
        return source;
    }

    private static bool TryFindDirectTextPart(ParsedDocument document, CompiledUiDescription model,
        CompiledNodeDefinition parentNode, HtmlUiCompiler.Element parent, int compiledContentIndex,
        out HtmlUiCompiler.TextPart? selected)
    {
        selected = null;
        int compiledIndex = 0;
        int lastSourceEnd = parent.StartTagEndOffset;
        foreach (object part in parent.Content)
        {
            if (part is HtmlUiCompiler.TextPart text)
            {
                if (compiledIndex >= parentNode.Content.Count || parentNode.Content[compiledIndex] is not CompiledContent.Text compiledText ||
                    !string.Equals(text.Value, compiledText.Value, StringComparison.Ordinal) ||
                    !IsOnlyComments(document.Source, lastSourceEnd, text.Offset))
                    return false;
                if (compiledIndex == compiledContentIndex) selected = text;
                compiledIndex++;
                lastSourceEnd = checked(text.Offset + text.Length);
            }
            else if (part is HtmlUiCompiler.Element child)
            {
                if (compiledIndex >= parentNode.Content.Count || parentNode.Content[compiledIndex] is not CompiledContent.Node compiledChild ||
                    child.EndOffset <= child.Offset || !IsOnlyComments(document.Source, lastSourceEnd, child.Offset))
                    return false;
                var (_, mappedChild) = GetNode(document, model, compiledChild.Index);
                if (mappedChild.Offset != child.Offset) return false;
                compiledIndex++;
                lastSourceEnd = child.EndOffset;
            }
        }
        return selected is not null && compiledIndex == parentNode.Content.Count &&
            IsOnlyComments(document.Source, lastSourceEnd, parent.EndTagOffset!.Value);
    }

    private static bool IsOnlyComments(string source, int start, int end)
    {
        if (start < 0 || end < start || end > source.Length) return false;
        int position = start;
        while (position < end)
        {
            if (!source.AsSpan(position, end - position).StartsWith("<!--", StringComparison.Ordinal)) return false;
            int close = source.IndexOf("-->", position + 4, StringComparison.Ordinal);
            if (close < 0 || close + 3 > end) return false;
            position = close + 3;
        }
        return true;
    }

    private static void ValidateSubtreeParent(CompiledUiDescription model, int parentIndex, int subtreeRootIndex)
    {
        if ((uint)subtreeRootIndex >= (uint)model.Nodes.Count || (uint)parentIndex >= (uint)model.Nodes.Count ||
            FindParent(model, subtreeRootIndex) != parentIndex ||
            model.Nodes[parentIndex].Content.OfType<CompiledContent.Node>().Count(child => child.Index == subtreeRootIndex) != 1)
            throw Unsupported("The generated subtree must be one child of the requested compiled parent.");
    }

    private static int FindEquivalentNode(CompiledUiDescription original, int originalIndex,
        CompiledUiDescription edited)
    {
        if ((uint)originalIndex >= (uint)original.Nodes.Count) throw Unsupported("The authored parent index is outside the original model.");
        var reversedPath = new List<int>();
        int cursor = originalIndex;
        while (cursor != original.RootNodeIndex)
        {
            int parent = FindParent(original, cursor);
            if (parent < 0) throw Unsupported("The authored parent has no path to the original root.");
            CompiledContent.Node[] children = original.Nodes[parent].Content.OfType<CompiledContent.Node>().ToArray();
            int childPosition = Array.FindIndex(children, child => child.Index == cursor);
            if (childPosition < 0) throw Unsupported("The authored parent path is ambiguous.");
            reversedPath.Add(childPosition);
            cursor = parent;
        }

        cursor = edited.RootNodeIndex;
        for (int pathIndex = reversedPath.Count - 1; pathIndex >= 0; pathIndex--)
        {
            CompiledContent.Node[] children = edited.Nodes[cursor].Content.OfType<CompiledContent.Node>().ToArray();
            int childPosition = reversedPath[pathIndex];
            if ((uint)childPosition >= (uint)children.Length) throw Unsupported("The edited model changed the authored parent path.");
            cursor = children[childPosition].Index;
        }
        return cursor;
    }

}
