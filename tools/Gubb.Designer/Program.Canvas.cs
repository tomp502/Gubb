using System.Globalization;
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
            if (string.Equals(request.Operation, "set-css-property", StringComparison.Ordinal)) return SetCssProperty(request);
            if (string.Equals(request.Operation, "code-behind", StringComparison.Ordinal)) return CodeBehind(request);
            if (string.Equals(request.Operation, "set-event", StringComparison.Ordinal)) return SetEvent(request);
            if (string.Equals(request.Operation, "snippet", StringComparison.Ordinal)) return GetSnippet(request);
            return Failure(request, "Operation must be 'render', 'snippet', 'probe', 'drop', 'select', 'properties', 'set-property', 'set-css-property', 'move-probe', 'structure', 'code-behind' or 'set-event'.");
        }

        private CanvasResponse CodeBehind(CanvasRequest request)
        {
            CanvasRenderState? current = _current;
            if (current is null || request.FrameId <= 0 || current.FrameId != request.FrameId)
                return Failure(request, "The canvas frame is stale. Render the current source before reading the code model.");
            try
            {
                ValidateSourceRequest(request);
                if (!current.Matches(request))
                    throw new InvalidOperationException("The form source or canvas geometry changed. Render it again before reading the code model.");
                var discovered = new List<RelativeCssInput>();
                CompileResult fresh = Compile(request, discovered);
                if (!SameCss(current.Inputs, fresh.Inputs) || !SameDescription(current.Description, fresh.Description))
                    throw new InvalidOperationException("The HTML or resolved CSS changed after this canvas frame. Render it again before reading the code model.");
                return new CanvasResponse
                {
                    RequestId = request.RequestId,
                    Success = true,
                    FrameId = current.FrameId,
                    CodeModel = CreateCodeModel(current)
                };
            }
            catch (Exception error)
            {
                return Failure(request, error.Message, current.Inputs.Select(input => input.Path));
            }
        }

        private CanvasResponse SetEvent(CanvasRequest request)
        {
            CanvasRenderState? current = _current;
            if (current is null || request.FrameId <= 0 || current.FrameId != request.FrameId)
                return Failure(request, "The canvas frame is stale. Render the current source before editing an event.");
            try
            {
                ValidateSourceRequest(request);
                if (request.EventEdit is not { } edit || request.NodeIndex is not int index)
                    throw new InvalidOperationException("A source node and event edit are required.");
                if (!current.Matches(request))
                    throw new InvalidOperationException("The form source or canvas geometry changed. Render it again before editing an event.");
                if ((uint)index >= (uint)current.Description.Nodes.Count)
                    throw new InvalidOperationException("The selected source node is unavailable in this canvas frame.");
                if (current.PartialNodes.Contains(index))
                    throw new InvalidOperationException("Event edits are unavailable for nodes supplied by an HTML partial.");
                IReadOnlyDictionary<int, (int StartOffset, int EndOffset)> sourceSpans =
                    DesignerSourceEdits.ReadSourceSpans(request.Html, current.Description, request.FormPath);
                if (!sourceSpans.ContainsKey(index))
                    throw new InvalidOperationException("The selected node has no source span in the form file.");
                DesignerSourceEdits.RejectAuthoredMenuEdit(current.Description, index);
                var discovered = new List<RelativeCssInput>();
                CompileResult fresh = Compile(request, discovered);
                if (!SameCss(current.Inputs, fresh.Inputs) || !SameDescription(current.Description, fresh.Description))
                    throw new InvalidOperationException("The HTML or resolved CSS changed after this canvas frame. Render it again before editing an event.");

                string updated = DesignerSourceEdits.SetEventHandler(request.Html, current.Description, index,
                    edit.EventName, edit.HandlerKey, request.Project);
                Dictionary<string, RelativeCssDraft> cssDrafts = FreshDrafts(fresh.Inputs);
                CompileResult candidate = CompileCandidate(request, updated, cssDrafts);
                if (!SameCss(fresh.Inputs, candidate.Inputs))
                    throw new InvalidOperationException("The event edit changed the form's resolved CSS inputs.");
                if (!SameEventEdit(current.Description, candidate.Description, index, edit.EventName, edit.HandlerKey))
                    throw new InvalidOperationException("The event edit changed compiled content outside the selected node's requested event.");
                CanvasSourceReplacement replacement = CreateReplacement(request.Html, updated);
                return new CanvasResponse
                {
                    RequestId = request.RequestId,
                    Success = true,
                    FrameId = current.FrameId,
                    SelectedNodeIndex = index,
                    Replacement = replacement,
                    CodeModel = CreateCodeModel(current, candidate.Description)
                };
            }
            catch (Exception error)
            {
                return Failure(request, error.Message, current.Inputs.Select(input => input.Path));
            }
        }

        private static CanvasCodeModel CreateCodeModel(CanvasRenderState current, CompiledUiDescription? description = null)
        {
            CompiledUiDescription model = description ?? current.Description;
            UiElement formRoot = current.ElementAt(model.RootNodeIndex);
            UiInstance formScope = FindScope(formRoot);
            var formScopeElements = new HashSet<UiElement>(UiNode.EnumerateScopeElements(formScope),
                ReferenceEqualityComparer.Instance);
            var namedCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int nodeIndex = 0; nodeIndex < model.Nodes.Count; nodeIndex++)
            {
                UiElement element = current.ElementAt(nodeIndex);
                if (formScopeElements.Contains(element) && element.Id is { } id)
                    namedCounts[id] = namedCounts.GetValueOrDefault(id) + 1;
            }

            var result = new CanvasCodeModel();
            var handlerKeys = new SortedSet<string>(StringComparer.Ordinal);
            CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
            for (int nodeIndex = 0; nodeIndex < model.Nodes.Count; nodeIndex++)
            {
                CompiledNodeDefinition definition = model.Nodes[nodeIndex];
                UiElement element = current.ElementAt(nodeIndex);
                string id = element.Id ?? string.Empty;
                bool inFormScope = formScopeElements.Contains(element);
                bool isAddressable = inFormScope && id.Length > 0 && namedCounts.GetValueOrDefault(id) == 1;
                string reason = string.Empty;
                if (id.Length == 0)
                    reason = "The node has no id.";
                else if (!inFormScope)
                    reason = "The node is not returned by UiInstance.Find in the form scope.";
                else if (namedCounts.GetValueOrDefault(id) != 1)
                    reason = "The id is duplicated in the form UiInstance scope.";

                string elementTypeName = string.Empty;
                if (!registry.Kinds.TryGetValue(definition.Kind, out CompiledUiRegistry.KindDefinition? kind))
                {
                    isAddressable = false;
                    reason = "The element kind is not registered by the default Gubb registry.";
                }
                else if (definition.Kind is "component" or "filebrowser")
                {
                    isAddressable = false;
                    reason = "The Designer preview placeholder does not identify the application's public element type.";
                }
                else
                {
                    Type? registeredType = kind.DerivedType ?? kind.ElementType;
                    if (registeredType is null || !registeredType.IsInstanceOfType(element))
                    {
                        isAddressable = false;
                        reason = "The registered element type is unavailable or does not match this compiled node.";
                    }
                    else
                    {
                        elementTypeName = registeredType.FullName ?? registeredType.Name;
                    }
                }
                List<string> nodeHandlers = definition.Events.Select(binding => binding.HandlerKey)
                    .Distinct(StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal).ToList();
                foreach (CompiledEventBinding binding in definition.Events) handlerKeys.Add(binding.HandlerKey);
                result.Nodes.Add(new CanvasCodeNode
                {
                    NodeIndex = nodeIndex,
                    Id = id,
                    ElementType = elementTypeName,
                    IsAddressable = isAddressable,
                    UnsupportedReason = reason,
                    HandlerKeys = nodeHandlers
                });
            }
            result.HandlerKeys.AddRange(handlerKeys);
            return result;
        }

        private static bool SameEventEdit(CompiledUiDescription original, CompiledUiDescription candidate,
            int index, string eventName, string handlerKey)
        {
            if (original.RootNodeIndex != candidate.RootNodeIndex) return false;
            if (original.Nodes.Count != candidate.Nodes.Count) return false;
            if ((uint)index >= (uint)candidate.Nodes.Count) return false;
            for (int nodeIndex = 0; nodeIndex < original.Nodes.Count; nodeIndex++)
            {
                CompiledNodeDefinition before = original.Nodes[nodeIndex];
                CompiledNodeDefinition after = candidate.Nodes[nodeIndex];
                if (nodeIndex != index)
                {
                    if (!SameNode(before, after)) return false;
                    continue;
                }
                if (before.Kind != after.Kind) return false;
                if (before.Id != after.Id || before.Tag != after.Tag) return false;
                if (before.IsInstanceBoundary != after.IsInstanceBoundary) return false;
                if (!before.Classes.SequenceEqual(after.Classes, StringComparer.Ordinal)) return false;
                if (!before.Properties.SequenceEqual(after.Properties)) return false;
                if (!before.InlineStyle.SequenceEqual(after.InlineStyle)) return false;
                if (!before.Content.SequenceEqual(after.Content)) return false;

                CompiledEventBinding[] expectedEvents = before.Events
                    .Where(binding => binding.EventKey != eventName)
                    .Append(new CompiledEventBinding(eventName, handlerKey))
                    .OrderBy(binding => binding.EventKey, StringComparer.Ordinal)
                    .ThenBy(binding => binding.HandlerKey, StringComparer.Ordinal).ToArray();
                CompiledEventBinding[] actualEvents = after.Events
                    .OrderBy(binding => binding.EventKey, StringComparer.Ordinal)
                    .ThenBy(binding => binding.HandlerKey, StringComparer.Ordinal).ToArray();
                if (!expectedEvents.SequenceEqual(actualEvents)) return false;
            }
            return true;
        }

        private static bool SameNode(CompiledNodeDefinition left, CompiledNodeDefinition right)
        {
            if (left.Kind != right.Kind) return false;
            if (left.Id != right.Id || left.Tag != right.Tag) return false;
            if (left.IsInstanceBoundary != right.IsInstanceBoundary) return false;
            if (!left.Classes.SequenceEqual(right.Classes, StringComparer.Ordinal)) return false;
            if (!left.Properties.SequenceEqual(right.Properties)) return false;
            if (!left.InlineStyle.SequenceEqual(right.InlineStyle)) return false;
            if (!left.Content.SequenceEqual(right.Content)) return false;
            return left.Events.SequenceEqual(right.Events);
        }

        private CanvasResponse MoveProbe(CanvasRequest request)
        {
            CanvasRenderState? current = _current;
            if (!_dropAllowed || current is null || request.FrameId <= 0 || current.FrameId != request.FrameId)
                return Failure(request, "The canvas frame is stale. Render the current source before moving a control.");
            try
            {
                if (request.NodeIndex is not int index || !current.HasSourceControl(index))
                    throw new InvalidOperationException("The selected source node is unavailable in this canvas frame.");
                if (current.NodesWithImpliedEndTags.Contains(index))
                    throw new InvalidOperationException("This element has no explicit closing tag and cannot be moved safely in the canvas.");
                if (!double.IsFinite(request.DropX) || !double.IsFinite(request.DropY))
                    throw new InvalidOperationException("Move coordinates must be finite.");
                if (current.HasPartials)
                    throw new InvalidOperationException("Moves in forms that use HTML partials are not supported.");
                if (current.Description.Nodes[index].Kind is "tabview" or "splitcontainer")
                    throw new InvalidOperationException("TabView and SplitContainer structure must be edited in HTML source.");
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
                if ((uint)index >= (uint)current.Description.Nodes.Count)
                    throw new InvalidOperationException("The selected source node is unavailable in this canvas frame.");
                if (current.HasPartials || current.PartialNodes.Contains(index))
                    throw new InvalidOperationException("Structure edits on HTML partials are not supported.");
                if (edit.Kind is "move" or "resize" && !current.HasSourceControl(index))
                    throw new InvalidOperationException("The selected source node has no visible canvas bounds.");
                if (edit.Kind is "move" or "resize" && DesignerSourceEdits.IsAuthoredMenuNode(current.Description, index))
                    throw new InvalidOperationException("Authored menu controls cannot be edited in the canvas.");
                if (edit.Kind is "delete" or "duplicate" && DesignerSourceEdits.IsAuthoredMenuNode(current.Description, index))
                    throw new InvalidOperationException("Authored menu controls cannot be edited in the canvas.");
                if (current.Description.Nodes[index].Kind is "tabview" or "splitcontainer")
                    throw new InvalidOperationException("TabView and SplitContainer structure must be edited in HTML source.");

                var discovered = new List<RelativeCssInput>();
                CompileResult fresh = Compile(request, discovered);
                if (!SameCss(current.Inputs, fresh.Inputs) || !SameDescription(current.Description, fresh.Description))
                    throw new InvalidOperationException("The HTML or resolved CSS changed after this canvas frame. Render it again before editing structure.");

                string updated;
                int? selectionSourceOffset = null;
                Dictionary<string, string> duplicateIds = new(StringComparer.Ordinal);
                Dictionary<string, string> duplicateGroups = new(StringComparer.Ordinal);
                int? movedNodeOffset = null;
                int? movedParentOffset = null;
                int? moveParentIndex = null;
                int? moveAfterIndex = null;
                int? moveBeforeIndex = null;
                switch (edit.Kind)
                {
                    case "delete":
                        if (index == current.Description.RootNodeIndex)
                            throw new InvalidOperationException("The authored root cannot be deleted.");
                        int parentIndex = FindParent(current.Description, index);
                        IReadOnlyDictionary<int, (int StartOffset, int EndOffset)> parentSpans =
                            DesignerSourceEdits.ReadSourceSpans(request.Html, current.Description, request.FormPath);
                        if (!parentSpans.TryGetValue(parentIndex, out var selectedParentSpan))
                            throw new InvalidOperationException("The surviving parent has no unambiguous source range.");
                        selectionSourceOffset = selectedParentSpan.StartOffset;
                        updated = DesignerSourceEdits.RemoveSubtree(request.Html, current.Description, index);
                        break;
                    case "move":
                        if (!double.IsFinite(request.DropX) || !double.IsFinite(request.DropY))
                            throw new InvalidOperationException("Move coordinates must be finite.");
                        if (!CanvasDropResolver.TryResolve(current, request.DropX, request.DropY, out int parent,
                                out int? after, out int? before, out _))
                            throw new InvalidOperationException("Move to an unambiguous ordinary div using block or non-wrapping flex layout.");
                        if (after == index || before == index)
                            return new CanvasResponse
                            {
                                RequestId = request.RequestId,
                                Success = true,
                                FrameId = current.FrameId,
                                NoChange = true
                            };
                        if (index == parent || IsDescendant(current.Description, index, parent))
                            throw new InvalidOperationException("A control cannot be moved into itself or one of its descendants.");
                        int insertion = DesignerSourceEdits.ResolveInsertionOffset(request.Html, current.Description, parent, after, before);
                        IReadOnlyDictionary<int, (int StartOffset, int EndOffset)> spans =
                            DesignerSourceEdits.ReadSourceSpans(request.Html, current.Description, request.FormPath);
                        if (!spans.TryGetValue(index, out var span) || span.EndOffset <= span.StartOffset)
                            throw new InvalidOperationException("The selected subtree has no unambiguous source range.");
                        bool sameParent = FindParent(current.Description, index) == parent;
                        bool whitespaceBefore = insertion <= span.StartOffset && IsCanvasWhitespace(
                            request.Html.Substring(insertion, span.StartOffset - insertion));
                        bool whitespaceAfter = insertion >= span.EndOffset && IsCanvasWhitespace(
                            request.Html.Substring(span.EndOffset, insertion - span.EndOffset));
                        bool whitespaceOnlyMove = sameParent && (whitespaceBefore || whitespaceAfter);
                        if (whitespaceOnlyMove)
                            return new CanvasResponse
                            {
                                RequestId = request.RequestId,
                                Success = true,
                                FrameId = current.FrameId,
                                NoChange = true
                            };

                        string markup = request.Html.Substring(span.StartOffset, span.EndOffset - span.StartOffset);
                        if (!spans.TryGetValue(parent, out var parentSpan))
                            throw new InvalidOperationException("The destination parent has no unambiguous source range.");
                        string without = DesignerSourceEdits.RemoveSubtree(request.Html, current.Description, index);
                        int adjustedOffset = insertion > span.StartOffset ? insertion - markup.Length : insertion;
                        updated = InsertAtSourceOffset(without, adjustedOffset, markup);
                        selectionSourceOffset = adjustedOffset;
                        movedNodeOffset = adjustedOffset;
                        movedParentOffset = parentSpan.StartOffset > span.StartOffset
                            ? parentSpan.StartOffset - markup.Length
                            : parentSpan.StartOffset;
                        moveParentIndex = parent;
                        moveAfterIndex = after;
                        moveBeforeIndex = before;
                        break;
                    case "resize":
                        updated = ApplyResize(request, current, index, edit);
                        break;
                    case "duplicate":
                        if (index == current.Description.RootNodeIndex)
                            throw new InvalidOperationException("The authored root cannot be duplicated as a subtree.");
                        int sourceParent = FindParent(current.Description, index);
                        if (sourceParent < 0)
                            throw new InvalidOperationException("The selected subtree has no authored parent.");
                        int duplicateOffset = DesignerSourceEdits.ResolveInsertionOffset(request.Html,
                            current.Description, sourceParent, index);
                        IReadOnlyDictionary<int, (int StartOffset, int EndOffset)> duplicateSpans =
                            DesignerSourceEdits.ReadSourceSpans(request.Html, current.Description, request.FormPath);
                        if (!duplicateSpans.TryGetValue(index, out var duplicateSpan) || duplicateSpan.EndOffset <= duplicateSpan.StartOffset)
                            throw new InvalidOperationException("The selected subtree has no unambiguous source range.");
                        int[] subtreeIndices = Enumerable.Range(0, current.Description.Nodes.Count)
                            .Where(nodeIndex => nodeIndex == index || IsDescendant(current.Description, index, nodeIndex)).ToArray();
                        List<string> reservedIds = new();
                        foreach (int subtreeIndex in subtreeIndices)
                        {
                            string? oldId = current.Description.Nodes[subtreeIndex].Id;
                            if (string.IsNullOrEmpty(oldId)) continue;
                            string newId = NextId(current.Description, reservedIds.ToArray());
                            duplicateIds.Add(oldId, newId);
                            reservedIds.Add(newId);
                        }
                        foreach (string groupKey in subtreeIndices.SelectMany(subtreeIndex => current.Description.Nodes[subtreeIndex].Properties)
                                     .Where(property => property.Key == "group-key" && property.Value.Value is string)
                                     .Select(property => (string)property.Value.Value!).Distinct(StringComparer.Ordinal))
                        {
                            string groupId = NextRadioCopyGroupKey(current.Description,
                                duplicateGroups.Values.ToArray(), duplicateGroups.Count);
                            duplicateGroups.Add(groupKey, groupId);
                        }
                        string clonedMarkup = DesignerSourceEdits.CloneSubtreeMarkup(request.Html,
                            current.Description, index, duplicateIds, duplicateGroups);
                        updated = InsertAtSourceOffset(request.Html, duplicateOffset, clonedMarkup);
                        selectionSourceOffset = duplicateOffset;
                        break;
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
                            DesignerSourceEdits.InlineDimensionText(candidate.Description, index, "width"),
                            DesignerSourceEdits.InlineDimensionText(candidate.Description, index, "height")))
                        throw new InvalidOperationException("The compiler produced an unexpected resized control.");
                }
                else if (edit.Kind == "delete")
                {
                    HashSet<int> deletedNodes = Enumerable.Range(0, current.Description.Nodes.Count)
                        .Where(nodeIndex => nodeIndex == index || IsDescendant(current.Description, index, nodeIndex)).ToHashSet();
                    if (candidate.Description.Nodes.Count != current.Description.Nodes.Count - deletedNodes.Count ||
                        !ExpectedDeleteMatches(current.Description, candidate.Description, index))
                        throw new InvalidOperationException("The compiler did not remove the selected subtree.");
                }
                else if (edit.Kind == "move")
                {
                    IReadOnlyDictionary<int, (int StartOffset, int EndOffset)> movedSpans =
                        DesignerSourceEdits.ReadSourceSpans(updated, candidate.Description, request.FormPath);
                    int movedIndex = movedNodeOffset is int movedOffset
                        ? movedSpans.Where(pair => pair.Value.StartOffset == movedOffset).Select(pair => pair.Key).SingleOrDefault(-1)
                        : -1;
                    int parentIndex = movedParentOffset is int parentOffset
                        ? movedSpans.Where(pair => pair.Value.StartOffset == parentOffset).Select(pair => pair.Key).SingleOrDefault(-1)
                        : -1;
                    if (candidate.Description.Nodes.Count != current.Description.Nodes.Count ||
                        moveParentIndex is not int destination ||
                        !ExpectedMoveMatches(current.Description, candidate.Description, index, destination,
                            moveAfterIndex, moveBeforeIndex) ||
                        movedIndex < 0 || parentIndex < 0 || FindParent(candidate.Description, movedIndex) != parentIndex)
                        throw new InvalidOperationException("The compiler changed control identity or properties while moving the subtree.");
                }
                else if (edit.Kind == "duplicate")
                {
                    int duplicatedNodeCount = Enumerable.Range(0, current.Description.Nodes.Count)
                        .Count(nodeIndex => nodeIndex == index || IsDescendant(current.Description, index, nodeIndex));
                    if (candidate.Description.Nodes.Count != current.Description.Nodes.Count + duplicatedNodeCount ||
                        duplicateIds.Values.Any(id => candidate.Description.Nodes.Count(node => node.Id == id) != 1) ||
                        !ExpectedDuplicateMatches(current.Description, candidate.Description, index,
                            duplicateIds, duplicateGroups))
                        throw new InvalidOperationException("The compiler did not produce the complete duplicated subtree.");
                }
                if (updated == request.Html)
                {
                    return new CanvasResponse
                    {
                        RequestId = request.RequestId,
                        Success = true,
                        FrameId = current.FrameId,
                        NoChange = edit.Kind == "move"
                    };
                }
                int selectionOffset = selectionSourceOffset ??
                    SourceOffsetForNode(candidate.Description, index, updated, request.FormPath);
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
            if (!current.HasSourceControl(index))
                throw new InvalidOperationException("The selected control has no measured canvas bounds.");
            if (!current.TryGetLayoutBox(index, out LayoutBox box))
                throw new InvalidOperationException("The selected control has no current layout box.");
            bool borderBox = current.ElementAt(index).TryGetEffectiveStyle(LayoutProperties.BoxSizing,
                out EffectiveStyle<LayoutBoxSizing> boxSizing) && boxSizing.Value == LayoutBoxSizing.BorderBox;
            double currentWidth = borderBox ? box.BorderBox.Width : box.ContentBox.Width;
            double currentHeight = borderBox ? box.BorderBox.Height : box.ContentBox.Height;
            CompiledNodeDefinition node = current.Description.Nodes[index];
            string classes = DesignerSourceEdits.ReadAuthoredClassText(request.Html, current.Description, index);
            return DesignerSourceEdits.ApplyIdentitySizeFields(request.Html, current.Description, index,
                node.Id ?? string.Empty, classes,
                edit.ChangeWidth == 0 ? DesignerSourceEdits.InlineDimensionText(current.Description, index, "width") :
                    Math.Max(1, currentWidth + edit.ChangeWidth).ToString("0.###", CultureInfo.InvariantCulture) + "px",
                edit.ChangeHeight == 0 ? DesignerSourceEdits.InlineDimensionText(current.Description, index, "height") :
                    Math.Max(1, currentHeight + edit.ChangeHeight).ToString("0.###", CultureInfo.InvariantCulture) + "px",
                _ => current.Description);
        }

        private static string NextRadioCopyGroupKey(CompiledUiDescription model,
            IReadOnlyCollection<string> reserved, int suffix)
        {
            var existing = model.Nodes.Where(node => node.Kind == "radiobutton")
                .SelectMany(node => node.Properties)
                .Where(property => property.Key == "group-key" && property.Value.Value is string)
                .Select(property => (string)property.Value.Value!).ToHashSet(StringComparer.Ordinal);
            for (int number = suffix + 1; ; number++)
            {
                string candidate = $"designer-radio-copy{number}";
                if (!existing.Contains(candidate) && !reserved.Contains(candidate, StringComparer.Ordinal)) return candidate;
            }
        }

        private static bool ExpectedDeleteMatches(CompiledUiDescription original,
            CompiledUiDescription candidate, int removedIndex)
        {
            int parent = FindParent(original, removedIndex);
            if (parent < 0) return false;
            CompiledNodeDefinition[] expectedNodes = original.Nodes.ToArray();
            List<CompiledContent> content = expectedNodes[parent].Content
                .Where(item => item is not CompiledContent.Node child || child.Index != removedIndex).ToList();
            expectedNodes[parent] = Copy(expectedNodes[parent], content: MergeAdjacentText(content));
            CompiledUiDescription expected = Reindex(new CompiledUiDescription(expectedNodes,
                original.Rules, original.RootNodeIndex), out _);
            return DesignerSourceEdits.SameCompiledNodes(expected, candidate);
        }

        private static bool ExpectedMoveMatches(CompiledUiDescription original, CompiledUiDescription candidate,
            int movedIndex, int destinationParent, int? afterIndex, int? beforeIndex)
        {
            int sourceParent = FindParent(original, movedIndex);
            if (sourceParent < 0) return false;
            CompiledNodeDefinition[] expectedNodes = original.Nodes.ToArray();
            List<CompiledContent> sourceContent = expectedNodes[sourceParent].Content
                .Where(item => item is not CompiledContent.Node child || child.Index != movedIndex).ToList();
            expectedNodes[sourceParent] = Copy(expectedNodes[sourceParent], content: MergeAdjacentText(sourceContent));
            List<CompiledContent> destinationContent = expectedNodes[destinationParent].Content.ToList();
            int insertionIndex = ResolveContentInsertion(destinationContent, afterIndex, beforeIndex);
            destinationContent.Insert(insertionIndex, CompiledContent.Child(movedIndex));
            expectedNodes[destinationParent] = Copy(expectedNodes[destinationParent],
                content: sourceParent == destinationParent ? MergeAdjacentText(destinationContent) : destinationContent);
            CompiledUiDescription expected = Reindex(new CompiledUiDescription(expectedNodes,
                original.Rules, original.RootNodeIndex), out _);
            return DesignerSourceEdits.SameCompiledNodes(expected, candidate);
        }

        private static bool ExpectedDuplicateMatches(CompiledUiDescription original, CompiledUiDescription candidate,
            int duplicatedIndex, IReadOnlyDictionary<string, string> idMap,
            IReadOnlyDictionary<string, string> groupMap)
        {
            int[] subtree = Enumerable.Range(0, original.Nodes.Count)
                .Where(index => index == duplicatedIndex || IsDescendant(original, duplicatedIndex, index)).ToArray();
            Dictionary<int, int> copiedIndices = subtree.Select((index, offset) => (index, copied: original.Nodes.Count + offset))
                .ToDictionary(item => item.index, item => item.copied);
            CompiledNodeDefinition[] expectedNodes = original.Nodes.Concat(Enumerable.Repeat<CompiledNodeDefinition>(null!, subtree.Length)).ToArray();
            foreach (int originalIndex in subtree)
            {
                CompiledNodeDefinition node = original.Nodes[originalIndex];
                string? id = node.Id is string oldId ? idMap.GetValueOrDefault(oldId) : null;
                CompiledPropertyValue[] properties = node.Properties.Select(property =>
                {
                    if (property.Key == "label-for" && property.Value.Value is string target && idMap.TryGetValue(target, out string? clonedTarget))
                        return new CompiledPropertyValue(property.Key, CompiledValue.From(clonedTarget));
                    if (property.Key == "group-key" && property.Value.Value is string group && groupMap.TryGetValue(group, out string? clonedGroup))
                        return new CompiledPropertyValue(property.Key, CompiledValue.From(clonedGroup));
                    if (property.Key == "viewport-id" && property.Value.Value is string viewport && idMap.TryGetValue(viewport, out string? clonedViewport))
                        return new CompiledPropertyValue(property.Key, CompiledValue.From(clonedViewport));
                    return property;
                }).ToArray();
                CompiledContent[] content = node.Content.Select(item => item is CompiledContent.Node child
                    ? CompiledContent.Child(copiedIndices[child.Index])
                    : item).ToArray();
                expectedNodes[copiedIndices[originalIndex]] = new CompiledNodeDefinition(node.Kind, id, node.Tag,
                    node.Classes, properties, node.InlineStyle, content, node.Events, node.IsInstanceBoundary);
            }
            int parent = FindParent(original, duplicatedIndex);
            List<CompiledContent> parentContent = expectedNodes[parent].Content.ToList();
            int insertAt = ResolveContentInsertion(parentContent, duplicatedIndex, null);
            parentContent.Insert(insertAt, CompiledContent.Child(copiedIndices[duplicatedIndex]));
            expectedNodes[parent] = Copy(expectedNodes[parent], content: parentContent);
            CompiledUiDescription expected = Reindex(new CompiledUiDescription(expectedNodes,
                original.Rules, original.RootNodeIndex), out _);
            return DesignerSourceEdits.SameCompiledNodes(expected, candidate);
        }

        private static int ResolveContentInsertion(IReadOnlyList<CompiledContent> content,
            int? afterIndex, int? beforeIndex)
        {
            if (afterIndex is int after)
            {
                int childPosition = content.ToList().FindIndex(item => item is CompiledContent.Node child && child.Index == after);
                if (childPosition < 0) throw new InvalidOperationException("The move anchor is not a direct child of its destination.");
                return childPosition + 1;
            }
            if (beforeIndex is int before)
            {
                int childPosition = content.ToList().FindIndex(item => item is CompiledContent.Node child && child.Index == before);
                if (childPosition < 0) throw new InvalidOperationException("The move anchor is not a direct child of its destination.");
                return childPosition;
            }
            return content.Count;
        }

        private static IReadOnlyList<CompiledContent> MergeAdjacentText(IReadOnlyList<CompiledContent> content)
        {
            var merged = new List<CompiledContent>(content.Count);
            foreach (CompiledContent item in content)
            {
                if (item is CompiledContent.Text text && merged.LastOrDefault() is CompiledContent.Text previous)
                    merged[^1] = CompiledContent.TextRun(previous.Value + text.Value);
                else merged.Add(item);
            }
            return merged;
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
            IReadOnlyDictionary<int, (int StartOffset, int EndOffset)> spans =
                DesignerSourceEdits.ReadSourceSpans(source, model, path);
            return spans.TryGetValue(index, out var span) ? span.StartOffset : 0;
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
                if (!current.HasSourceControl(index) ||
                    DesignerSourceEdits.IsAuthoredMenuNode(current.Description, index))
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

        private CanvasResponse SetCssProperty(CanvasRequest request)
        {
            CanvasRenderState? current = _current;
            if (!_dropAllowed || current is null || request.FrameId <= 0 || current.FrameId != request.FrameId)
                return Failure(request, "The canvas frame is stale. Render the current source before editing CSS.");
            try
            {
                ValidateRequest(request);
                if (request.NodeIndex is not int index || request.SharedCssEdit is not { } edit)
                    throw new InvalidOperationException("A source node and CSS property edit are required.");
                if (!current.Matches(request))
                    throw new InvalidOperationException("The form source or canvas geometry changed. Render it again before editing CSS.");
                if (!current.TryGetControlProperties(index, out CanvasControlProperties properties))
                    throw new InvalidOperationException("The selected source node is unavailable in this canvas frame.");
                CompileResult fresh = Compile(request, new List<RelativeCssInput>());
                if (!SameCss(current.Inputs, fresh.Inputs) || !SameDescription(current.Description, fresh.Description))
                    throw new InvalidOperationException("The resolved CSS changed after this canvas frame. Render it again before editing CSS.");
                CanvasPropertyOrigin origin = properties.Origins.SingleOrDefault(item =>
                    item.Property == edit.Property && item.RuleIndex == edit.RuleIndex &&
                    item.DeclarationIndex == edit.DeclarationIndex && PathEquals(item.Path, edit.Path))
                    ?? throw new InvalidOperationException("The requested CSS declaration is no longer the selected property's reported origin.");
                if (!origin.Editable)
                    throw new InvalidOperationException(origin.Reason.Length == 0 ? "This CSS origin cannot be edited directly." : origin.Reason);
                if (!IsSafeCssLiteral(edit.Property, edit.Value))
                    throw new InvalidOperationException("Enter one width, height or color literal without comments or declaration separators.");

                RelativeCssInput input = current.Inputs.Single(item => PathEquals(item.Path, origin.Path));
                CompiledStyleValue declaration = current.Description.Rules[edit.RuleIndex].Declarations[edit.DeclarationIndex];
                if (declaration.DeclarationKind != CompiledStyleDeclarationKind.Typed ||
                    declaration.Keyword != StyleKeyword.Value ||
                    !declaration.Key.Equals(edit.Property, StringComparison.OrdinalIgnoreCase) ||
                    declaration.Value.Value is not (LayoutLength or RgbaColor))
                    throw new InvalidOperationException("Only typed width, height and color longhand declarations can be edited.");
                int valueOffset = FindCssValueOffset(input.Text, current.Description, edit.RuleIndex, edit.DeclarationIndex, declaration.Key);
                (int valueLength, bool important) = FindCssValueLength(input.Text, valueOffset);
                if (important != declaration.Important)
                    throw new InvalidOperationException("The CSS declaration changed after this canvas frame. Render it again before editing.");
                string updatedText = input.Text.Remove(valueOffset, valueLength).Insert(valueOffset, edit.Value);
                Dictionary<string, RelativeCssDraft> cssDrafts = FreshDrafts(current.Inputs);
                cssDrafts[Path.GetFullPath(input.Path)] = new RelativeCssDraft(updatedText, input.HasUtf8Bom);
                CompileResult candidate = CompileCandidate(request, request.Html, cssDrafts);
                if (!SameCssExcept(current.Inputs, candidate.Inputs, input.Path, updatedText) ||
                    candidate.Partials.Count != 0 || candidate.PartialNodes.Count != 0 ||
                    !SameDescriptionExceptCssValue(current.Description, candidate.Description, edit.RuleIndex, edit.DeclarationIndex))
                    throw new InvalidOperationException("The CSS edit changed another declaration, control or resolved input.");
                CanvasRenderState candidateState = CreateState(request, candidate);
                try
                {
                    _ = candidateState.Render();
                    candidateState.SetSourceControls(candidateState.BuildSourceControls());
                    CanvasPropertyOrigin? candidateOrigin = candidateState.TryGetControlProperties(index, out CanvasControlProperties candidateProperties)
                        ? candidateProperties.Origins.SingleOrDefault(item => item.Property == edit.Property && item.Editable &&
                            item.RuleIndex == edit.RuleIndex && item.DeclarationIndex == edit.DeclarationIndex && PathEquals(item.Path, edit.Path))
                        : null;
                    CompiledStyleValue candidateDeclaration = candidate.Description.Rules[edit.RuleIndex].Declarations[edit.DeclarationIndex];
                    if (candidateOrigin is null || !EffectiveValueMatches(candidateState, index, edit.Property, candidateDeclaration))
                        throw new InvalidOperationException("The edited declaration did not remain the effective value for this control.");
                }
                finally
                {
                    candidateState.Dispose();
                }

                return new CanvasResponse
                {
                    RequestId = request.RequestId,
                    Success = true,
                    FrameId = current.FrameId,
                    SelectedNodeIndex = index,
                    CssReplacement = new CanvasCssReplacement
                    {
                        Path = input.Path,
                        Offset = valueOffset,
                        Length = valueLength,
                        Text = edit.Value
                    }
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
                    var colour = DesignerSourceEdits.AuthoredInline(candidate, index, "color");
                    if ((edit.Colour.Length == 0) != (colour is null) ||
                        colour is not null && (colour.Value.Value is not RgbaColor actual || actual != ParseColour(edit.Colour)) ||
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
                DesignerSourceEdits.CheckInsertion(request.Project, markup);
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
                DesignerSourceEdits.CheckInsertion(request.Project, markup);
                string updated = request.Html.Insert(offset, markup);
                Dictionary<string, RelativeCssDraft> cssDrafts = FreshDrafts(fresh.Inputs);
                CompileResult candidate = CompileCandidate(request, updated, cssDrafts);
                if (!SameCss(fresh.Inputs, candidate.Inputs) || candidate.Partials.Count != 0 ||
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
                document = ApplicationDocument.CreateForDesigner(compiled.Description, InertHandlers(compiled.Description), CreateFileBrowserPreview);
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
            var result = DesignerFormCompiler.Compile(request.Html, request.FormPath, request.ProjectRoot,
                request.Project, drafts, onFailure: inputs => observedOnFailure.AddRange(inputs));
            return new CompileResult(result.Description, result.Inputs, result.HtmlPartials, result.PartialNodes);
        }

        private static CompileResult CompileCandidate(CanvasRequest request, string html,
            Dictionary<string, RelativeCssDraft> cssDrafts)
        {
            var result = DesignerFormCompiler.Compile(html, request.FormPath, request.ProjectRoot,
                request.Project, cssDrafts, freezeCss: true);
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

        private static bool SameCssExcept(IReadOnlyList<RelativeCssInput> before, IReadOnlyList<RelativeCssInput> after,
            string changedPath, string changedText)
        {
            if (before.Count != after.Count) return false;
            for (int index = 0; index < before.Count; index++)
            {
                RelativeCssInput original = before[index];
                RelativeCssInput candidate = after[index];
                if (!PathEquals(original.Path, candidate.Path) || original.HasUtf8Bom != candidate.HasUtf8Bom) return false;
                string expected = PathEquals(original.Path, changedPath) ? changedText : original.Text;
                if (candidate.Text != expected) return false;
            }
            return true;
        }

        private static bool SameDescriptionExceptCssValue(CompiledUiDescription original, CompiledUiDescription candidate,
            int ruleIndex, int declarationIndex)
        {
            if ((uint)ruleIndex >= (uint)original.Rules.Count || (uint)ruleIndex >= (uint)candidate.Rules.Count)
                return false;
            CompiledStyleRule originalRule = original.Rules[ruleIndex];
            CompiledStyleRule candidateRule = candidate.Rules[ruleIndex];
            if ((uint)declarationIndex >= (uint)originalRule.Declarations.Count ||
                (uint)declarationIndex >= (uint)candidateRule.Declarations.Count)
                return false;

            CompiledStyleValue[] declarations = candidateRule.Declarations.ToArray();
            declarations[declarationIndex] = declarations[declarationIndex] with
            {
                Value = originalRule.Declarations[declarationIndex].Value
            };
            var rules = candidate.Rules.ToArray();
            rules[ruleIndex] = candidateRule.ContainerWidth is { } containerWidth
                ? CompiledStyleRule.ForContainerWidth(candidateRule.Selector, declarations, containerWidth, candidateRule.DiagnosticSelectorText)
                : candidateRule.ViewportRanges is { } ranges
                    ? CompiledStyleRule.ForViewport(candidateRule.Selector, declarations, ranges, candidateRule.DiagnosticSelectorText)
                    : new CompiledStyleRule(candidateRule.Selector, declarations, candidateRule.DiagnosticSelectorText, candidateRule.MinWidth);
            var normalised = new CompiledUiDescription(candidate.Nodes, rules, candidate.RootNodeIndex, original.SourceMap);
            return SameDescription(original, normalised);
        }

        internal static bool IsSafeCssLiteral(string property, string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsWhiteSpace) || value.Contains("/*", StringComparison.Ordinal) ||
                value.Contains("*/", StringComparison.Ordinal) || value.Contains('!') || value.Contains(';') ||
                value.Contains('{') || value.Contains('}')) return false;

            if (property is "width" or "height")
            {
                if (value is "auto" or "min-content" or "max-content" or "none") return true;
                int numberEnd = 0;
                bool hasDigit = false;
                while (numberEnd < value.Length && (char.IsAsciiDigit(value[numberEnd]) || value[numberEnd] == '.'))
                {
                    hasDigit |= char.IsAsciiDigit(value[numberEnd]);
                    numberEnd++;
                }
                if (!hasDigit) return false;
                string unit = value[numberEnd..];
                return unit is "" or "px" or "%" or "em" or "rem";
            }

            if (property != "color") return false;
            if ((value.Length is 4 or 5 or 7 or 9) && value[0] == '#')
                return value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;
            if (value.All(char.IsAsciiLetter)) return true;
            if (!value.StartsWith("rgb(", StringComparison.Ordinal) || !value.EndsWith(')')) return false;
            string channels = value[4..^1];
            return channels.Count(character => character == ',') == 2 &&
                channels.All(character => char.IsAsciiDigit(character) || character is ',' or '.' or '%');
        }

        internal static bool PathEquals(string left, string right) =>
            string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        internal static int FindCssValueOffset(string source, CompiledUiDescription description, int ruleIndex,
            int declarationIndex, string property)
        {
            CompiledSourceLocation[] locations = description.SourceMap?.Locations.Where(location =>
                location.Kind == CompiledSourceRecordKind.RuleDeclaration && location.OwnerIndex == ruleIndex &&
                location.ItemIndex == declarationIndex).ToArray() ?? [];
            if (locations.Length != 1) throw new InvalidOperationException("The CSS declaration has no unique source location.");
            int keyStart = FindOffsetAtLineColumn(source, locations[0].Line, locations[0].Column);
            int colon = source.IndexOf(':', keyStart);
            if (colon < 0) throw new InvalidOperationException("The CSS declaration value could not be located.");
            string authoredKey = source[keyStart..colon].Trim();
            if (!string.Equals(authoredKey, property, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Only direct CSS longhand declarations can be edited.");
            int valueStart = colon + 1;
            while (valueStart < source.Length && char.IsWhiteSpace(source[valueStart])) valueStart++;
            return valueStart;
        }

        private static int FindOffsetAtLineColumn(string source, int line, int column)
        {
            int[] starts = SourceLineMap.BuildLineStarts(source);
            if (line <= 0 || line > starts.Length || column <= 0)
                throw new InvalidOperationException("The CSS declaration source location is invalid.");
            return Math.Min(source.Length, starts[line - 1] + column - 1);
        }

        internal static (int Length, bool Important) FindCssValueLength(string source, int valueOffset)
        {
            int end = valueOffset;
            while (end < source.Length && source[end] is not (';' or '}' or '\r' or '\n')) end++;
            int trimmedEnd = end;
            while (trimmedEnd > valueOffset && char.IsWhiteSpace(source[trimmedEnd - 1])) trimmedEnd--;
            string value = source[valueOffset..trimmedEnd];
            bool important = value.EndsWith("!important", StringComparison.OrdinalIgnoreCase);
            int valueEnd = important ? value.LastIndexOf("!important", StringComparison.OrdinalIgnoreCase) : value.Length;
            while (valueEnd > 0 && char.IsWhiteSpace(value[valueEnd - 1])) valueEnd--;
            return (valueEnd, important);
        }

        internal static bool HasSimpleCssValueSpan(string source, int valueOffset, out int valueLength, out bool important)
        {
            valueLength = 0;
            important = false;
            int end = valueOffset;
            while (end < source.Length && source[end] is not (';' or '}' or '\r' or '\n'))
            {
                if (source[end] == '/' && end + 1 < source.Length && source[end + 1] == '*') return false;
                end++;
            }
            if (end < source.Length && source[end] is '\r' or '\n') return false;
            (valueLength, important) = FindCssValueLength(source, valueOffset);
            return valueLength > 0;
        }

        internal static bool EffectiveValueMatches(CanvasRenderState state, int index, string property, CompiledStyleValue declaration)
        {
            UiElement element = state.ElementAt(index);
            if (property is "width" or "height")
            {
                StyleProperty<LayoutLength> styleProperty = property == "width" ? LayoutProperties.Width : LayoutProperties.Height;
                return element.TryGetEffectiveStyle(styleProperty, out EffectiveStyle<LayoutLength> effective) &&
                    declaration.Value.Value is LayoutLength expected && effective.Value == expected;
            }
            return property == "color" && element.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> colour) &&
                declaration.Value.Value is RgbaColor expectedColour && colour.Value == expectedColour;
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
        internal HashSet<int> NodesWithImpliedEndTags { get; } = new();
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

        internal bool TryGetLayoutBox(int index, out LayoutBox box)
        {
            if ((uint)index >= (uint)Description.Nodes.Count)
            {
                box = default;
                return false;
            }

            return _canvas.TryGetLayoutBox(ElementAt(index), out box);
        }

        internal UiElement ElementAt(int index) => _document.ElementAt(index);
        internal ApplicationDocument DocumentForDrop => _document;

        internal bool TryGetControlProperties(int index, out CanvasControlProperties properties)
        {
            properties = new CanvasControlProperties { NodeIndex = index };
            if (!HasSourceControl(index)) return false;
            bool hasPlacement = TryGetLayoutBox(index, out LayoutBox layoutBox);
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
            CompiledStyleValue? colour = DesignerSourceEdits.AuthoredInline(Description, index, "color");
            string colourText = colour?.Value.Value is RgbaColor rgba ? FormatColour(rgba) : string.Empty;
            List<CanvasAuthoredEvent> events = ReadAuthoredEvents(_html, Description, index, node);
            properties = new CanvasControlProperties
            {
                NodeIndex = index,
                ControlType = node.Kind,
                Id = node.Id ?? string.Empty,
                Classes = DesignerSourceEdits.ReadAuthoredClassText(_html, Description, index),
                Width = DesignerSourceEdits.InlineDimensionText(Description, index, "width"),
                Height = DesignerSourceEdits.InlineDimensionText(Description, index, "height"),
                Text = text,
                Colour = colourText,
                MeasuredWidth = hasPlacement ? layoutBox.BorderBox.Width : 0,
                MeasuredHeight = hasPlacement ? layoutBox.BorderBox.Height : 0,
                CanEditIdentitySize = !HasPartials,
                CanEditColour = !HasPartials && (colour?.Value.Value is RgbaColor || colour is null),
                HasMeasuredPlacement = hasPlacement,
                Origins = BuildPropertyOrigins(index),
                Events = events,
                EditRestriction = HasPartials
                    ? "Property edits are disabled while the form uses HTML partials."
                    : text is not null || !textSupported ? string.Empty : "Text is not representable by the current source editor."
            };
            return true;
        }

        internal bool HasSourceControl(int index) =>
            (uint)index < (uint)Description.Nodes.Count &&
            _sourceControlIndices.Contains(index) &&
            !PartialNodes.Contains(index);

        private List<CanvasPropertyOrigin> BuildPropertyOrigins(int index)
        {
            var result = new List<CanvasPropertyOrigin>();
            UiElement element = ElementAt(index);
            Add("width", LayoutProperties.Width, FormatLayout);
            Add("height", LayoutProperties.Height, FormatLayout);
            Add("color", StyleProperties.Color, FormatColour);
            return result;

            void Add<T>(string property, StyleProperty<T> styleProperty, Func<T, string> format)
            {
                if (!element.TryGetEffectiveStyle(styleProperty, out EffectiveStyle<T> effective))
                {
                    result.Add(new CanvasPropertyOrigin { Property = property, Origin = "unavailable", Reason = "The runtime has no effective value for this property." });
                    return;
                }

                StyleSource source = effective.Source;
                var origin = new CanvasPropertyOrigin { Property = property, Origin = source.Origin.ToString(), Value = format(effective.Value) };
                if (source.Origin == StyleOrigin.Author && source.RuleOrder >= 0 && source.DeclarationOrder >= 0 &&
                    (uint)source.RuleOrder < (uint)Description.Rules.Count &&
                    (uint)source.DeclarationOrder < (uint)Description.Rules[source.RuleOrder].Declarations.Count)
                {
                    CompiledStyleValue declaration = Description.Rules[source.RuleOrder].Declarations[source.DeclarationOrder];
                    CompiledSourceLocation[] locations = Description.SourceMap?.Locations.Where(location =>
                        location.Kind == CompiledSourceRecordKind.RuleDeclaration && location.OwnerIndex == source.RuleOrder &&
                        location.ItemIndex == source.DeclarationOrder).ToArray() ?? [];
                    if (locations.Length == 1)
                    {
                        CompiledSourceLocation location = locations[0];
                        origin.Path = Path.GetFullPath(location.File);
                        origin.Selector = source.Selector ?? Description.Rules[source.RuleOrder].DiagnosticSelectorText ?? string.Empty;
                        origin.RuleIndex = source.RuleOrder;
                        origin.DeclarationIndex = source.DeclarationOrder;
                        origin.Line = location.Line;
                        origin.Column = location.Column;
                        origin.Important = declaration.Important;
                        bool directTyped = declaration.Key.Equals(property, StringComparison.OrdinalIgnoreCase) &&
                            declaration.DeclarationKind == CompiledStyleDeclarationKind.Typed &&
                            declaration.Keyword == StyleKeyword.Value &&
                            (property == "color" ? declaration.Value.Value is RgbaColor : declaration.Value.Value is LayoutLength);
                        if (directTyped)
                        {
                            RelativeCssInput? input = Inputs.FirstOrDefault(item => VisualStudioCanvasWorker.PathEquals(item.Path, location.File));
                            if (input is not null)
                            {
                                try
                                {
                                    int valueOffset = VisualStudioCanvasWorker.FindCssValueOffset(input.Text, Description, source.RuleOrder, source.DeclarationOrder, declaration.Key);
                                    if (VisualStudioCanvasWorker.HasSimpleCssValueSpan(input.Text, valueOffset, out int length, out bool important) &&
                                        important == declaration.Important)
                                    {
                                        string authoredValue = input.Text.Substring(valueOffset, length).Trim();
                                        if (VisualStudioCanvasWorker.IsSafeCssLiteral(property, authoredValue))
                                        {
                                            origin.Value = authoredValue;
                                            origin.Editable = true;
                                        }
                                    }
                                }
                                catch (InvalidOperationException)
                                {
                                    // Keep provenance visible when its authored span cannot be edited safely.
                                }
                            }
                        }
                        if (!origin.Editable)
                            origin.Reason = "The winning author declaration is not a directly editable linked CSS literal; only simple typed width, height and color declarations can be changed.";
                        else if (declaration.Important)
                            origin.Reason = "This shared !important rule wins over the inline value.";
                        result.Add(origin);
                        return;
                    }
                }

                origin.Reason = source.Origin switch
                {
                    StyleOrigin.Inline => "This value comes from an inline declaration; the Properties editor preserves inline authoring.",
                    StyleOrigin.Inherited => "This value is inherited from an ancestor.",
                    StyleOrigin.Theme => "This value comes from the applied theme.",
                    StyleOrigin.Framework => "This value comes from a framework default.",
                    StyleOrigin.Local => "This value was set locally at runtime.",
                    StyleOrigin.Transition => "This value is currently produced by a transition.",
                    _ => "This value has no directly editable shared CSS declaration."
                };
                result.Add(origin);
            }

            static string FormatLayout(LayoutLength value) => value.Kind switch
            {
                LayoutLengthKind.Pixels => value.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "px",
                LayoutLengthKind.Percentage => value.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "%",
                LayoutLengthKind.Em => value.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "em",
                LayoutLengthKind.Rem => value.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "rem",
                LayoutLengthKind.Auto => "auto",
                LayoutLengthKind.MinContent => "min-content",
                LayoutLengthKind.MaxContent => "max-content",
                LayoutLengthKind.None => "none",
                _ => string.Empty
            };
        }
        private static List<CanvasAuthoredEvent> ReadAuthoredEvents(string source,
            CompiledUiDescription description, int nodeIndex, CompiledNodeDefinition node)
        {
            var events = new List<CanvasAuthoredEvent>();
            IReadOnlyList<string> supportedEvents =
                DesignerSourceEdits.GetVisualStudioAuthoredEvents(source, description, nodeIndex);
            foreach (string supportedEvent in supportedEvents)
            {
                string handlerKey = node.Events.FirstOrDefault(binding => binding.EventKey == supportedEvent)?.HandlerKey ?? string.Empty;
                events.Add(new CanvasAuthoredEvent
                {
                    EventName = supportedEvent,
                    HandlerKey = handlerKey,
                    IsSupported = true
                });
            }
            foreach (CompiledEventBinding binding in node.Events)
            {
                if (supportedEvents.Contains(binding.EventKey, StringComparer.Ordinal)) continue;
                events.Add(new CanvasAuthoredEvent
                {
                    EventName = binding.EventKey,
                    HandlerKey = binding.HandlerKey,
                    IsSupported = false,
                    UnsupportedReason = $"Event '{binding.EventKey}' is not supported by the Visual Studio event editor for kind '{node.Kind}'."
                });
            }
            return events;
        }

        internal List<CanvasSourceControl> BuildSourceControls()
        {
            IReadOnlyDictionary<int, (int StartOffset, int EndOffset)> spans =
                DesignerSourceEdits.ReadSourceSpans(_html, Description, _formPath, NodesWithImpliedEndTags);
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
                string caption = $"<{DesignerFormCompiler.SourceTag(Description, index) ?? node.Kind}>";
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
                        out _, out bool horizontal, out bool reverse)) continue;

                int[] directChildren = model.Nodes[candidateParent].Content.OfType<CompiledContent.Node>()
                    .Select(node => node.Index).ToArray();
                int[] childHits = hits.Where(index => directChildren.Contains(index) &&
                    state.Placements.TryGetValue(state.ElementAt(index), out var childPlacement) &&
                    childPlacement.Bounds.Contains(x, y) && childPlacement.Clip.Contains(x, y)).ToArray();
                if (childHits.Length > 1) return false;
                if (childHits.Length == 0)
                {
                    if (!state.Placements.TryGetValue(actualParent, out var parentPlacement)) return false;
                    if (TryCreateGapDestination(state, model, candidateParent, horizontal, reverse,
                            x, y, out int gapReference, out CanvasDropHint? gapHint))
                    {
                        parentIndex = candidateParent;
                        beforeIndex = gapReference;
                        hint = gapHint;
                        return true;
                    }

                    parentIndex = candidateParent;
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
                    !state.Placements.TryGetValue(state.ElementAt(referenceIndex), out var referencePlacement)) return false;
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

        private static bool TryCreateGapDestination(CanvasRenderState state, CompiledUiDescription model,
            int parentIndex, bool horizontal, bool reverse, double x, double y,
            out int referenceIndex, out CanvasDropHint? hint)
        {
            referenceIndex = -1;
            hint = null;
            if (!TryFindClearSpaceReference(state.DocumentForDrop, model, parentIndex, x, y, horizontal, reverse,
                    state.Placements, out int candidateReference)) return false;
            if (state.PartialNodes.Contains(candidateReference)) return false;
            if (!state.Placements.TryGetValue(state.ElementAt(candidateReference), out var placement)) return false;

            double left = Math.Max(0, Math.Max(placement.Bounds.X, placement.Clip.X));
            double top = Math.Max(0, Math.Max(placement.Bounds.Y, placement.Clip.Y));
            double right = Math.Min(state.Width, Math.Min(placement.Bounds.Right, placement.Clip.Right));
            double bottom = Math.Min(state.Height, Math.Min(placement.Bounds.Bottom, placement.Clip.Bottom));
            if (right <= left || bottom <= top) return false;

            double edge = horizontal
                ? reverse ? right : left
                : reverse ? bottom : top;
            hint = horizontal
                ? new CanvasDropHint { X = edge - 1, Y = top, Width = 2, Height = bottom - top, Kind = "line" }
                : new CanvasDropHint { X = left, Y = edge - 1, Width = right - left, Height = 2, Kind = "line" };
            referenceIndex = candidateReference;
            return true;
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
