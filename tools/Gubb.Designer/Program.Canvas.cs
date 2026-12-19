using Gubb.Controls;
using Gubb.Compilation;
using Gubb.Designer.CanvasProtocol;
using Gubb.Hosting;
using Gubb.Hosting.Win32;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Designer;

internal static partial class Program
{
    private static int RunVisualStudioCanvas()
    {
        using var worker = new VisualStudioCanvasWorker();
        Stream input = Console.OpenStandardInput();
        Stream output = Console.OpenStandardOutput();
        while (true)
        {
            CanvasRequest? request;
            try { request = CanvasWire.Read<CanvasRequest>(input); }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Canvas protocol failed: {error.Message}");
                return 2;
            }
            if (request is null) return 0;

            CanvasResponse response;
            try { response = worker.Handle(request); }
            catch (Exception error)
            {
                response = new CanvasResponse { RequestId = request.RequestId, Error = error.Message };
                Console.Error.WriteLine($"Canvas request {request.RequestId} failed: {error}");
            }
            try { CanvasWire.Write(output, response); }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Canvas response failed: {error}");
                return 3;
            }
        }
    }

    private static bool TryGetCanvasInsertionLayout(ApplicationDocument document,
        CompiledUiDescription model, int parentIndex, UiElement actualParent, int? referenceNodeIndex,
        out int rawContentIndex, out bool horizontal, out bool reverse)
    {
        rawContentIndex = -1;
        horizontal = false;
        reverse = false;
        if ((uint)parentIndex >= (uint)model.Nodes.Count) return false;
        IReadOnlyList<CompiledContent> content = model.Nodes[parentIndex].Content;
        IReadOnlyList<UiNode> actualChildren = actualParent.Children;
        if (actualChildren.Count != content.Count) return false;
        if (content.Any(item => item is CompiledContent.Text) &&
            (!actualParent.TryGetEffectiveStyle(StyleProperties.WhiteSpace, out EffectiveStyle<WhiteSpaceMode> whiteSpace) ||
             whiteSpace.Value is not (WhiteSpaceMode.Normal or WhiteSpaceMode.NoWrap))) return false;

        for (int index = 0; index < content.Count; index++)
        {
            switch (content[index])
            {
                case CompiledContent.Text text:
                    if (!IsCanvasWhitespace(text.Value) || actualChildren[index] is not UiText actualText ||
                        !string.Equals(actualText.Text, text.Value, StringComparison.Ordinal)) return false;
                    break;
                case CompiledContent.Node node:
                    if (actualChildren[index] is not UiElement child ||
                        !ReferenceEquals(child, document.ElementAt(node.Index)) ||
                        !child.TryGetEffectiveStyle(LayoutProperties.Position, out var position) || position.Value != PositionMode.Static ||
                        !child.TryGetEffectiveStyle(LayoutProperties.Order, out var order) || order.Value != 0) return false;
                    if (node.Index == referenceNodeIndex) rawContentIndex = index;
                    break;
                default:
                    return false;
            }
        }

        if (referenceNodeIndex is null) rawContentIndex = content.Count;
        else if (rawContentIndex < 0) return false;
        if (!actualParent.TryGetEffectiveStyle(LayoutProperties.Display, out var display)) return false;
        if (display.Value == LayoutDisplay.Block) return !horizontal;
        if (display.Value != LayoutDisplay.Flex ||
            !actualParent.TryGetEffectiveStyle(LayoutProperties.Direction, out var direction) ||
            !actualParent.TryGetEffectiveStyle(LayoutProperties.Wrap, out var wrap) || wrap.Value != FlexWrap.NoWrap)
            return false;
        switch (direction.Value)
        {
            case FlexDirection.Row: horizontal = true; break;
            case FlexDirection.RowReverse: horizontal = true; reverse = true; break;
            case FlexDirection.Column: break;
            case FlexDirection.ColumnReverse: reverse = true; break;
            default: return false;
        }
        return true;
    }

    private static bool IsCanvasWhitespace(string value)
    {
        foreach (char character in value)
            if (character is not (' ' or '\t' or '\r' or '\n' or '\f')) return false;
        return true;
    }

    private sealed class VisualStudioCanvasWorker : IDisposable
    {
        private CanvasRenderState? _current;
        private bool _dropAllowed;

        internal CanvasResponse Handle(CanvasRequest request)
        {
            if (request.RequestId <= 0) return Failure(request, "RequestId must be positive.");
            if (string.Equals(request.Operation, "render", StringComparison.Ordinal)) return Render(request);
            if (string.Equals(request.Operation, "probe", StringComparison.Ordinal)) return Probe(request);
            if (string.Equals(request.Operation, "drop", StringComparison.Ordinal)) return Drop(request);
            if (string.Equals(request.Operation, "select", StringComparison.Ordinal)) return Select(request);
            if (string.Equals(request.Operation, "properties", StringComparison.Ordinal)) return Properties(request);
            if (string.Equals(request.Operation, "set-property", StringComparison.Ordinal)) return SetProperty(request);
            if (string.Equals(request.Operation, "move-probe", StringComparison.Ordinal)) return MoveProbe(request);
            if (string.Equals(request.Operation, "structure", StringComparison.Ordinal)) return Structure(request);
            if (string.Equals(request.Operation, "snippet", StringComparison.Ordinal)) return GetSnippet(request);
            return Failure(request, "Operation must be 'render', 'snippet', 'probe', 'drop', 'select', 'properties' or 'set-property'.");
        }

        private CanvasResponse MoveProbe(CanvasRequest request)
        {
            CanvasRenderState? current = _current;
            if (!_dropAllowed || current is null || request.FrameId <= 0 || current.FrameId != request.FrameId)
                return Failure(request, "The canvas frame is stale. Render the current source before moving a control.");
            try
            {
                if (request.NodeIndex is not int index || !current.TryGetControlProperties(index, out _))
                    throw new InvalidOperationException("The selected source node is unavailable in this canvas frame.");
                if (!double.IsFinite(request.DropX) || !double.IsFinite(request.DropY))
                    throw new InvalidOperationException("Move coordinates must be finite.");
                if (current.HasPartials)
                    throw new InvalidOperationException("Moves in forms that use HTML partials are not supported.");
                if (!CanvasDropResolver.TryResolve(current, request.DropX, request.DropY, out int parentIndex,
                        out int? afterIndex, out int? beforeIndex, out CanvasDropHint? hint))
                    throw new InvalidOperationException("Move to an unambiguous ordinary div using block or non-wrapping flex layout.");
                if (index == parentIndex || IsDescendant(current.Description, index, parentIndex))
                    throw new InvalidOperationException("A control cannot be moved into itself or one of its descendants.");
                if (DesignerSourceEdits.IsAuthoredMenuNode(current.Description, index))
                    throw new InvalidOperationException("Authored menu controls cannot be moved in the canvas.");
                int offset = DesignerSourceEdits.ResolveInsertionOffset(current.SourceHtml, current.Description,
                    parentIndex, afterIndex, beforeIndex);
                return new CanvasResponse { RequestId = request.RequestId, Success = true, FrameId = current.FrameId,
                    DropHint = hint, InsertionOffset = offset };
            }
            catch (Exception error) { return Failure(request, error.Message); }
        }

        private CanvasResponse Structure(CanvasRequest request)
        {
            CanvasRenderState? current = _current;
            if (!_dropAllowed || current is null || request.FrameId <= 0 || current.FrameId != request.FrameId)
                return Failure(request, "The canvas frame is stale. Render the current source before editing its structure.");
            try
            {
                ValidateRequest(request);
                if (request.NodeIndex is not int index || request.StructureEdit is not { } edit)
                    throw new InvalidOperationException("A source node and structure edit are required.");
                if (!current.Matches(request))
                    throw new InvalidOperationException("The form source or canvas geometry changed. Render it again before editing structure.");
                if (!current.TryGetControlProperties(index, out _))
                    throw new InvalidOperationException("The selected source node is unavailable in this canvas frame.");
                if (current.HasPartials || current.PartialNodes.Contains(index))
                    throw new InvalidOperationException("Structure edits on HTML partials are not supported.");
                if (DesignerSourceEdits.IsAuthoredMenuNode(current.Description, index))
                    throw new InvalidOperationException("Authored menu controls cannot be edited in the canvas.");

                var discovered = new List<RelativeCssInput>();
                CompileResult fresh = Compile(request, discovered);
                if (!SameCss(current.Inputs, fresh.Inputs) || !SameDescription(current.Description, fresh.Description))
                    throw new InvalidOperationException("The HTML or resolved CSS changed after this canvas frame. Render it again before editing structure.");

                string updated;
                int? selectionIndex = index;
                switch (edit.Kind)
                {
                    case "delete":
                        if (index == current.Description.RootNodeIndex)
                            throw new InvalidOperationException("The authored root cannot be deleted.");
                        selectionIndex = FindParent(current.Description, index);
                        updated = DesignerSourceEdits.RemoveSubtree(request.Html, current.Description, index);
                        break;
                    case "move":
                        if (!double.IsFinite(request.DropX) || !double.IsFinite(request.DropY))
                            throw new InvalidOperationException("Move coordinates must be finite.");
                        if (!CanvasDropResolver.TryResolve(current, request.DropX, request.DropY, out int parent,
                                out int? after, out int? before, out _))
                            throw new InvalidOperationException("Move to an unambiguous ordinary div using block or non-wrapping flex layout.");
                        if (index == parent || IsDescendant(current.Description, index, parent))
                            throw new InvalidOperationException("A control cannot be moved into itself or one of its descendants.");
                        int insertion = DesignerSourceEdits.ResolveInsertionOffset(request.Html, current.Description, parent, after, before);
                        IReadOnlyDictionary<int, (int StartOffset, int EndOffset)> spans =
                            DesignerSourceEdits.ReadSourceSpans(request.Html, current.Description, request.FormPath);
                        if (!spans.TryGetValue(index, out var span) || span.EndOffset <= span.StartOffset)
                            throw new InvalidOperationException("The selected subtree has no unambiguous source range.");
                        string markup = request.Html.Substring(span.StartOffset, span.EndOffset - span.StartOffset);
                        string without = DesignerSourceEdits.RemoveSubtree(request.Html, current.Description, index);
                        int adjustedOffset = insertion > span.StartOffset ? insertion - markup.Length : insertion;
                        updated = InsertAtSourceOffset(without, adjustedOffset, markup);
                        break;
                    case "resize":
                        updated = ApplyResize(request, current, index, edit);
                        break;
                    case "duplicate":
                        throw new InvalidOperationException("Duplicating controls with authored IDs or references is not yet supported by this worker.");
                    default:
                        throw new InvalidOperationException("Structure edit kind must be delete, duplicate, move or resize.");
                }

                Dictionary<string, RelativeCssDraft> cssDrafts = FreshDrafts(fresh.Inputs);
                CompileResult candidate = CompileCandidate(request, updated, cssDrafts);
                if (!SameCss(fresh.Inputs, candidate.Inputs) || candidate.Partials.Count != 0 || candidate.PartialNodes.Count != 0)
                    throw new InvalidOperationException("The edited form changed resolved CSS or introduced unsupported HTML partials.");
                if (edit.Kind == "resize")
                {
                    if (!DesignerSourceEdits.InspectorCandidateMatches(current.Description, candidate.Description, index,
                            updated, current.Description.Nodes[index].Id ?? string.Empty,
                            DesignerSourceEdits.ReadAuthoredClassText(request.Html, current.Description, index),
                            DesignerSourceEdits.InlineDimensionText(candidate.Description.Nodes[index], "width"),
                            DesignerSourceEdits.InlineDimensionText(candidate.Description.Nodes[index], "height")))
                        throw new InvalidOperationException("The compiler produced an unexpected resized control.");
                }
                else if (edit.Kind == "delete")
                {
                    if (candidate.Description.Nodes.Count >= current.Description.Nodes.Count ||
                        current.Description.Nodes[index].Id is string deletedId && deletedId.Length != 0 &&
                        candidate.Description.Nodes.Any(node => node.Id == deletedId))
                        throw new InvalidOperationException("The compiler did not remove the selected subtree.");
                }
                int selectionOffset = selectionIndex is int selected
                    ? SourceOffsetForNode(candidate.Description, selected, updated, request.FormPath)
                    : 0;
                return new CanvasResponse
                {
                    RequestId = request.RequestId,
                    Success = true,
                    FrameId = current.FrameId,
                    CssPaths = fresh.Inputs.Select(input => input.Path).ToList(),
                    Replacement = CreateReplacement(request.Html, updated),
                    SelectionOffset = selectionOffset
                };
            }
            catch (Exception error)
            {
                return Failure(request, error.Message, current.Inputs.Select(input => input.Path));
            }
        }

        private static string ApplyResize(CanvasRequest request, CanvasRenderState current, int index, CanvasStructureEdit edit)
        {
            if (!double.IsFinite(edit.ChangeWidth) || !double.IsFinite(edit.ChangeHeight))
                throw new InvalidOperationException("Resize changes must be finite.");
            if (edit.ChangeWidth == 0 && edit.ChangeHeight == 0) return request.Html;
            if (!current.TryGetControlProperties(index, out _))
                throw new InvalidOperationException("The selected control has no measured canvas bounds.");
            if (!current.TryGetLayoutBox(index, out LayoutBox box))
                throw new InvalidOperationException("The selected control has no current layout box.");
            bool borderBox = current.ElementAt(index).TryGetEffectiveStyle(LayoutProperties.BoxSizing,
                out EffectiveStyle<LayoutBoxSizing> boxSizing) && boxSizing.Value == LayoutBoxSizing.BorderBox;
            string updated = request.Html;
            if (edit.ChangeWidth != 0)
            {
                double currentWidth = borderBox ? box.BorderBox.Width : box.ContentBox.Width;
                double width = Math.Max(1, currentWidth + edit.ChangeWidth);
                updated = DesignerSourceEdits.SetInlineStyleProperty(updated, current.Description, index, "width", $"{width:0.###}px");
            }
            if (edit.ChangeHeight != 0)
            {
                double currentHeight = borderBox ? box.BorderBox.Height : box.ContentBox.Height;
                double height = Math.Max(1, currentHeight + edit.ChangeHeight);
                updated = DesignerSourceEdits.SetInlineStyleProperty(updated, current.Description, index, "height", $"{height:0.###}px");
            }
            return updated;
        }

        private static bool IsDescendant(CompiledUiDescription model, int ancestor, int node)
        {
            for (int parent = FindParent(model, node); parent >= 0; parent = FindParent(model, parent))
                if (parent == ancestor) return true;
            return false;
        }

        private static int FindParent(CompiledUiDescription model, int node)
        {
            for (int parent = 0; parent < model.Nodes.Count; parent++)
                if (model.Nodes[parent].Content.OfType<CompiledContent.Node>().Any(child => child.Index == node)) return parent;
            return -1;
        }

        private static int SourceOffsetForNode(CompiledUiDescription model, int index, string source, string path)
        {
            if (model.SourceMap is null) return 0;
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            CompiledSourceLocation[] locations = model.SourceMap.Locations.Where(location =>
                location.Kind == CompiledSourceRecordKind.Node && location.OwnerIndex == index &&
                comparer.Equals(Path.GetFullPath(location.File), Path.GetFullPath(path))).ToArray();
            if (locations.Length != 1) return 0;
            int line = 1, column = 1;
            for (int offset = 0; offset < source.Length; offset++)
            {
                if (line == locations[0].Line && column == locations[0].Column) return offset;
                if (source[offset] == '\n') { line++; column = 1; }
                else column++;
            }
            return source.Length;
        }

        private CanvasResponse Select(CanvasRequest request)
        {
            CanvasRenderState? current = _current;
            if (!_dropAllowed || current is null || request.FrameId <= 0 || current.FrameId != request.FrameId)
                return Failure(request, "The canvas frame is stale. Render the current source before selecting a control.");
            if (!double.IsFinite(request.DropX) || !double.IsFinite(request.DropY))
                return Failure(request, "Selection coordinates must be finite.");

            int? selectedIndex = current.TrySelect(request.DropX, request.DropY);
            return new CanvasResponse
            {
                RequestId = request.RequestId,
                Success = true,
                FrameId = current.FrameId,
                SelectedNodeIndex = selectedIndex
            };
        }

        private CanvasResponse Properties(CanvasRequest request)
        {
            CanvasRenderState? current = _current;
            if (!_dropAllowed || current is null || request.FrameId <= 0 || current.FrameId != request.FrameId)
                return Failure(request, "The canvas frame is stale. Render the current source before reading properties.");
            try
            {
                if (request.NodeIndex is not int index || !current.TryGetControlProperties(index, out CanvasControlProperties? properties))
                    return Failure(request, "The selected source node is unavailable in this canvas frame.");
                return new CanvasResponse
                {
                    RequestId = request.RequestId,
                    Success = true,
                    FrameId = current.FrameId,
                    SelectedNodeIndex = index,
                    Properties = properties
                };
            }
            catch (Exception error)
            {
                return Failure(request, error.Message, current.Inputs.Select(input => input.Path));
            }
        }

        private CanvasResponse SetProperty(CanvasRequest request)
        {
            CanvasRenderState? current = _current;
            if (!_dropAllowed || current is null || request.FrameId <= 0 || current.FrameId != request.FrameId)
                return Failure(request, "The canvas frame is stale. Render the current source before editing properties.");
            try
            {
                ValidateRequest(request);
                if (request.NodeIndex is not int index || request.PropertyEdit is not { } edit)
                    throw new InvalidOperationException("A source node and property edit are required.");
                if (!current.Matches(request))
                    throw new InvalidOperationException("The form source or canvas geometry changed. Render it again before editing properties.");
                if (!current.TryGetControlProperties(index, out _))
                    throw new InvalidOperationException("The selected source node is unavailable in this canvas frame.");

                var discovered = new List<RelativeCssInput>();
                CompileResult fresh = Compile(request, discovered);
                if (!SameCss(current.Inputs, fresh.Inputs) || !SameDescription(current.Description, fresh.Description))
                    throw new InvalidOperationException("The HTML or resolved CSS changed after this canvas frame. Render it again before editing properties.");
                if (current.HasPartials || fresh.Partials.Count != 0 || fresh.PartialNodes.Count != 0 || current.PartialNodes.Contains(index))
                    throw new InvalidOperationException("Property edits on HTML partials are not supported.");

                string updated = ApplyPropertyEdit(request, current, index, edit);
                if (string.Equals(updated, request.Html, StringComparison.Ordinal))
                    return new CanvasResponse { RequestId = request.RequestId, Success = true, FrameId = current.FrameId, SelectedNodeIndex = index };
                Dictionary<string, RelativeCssDraft> cssDrafts = FreshDrafts(fresh.Inputs);
                CompileResult candidate = CompileCandidate(request, updated, cssDrafts);
                bool candidateMatches = edit.Group == "identity-size"
                    ? DesignerSourceEdits.InspectorCandidateMatches(current.Description, candidate.Description, index,
                        updated, edit.Id, edit.Classes, edit.Width, edit.Height)
                    : PropertyCandidateMatches(current.Description, candidate.Description, index, edit);
                if (!SameCss(fresh.Inputs, candidate.Inputs) || candidate.Partials.Count != 0 ||
                    candidate.PartialNodes.Count != 0 || !candidateMatches)
                    throw new InvalidOperationException("The source edit changed another authored control or did not produce the requested properties.");

                CanvasSourceReplacement replacement = CreateReplacement(request.Html, updated);
                return new CanvasResponse
                {
                    RequestId = request.RequestId,
                    Success = true,
                    FrameId = current.FrameId,
                    SelectedNodeIndex = index,
                    Replacement = replacement
                };
            }
            catch (Exception error)
            {
                return Failure(request, error.Message, current.Inputs.Select(input => input.Path));
            }
        }

        private static string ApplyPropertyEdit(CanvasRequest request, CanvasRenderState current, int index, CanvasPropertyEdit edit)
        {
            string source = request.Html;
            CompiledUiDescription model = current.Description;
            if (DesignerSourceEdits.IsAuthoredMenuNode(model, index))
                throw new InvalidOperationException("Menu property edits are not supported.");
            CompiledNodeDefinition node = model.Nodes[index];
            string existingId = node.Id ?? string.Empty;
            string next = source;
            switch (edit.Group)
            {
                case "identity-size":
                    if (existingId.Length > 0 && !string.Equals(existingId, edit.Id, StringComparison.Ordinal) && !edit.ConfirmIdChange)
                        throw new InvalidOperationException("Changing an existing ID affects only this element; confirm the ID change before applying it.");
                    next = DesignerSourceEdits.ApplyIdentitySizeFields(next, model, index, edit.Id, edit.Classes,
                        edit.Width, edit.Height, identitySource =>
                        {
                            CompileResult identityCandidate = CompileCandidate(request, identitySource, FreshDrafts(current.Inputs));
                            if (!SameCss(current.Inputs, identityCandidate.Inputs) || identityCandidate.Partials.Count != 0 || identityCandidate.PartialNodes.Count != 0)
                                throw new InvalidOperationException("The ID edit changed resolved CSS or introduced unsupported HTML partials.");
                            return identityCandidate.Description;
                        });
                    return next;
                case "text":
                    if (!IsTextBoxSingleLine(edit.Text))
                        throw new InvalidOperationException("Text must be well-formed single-line text without control characters, U+2028 or U+2029.");
                    if (node.Kind is "label" or "button" or "splitbutton")
                    {
                        string currentText = string.Concat(node.Content.OfType<CompiledContent.Text>().Select(part => part.Value));
                        if (currentText == edit.Text) return next;
                        return node.Tag == "input"
                            ? DesignerSourceEdits.SetInputValue(next, model, index, edit.Text)
                            : DesignerSourceEdits.ReplaceCaption(next, model, index, edit.Text);
                    }
                    if (node.Kind == "textbox")
                    {
                        string currentText = node.Properties.FirstOrDefault(property => property.Key == "text")?.Value.Value as string ?? string.Empty;
                        if (currentText == edit.Text) return next;
                        return DesignerSourceEdits.SetInputValue(next, model, index, edit.Text);
                    }
                    throw new InvalidOperationException("Text edits are available for simple Label, Button, SplitButton and TextBox controls.");
                case "colour":
                    string colour = edit.Colour.Length == 0 ? string.Empty : FormatColour(ParseColour(edit.Colour));
                    return DesignerSourceEdits.SetInlineStyleProperty(next, model, index, "color", colour);
                default:
                    throw new InvalidOperationException("Property group must be identity-size, text or colour.");
            }
        }

        private static bool PropertyCandidateMatches(CompiledUiDescription original, CompiledUiDescription candidate,
            int index, CanvasPropertyEdit edit)
        {
            if (original.RootNodeIndex != candidate.RootNodeIndex || original.Nodes.Count != candidate.Nodes.Count ||
                (uint)index >= (uint)candidate.Nodes.Count) return false;
            CompiledNodeDefinition before = original.Nodes[index];
            CompiledNodeDefinition after = candidate.Nodes[index];
            CompiledNodeDefinition expected;
            if (before.Kind != after.Kind || before.Tag != after.Tag || before.IsInstanceBoundary != after.IsInstanceBoundary ||
                !before.Events.SequenceEqual(after.Events)) return false;
            switch (edit.Group)
            {
                case "text":
                    if (before.Kind == "textbox")
                    {
                        CompiledPropertyValue[] textProperties = before.Properties.Select(property => property.Key == "text"
                            ? new CompiledPropertyValue("text", new CompiledValue(CompiledValueKind.String, edit.Text))
                            : property).ToArray();
                        if (!textProperties.Any(property => property.Key == "text"))
                            textProperties = textProperties.Append(new CompiledPropertyValue("text",
                                new CompiledValue(CompiledValueKind.String, edit.Text))).ToArray();
                        expected = new CompiledNodeDefinition(before.Kind, before.Id, before.Tag, before.Classes,
                            textProperties,
                            before.InlineStyle, before.Content, before.Events, before.IsInstanceBoundary);
                    }
                    else
                    {
                        expected = new CompiledNodeDefinition(before.Kind, before.Id, before.Tag, before.Classes,
                            before.Properties, before.InlineStyle, [CompiledContent.TextRun(edit.Text)], before.Events, before.IsInstanceBoundary);
                    }
                    break;
                case "colour":
                    CompiledStyleValue[] colours = after.InlineStyle.Where(item => item.Key == "color").ToArray();
                    if (colours.Length > 1 || (edit.Colour.Length == 0) != (colours.Length == 0) ||
                        edit.Colour.Length != 0 && (colours[0].Value.Value is not RgbColor actual || actual != ParseColour(edit.Colour)) ||
                        !before.InlineStyle.Where(item => item.Key != "color")
                            .SequenceEqual(after.InlineStyle.Where(item => item.Key != "color"))) return false;
                    expected = new CompiledNodeDefinition(before.Kind, before.Id, before.Tag, before.Classes,
                        before.Properties, after.InlineStyle, before.Content, before.Events, before.IsInstanceBoundary);
                    break;
                default:
                    return false;
            }
            var expectedNodes = original.Nodes.ToArray();
            expectedNodes[index] = expected;
            var expectedDescription = new CompiledUiDescription(expectedNodes, original.Rules, original.RootNodeIndex, original.SourceMap);
            return DesignerSourceEdits.SameCompiledNodes(expectedDescription, candidate);
        }

        private static CanvasSourceReplacement CreateReplacement(string original, string updated)
        {
            int prefix = 0;
            while (prefix < original.Length && prefix < updated.Length && original[prefix] == updated[prefix]) prefix++;
            if (prefix > 0 && prefix < original.Length && char.IsLowSurrogate(original[prefix]) && char.IsHighSurrogate(original[prefix - 1])) prefix--;
            int suffix = 0;
            while (suffix < original.Length - prefix && suffix < updated.Length - prefix &&
                original[original.Length - suffix - 1] == updated[updated.Length - suffix - 1]) suffix++;
            if (suffix > 0 && suffix < original.Length - prefix && char.IsLowSurrogate(original[original.Length - suffix]) &&
                char.IsHighSurrogate(original[original.Length - suffix - 1])) suffix--;
            return new CanvasSourceReplacement
            {
                Offset = prefix,
                Length = original.Length - prefix - suffix,
                Text = updated.Substring(prefix, updated.Length - prefix - suffix)
            };
        }

        private CanvasResponse Probe(CanvasRequest request)
        {
            CanvasRenderState? current = _current;
            if (!_dropAllowed || current is null || request.FrameId <= 0 || current.FrameId != request.FrameId)
                return Failure(request, "The canvas frame is stale. Render the current source before probing a drop.");
            try
            {
                if (!DesignerToolboxCatalogue.CanInsertInVisualStudio(request.ControlKind))
                    throw new InvalidOperationException(ToolboxInsertionError(request.ControlKind));
                if (!double.IsFinite(request.DropX) || !double.IsFinite(request.DropY))
                    throw new InvalidOperationException("Drop coordinates must be finite.");
                if (current.HasPartials)
                    throw new InvalidOperationException("Drops into forms that use HTML partials are not supported.");
                if (!CanvasDropResolver.TryResolve(current, request.DropX, request.DropY,
                        out int parentIndex, out int? afterIndex, out int? beforeIndex, out CanvasDropHint? hint))
                    throw new InvalidOperationException("Drop on an unambiguous ordinary div using block or non-wrapping flex layout.");
                int offset = DesignerSourceEdits.ResolveInsertionOffset(current.SourceHtml, current.Description,
                    parentIndex, afterIndex, beforeIndex);
                return new CanvasResponse { RequestId = request.RequestId, Success = true, FrameId = current.FrameId,
                    DropHint = hint, InsertionOffset = offset };
            }
            catch (Exception error) { return Failure(request, error.Message); }
        }

        private CanvasResponse GetSnippet(CanvasRequest request)
        {
            var discovered = new List<RelativeCssInput>();
            try
            {
                ValidateSourceRequest(request);
                if (!DesignerToolboxCatalogue.CanInsertInVisualStudio(request.ControlKind))
                    throw new InvalidOperationException(ToolboxInsertionError(request.ControlKind));
                CompileResult compiled = Compile(request, discovered);
                if (request.InsertionOffset is not int offset)
                    throw new InvalidOperationException("A source insertion offset is required to generate a control snippet.");
                if (compiled.Partials.Count != 0 || compiled.PartialNodes.Count != 0)
                    throw new InvalidOperationException("Control insertion into forms that use HTML partials is not supported.");
                string markup = CreateVisualStudioStarterMarkup(compiled.Description, request.ControlKind,
                    request.ControlKind == "container"
                        ? compiled.Description.RootNodeIndex
                        : FindStarterParent(compiled.Description, request.ControlKind),
                    out string expectedKind, out string expectedTag, out string? expectedId);
                string updated = InsertAtSourceOffset(request.Html, offset, markup);
                Dictionary<string, RelativeCssDraft> cssDrafts = FreshDrafts(compiled.Inputs);
                CompileResult candidate = CompileCandidate(request, updated, cssDrafts);
                if (!SameCss(compiled.Inputs, candidate.Inputs) || candidate.Partials.Count != 0 ||
                    candidate.PartialNodes.Count != 0 ||
                    !TryFindInsertedNode(candidate.Description, request.FormPath, updated, offset,
                        expectedKind, expectedTag, expectedId, out _))
                    throw new InvalidOperationException("The control cannot be inserted at this source position.");
                return new CanvasResponse
                {
                    RequestId = request.RequestId,
                    Success = true,
                    CssPaths = compiled.Inputs.Select(input => input.Path).ToList(),
                    InsertionOffset = offset,
                    InsertionMarkup = markup
                };
            }
            catch (Exception error)
            {
                return Failure(request, error.Message, discovered.Select(input => input.Path));
            }
        }

        private CanvasResponse Render(CanvasRequest request)
        {
            var discovered = new List<RelativeCssInput>();
            CanvasRenderState? candidate = null;
            try
            {
                ValidateRequest(request);
                CompileResult compiled = Compile(request, discovered);
                discovered = compiled.Inputs.ToList();

                candidate = CreateState(request, compiled);
                byte[] pixels = candidate.Render();
                List<CanvasSourceControl> sourceControls = candidate.BuildSourceControls();
                var response = new CanvasResponse
                {
                    RequestId = request.RequestId,
                    Success = true,
                    FrameId = request.RequestId,
                    PixelWidth = candidate.PixelWidth,
                    PixelHeight = candidate.PixelHeight,
                    PixelsBase64 = Convert.ToBase64String(pixels),
                    CssPaths = compiled.Inputs.Select(input => input.Path).ToList(),
                    SourceControls = sourceControls
                };
                CanvasRenderState? previous = _current;
                candidate.SetSourceControls(sourceControls);
                _current = candidate;
                candidate = null;
                _dropAllowed = true;
                try { previous?.Dispose(); }
                catch (Exception error) { Console.Error.WriteLine($"Retiring the previous canvas state failed: {error}"); }
                return response;
            }
            catch (Exception error)
            {
                _dropAllowed = false;
                try { candidate?.Dispose(); }
                catch (Exception disposeError) { Console.Error.WriteLine($"Discarding a failed canvas state failed: {disposeError}"); }
                return Failure(request, error.Message, discovered.Select(input => input.Path));
            }
        }

        private CanvasResponse Drop(CanvasRequest request)
        {
            CanvasRenderState? current = _current;
            if (!_dropAllowed || current is null || request.FrameId <= 0 || current.FrameId != request.FrameId)
                return Failure(request, "The canvas frame is stale. Render the current source before dropping a control.");
            try
            {
                ValidateRequest(request);
                if (!DesignerToolboxCatalogue.CanInsertInVisualStudio(request.ControlKind))
                    throw new InvalidOperationException(ToolboxInsertionError(request.ControlKind));
                if (!current.Matches(request))
                    throw new InvalidOperationException("The form source or canvas geometry changed. Render it again before dropping a control.");
                var discovered = new List<RelativeCssInput>();
                CompileResult fresh = Compile(request, discovered);
                if (!SameCss(current.Inputs, fresh.Inputs) || !SameDescription(current.Description, fresh.Description))
                    throw new InvalidOperationException("The HTML or resolved CSS changed after this canvas frame. Render it again before dropping a control.");
                if (fresh.Partials.Count != 0 || fresh.PartialNodes.Count != 0)
                    throw new InvalidOperationException("Drops into forms that use HTML partials are not supported.");
                if (!CanvasDropResolver.TryResolve(current, request.DropX, request.DropY, out int parentIndex,
                        out int? afterIndex, out int? beforeIndex, out _))
                    throw new InvalidOperationException("Drop on an unambiguous ordinary div using block or non-wrapping flex layout.");

                string markup = CreateVisualStudioStarterMarkup(current.Description, request.ControlKind, parentIndex,
                    out string expectedKind, out string expectedTag, out string? expectedId);
                int offset = DesignerSourceEdits.ResolveInsertionOffset(request.Html, current.Description,
                    parentIndex, afterIndex, beforeIndex);
                string updated = request.Html.Insert(offset, markup);
                Dictionary<string, RelativeCssDraft> cssDrafts = FreshDrafts(fresh.Inputs);
                var candidate = HtmlUiCompiler.CompileWithRelativeCss(updated, request.FormPath, includeSourceMap: true,
                    resolvedCssDrafts: cssDrafts, requireResolvedCssDrafts: true, projectRoot: request.ProjectRoot);
                if (!SameCss(fresh.Inputs, candidate.Inputs) || candidate.HtmlPartials.Count != 0 ||
                    !TryFindInsertedNode(candidate.Description, request.FormPath, updated, offset,
                        expectedKind, expectedTag, expectedId, out int insertedIndex))
                    throw new InvalidOperationException("The compiler did not produce one intended direct child at the selected source position.");
                int candidateParent = ParentOf(candidate.Description, insertedIndex);
                if (candidateParent < 0 ||
                    !SameSourceNode(current.Description, candidate.Description,
                        parentIndex, candidateParent, request.FormPath))
                    throw new InvalidOperationException("The candidate control is not a direct authored child of the selected div.");
                return new CanvasResponse
                {
                    RequestId = request.RequestId,
                    Success = true,
                    FrameId = current.FrameId,
                    CssPaths = fresh.Inputs.Select(input => input.Path).ToList(),
                    InsertionOffset = offset,
                    InsertionMarkup = markup
                };
            }
            catch (Exception error)
            {
                return Failure(request, error.Message, current.Inputs.Select(input => input.Path));
            }
        }

        private static CanvasRenderState CreateState(CanvasRequest request, CompileResult compiled)
        {
            ApplicationDocument? document = null;
            GdiDesignerCanvas? canvas = null;
            try
            {
                document = ApplicationDocument.Create(compiled.Description, InertHandlers(compiled.Description), CreateFileBrowserPreview);
                document.Root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
                int pixelWidth = checked((int)Math.Ceiling(request.Width * request.Scale));
                int pixelHeight = checked((int)Math.Ceiling(request.Height * request.Scale));
                canvas = new GdiDesignerCanvas(document.Root, pixelWidth, pixelHeight,
                    request.Width, request.Height, request.Scale);
                var state = new CanvasRenderState(request, compiled, document, canvas);
                document = null;
                canvas = null;
                return state;
            }
            catch
            {
                canvas?.Dispose();
                document?.Dispose();
                throw;
            }
        }

        private static CompileResult Compile(CanvasRequest request, List<RelativeCssInput> observedOnFailure)
        {
            Dictionary<string, RelativeCssDraft> drafts = RequestDrafts(request);
            var result = HtmlUiCompiler.CompileWithRelativeCss(request.Html, request.FormPath,
                includeSourceMap: true, resolvedCssDrafts: drafts, projectRoot: request.ProjectRoot,
                relativeCssInputsReadOnFailure: inputs => observedOnFailure.AddRange(inputs));
            return new CompileResult(result.Description, result.Inputs, result.HtmlPartials, result.PartialNodes);
        }

        private static CompileResult CompileCandidate(CanvasRequest request, string html,
            Dictionary<string, RelativeCssDraft> cssDrafts)
        {
            var result = HtmlUiCompiler.CompileWithRelativeCss(html, request.FormPath, includeSourceMap: true,
                resolvedCssDrafts: cssDrafts, requireResolvedCssDrafts: true, projectRoot: request.ProjectRoot);
            return new CompileResult(result.Description, result.Inputs, result.HtmlPartials, result.PartialNodes);
        }

        private static Dictionary<string, RelativeCssDraft> RequestDrafts(CanvasRequest request)
        {
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var drafts = new Dictionary<string, RelativeCssDraft>(comparer);
            foreach (CanvasCssDraft input in request.CssDrafts)
            {
                string path = Path.GetFullPath(input.Path);
                if (!drafts.TryAdd(path, new RelativeCssDraft(input.Text, input.HasUtf8Bom)))
                    throw new InvalidOperationException($"CSS draft paths must be unique: {path}");
            }
            return drafts;
        }

        private static Dictionary<string, RelativeCssDraft> FreshDrafts(IReadOnlyList<RelativeCssInput> inputs)
        {
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            return inputs.ToDictionary(input => Path.GetFullPath(input.Path),
                input => new RelativeCssDraft(input.Text, input.HasUtf8Bom), comparer);
        }

        private static bool SameCss(IReadOnlyList<RelativeCssInput> left, IReadOnlyList<RelativeCssInput> right)
        {
            if (left.Count != right.Count) return false;
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            for (int i = 0; i < left.Count; i++)
            {
                RelativeCssInput a = left[i], b = right[i];
                if (!comparer.Equals(Path.GetFullPath(a.Path), Path.GetFullPath(b.Path)) ||
                    a.Text != b.Text || a.HasUtf8Bom != b.HasUtf8Bom) return false;
            }
            return true;
        }

        private static bool SameDescription(CompiledUiDescription left, CompiledUiDescription right)
        {
            using var leftStream = new MemoryStream();
            using var rightStream = new MemoryStream();
            CompiledUiCodec.Write(leftStream, left);
            CompiledUiCodec.Write(rightStream, right);
            return leftStream.ToArray().AsSpan().SequenceEqual(rightStream.ToArray());
        }

        private static bool SameSourceNode(CompiledUiDescription oldModel, CompiledUiDescription nextModel,
            int oldIndex, int nextIndex, string path)
        {
            if (!TryGetNodeLocation(oldModel, oldIndex, path, out int oldLine, out int oldColumn) ||
                !TryGetNodeLocation(nextModel, nextIndex, path, out int nextLine, out int nextColumn)) return false;
            return oldLine == nextLine && oldColumn == nextColumn &&
                oldModel.Nodes[oldIndex].Kind == nextModel.Nodes[nextIndex].Kind &&
                oldModel.Nodes[oldIndex].Tag == nextModel.Nodes[nextIndex].Tag;
        }

        private static bool TryFindInsertedNode(CompiledUiDescription model, string path, string source,
            int offset, string expectedKind, string expectedTag, string? expectedId, out int index)
        {
            index = -1;
            int line = 1, column = 1;
            for (int i = 0; i < offset; i++)
            {
                if (source[i] == '\n') { line++; column = 1; }
                else column++;
            }
            if (model.SourceMap is null) return false;
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            int matches = 0;
            foreach (CompiledSourceLocation location in model.SourceMap.Locations)
            {
                if (location.Kind != CompiledSourceRecordKind.Node || location.Line != line || location.Column != column ||
                    !comparer.Equals(Path.GetFullPath(location.File), Path.GetFullPath(path)) ||
                    (uint)location.OwnerIndex >= (uint)model.Nodes.Count) continue;
                CompiledNodeDefinition node = model.Nodes[location.OwnerIndex];
                if (node.Kind != expectedKind || node.Tag != expectedTag || node.Id != expectedId) continue;
                index = location.OwnerIndex;
                matches++;
            }
            return matches == 1;
        }

        private static bool TryGetNodeLocation(CompiledUiDescription model, int nodeIndex, string path,
            out int line, out int column)
        {
            line = column = 0;
            if (model.SourceMap is null) return false;
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            CompiledSourceLocation[] matches = model.SourceMap.Locations.Where(location =>
                location.Kind == CompiledSourceRecordKind.Node && location.OwnerIndex == nodeIndex &&
                comparer.Equals(Path.GetFullPath(location.File), Path.GetFullPath(path))).ToArray();
            if (matches.Length != 1) return false;
            line = matches[0].Line;
            column = matches[0].Column;
            return true;
        }

        private static int ParentOf(CompiledUiDescription model, int child)
        {
            int found = -1;
            for (int index = 0; index < model.Nodes.Count; index++)
            foreach (CompiledContent item in model.Nodes[index].Content)
            {
                if (item is not CompiledContent.Node reference || reference.Index != child) continue;
                if (found >= 0) return -1;
                found = index;
            }
            return found;
        }

        private static string CreateVisualStudioStarterMarkup(CompiledUiDescription model, string kind, int parentIndex,
            out string expectedKind, out string expectedTag, out string? expectedId)
        {
            if (!DesignerToolboxCatalogue.CanInsertInVisualStudio(kind))
                throw new InvalidOperationException(ToolboxInsertionError(kind));

            if (kind == "container")
            {
                expectedKind = "element";
                expectedTag = "div";
                expectedId = null;
                return "<div>\n</div>";
            }

            CompiledUiDescription withStarter = DesignerEditor.CreateVisualStudioStarter(model, kind,
                parentIndex, out int addedIndex);
            CompiledNodeDefinition starter = withStarter.Nodes[addedIndex];
            expectedKind = starter.Kind;
            expectedTag = starter.Tag ?? string.Empty;
            expectedId = starter.Id;

            CompiledNodeDefinition[] nodesWithoutDesignerHandlers = withStarter.Nodes.Select(node =>
                new CompiledNodeDefinition(node.Kind, node.Id, node.Tag, node.Classes, node.Properties,
                    node.InlineStyle, node.Content,
                    node.Events.Where(binding => binding.HandlerKey != NoopHandler).ToArray(), node.IsInstanceBoundary))
                .ToArray();
            var serializable = new CompiledUiDescription(nodesWithoutDesignerHandlers, withStarter.Rules,
                withStarter.RootNodeIndex);
            return HtmlSourceWriter.WriteSubtree(serializable, addedIndex);
        }

        private static string ToolboxInsertionError(string? kind)
        {
            foreach (DesignerToolboxEntry entry in DesignerToolboxCatalogue.Entries)
            {
                if (entry.Kind != kind) continue;
                return entry.VisualStudioUnavailableReason ?? "This control cannot be inserted by the Visual Studio Designer.";
            }
            return "The selected control kind is not in the Designer toolbox.";
        }

        private static string InsertAtSourceOffset(string source, int offset, string markup)
        {
            if ((uint)offset > (uint)source.Length)
                throw new InvalidOperationException("The source insertion offset is outside the form.");
            if (offset > 0 && offset < source.Length && char.IsHighSurrogate(source[offset - 1]) &&
                char.IsLowSurrogate(source[offset]))
                throw new InvalidOperationException("The source insertion offset splits a Unicode character.");
            return source.Insert(offset, markup);
        }

        private static int FindStarterParent(CompiledUiDescription model, string kind)
        {
            if (CanGenerateUnder(model.Nodes[model.RootNodeIndex], kind)) return model.RootNodeIndex;

            for (int index = 0; index < model.Nodes.Count; index++)
            {
                CompiledNodeDefinition node = model.Nodes[index];
                if (node.Kind == "element" && node.Tag == "div" && CanGenerateUnder(node, kind)) return index;
            }
            for (int index = 0; index < model.Nodes.Count; index++)
                if (CanGenerateUnder(model.Nodes[index], kind)) return index;
            throw new InvalidOperationException("This form has no parent that accepts toolbox controls.");
        }

        private static bool CanGenerateUnder(CompiledNodeDefinition parent, string kind)
        {
            if (parent.Kind is "tabview" or "splitcontainer") return false;
            if (parent.Kind == "toolbar" && kind != "button") return false;
            return true;
        }

        private static void ValidateRequest(CanvasRequest request)
        {
            ValidateSourceRequest(request);
            if (!double.IsFinite(request.Width) || request.Width <= 0 || !double.IsFinite(request.Height) || request.Height <= 0 ||
                !double.IsFinite(request.Scale) || request.Scale <= 0 || request.Scale > 8)
                throw new InvalidOperationException("Canvas dimensions and scale must be finite and positive.");
            double pixelWidth = Math.Ceiling(request.Width * request.Scale);
            double pixelHeight = Math.Ceiling(request.Height * request.Scale);
            if (pixelWidth > 4096 || pixelHeight > 4096 || pixelWidth * pixelHeight > 8_000_000)
                throw new InvalidOperationException("Canvas pixel dimensions exceed the supported 4096 by 4096 and 8 million pixel bounds.");
        }

        private static void ValidateSourceRequest(CanvasRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.FormPath) || string.IsNullOrWhiteSpace(request.ProjectRoot))
                throw new InvalidOperationException("FormPath and ProjectRoot are required.");
            string formPath = Path.GetFullPath(request.FormPath);
            string projectRoot = Path.GetFullPath(request.ProjectRoot);
            if (!File.Exists(formPath)) throw new FileNotFoundException("The HTML form does not exist.", formPath);
            if (!formPath.StartsWith(projectRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
                !string.Equals(formPath, projectRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new InvalidOperationException("The form path must be inside the project root.");
            if (request.Html is null || request.Html.Length > HtmlUiCompiler.MaximumSourceCharacters)
                throw new InvalidOperationException("HTML source exceeds the compiler limit.");
            if (request.CssDrafts is null || request.CssDrafts.Count > 32)
                throw new InvalidOperationException("At most 32 CSS drafts can be supplied.");
            foreach (CanvasCssDraft draft in request.CssDrafts)
                if (draft is null || string.IsNullOrWhiteSpace(draft.Path) || draft.Text is null)
                    throw new InvalidOperationException("Each CSS draft requires a path and text.");
        }

        private static CanvasResponse Failure(CanvasRequest request, string error, IEnumerable<string>? cssPaths = null) =>
            new() { RequestId = request.RequestId, Success = false, Error = error, CssPaths = cssPaths?.Distinct().ToList() ?? [] };

        public void Dispose()
        {
            CanvasRenderState? current = _current;
            _current = null;
            _dropAllowed = false;
            current?.Dispose();
        }

        internal sealed record CompileResult(CompiledUiDescription Description, IReadOnlyList<RelativeCssInput> Inputs,
            IReadOnlyList<RelativeHtmlPartialInput> Partials, IReadOnlyList<HtmlPartialNodeMetadata> PartialNodes);
    }

    private sealed class CanvasRenderState : IDisposable
    {
        private readonly string _formPath;
        private readonly string _projectRoot;
        private readonly string _html;
        private readonly double _width, _height, _scale;
        private readonly ApplicationDocument _document;
        private readonly GdiDesignerCanvas _canvas;
        private bool _disposed;
        internal long FrameId { get; }
        internal CompiledUiDescription Description { get; }
        internal string SourceHtml => _html;
        internal IReadOnlyList<RelativeCssInput> Inputs { get; }
        internal int PixelWidth { get; }
        internal int PixelHeight { get; }
        internal double Width => _width;
        internal double Height => _height;
        internal IReadOnlySet<int> PartialNodes { get; }
        internal bool HasPartials { get; }
        private HashSet<int> _sourceControlIndices = new();
        private HashSet<int> _placedSourceControlIndices = new();

        internal CanvasRenderState(CanvasRequest request, VisualStudioCanvasWorker.CompileResult compiled,
            ApplicationDocument document, GdiDesignerCanvas canvas)
        {
            _formPath = Path.GetFullPath(request.FormPath);
            _projectRoot = Path.GetFullPath(request.ProjectRoot);
            _html = request.Html;
            _width = request.Width; _height = request.Height; _scale = request.Scale;
            PixelWidth = checked((int)Math.Ceiling(_width * _scale));
            PixelHeight = checked((int)Math.Ceiling(_height * _scale));
            FrameId = request.RequestId;
            Description = compiled.Description;
            Inputs = compiled.Inputs;
            PartialNodes = compiled.PartialNodes.Select(item => item.NodeIndex).ToHashSet();
            HasPartials = compiled.Partials.Count != 0 || compiled.PartialNodes.Count != 0;
            _document = document;
            _canvas = canvas;
        }

        internal bool Matches(CanvasRequest request) =>
            string.Equals(_formPath, Path.GetFullPath(request.FormPath), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
            string.Equals(_projectRoot, Path.GetFullPath(request.ProjectRoot), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
            _html == request.Html && _width == request.Width && _height == request.Height && _scale == request.Scale;

        internal IReadOnlyDictionary<UiElement, (LogicalBounds Bounds, LogicalBounds Clip)> Placements =>
            _canvas.Placements;

        internal UiElement ElementAt(int index) => _document.ElementAt(index);
        internal bool TryGetLayoutBox(int index, out LayoutBox box) =>
            _canvas.TryGetLayoutBox(ElementAt(index), out box);
        internal ApplicationDocument DocumentForDrop => _document;

        internal bool TryGetControlProperties(int index, out CanvasControlProperties properties)
        {
            properties = new CanvasControlProperties { NodeIndex = index };
            if (!_sourceControlIndices.Contains(index) || (uint)index >= (uint)Description.Nodes.Count ||
                PartialNodes.Contains(index)) return false;
            bool hasPlacement = TryGetVisiblePlacement(index, out LogicalBounds visiblePlacement);
            CompiledNodeDefinition node = Description.Nodes[index];
            if (DesignerSourceEdits.IsAuthoredMenuNode(Description, index)) return false;
            bool textSupported = node.Kind is "label" or "button" or "splitbutton" or "textbox";
            string? text = node.Kind == "textbox"
                ? node.Properties.FirstOrDefault(property => property.Key == "text")?.Value.Value as string ?? string.Empty
                : textSupported ? string.Concat(node.Content.OfType<CompiledContent.Text>().Select(part => part.Value)) : null;
            if (HasPartials) text = null;
            if (text is not null)
            {
                if (!IsTextBoxSingleLine(text))
                {
                    text = null;
                }
                else
                {
                    try
                    {
                        if (node.Kind == "textbox" || node.Kind == "button" && node.Tag == "input")
                            _ = DesignerSourceEdits.SetInputValue(_html, Description, index, text);
                        else
                            _ = DesignerSourceEdits.ReplaceCaption(_html, Description, index, text);
                    }
                    catch (Exception)
                    {
                        text = null;
                    }
                }
            }
            CompiledStyleValue? colour = node.InlineStyle.FirstOrDefault(value => value.Key == "color");
            string colourText = colour?.Value.Value is RgbColor rgb ? FormatColour(rgb) : string.Empty;
            properties = new CanvasControlProperties
            {
                NodeIndex = index,
                ControlType = node.Kind,
                Id = node.Id ?? string.Empty,
                Classes = DesignerSourceEdits.ReadAuthoredClassText(_html, Description, index),
                Width = DesignerSourceEdits.InlineDimensionText(node, "width"),
                Height = DesignerSourceEdits.InlineDimensionText(node, "height"),
                Text = text,
                Colour = colourText,
                MeasuredWidth = hasPlacement ? visiblePlacement.Width : 0,
                MeasuredHeight = hasPlacement ? visiblePlacement.Height : 0,
                CanEditIdentitySize = !HasPartials,
                CanEditColour = !HasPartials && (colour?.Value.Value is RgbColor || colour is null),
                HasMeasuredPlacement = hasPlacement,
                EditRestriction = HasPartials
                    ? "Property edits are disabled while the form uses HTML partials."
                    : text is not null || !textSupported ? string.Empty : "Text is not representable by the current source editor."
            };
            return true;
        }

        internal List<CanvasSourceControl> BuildSourceControls()
        {
            IReadOnlyDictionary<int, (int StartOffset, int EndOffset)> spans =
                DesignerSourceEdits.ReadSourceSpans(_html, Description, _formPath);
            var controls = new List<CanvasSourceControl>();
            var parentIndices = new Dictionary<int, int?>();
            foreach (int index in spans.Keys)
            {
                int? parentIndex = null;
                for (UiNode? parent = ElementAt(index).Parent; parent is not null; parent = parent.Parent)
                {
                    if (parent is not UiElement parentElement || !_document.TryGetIndex(parentElement, out int candidate))
                        continue;
                    if (spans.ContainsKey(candidate) && !PartialNodes.Contains(candidate))
                    {
                        parentIndex = candidate;
                        break;
                    }
                }
                parentIndices[index] = parentIndex;
            }

            var orderedIndices = spans.Keys
                .Where(index => !PartialNodes.Contains(index))
                .OrderBy(index => spans[index].StartOffset)
                .ThenBy(index => spans[index].EndOffset)
                .ToArray();
            var siblingOrdinals = new Dictionary<int, int>();
            var siblingIdOccurrences = new Dictionary<(int ParentIndex, string Id), int>();
            var expansionKeys = new Dictionary<int, string>();
            foreach (int index in orderedIndices)
            {
                int? parentIndex = parentIndices[index];
                int ordinal = siblingOrdinals.GetValueOrDefault(parentIndex ?? -1);
                siblingOrdinals[parentIndex ?? -1] = ordinal + 1;
                CompiledNodeDefinition node = Description.Nodes[index];
                string keySegment;
                if (node.Id is { Length: > 0 } id)
                {
                    int parentKey = parentIndex ?? -1;
                    var occurrenceKey = (parentKey, id);
                    int occurrence = siblingIdOccurrences.GetValueOrDefault(occurrenceKey) + 1;
                    siblingIdOccurrences[occurrenceKey] = occurrence;
                    keySegment = "id:" + Uri.EscapeDataString(id);
                    if (occurrence > 1)
                        keySegment += "#" + occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                else
                {
                    keySegment = "index:" + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                string expansionKey = parentIndex is int parent
                    ? expansionKeys[parent] + "/" + keySegment
                    : "root/" + keySegment;
                expansionKeys[index] = expansionKey;
                string caption = $"<{node.Tag ?? node.Kind}>";
                if (node.Id is { Length: > 0 } authoredId)
                    caption += "  #" + authoredId;
                else if (node.Classes.Count > 0)
                    caption += "  ." + string.Join(".", node.Classes);
                var sourceControl = new CanvasSourceControl
                {
                    NodeIndex = index,
                    StartOffset = spans[index].StartOffset,
                    EndOffset = spans[index].EndOffset,
                    ParentNodeIndex = parentIndex,
                    Caption = caption,
                    ExpansionKey = expansionKey
                };
                if (TryGetVisiblePlacement(index, out LogicalBounds visible))
                {
                    sourceControl.X = visible.X;
                    sourceControl.Y = visible.Y;
                    sourceControl.Width = visible.Width;
                    sourceControl.Height = visible.Height;
                    sourceControl.HasPlacement = true;
                }
                controls.Add(sourceControl);
            }
            return controls;

        }

        private bool TryGetVisiblePlacement(int index, out LogicalBounds visible)
        {
            visible = default;
            if (!Placements.TryGetValue(ElementAt(index), out var placement))
                return false;

            visible = Intersect(Intersect(placement.Bounds, placement.Clip), new LogicalBounds(0, 0, _width, _height));
            return visible.Width > 0 && visible.Height > 0 &&
                double.IsFinite(visible.X) && double.IsFinite(visible.Y) &&
                double.IsFinite(visible.Width) && double.IsFinite(visible.Height);
        }

        private static LogicalBounds Intersect(LogicalBounds left, LogicalBounds right)
        {
            double x = Math.Max(left.X, right.X);
            double y = Math.Max(left.Y, right.Y);
            double rightEdge = Math.Max(x, Math.Min(left.Right, right.Right));
            double bottomEdge = Math.Max(y, Math.Min(left.Bottom, right.Bottom));
            return new LogicalBounds(x, y, rightEdge - x, bottomEdge - y);
        }

        internal void SetSourceControls(List<CanvasSourceControl> sourceControls)
        {
            _sourceControlIndices = sourceControls.Select(control => control.NodeIndex).ToHashSet();
            _placedSourceControlIndices = sourceControls
                .Where(control => control.HasPlacement)
                .Select(control => control.NodeIndex)
                .ToHashSet();
        }

        internal int? TrySelect(double x, double y)
        {
            if (!_canvas.TryHitTest(x, y, _width, _height, out UiElement? target) || target is null) return null;
            for (UiNode? current = target; current is not null; current = current.Parent)
            {
                if (current is not UiElement element || !_document.TryGetIndex(element, out int index)) continue;
                if (_placedSourceControlIndices.Contains(index)) return index;
            }
            return null;
        }

        internal byte[] Render()
        {
            return _canvas.Render(_width, _height);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Exception? error = null;
            try { _canvas.Dispose(); } catch (Exception caught) { error = caught; }
            try { _document.Dispose(); } catch (Exception caught) { error = error is null ? caught : new AggregateException(error, caught); }
            if (error is not null) throw error;
        }
    }

    private static class CanvasDropResolver
    {
        internal static bool TryResolve(CanvasRenderState state, double x, double y,
            out int parentIndex, out int? afterIndex, out int? beforeIndex, out CanvasDropHint? hint)
        {
            parentIndex = -1; afterIndex = beforeIndex = null;
            hint = null;
            if (!double.IsFinite(x) || !double.IsFinite(y)) return false;
            CompiledUiDescription model = state.Description;
            var hits = new List<int>();
            for (int i = 0; i < model.Nodes.Count; i++)
            {
                if (!state.Placements.TryGetValue(state.ElementAt(i), out var placement) ||
                    !placement.Bounds.Contains(x, y) || !placement.Clip.Contains(x, y)) continue;
                hits.Add(i);
            }
            for (int i = 0; i < hits.Count; i++)
            for (int j = i + 1; j < hits.Count; j++)
                if (!IsAncestor(model, hits[i], hits[j]) && !IsAncestor(model, hits[j], hits[i])) return false;

            int[] eligibleParents = hits.Where(index => IsOrdinaryDiv(model.Nodes[index]) && !state.PartialNodes.Contains(index))
                .OrderByDescending(index => Depth(model, index)).ToArray();
            foreach (int candidateParent in eligibleParents)
            {
                if (hits.Any(index => state.PartialNodes.Contains(index) &&
                    (index == candidateParent || IsAncestor(model, candidateParent, index)))) return false;
                UiElement actualParent = state.ElementAt(candidateParent);
                if (!TryGetCanvasInsertionLayout(state.DocumentForDrop, model, candidateParent, actualParent, null,
                        out _, out _, out _)) continue;

                int[] directChildren = model.Nodes[candidateParent].Content.OfType<CompiledContent.Node>()
                    .Select(node => node.Index).ToArray();
                int[] childHits = hits.Where(index => directChildren.Contains(index) &&
                    state.Placements.TryGetValue(state.ElementAt(index), out var childPlacement) &&
                    childPlacement.Bounds.Contains(x, y) && childPlacement.Clip.Contains(x, y)).ToArray();
                if (childHits.Length > 1) return false;
                if (childHits.Length == 0)
                {
                    parentIndex = candidateParent;
                    if (!state.Placements.TryGetValue(actualParent, out var parentPlacement)) return false;
                    double left = Math.Max(0, Math.Max(parentPlacement.Bounds.X, parentPlacement.Clip.X));
                    double top = Math.Max(0, Math.Max(parentPlacement.Bounds.Y, parentPlacement.Clip.Y));
                    double right = Math.Min(state.Width, Math.Min(parentPlacement.Bounds.Right, parentPlacement.Clip.Right));
                    double bottom = Math.Min(state.Height, Math.Min(parentPlacement.Bounds.Bottom, parentPlacement.Clip.Bottom));
                    if (right <= left || bottom <= top) return false;
                    hint = new CanvasDropHint { X = left, Y = top, Width = right - left, Height = bottom - top, Kind = "container" };
                    return true;
                }

                int referenceIndex = childHits[0];
                if (state.PartialNodes.Contains(referenceIndex) ||
                    !state.Placements.TryGetValue(state.ElementAt(referenceIndex), out var referencePlacement) ||
                    !TryGetCanvasInsertionLayout(state.DocumentForDrop, model, candidateParent, actualParent,
                        referenceIndex, out _, out bool horizontal, out bool reverse)) return false;
                double visibleLeft = Math.Max(0, Math.Max(referencePlacement.Bounds.X, referencePlacement.Clip.X));
                double visibleTop = Math.Max(0, Math.Max(referencePlacement.Bounds.Y, referencePlacement.Clip.Y));
                double visibleRight = Math.Min(state.Width, Math.Min(referencePlacement.Bounds.Right, referencePlacement.Clip.Right));
                double visibleBottom = Math.Min(state.Height, Math.Min(referencePlacement.Bounds.Bottom, referencePlacement.Clip.Bottom));
                if (visibleRight <= visibleLeft || visibleBottom <= visibleTop) return false;
                bool leading = horizontal ? x < referencePlacement.Bounds.X + referencePlacement.Bounds.Width / 2
                    : y < referencePlacement.Bounds.Y + referencePlacement.Bounds.Height / 2;
                bool before = reverse ? !leading : leading;
                parentIndex = candidateParent;
                bool physicalLeading = before != reverse;
                if (before) beforeIndex = referenceIndex;
                else afterIndex = referenceIndex;
                double edge = horizontal
                    ? (physicalLeading ? visibleLeft : visibleRight)
                    : (physicalLeading ? visibleTop : visibleBottom);
                hint = horizontal
                    ? new CanvasDropHint { X = edge - 1, Y = visibleTop, Width = 2, Height = visibleBottom - visibleTop, Kind = "line" }
                    : new CanvasDropHint { X = visibleLeft, Y = edge - 1, Width = visibleRight - visibleLeft, Height = 2, Kind = "line" };
                return true;
            }
            return false;
        }

        private static bool IsOrdinaryDiv(CompiledNodeDefinition node) => node.Kind == "element" && node.Tag == "div";
        private static bool IsAncestor(CompiledUiDescription model, int ancestor, int node)
        {
            for (int current = ParentOf(model, node); current >= 0; current = ParentOf(model, current))
                if (current == ancestor) return true;
            return false;
        }
        private static int Depth(CompiledUiDescription model, int index)
        {
            int depth = 0;
            while ((index = ParentOf(model, index)) >= 0) depth++;
            return depth;
        }
    }
}
