using System.Text;

namespace Gubb.Html;

internal sealed class HtmlBindingPlan(string rootId, string modelType, string modelFile, int modelLine, int modelColumn,
    IReadOnlyList<HtmlBindingPlan.Declaration> declarations, IReadOnlyList<HtmlBindingPlan.Partial>? partials = null)
{
    internal string RootId { get; } = rootId;
    internal string ModelType { get; } = modelType;
    internal string ModelFile { get; } = modelFile;
    internal int ModelLine { get; } = modelLine;
    internal int ModelColumn { get; } = modelColumn;
    internal IReadOnlyList<Declaration> Declarations { get; } = Array.AsReadOnly(declarations.ToArray());
    internal IReadOnlyList<Partial> Partials { get; } = Array.AsReadOnly((partials ?? []).ToArray());

    internal sealed record Declaration(string TargetId, string TargetKind, string PropertyName, string Mode,
        string File, int Line, int Column);
    internal sealed record Partial(string RootId, string ModelMember, string ModelType, string ModelFile, int ModelLine, int ModelColumn,
        string SelectorFile, int SelectorLine, int SelectorColumn, IReadOnlyList<Declaration> Declarations);

    internal string GenerateCSharp(string bindingClass)
    {
        (string className, string classNamespace) = GetBindingClassParts(bindingClass);
        string modelTypeName = ModelType.StartsWith("global::", StringComparison.Ordinal) ? ModelType[8..] : ModelType;
        string modelType = "global::" + string.Join('.', modelTypeName.Split('.').Select(EscapeIdentifier));
        var generatedNames = new HashSet<string>(StringComparer.Ordinal) { className };
        string stateName = UniqueName("__GubbBindingLifetime", generatedNames);
        string tableName = UniqueName("__gubbBindingInstances", generatedNames);
        string nearestScopeName = UniqueName("__GubbNearestInstance", generatedNames);
        string ensureTargetName = UniqueName("__GubbEnsureBindingTarget", generatedNames);
        string ensureScopeName = UniqueName("__GubbEnsureBindingScope", generatedNames);
        string isScopeCurrentName = UniqueName("__GubbIsBindingScopeCurrent", generatedNames);
        string setupFlagName = UniqueName("__gubbBindingSetupInProgress", generatedNames);
        string replacementTypeName = UniqueName("ReplacementAttachment", generatedNames);
        string replaceableAttachName = UniqueName("AttachReplaceable", generatedNames);
        string diagnosticsAttachName = UniqueName("AttachWithDiagnostics", generatedNames);
        string diagnosticsReplaceableAttachName = UniqueName("AttachReplaceableWithDiagnostics", generatedNames);
        string attachCoreName = UniqueName("__GubbAttachCore", generatedNames);
        string draftAttachCoreName = UniqueName("__GubbAttachDraftCore", generatedNames);
        static string SafeIdentifier(string value)
        {
            var result = new StringBuilder(value.Length);
            foreach (char character in value) result.Append(IdentifierPart(character) ? character : '_');
            return result.ToString();
        }
        var partialReplaceNames = Partials.Select(partial =>
            (Partial: partial, Method: UniqueName("AttachPartial_" + SafeIdentifier(partial.RootId), generatedNames),
                ReplaceMethod: UniqueName("TryReplacePartial_" + SafeIdentifier(partial.ModelMember), generatedNames),
                Group: "partial:" + partial.RootId)).ToArray();
        static string ControlType(Declaration declaration) => declaration.TargetKind switch
        { "label" => "Label", "textbox" => "TextBox", "textarea" => "TextEditor", "checkbox" => "CheckBox", "slider" => "Slider", "rating" => "Rating", "datepicker" => "DatePicker", _ => throw new InvalidOperationException() };
        static string BindingExpression(Declaration declaration, string target, string model, string ownerCurrent,
            string faultCallback)
        {
            string property = EscapeIdentifier(declaration.PropertyName), name = Literal(declaration.PropertyName);
            string callbackArgument = ", " + faultCallback;
            return declaration.TargetKind switch
            {
                "label" => $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, (t, v) => t.Text = v, {ownerCurrent}{callbackArgument})",
                "textbox" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindTextOwned({target}, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v, {ownerCurrent}{callbackArgument})",
                "textbox" => $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, (t, v) => t.Text = v, {ownerCurrent}{callbackArgument})",
                "checkbox" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindCheckedOwned({target}, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v, {ownerCurrent}{callbackArgument})",
                "checkbox" => $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, (t, v) => {{ if (t.IsChecked != v) t.IsChecked = v; }}, {ownerCurrent}{callbackArgument})",
                "slider" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindTwoWayOwned({target}, global::Gubb.Controls.UiBindingProperties.SliderValue, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v, {ownerCurrent}{callbackArgument})",
                "rating" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindTwoWayOwned({target}, global::Gubb.Controls.UiBindingProperties.RatingValue, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v, {ownerCurrent}{callbackArgument})",
                "textarea" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindTwoWayOwned({target}, global::Gubb.Controls.UiBindingProperties.TextEditorText, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v, {ownerCurrent}{callbackArgument})",
                "textarea" => $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, (t, v) => t.Text = v, {ownerCurrent}{callbackArgument})",
                "datepicker" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindTwoWayOwned({target}, global::Gubb.Controls.UiBindingProperties.DatePickerSelectedDate, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v, {ownerCurrent}{callbackArgument})",
                "datepicker" => $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, (t, v) => t.SelectedDate = v, {ownerCurrent}{callbackArgument})",
                _ => $"global::Gubb.Controls.UiBinding.BindOneWayOwned({target}, {model}, {name}, m => m.{property}, (t, v) => t.Value = v, {ownerCurrent}{callbackArgument})"
            };
        }
        var draftDeclarations = new List<(string ScopeRoot, Declaration Declaration, string Member)>();
        var draftMemberNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (Declaration declaration in Declarations.Where(static declaration =>
                     declaration.TargetKind == "textbox" && declaration.Mode == "two-way"))
            draftDeclarations.Add((RootId, declaration, DraftMember(RootId, declaration.TargetId)));
        foreach (Partial partial in Partials)
        foreach (Declaration declaration in partial.Declarations.Where(static declaration =>
                     declaration.TargetKind == "textbox" && declaration.Mode == "two-way"))
            draftDeclarations.Add((partial.RootId, declaration, DraftMember(partial.RootId, declaration.TargetId)));
        var draftIndexes = draftDeclarations.Select((item, index) => (item.ScopeRoot, item.Declaration.TargetId, index))
            .ToDictionary(static item => (item.ScopeRoot, item.TargetId), static item => item.index);
        string optionsTypeName = UniqueName("DraftOptions", generatedNames);
        string attachmentTypeName = UniqueName("DraftAttachment", generatedNames);
        string DraftMember(string scopeRoot, string targetId)
        {
            string source = scopeRoot == RootId ? targetId : scopeRoot + "_" + targetId;
            var name = new StringBuilder("Draft_");
            foreach (char character in source) name.Append(IdentifierPart(character) ? character : '_');
            return UniqueName(name.ToString(), draftMemberNames);
        }
        var b = new StringBuilder();
        b.AppendLine("#nullable enable");
        if (classNamespace.Length != 0) b.Append("namespace ").Append(classNamespace).AppendLine(";");
        b.AppendLine("internal static class " + className);
        b.AppendLine("{");
        b.Append("    private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::Gubb.Ui.UiInstance, ").Append(stateName).Append("> ").Append(tableName).AppendLine(" = new();");
        b.Append("    internal sealed class ").Append(stateName).AppendLine(" : global::System.IDisposable");
        b.AppendLine("    {");
        b.AppendLine("        private readonly int thread = global::System.Environment.CurrentManagedThreadId;");
        b.AppendLine("        private global::System.Collections.Generic.Dictionary<string, global::System.Collections.Generic.List<global::System.IDisposable>>? groups = new();");
        b.AppendLine("        private readonly global::System.Collections.Generic.List<string> order = new();");
        b.AppendLine("        private readonly global::System.Collections.Generic.List<(string Group, string Name, global::Gubb.Controls.UiTextDraftBinding Draft)> drafts = new();");
        b.AppendLine("        private readonly global::System.Collections.Generic.Dictionary<string, object> partialModels = new();");
        b.Append("        internal ").Append(stateName).AppendLine("(int capacity) { }");
        b.AppendLine("        internal void Add(string group, global::System.IDisposable item, string? draftName = null)");
        b.AppendLine("        {");
        b.AppendLine("            var current = groups;");
        b.AppendLine("            if (current is null) { var retired = new global::System.ObjectDisposedException(GetType().Name); try { item.Dispose(); } catch (global::System.Exception cleanup) { throw new global::System.AggregateException(retired, cleanup); } throw retired; }");
        b.AppendLine("            if (!current.TryGetValue(group, out var owned)) { owned = new(); current.Add(group, owned); order.Add(group); }");
        b.AppendLine("            owned.Add(item);");
        b.AppendLine("            if (draftName is not null && item is global::Gubb.Controls.UiTextDraftBinding draft) drafts.Add((group, draftName, draft));");
        b.AppendLine("        }");
        b.AppendLine("        internal bool HasDirtyDrafts(string? group = null) { foreach (var item in drafts) if ((group is null || item.Group == group) && item.Draft.IsDirty) return true; return false; }");
        b.AppendLine("        internal global::Gubb.Controls.UiTextDraftBinding? GetDraft(string name) { for (int i = drafts.Count - 1; i >= 0; i--) if (drafts[i].Name == name) return drafts[i].Draft; return null; }");
        b.AppendLine("        internal void SetPartial(string group, object model) => partialModels[group] = model;");
        b.AppendLine("        internal object? GetPartial(string group) => partialModels.TryGetValue(group, out var model) ? model : null;");
        b.AppendLine("        internal bool HasGroup(string group) => groups is { } current && current.ContainsKey(group);");
        b.AppendLine("        internal bool IsActive => groups is not null;");
        b.AppendLine("        internal void RetireAll()");
        b.AppendLine("        {");
        b.AppendLine("            if (global::System.Environment.CurrentManagedThreadId != thread) throw new global::System.InvalidOperationException(\"Binding disposal must run on its creating thread.\");");
        b.AppendLine("            var current = groups; if (current is null) return; drafts.Clear(); partialModels.Clear(); if (current.Count == 0) { order.Clear(); return; } groups = new(); var retiredOrder = new global::System.Collections.Generic.List<string>(order); order.Clear();");
        b.AppendLine("            global::System.Collections.Generic.List<global::System.Exception>? errors = null;");
        b.AppendLine("            for (int g = retiredOrder.Count - 1; g >= 0; g--) if (current.TryGetValue(retiredOrder[g], out var group)) for (int i = group.Count - 1; i >= 0; i--) try { group[i].Dispose(); } catch (global::System.Exception e) { (errors ??= new()).Add(e); }");
        b.AppendLine("            if (errors is { Count: 1 }) global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();");
        b.AppendLine("            if (errors is { Count: > 1 }) throw new global::System.AggregateException(errors);");
        b.AppendLine("        }");
        b.AppendLine("        internal void RemoveGroup(string group)");
        b.AppendLine("        {");
        b.AppendLine("            if (global::System.Environment.CurrentManagedThreadId != thread) throw new global::System.InvalidOperationException(\"Binding disposal must run on its creating thread.\");");
        b.AppendLine("            var current = groups; if (current is null || !current.Remove(group, out var owned)) return;");
        b.AppendLine("            order.Remove(group); drafts.RemoveAll(item => item.Group == group); partialModels.Remove(group);");
        b.AppendLine("            global::System.Collections.Generic.List<global::System.Exception>? errors = null;");
        b.AppendLine("            for (int i = owned.Count - 1; i >= 0; i--) try { owned[i].Dispose(); } catch (global::System.Exception e) { (errors ??= new()).Add(e); }");
        b.AppendLine("            if (errors is { Count: 1 }) global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();");
        b.AppendLine("            if (errors is { Count: > 1 }) throw new global::System.AggregateException(errors);");
        b.AppendLine("        }");
        b.AppendLine("        public void Dispose()");
        b.AppendLine("        {");
        b.AppendLine("            if (global::System.Environment.CurrentManagedThreadId != thread) throw new global::System.InvalidOperationException(\"Binding disposal must run on its creating thread.\");");
        b.AppendLine("            var owned = groups; if (owned is null) return; groups = null; drafts.Clear(); partialModels.Clear(); var form = owner; owner = null;");
        b.AppendLine("            global::System.Collections.Generic.List<global::System.Exception>? errors = null;");
        b.AppendLine("            try { for (int g = order.Count - 1; g >= 0; g--) if (owned.TryGetValue(order[g], out var group)) for (int i = group.Count - 1; i >= 0; i--) try { group[i].Dispose(); } catch (global::System.Exception e) { (errors ??= new()).Add(e); } }");
        b.Append("            finally { if (form is not null) ").Append(tableName).AppendLine(".Remove(form); }");
        b.AppendLine("            if (errors is { Count: 1 }) global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();");
            b.AppendLine("            if (errors is { Count: > 1 }) throw new global::System.AggregateException(errors);");
        b.AppendLine("        }");
        b.AppendLine("        internal global::Gubb.Ui.UiInstance? owner;");
        b.AppendLine("    }");
        if (draftDeclarations.Count != 0)
        {
            b.Append("    internal sealed class ").Append(optionsTypeName).AppendLine();
            b.AppendLine("    {");
            foreach (var draft in draftDeclarations)
                b.Append("        internal global::Gubb.Controls.UiTextDraftPolicy? ").Append(draft.Member).AppendLine(" { get; init; }");
            b.AppendLine("    }");
            b.Append("    internal sealed class ").Append(attachmentTypeName).AppendLine(" : global::System.IDisposable");
            b.AppendLine("    {");
            b.Append("        private readonly ").Append(stateName).AppendLine(" state;");
            b.Append("        internal ").Append(attachmentTypeName).Append('(').Append(stateName).Append(" state");
            for (int i = 0; i < draftDeclarations.Count; i++)
                b.Append(", global::Gubb.Controls.UiTextDraftBinding? draft_").Append(i);
            b.AppendLine(")");
            b.AppendLine("        {");
            b.AppendLine("            this.state = state;");
            for (int i = 0; i < draftDeclarations.Count; i++)
                b.Append("            ").Append(draftDeclarations[i].Member).Append(" = draft_").Append(i).AppendLine(";");
            b.AppendLine("        }");
            for (int i = 0; i < draftDeclarations.Count; i++)
                b.Append("        internal global::Gubb.Controls.UiTextDraftBinding? ").Append(draftDeclarations[i].Member).AppendLine(" { get; }");
            b.Append("        internal ").Append(stateName).AppendLine(" Lifetime => state;");
            b.AppendLine("        public void Dispose() => state.Dispose();");
            b.AppendLine("    }");
        }
        b.Append("    internal sealed class ").Append(replacementTypeName).AppendLine(" : global::System.IDisposable");
        b.AppendLine("    {");
        b.AppendLine("        private readonly int thread = global::System.Environment.CurrentManagedThreadId;");
        b.AppendLine("        private global::Gubb.Ui.UiInstance? form;");
        b.Append("        private ").Append(stateName).AppendLine("? lifetime;");
        b.AppendLine("        private global::System.Action<global::Gubb.Controls.UiBindingFault>? faultCallback;");
        if (draftDeclarations.Count != 0) b.Append("        private ").Append(optionsTypeName).AppendLine("? options;");
        b.AppendLine("        private long generation;");
        b.AppendLine("        private readonly global::System.Collections.Generic.Dictionary<string, long> scopeGenerations = new();");
        b.AppendLine("        private bool disposed, replacing;");
        b.Append("        internal ").Append(replacementTypeName).Append("(global::Gubb.Ui.UiInstance form, ").Append(stateName).Append("? lifetime");
        if (draftDeclarations.Count != 0) b.Append(", ").Append(optionsTypeName).Append("? options");
        b.Append(", global::System.Action<global::Gubb.Controls.UiBindingFault>? faultCallback = null");
        b.AppendLine(")");
        b.AppendLine("        {");
        b.AppendLine("            this.form = form; this.lifetime = lifetime; this.faultCallback = faultCallback;");
        if (draftDeclarations.Count != 0) b.AppendLine("            this.options = options;");
        b.AppendLine("        }");
        b.AppendLine("        private void VerifyThread() { if (global::System.Environment.CurrentManagedThreadId != thread) throw new global::System.InvalidOperationException(\"A binding attachment can only be accessed from its creating UI thread.\"); }");
        b.AppendLine("        private void VerifyUsable() { VerifyThread(); if (disposed || form is null) throw new global::System.ObjectDisposedException(GetType().Name); }");
        b.AppendLine("        internal bool IsCurrent(long value) => !disposed && value == generation && form is not null;");
        b.AppendLine("        internal void EnsureCurrent(long value) { if (!IsCurrent(value)) throw new global::System.ObjectDisposedException(GetType().Name); }");
        b.AppendLine("        internal long ScopeGeneration(string group) => scopeGenerations.TryGetValue(group, out long value) ? value : 0;");
        b.AppendLine("        private void SetScopeGeneration(string group, long value) => scopeGenerations[group] = value;");
        b.AppendLine("        internal bool IsCurrent(long rootGeneration, string group, long scopeGeneration) => IsCurrent(rootGeneration) && ScopeGeneration(group) == scopeGeneration;");
        b.AppendLine("        internal void EnsureCurrent(long rootGeneration, string group, long scopeGeneration) { if (!IsCurrent(rootGeneration, group, scopeGeneration)) throw new global::System.ObjectDisposedException(GetType().Name); }");
        b.Append("        internal void SetLifetime(").Append(stateName).AppendLine(" value, long expected) { EnsureCurrent(expected); lifetime = value; }");
        b.Append("        internal ").Append(stateName).Append("? GetLifetimeForAttach(long expected) { EnsureCurrent(expected); return lifetime; }").AppendLine();
        b.AppendLine("        public bool TryReplaceModel(" + modelType + " replacement)");
        b.AppendLine("        {");
        b.AppendLine("            VerifyUsable(); global::System.ArgumentNullException.ThrowIfNull(replacement); if (replacing) return false;");
        b.AppendLine("            if (lifetime is { } current && current.HasDirtyDrafts()) return false;");
        b.AppendLine("            long reserved = unchecked(++generation); replacing = true; var old = lifetime;");
        b.AppendLine("            try");
        b.AppendLine("            {");
        b.AppendLine("                old?.RetireAll(); EnsureCurrent(reserved);");
        if (draftDeclarations.Count == 0)
        {
            b.Append("                var attached = ").Append(className).Append('.').Append(attachCoreName).AppendLine("(form!, replacement, this, reserved, faultCallback);");
            b.AppendLine("                if (!IsCurrent(reserved)) { attached.Dispose(); EnsureCurrent(reserved); }");
        }
        else
        {
            b.AppendLine("                if (options is null)");
            b.AppendLine("                {");
            b.Append("                    var attached = ").Append(className).Append('.').Append(attachCoreName).AppendLine("(form!, replacement, this, reserved, faultCallback);");
            b.AppendLine("                    if (!IsCurrent(reserved)) { attached.Dispose(); EnsureCurrent(reserved); }");
            b.AppendLine("                }");
            b.AppendLine("                else");
            b.AppendLine("                {");
            b.Append("                    var attached = ").Append(className).Append('.').Append(draftAttachCoreName).AppendLine("(form!, replacement, options, this, reserved, faultCallback);");
            b.AppendLine("                    if (!IsCurrent(reserved)) { attached.Dispose(); EnsureCurrent(reserved); }");
            b.AppendLine("                }");
            b.AppendLine("                EnsureCurrent(reserved); if (lifetime is null) throw new global::System.InvalidOperationException(\"Generated binding lifetime was not established.\");");
        }
        b.AppendLine("                return true;");
        b.AppendLine("            }");
        b.AppendLine("            catch { if (lifetime is { IsActive: false }) lifetime = null; throw; }");
        b.AppendLine("            finally { if (generation == reserved) replacing = false; }");
        b.AppendLine("        }");
        foreach (var item in partialReplaceNames)
        {
            string partialTypeName = item.Partial.ModelType.StartsWith("global::", StringComparison.Ordinal) ? item.Partial.ModelType[8..] : item.Partial.ModelType;
            string partialType = "global::" + string.Join('.', partialTypeName.Split('.').Select(EscapeIdentifier));
            b.Append("        internal bool ").Append(item.ReplaceMethod).Append('(').Append(partialType).AppendLine(" replacement)");
            b.AppendLine("        {");
            b.AppendLine("            VerifyUsable(); global::System.ArgumentNullException.ThrowIfNull(replacement); if (replacing) return false;");
            b.Append("            const string group = ").Append(Literal(item.Group)).AppendLine(";");
            b.Append("            var current = lifetime; var owner = form!; if (current is null) return false; if (current.HasGroup(group) && global::System.Object.ReferenceEquals(current.GetPartial(group), replacement)) return true; if (current.HasDirtyDrafts(group)) return false;").AppendLine();
            b.AppendLine("            long rootGeneration = generation; long reserved = unchecked(ScopeGeneration(group) + 1); SetScopeGeneration(group, reserved); replacing = true;");
            b.AppendLine("            try");
            b.AppendLine("            {");
            b.AppendLine("                current.RemoveGroup(group); EnsureCurrent(rootGeneration, group, reserved);");
            b.Append("                ").Append(className).Append('.').Append(item.Method).Append("(current, owner, replacement, ");
            if (draftDeclarations.Count != 0) b.Append("options"); else b.Append("null");
            b.Append(", this, rootGeneration, reserved, faultCallback); current.SetPartial(group, replacement); EnsureCurrent(rootGeneration, group, reserved); return true;").AppendLine();
            b.AppendLine("            }");
            b.AppendLine("            catch (global::System.Exception setup)");
            b.AppendLine("            {");
            b.AppendLine("                try { current.RemoveGroup(group); } catch (global::System.Exception cleanup) { throw new global::System.AggregateException(setup, cleanup); } throw;");
            b.AppendLine("            }");
            b.AppendLine("            finally { if (generation == rootGeneration) replacing = false; }");
            b.AppendLine("        }");
        }
        for (int i = 0; i < draftDeclarations.Count; i++)
            b.Append("        internal global::Gubb.Controls.UiTextDraftBinding? ").Append(draftDeclarations[i].Member).Append(" => lifetime?.GetDraft(").Append(Literal(draftDeclarations[i].Member)).AppendLine(");");
        b.AppendLine("        public void Dispose() { VerifyThread(); if (disposed) return; disposed = true; unchecked { generation++; } form = null; faultCallback = null; var current = lifetime; lifetime = null; current?.Dispose(); }");
        b.AppendLine("    }");
        AppendAttachMethod(withDraftOptions: false);
        if (draftDeclarations.Count != 0) AppendAttachMethod(withDraftOptions: true);
        b.Append("    internal static ").Append(replacementTypeName).Append(' ').Append(replaceableAttachName)
            .Append("(global::Gubb.Ui.UiInstance form, ").Append(modelType).AppendLine(" model)");
        b.AppendLine("    {");
        b.Append("        var owner = new ").Append(replacementTypeName).Append("(form, null");
        if (draftDeclarations.Count != 0) b.Append(", null");
        b.AppendLine(");");
        b.AppendLine("        try");
        b.AppendLine("        {");
        b.Append("            ").Append(attachCoreName).AppendLine("(form, model, owner, 0); return owner;");
        b.AppendLine("        }");
        b.AppendLine("        catch (global::System.Exception setup) { try { owner.Dispose(); } catch (global::System.Exception cleanup) { throw new global::System.AggregateException(setup, cleanup); } throw; }");
        b.AppendLine("    }");
        b.Append("    internal static ").Append(replacementTypeName).Append(' ').Append(diagnosticsReplaceableAttachName).Append("(global::Gubb.Ui.UiInstance form, ")
            .Append(modelType).AppendLine(" model, global::System.Action<global::Gubb.Controls.UiBindingFault> onFault)");
        b.AppendLine("    {");
        b.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(onFault);");
        b.Append("        var owner = new ").Append(replacementTypeName).Append("(form, null");
        if (draftDeclarations.Count != 0) b.Append(", null");
        b.AppendLine(", onFault);");
        b.AppendLine("        try");
        b.AppendLine("        {");
        b.Append("            ").Append(attachCoreName).AppendLine("(form, model, owner, 0, onFault); return owner;");
        b.AppendLine("        }");
        b.AppendLine("        catch (global::System.Exception setup) { try { owner.Dispose(); } catch (global::System.Exception cleanup) { throw new global::System.AggregateException(setup, cleanup); } throw; }");
        b.AppendLine("    }");
        if (draftDeclarations.Count != 0)
        {
            b.Append("    internal static ").Append(replacementTypeName).Append(' ').Append(replaceableAttachName)
                .Append("(global::Gubb.Ui.UiInstance form, ").Append(modelType).Append(" model, ").Append(optionsTypeName).AppendLine(" options)");
            b.AppendLine("    {");
            b.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(options);");
            b.Append("        var owner = new ").Append(replacementTypeName).AppendLine("(form, null, options);");
            b.AppendLine("        try");
            b.AppendLine("        {");
            b.Append("            ").Append(draftAttachCoreName).AppendLine("(form, model, options, owner, 0); return owner;");
            b.AppendLine("        }");
            b.AppendLine("        catch (global::System.Exception setup) { try { owner.Dispose(); } catch (global::System.Exception cleanup) { throw new global::System.AggregateException(setup, cleanup); } throw; }");
            b.AppendLine("    }");
            b.Append("    internal static ").Append(replacementTypeName).Append(' ').Append(diagnosticsReplaceableAttachName).Append("(global::Gubb.Ui.UiInstance form, ")
                .Append(modelType).Append(" model, ").Append(optionsTypeName).AppendLine(" options, global::System.Action<global::Gubb.Controls.UiBindingFault> onFault)");
            b.AppendLine("    {");
            b.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(options); global::System.ArgumentNullException.ThrowIfNull(onFault);");
            b.Append("        var owner = new ").Append(replacementTypeName).AppendLine("(form, null, options, onFault);");
            b.AppendLine("        try");
            b.AppendLine("        {");
            b.Append("            ").Append(draftAttachCoreName).AppendLine("(form, model, options, owner, 0, onFault); return owner;");
            b.AppendLine("        }");
            b.AppendLine("        catch (global::System.Exception setup) { try { owner.Dispose(); } catch (global::System.Exception cleanup) { throw new global::System.AggregateException(setup, cleanup); } throw; }");
            b.AppendLine("    }");
        }
        foreach (var item in partialReplaceNames) AppendPartialAttachMethod(item.Partial, item.Method, item.Group);
        b.Append("    private static void ").Append(ensureTargetName).AppendLine("<T>(global::Gubb.Ui.UiInstance scope, T target, global::Gubb.Ui.GeneratedBindingCapture capture, string id) where T : global::Gubb.Ui.UiElement");
        b.AppendLine("    {");
        b.AppendLine("        if (!capture.IsCurrent(scope, target)) throw new global::System.InvalidOperationException(\"Binding target '\" + id + \"' is no longer the captured target in the prepared form.\");");
        b.AppendLine("    }");
        if (Partials.Count != 0)
        {
            b.Append("    private static bool ").Append(isScopeCurrentName).AppendLine("(global::Gubb.Ui.UiInstance form, global::System.Collections.Generic.IReadOnlyList<global::Gubb.Ui.UiInstance> scopes, global::Gubb.Ui.GeneratedBindingCapture capture)");
            b.AppendLine("    {");
            b.Append("        return scopes.Count == 1 && global::System.Object.ReferenceEquals(").Append(nearestScopeName).AppendLine("(scopes[0]), form) && capture.IsCurrent(form, scopes[0]);");
            b.AppendLine("    }");
            b.Append("    private static void ").Append(ensureScopeName).AppendLine("(global::Gubb.Ui.UiInstance form, global::System.Collections.Generic.IReadOnlyList<global::Gubb.Ui.UiInstance> scopes, global::Gubb.Ui.GeneratedBindingCapture capture, string id)");
            b.AppendLine("    {");
            b.Append("        if (!").Append(isScopeCurrentName).AppendLine("(form, scopes, capture))");
            b.AppendLine("            throw new global::System.InvalidOperationException(\"Partial binding scope '\" + id + \"' is no longer the captured scope in the prepared form.\");");
            b.AppendLine("    }");
            b.Append("    private static global::Gubb.Ui.UiInstance? ").Append(nearestScopeName).AppendLine("(global::Gubb.Ui.UiInstance scope)");
            b.AppendLine("    {");
            b.AppendLine("        for (global::Gubb.Ui.UiNode? node = scope.Parent; node is not null; node = node.Parent) if (node is global::Gubb.Ui.UiInstance instance) return instance;");
            b.AppendLine("        return null;");
            b.AppendLine("    }");
        }
        void AppendPropertyStatement(Declaration declaration, string statement)
        {
            // Map both generated lambdas to the authored binding, including the setter on two-way bindings.
            AppendLineDirective(b, declaration.Line, declaration.Column, declaration.Column + declaration.PropertyName.Length,
                declaration.File, statement.Length);
            b.AppendLine(statement);
            b.AppendLine("            #line default");
        }

        void AppendAttachMethod(bool withDraftOptions)
        {
            AppendLineDirective(b, ModelLine, ModelColumn, ModelColumn + Math.Max(1, ModelType.Length), ModelFile);
            b.Append("    internal static ");
            b.Append(withDraftOptions ? attachmentTypeName : "global::System.IDisposable");
            b.Append(" Attach(global::Gubb.Ui.UiInstance form, ").Append(modelType).Append(" model");
            if (withDraftOptions) b.Append(", ").Append(optionsTypeName).Append(" options");
            b.AppendLine(")");
            b.AppendLine("    #line default");
            b.AppendLine("    {");
            b.Append("        return ").Append(withDraftOptions ? draftAttachCoreName : attachCoreName).Append("(form, model");
            if (withDraftOptions) b.Append(", options");
            b.AppendLine(", null, 0);");
            b.AppendLine("    }");
            b.Append("    internal static ").Append(withDraftOptions ? attachmentTypeName : "global::System.IDisposable")
                .Append(' ').Append(diagnosticsAttachName).Append("(global::Gubb.Ui.UiInstance form, ").Append(modelType).Append(" model");
            if (withDraftOptions) b.Append(", ").Append(optionsTypeName).Append(" options");
            b.AppendLine(", global::System.Action<global::Gubb.Controls.UiBindingFault> onFault)");
            b.AppendLine("    {");
            b.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(onFault);");
            b.Append("        return ").Append(withDraftOptions ? draftAttachCoreName : attachCoreName).Append("(form, model");
            if (withDraftOptions) b.Append(", options");
            b.AppendLine(", null, 0, onFault);");
            b.AppendLine("    }");
            b.Append("    private static ").Append(withDraftOptions ? attachmentTypeName : "global::System.IDisposable");
            b.Append(' ').Append(withDraftOptions ? draftAttachCoreName : attachCoreName).Append("(global::Gubb.Ui.UiInstance form, ").Append(modelType).Append(" model");
            if (withDraftOptions) b.Append(", ").Append(optionsTypeName).Append(" options");
            b.Append(", ").Append(replacementTypeName).AppendLine("? owner, long generation, global::System.Action<global::Gubb.Controls.UiBindingFault>? onFault = null)");
            b.AppendLine("    {");
            b.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(form); global::System.ArgumentNullException.ThrowIfNull(model);");
            if (withDraftOptions) b.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(options);");
            b.Append("        if (form.Id != ").Append(Literal(RootId)).AppendLine(") throw new global::System.ArgumentException(\"The form root ID does not match this binding plan.\", nameof(form));");
            b.AppendLine("        owner?.EnsureCurrent(generation);");
            b.Append("        if (owner is null && ").Append(tableName).AppendLine(".TryGetValue(form, out _)) throw new global::System.InvalidOperationException(\"Bindings are already attached to this form.\");");
            b.Append("        var state = owner?.GetLifetimeForAttach(generation); bool createdLifetime = state is null; state ??= new ").Append(stateName).Append('(').Append(Declarations.Count + Partials.Sum(partial => partial.Declarations.Count)).AppendLine(") { owner = form };");
            b.Append("        if (owner is null || createdLifetime) ").Append(tableName).AppendLine(".Add(form, state);");
            b.AppendLine("        owner?.SetLifetime(state, generation);");
            b.Append("        bool ").Append(setupFlagName).AppendLine(" = true;");
            b.AppendLine("        try");
            b.AppendLine("        {");
            for (int i = 0; i < Declarations.Count; i++)
            {
                Declaration declaration = Declarations[i];
                b.Append("            var target_").Append(i).Append(" = form.Find<global::Gubb.Controls.").Append(ControlType(declaration)).Append(">(").Append(Literal(declaration.TargetId)).AppendLine(") ?? throw new global::System.InvalidOperationException(\"Expected binding target is missing or has the wrong type.\");");
            }
            for (int i = 0; i < Declarations.Count; i++)
            {
                Declaration declaration = Declarations[i];
                b.Append("            var targetCapture_").Append(i).Append(" = global::Gubb.Ui.GeneratedBindingCapture.Capture(form, target_").Append(i).Append(", ").Append(Literal(declaration.TargetId)).AppendLine(");");
            }
            for (int p = 0; p < Partials.Count; p++)
            {
                Partial partial = Partials[p];
                b.Append("            var scopes_").Append(p).Append(" = form.FindAll<global::Gubb.Ui.UiInstance>(").Append(Literal(partial.RootId)).AppendLine(");");
                b.Append("            if (scopes_").Append(p).Append(".Count != 1 || !global::System.Object.ReferenceEquals(").Append(nearestScopeName).Append("(scopes_").Append(p).AppendLine("[0]), form)) throw new global::System.InvalidOperationException(\"Expected partial binding scope is missing, duplicated, or outside this form.\");");
                b.Append("            var scopeCapture_").Append(p).Append(" = global::Gubb.Ui.GeneratedBindingCapture.Capture(form, scopes_").Append(p).Append("[0], ").Append(Literal(partial.RootId)).AppendLine(");");
                for (int i = 0; i < partial.Declarations.Count; i++)
                {
                    Declaration declaration = partial.Declarations[i];
                    string target = "partialTarget_" + p + "_" + i;
                    b.Append("            var ").Append(target).Append(" = scopes_").Append(p).Append("[0].Find<global::Gubb.Controls.").Append(ControlType(declaration)).Append(">(").Append(Literal(declaration.TargetId)).AppendLine(") ?? throw new global::System.InvalidOperationException(\"Expected partial binding target is missing or has the wrong type.\");");
                    b.Append("            var partialTargetCapture_").Append(p).Append('_').Append(i).Append(" = global::Gubb.Ui.GeneratedBindingCapture.Capture(scopes_").Append(p).Append("[0], ").Append(target).Append(", ").Append(Literal(declaration.TargetId)).AppendLine(");");
                }
            }
            for (int p = 0; p < Partials.Count; p++)
            {
                Partial partial = Partials[p];
                b.Append("            ").Append(ensureScopeName).Append("(form, scopes_").Append(p).Append(", scopeCapture_").Append(p).Append(", ").Append(Literal(partial.RootId)).AppendLine(");");
                string childModelType = partial.ModelType.StartsWith("global::", StringComparison.Ordinal) ? partial.ModelType[8..] : partial.ModelType;
                string qualifiedChildModelType = "global::" + string.Join('.', childModelType.Split('.').Select(EscapeIdentifier));
                b.AppendLine("        #line default");
                AppendLineDirective(b, partial.ModelLine, partial.ModelColumn, partial.ModelColumn + Math.Max(1, partial.ModelType.Length), partial.ModelFile);
                b.Append("            ").Append(qualifiedChildModelType).Append(" model_").Append(p).AppendLine(";");
                b.AppendLine("        #line default");
                AppendLineDirective(b, partial.SelectorLine, partial.SelectorColumn, partial.SelectorColumn + Math.Max(1, partial.ModelMember.Length), partial.SelectorFile);
                b.Append("            model_").Append(p).Append(" = model.").Append(EscapeIdentifier(partial.ModelMember)).AppendLine(" ?? throw new global::System.InvalidOperationException(\"Selected partial model is null.\");");
                b.AppendLine("        #line default");
                b.AppendLine("            owner?.EnsureCurrent(generation);");
                b.Append("            ").Append(ensureScopeName).Append("(form, scopes_").Append(p).Append(", scopeCapture_").Append(p).Append(", ").Append(Literal(partial.RootId)).AppendLine(");");
                b.Append("            state.SetPartial(").Append(Literal("partial:" + partial.RootId)).Append(", model_").Append(p).AppendLine(");");
            }

            void AppendBinding(Declaration declaration, string scopeRoot, string target, string model, string scopeExpression,
                string targetCapture, string? scopeValidation, string scopeCurrentExpression, string group)
            {
                if (scopeValidation is not null) b.Append("            ").AppendLine(scopeValidation);
                b.Append("            ").Append(ensureTargetName).Append("(").Append(scopeExpression).Append(", ").Append(target).Append(", ").Append(targetCapture).Append(", ").Append(Literal(declaration.TargetId)).AppendLine(");");
                string scopeGeneration = "scopeGeneration_" + SafeIdentifier(target);
                string ownerCurrent = "() => owner is null || (owner.IsCurrent(generation, " + Literal(group) + ", " + scopeGeneration + ") && (!" + setupFlagName + " || (" + scopeCurrentExpression + ")))";
                b.Append("            long ").Append(scopeGeneration).Append(" = owner is null ? 0 : owner.ScopeGeneration(").Append(Literal(group)).AppendLine(");");
                if (withDraftOptions && draftIndexes.TryGetValue((scopeRoot, declaration.TargetId), out int draftIndex))
                {
                    string draftVar = "draft_" + draftIndex;
                    string policyVar = "draftPolicy_" + draftIndex;
                    string property = EscapeIdentifier(declaration.PropertyName);
                    string policyMember = draftDeclarations[draftIndex].Member;
                    b.Append("            global::Gubb.Controls.UiTextDraftBinding? ").Append(draftVar).Append(" = null;");
                    b.Append(" if (options.").Append(policyMember).Append(" is { } ").Append(policyVar).AppendLine(")");
                    b.AppendLine("            {");
                    AppendPropertyStatement(declaration,
                        $"                {draftVar} = global::Gubb.Controls.UiBinding.BindDraftTextOwned({target}, {model}, {Literal(declaration.PropertyName)}, m => m.{property}, (m, v) => m.{property} = v, {policyVar}, {ownerCurrent}, onFault);");
                    b.AppendLine("            }");
                    b.Append("            if (").Append(draftVar).Append(" is not null) state.Add(").Append(Literal(group)).Append(", ").Append(draftVar).Append(", ").Append(Literal(policyMember)).AppendLine(");");
                    b.AppendLine("            else");
                }
                string expression = BindingExpression(declaration, target, model, ownerCurrent, "onFault");
                AppendPropertyStatement(declaration, $"            state.Add({Literal(group)}, {expression});");
                b.AppendLine("            owner?.EnsureCurrent(generation);");
                b.Append("            ").Append(ensureTargetName).Append("(").Append(scopeExpression).Append(", ").Append(target).Append(", ").Append(targetCapture).Append(", ").Append(Literal(declaration.TargetId)).AppendLine(");");
                if (scopeValidation is not null) b.Append("            ").AppendLine(scopeValidation);
            }

            for (int i = 0; i < Declarations.Count; i++)
                AppendBinding(Declarations[i], RootId, "target_" + i, "model", "form", "targetCapture_" + i, null,
                    "targetCapture_" + i + ".IsCurrent(form, target_" + i + ")", "root");
            for (int p = 0; p < Partials.Count; p++)
            for (int i = 0; i < Partials[p].Declarations.Count; i++)
                AppendBinding(Partials[p].Declarations[i], Partials[p].RootId, "partialTarget_" + p + "_" + i,
                    "model_" + p, $"scopes_{p}[0]", "partialTargetCapture_" + p + "_" + i,
                    $"{ensureScopeName}(form, scopes_{p}, scopeCapture_{p}, {Literal(Partials[p].RootId)});",
                    $"{isScopeCurrentName}(form, scopes_{p}, scopeCapture_{p}) && partialTargetCapture_{p}_{i}.IsCurrent(scopes_{p}[0], partialTarget_{p}_{i})",
                    "partial:" + Partials[p].RootId);

            for (int i = 0; i < Declarations.Count; i++)
                b.Append("            ").Append(ensureTargetName).Append("(form, target_").Append(i).Append(", targetCapture_").Append(i).Append(", ").Append(Literal(Declarations[i].TargetId)).AppendLine(");");
            for (int p = 0; p < Partials.Count; p++)
            {
                Partial partial = Partials[p];
                b.Append("            ").Append(ensureScopeName).Append("(form, scopes_").Append(p).Append(", scopeCapture_").Append(p).Append(", ").Append(Literal(partial.RootId)).AppendLine(");");
                for (int i = 0; i < partial.Declarations.Count; i++)
                    b.Append("            ").Append(ensureTargetName).Append("(scopes_").Append(p).Append("[0], partialTarget_").Append(p).Append('_').Append(i).Append(", partialTargetCapture_").Append(p).Append('_').Append(i).Append(", ").Append(Literal(partial.Declarations[i].TargetId)).AppendLine(");");
            }
            b.AppendLine("            owner?.EnsureCurrent(generation);");

            if (withDraftOptions)
            {
                b.Append("            return new ").Append(attachmentTypeName).Append("(state");
                for (int i = 0; i < draftDeclarations.Count; i++) b.Append(", draft_").Append(i);
                b.AppendLine(");");
            }
            else b.AppendLine("            return state;");
            b.AppendLine("        }");
            b.AppendLine("        catch (global::System.Exception setup)");
            b.AppendLine("        {");
            b.AppendLine("            try { if (owner is null) state.Dispose(); else state.RetireAll(); } catch (global::System.Exception cleanup) { throw new global::System.AggregateException(setup, cleanup); }");
            b.AppendLine("            throw;");
            b.AppendLine("        }");
            b.Append("        finally { ").Append(setupFlagName).AppendLine(" = false; }");
            b.AppendLine("    }");
        }
        void AppendPartialAttachMethod(Partial partial, string methodName, string group)
        {
            string partialTypeName = partial.ModelType.StartsWith("global::", StringComparison.Ordinal) ? partial.ModelType[8..] : partial.ModelType;
            string partialType = "global::" + string.Join('.', partialTypeName.Split('.').Select(EscapeIdentifier));
            b.Append("    private static void ").Append(methodName).Append("(").Append(stateName)
                .Append(" state, global::Gubb.Ui.UiInstance form, ").Append(partialType).Append(" model, ");
            if (draftDeclarations.Count != 0) b.Append(optionsTypeName).Append("? options, "); else b.Append("object? options, ");
            b.Append(replacementTypeName).AppendLine(" owner, long generation, long scopeGeneration, global::System.Action<global::Gubb.Controls.UiBindingFault>? onFault)");
            b.AppendLine("    {");
            b.Append("        owner.EnsureCurrent(generation, ").Append(Literal(group)).AppendLine(", scopeGeneration); global::System.ArgumentNullException.ThrowIfNull(form); global::System.ArgumentNullException.ThrowIfNull(model);");
            b.Append("        if (form.Id != ").Append(Literal(RootId)).AppendLine(" || form.IsDisposed) throw new global::System.InvalidOperationException(\"The prepared form root is no longer available.\");");
            b.Append("        bool ").Append(setupFlagName).AppendLine(" = true;");
            b.AppendLine("        try");
            b.AppendLine("        {");
            b.Append("            var scopes = form.FindAll<global::Gubb.Ui.UiInstance>(").Append(Literal(partial.RootId)).AppendLine(");");
            b.Append("            if (scopes.Count != 1 || !global::System.Object.ReferenceEquals(").Append(nearestScopeName).AppendLine("(scopes[0]), form)) throw new global::System.InvalidOperationException(\"Expected partial binding scope is missing, duplicated, or outside this form.\");");
            b.Append("            var scope = scopes[0]; var scopeCapture = global::Gubb.Ui.GeneratedBindingCapture.Capture(form, scope, ").Append(Literal(partial.RootId)).AppendLine(");");
            for (int i = 0; i < partial.Declarations.Count; i++)
            {
                Declaration declaration = partial.Declarations[i];
                string target = "target_" + i;
                string capture = "targetCapture_" + i;
                b.Append("            var ").Append(target).Append(" = scope.Find<global::Gubb.Controls.").Append(ControlType(declaration)).Append(">(").Append(Literal(declaration.TargetId)).AppendLine(") ?? throw new global::System.InvalidOperationException(\"Expected partial binding target is missing or has the wrong type.\");");
                b.Append("            var ").Append(capture).Append(" = global::Gubb.Ui.GeneratedBindingCapture.Capture(scope, ").Append(target).Append(", ").Append(Literal(declaration.TargetId)).AppendLine(");");
            }
            b.Append("            ").Append(ensureScopeName).Append("(form, scopes, scopeCapture, ").Append(Literal(partial.RootId)).Append("); owner.EnsureCurrent(generation, ").Append(Literal(group)).AppendLine(", scopeGeneration);");
            for (int i = 0; i < partial.Declarations.Count; i++)
            {
                Declaration declaration = partial.Declarations[i];
                string target = "target_" + i, capture = "targetCapture_" + i;
                b.Append("            ").Append(ensureTargetName).Append("(scope, ").Append(target).Append(", ").Append(capture).Append(", ").Append(Literal(declaration.TargetId)).Append("); owner.EnsureCurrent(generation, ").Append(Literal(group)).AppendLine(", scopeGeneration);");
                var draft = draftDeclarations.FirstOrDefault(value => value.ScopeRoot == partial.RootId && value.Declaration.TargetId == declaration.TargetId);
                string ownerCurrent = "() => owner.IsCurrent(generation, " + Literal(group) + ", scopeGeneration) && (!" + setupFlagName + " || (" + isScopeCurrentName + "(form, scopes, scopeCapture) && " + capture + ".IsCurrent(scope, " + target + ")))";
                if (draft.Member is not null && draftDeclarations.Count != 0)
                {
                    string policy = "policy_" + i;
                    string property = EscapeIdentifier(declaration.PropertyName);
                    b.Append("            if (options?.").Append(draft.Member).Append(" is { } ").Append(policy).AppendLine(")");
                    b.AppendLine("            {");
                    AppendPropertyStatement(declaration,
                        $"                var draft = global::Gubb.Controls.UiBinding.BindDraftTextOwned({target}, model, {Literal(declaration.PropertyName)}, m => m.{property}, (m, v) => m.{property} = v, {policy}, {ownerCurrent}, onFault);");
                    b.Append("                state.Add(").Append(Literal(group)).Append(", draft, ").Append(Literal(draft.Member)).AppendLine(");");
                    b.AppendLine("            }");
                    b.AppendLine("            else");
                }
                string expression = BindingExpression(declaration, target, "model", ownerCurrent, "onFault");
                AppendPropertyStatement(declaration, $"            state.Add({Literal(group)}, {expression});");
                b.Append("            ").Append(ensureScopeName).Append("(form, scopes, scopeCapture, ").Append(Literal(partial.RootId)).Append("); owner.EnsureCurrent(generation, ").Append(Literal(group)).AppendLine(", scopeGeneration);");
                b.Append("            ").Append(ensureTargetName).Append("(scope, ").Append(target).Append(", ").Append(capture).Append(", ").Append(Literal(declaration.TargetId)).AppendLine(");");
            }
            b.Append("            state.SetPartial(").Append(Literal(group)).Append(", model); owner.EnsureCurrent(generation, ").Append(Literal(group)).AppendLine(", scopeGeneration);");
            b.AppendLine("        }");
            b.AppendLine("        catch (global::System.Exception setup)");
            b.AppendLine("        {");
            b.Append("            try { state.RemoveGroup(").Append(Literal(group)).AppendLine("); } catch (global::System.Exception cleanup) { throw new global::System.AggregateException(setup, cleanup); } throw;");
            b.AppendLine("        }");
            b.Append("        finally { ").Append(setupFlagName).AppendLine(" = false; }");
            b.AppendLine("    }");
        }
        b.AppendLine("}");
        return b.ToString();
    }

    internal void ValidateBindingClass(string bindingClass) => _ = GetBindingClassParts(bindingClass);

    private static (string ClassName, string Namespace) GetBindingClassParts(string bindingClass)
    {
        string[] classParts = bindingClass.Split('.');
        if (classParts.Length == 0 || classParts.Any(part => !IsIdentifier(part)))
            throw new ArgumentException("A qualified C# class name is required.", nameof(bindingClass));
        string className = EscapeIdentifier(classParts[^1]);
        if (className == "Attach")
            throw new ArgumentException("The generated helper class name 'Attach' conflicts with its required Attach method.", nameof(bindingClass));
        string classNamespace = classParts.Length > 1 ? string.Join('.', classParts[..^1].Select(EscapeIdentifier)) : "";
        return (className, classNamespace);
    }

    internal static bool IsQualifiedType(string value)
    {
        string candidate = value.StartsWith("global::", StringComparison.Ordinal) ? value[8..] : value;
        return candidate.Split('.').All(IsIdentifier);
    }

    internal static bool IsIdentifier(string value) => value.Length > 0 && IdentifierStart(value[0]) && value.Skip(1).All(IdentifierPart);
    private static string UniqueName(string candidate, HashSet<string> used)
    {
        string name = candidate;
        for (int suffix = 2; !used.Add(name); suffix++) name = candidate + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return name;
    }
    private static void AppendLineDirective(StringBuilder builder, int line, int startColumn, int endColumn,
        string file, int? characterOffset = null)
    {
        builder.Append("            #line (").Append(line).Append(',').Append(startColumn)
            .Append(")-(").Append(line).Append(',').Append(Math.Max(startColumn + 1, endColumn)).Append(") ");
        if (characterOffset is int offset)
            builder.Append(Math.Min(offset, 65_535)).Append(' ');
        builder.Append('"').Append(DirectiveFile(file)).AppendLine("\"");
    }

    private static string DirectiveFile(string file)
    {
        bool windowsPath = OperatingSystem.IsWindows() || file.Length >= 3 && char.IsAsciiLetter(file[0]) && file[1] == ':' && file[2] is '\\' or '/';
        var safe = new StringBuilder(file.Length);
        foreach (char character in file)
        {
            if (character == '\\' && windowsPath) safe.Append('/');
            else if (character == '"') safe.Append("%22");
            else if (char.IsControl(character) || character is '\u2028' or '\u2029') safe.Append('%').Append(((int)character).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
            else safe.Append(character);
        }
        return safe.ToString();
    }
    private static bool IdentifierStart(char c) => c == '_' || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.UppercaseLetter or System.Globalization.UnicodeCategory.LowercaseLetter or System.Globalization.UnicodeCategory.TitlecaseLetter or System.Globalization.UnicodeCategory.ModifierLetter or System.Globalization.UnicodeCategory.OtherLetter or System.Globalization.UnicodeCategory.LetterNumber;
    private static bool IdentifierPart(char c) => IdentifierStart(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark or System.Globalization.UnicodeCategory.DecimalDigitNumber or System.Globalization.UnicodeCategory.ConnectorPunctuation or System.Globalization.UnicodeCategory.Format;
    private static string EscapeIdentifier(string value) => Keywords.Contains(value) ? "@" + value : value;
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    { "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while" };
    private static string Literal(string value)
    {
        var b = new StringBuilder(value.Length + 2).Append('"');
        foreach (char character in value)
        {
            switch (character)
            {
                case '\\': b.Append("\\\\"); break;
                case '"': b.Append("\\\""); break;
                case '\r': b.Append("\\r"); break;
                case '\n': b.Append("\\n"); break;
                case '\t': b.Append("\\t"); break;
                default:
                    if (char.IsControl(character) || character is '\u2028' or '\u2029') b.Append("\\u").Append(((int)character).ToString("X4"));
                    else b.Append(character);
                    break;
            }
        }
        return b.Append('"').ToString();
    }

}
