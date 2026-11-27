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
        string[] classParts = bindingClass.Split('.');
        if (classParts.Length == 0 || classParts.Any(part => !IsIdentifier(part))) throw new ArgumentException("A qualified C# class name is required.", nameof(bindingClass));
        string className = EscapeIdentifier(classParts[^1]);
        if (className == "Attach") throw new ArgumentException("The generated helper class name 'Attach' conflicts with its required Attach method.", nameof(bindingClass));
        string classNamespace = classParts.Length > 1 ? string.Join('.', classParts[..^1].Select(EscapeIdentifier)) : "";
        string modelTypeName = ModelType.StartsWith("global::", StringComparison.Ordinal) ? ModelType[8..] : ModelType;
        string modelType = "global::" + string.Join('.', modelTypeName.Split('.').Select(EscapeIdentifier));
        var generatedNames = new HashSet<string>(StringComparer.Ordinal) { className };
        string stateName = UniqueName("__GubbBindingLifetime", generatedNames);
        string tableName = UniqueName("__gubbBindingInstances", generatedNames);
        string nearestScopeName = UniqueName("__GubbNearestInstance", generatedNames);
        string ensureTargetName = UniqueName("__GubbEnsureBindingTarget", generatedNames);
        string ensureScopeName = UniqueName("__GubbEnsureBindingScope", generatedNames);
        static string ControlType(Declaration declaration) => declaration.TargetKind switch
        { "label" => "Label", "textbox" => "TextBox", "textarea" => "TextEditor", "checkbox" => "CheckBox", "slider" => "Slider", "datepicker" => "DatePicker", _ => throw new InvalidOperationException() };
        static string BindingExpression(Declaration declaration, string target, string model)
        {
            string property = EscapeIdentifier(declaration.PropertyName), name = Literal(declaration.PropertyName);
            return declaration.TargetKind switch
            {
                "label" => $"global::Gubb.Controls.UiBinding.BindOneWay({target}, {model}, {name}, m => m.{property}, (t, v) => t.Text = v)",
                "textbox" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindText({target}, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v)",
                "textbox" => $"global::Gubb.Controls.UiBinding.BindOneWay({target}, {model}, {name}, m => m.{property}, (t, v) => t.Text = v)",
                "checkbox" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindChecked({target}, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v)",
                "checkbox" => $"global::Gubb.Controls.UiBinding.BindOneWay({target}, {model}, {name}, m => m.{property}, (t, v) => t.IsChecked = v)",
                "slider" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindTwoWay({target}, global::Gubb.Controls.UiBindingProperties.SliderValue, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v)",
                "textarea" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindTwoWay({target}, global::Gubb.Controls.UiBindingProperties.TextEditorText, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v)",
                "textarea" => $"global::Gubb.Controls.UiBinding.BindOneWay({target}, {model}, {name}, m => m.{property}, (t, v) => t.Text = v)",
                "datepicker" when declaration.Mode == "two-way" => $"global::Gubb.Controls.UiBinding.BindTwoWay({target}, global::Gubb.Controls.UiBindingProperties.DatePickerSelectedDate, {model}, {name}, m => m.{property}, (m, v) => m.{property} = v)",
                "datepicker" => $"global::Gubb.Controls.UiBinding.BindOneWay({target}, {model}, {name}, m => m.{property}, (t, v) => t.SelectedDate = v)",
                _ => $"global::Gubb.Controls.UiBinding.BindOneWay({target}, {model}, {name}, m => m.{property}, (t, v) => t.Value = v)"
            };
        }
        var b = new StringBuilder();
        b.AppendLine("#nullable enable");
        if (classNamespace.Length != 0) b.Append("namespace ").Append(classNamespace).AppendLine(";");
        b.AppendLine("internal static class " + className);
        b.AppendLine("{");
        b.Append("    private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::Gubb.Ui.UiInstance, ").Append(stateName).Append("> ").Append(tableName).AppendLine(" = new();");
        b.Append("    private sealed class ").Append(stateName).AppendLine(" : global::System.IDisposable");
        b.AppendLine("    {");
        b.AppendLine("        private readonly int thread = global::System.Environment.CurrentManagedThreadId;");
        b.AppendLine("        private global::System.Collections.Generic.List<global::System.IDisposable>? items;");
        b.Append("        internal ").Append(stateName).AppendLine("(int capacity) => items = new(capacity);");
        b.AppendLine("        internal void Add(global::System.IDisposable item) => items!.Add(item);");
        b.AppendLine("        public void Dispose()");
        b.AppendLine("        {");
        b.AppendLine("            if (global::System.Environment.CurrentManagedThreadId != thread) throw new global::System.InvalidOperationException(\"Binding disposal must run on its creating thread.\");");
        b.AppendLine("            var owned = items; if (owned is null) return; items = null; var form = owner; owner = null;");
        b.AppendLine("            global::System.Collections.Generic.List<global::System.Exception>? errors = null;");
        b.AppendLine("            try { for (int i = owned.Count - 1; i >= 0; i--) try { owned[i].Dispose(); } catch (global::System.Exception e) { (errors ??= new()).Add(e); } }");
        b.Append("            finally { if (form is not null) ").Append(tableName).AppendLine(".Remove(form); }");
        b.AppendLine("            if (errors is { Count: 1 }) global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();");
        b.AppendLine("            if (errors is { Count: > 1 }) throw new global::System.AggregateException(errors);");
        b.AppendLine("        }");
        b.AppendLine("        internal global::Gubb.Ui.UiInstance? owner;");
        b.AppendLine("    }");
        AppendLineDirective(b, ModelLine, ModelColumn, ModelColumn + Math.Max(1, ModelType.Length), ModelFile);
        b.Append("    internal static global::System.IDisposable Attach(global::Gubb.Ui.UiInstance form, ").Append(modelType).AppendLine(" model)");
        b.AppendLine("    #line default");
        b.AppendLine("    {");
        b.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(form); global::System.ArgumentNullException.ThrowIfNull(model);");
        b.Append("        if (form.Id != ").Append(Literal(RootId)).AppendLine(") throw new global::System.ArgumentException(\"The form root ID does not match this binding plan.\", nameof(form));");
        b.Append("        if (").Append(tableName).AppendLine(".TryGetValue(form, out _)) throw new global::System.InvalidOperationException(\"Bindings are already attached to this form.\");");
        b.Append("        var state = new ").Append(stateName).Append('(').Append(Declarations.Count + Partials.Sum(partial => partial.Declarations.Count)).Append(") { owner = form }; ").Append(tableName).AppendLine(".Add(form, state);");
        b.AppendLine("        try");
        b.AppendLine("        {");
        for (int i = 0; i < Declarations.Count; i++)
        {
            var d = Declarations[i];
            b.Append("            var target_").Append(i).Append(" = form.Find<global::Gubb.Controls.").Append(ControlType(d)).Append(">(").Append(Literal(d.TargetId)).AppendLine(") ?? throw new global::System.InvalidOperationException(\"Expected binding target is missing or has the wrong type.\");");
        }
        for (int i = 0; i < Declarations.Count; i++)
        {
            Declaration d = Declarations[i];
            b.Append("            var targetCapture_").Append(i).Append(" = global::Gubb.Ui.GeneratedBindingCapture.Capture(form, target_").Append(i).Append(", ").Append(Literal(d.TargetId)).AppendLine(");");
        }
        for (int p = 0; p < Partials.Count; p++)
        {
            Partial partial = Partials[p];
            b.Append("            var scopes_").Append(p).Append(" = form.FindAll<global::Gubb.Ui.UiInstance>(").Append(Literal(partial.RootId)).AppendLine(");");
            b.Append("            if (scopes_").Append(p).Append(".Count != 1 || !global::System.Object.ReferenceEquals(").Append(nearestScopeName).Append("(scopes_").Append(p).AppendLine("[0]), form)) throw new global::System.InvalidOperationException(\"Expected partial binding scope is missing, duplicated, or outside this form.\");");
            b.Append("            var scopeCapture_").Append(p).Append(" = global::Gubb.Ui.GeneratedBindingCapture.Capture(form, scopes_").Append(p).Append("[0], ").Append(Literal(partial.RootId)).AppendLine(");");
            for (int i = 0; i < partial.Declarations.Count; i++)
            {
                Declaration d = partial.Declarations[i];
                b.Append("            var partialTarget_").Append(p).Append('_').Append(i).Append(" = scopes_").Append(p).Append("[0].Find<global::Gubb.Controls.").Append(ControlType(d)).Append(">(").Append(Literal(d.TargetId)).AppendLine(") ?? throw new global::System.InvalidOperationException(\"Expected partial binding target is missing or has the wrong type.\");");
                b.Append("            var partialTargetCapture_").Append(p).Append('_').Append(i).Append(" = global::Gubb.Ui.GeneratedBindingCapture.Capture(scopes_").Append(p).Append("[0], partialTarget_").Append(p).Append('_').Append(i).Append(", ").Append(Literal(d.TargetId)).AppendLine(");");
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
            b.Append("            model_").Append(p).Append(" = model.").Append(EscapeIdentifier(partial.ModelMember)).Append(" ?? throw new global::System.InvalidOperationException(\"Selected partial model is null.\");").AppendLine();
            b.AppendLine("        #line default");
        }
        for (int i = 0; i < Declarations.Count; i++)
        {
            var d = Declarations[i];
            b.Append("            ").Append(ensureTargetName).Append("(form, target_").Append(i).Append(", targetCapture_").Append(i).Append(", ").Append(Literal(d.TargetId)).AppendLine(");");
            AppendLineDirective(b, d.Line, d.Column, d.Column + Math.Max(1, d.PropertyName.Length), d.File);
            string targetVar = "target_" + i;
            b.Append("            state.Add(").Append(BindingExpression(d, targetVar, "model")).AppendLine(");");
            b.AppendLine("            #line default");
        }
        for (int p = 0; p < Partials.Count; p++)
        for (int i = 0; i < Partials[p].Declarations.Count; i++)
        {
            Declaration d = Partials[p].Declarations[i];
            b.Append("            ").Append(ensureScopeName).Append("(form, scopes_").Append(p).Append(", scopeCapture_").Append(p).Append(", ").Append(Literal(Partials[p].RootId)).AppendLine(");");
            b.Append("            ").Append(ensureTargetName).Append("(scopes_").Append(p).Append("[0], partialTarget_").Append(p).Append('_').Append(i).Append(", partialTargetCapture_").Append(p).Append('_').Append(i).Append(", ").Append(Literal(d.TargetId)).AppendLine(");");
            AppendLineDirective(b, d.Line, d.Column, d.Column + Math.Max(1, d.PropertyName.Length), d.File);
            string target = "partialTarget_" + p + "_" + i, partialModel = "model_" + p;
            b.Append("            state.Add(").Append(BindingExpression(d, target, partialModel)).AppendLine(");");
            b.AppendLine("            #line default");
        }
        for (int i = 0; i < Declarations.Count; i++)
        {
            Declaration d = Declarations[i];
            b.Append("            ").Append(ensureTargetName).Append("(form, target_").Append(i).Append(", targetCapture_").Append(i).Append(", ").Append(Literal(d.TargetId)).AppendLine(");");
        }
        for (int p = 0; p < Partials.Count; p++)
        {
            Partial partial = Partials[p];
            b.Append("            ").Append(ensureScopeName).Append("(form, scopes_").Append(p).Append(", scopeCapture_").Append(p).Append(", ").Append(Literal(partial.RootId)).AppendLine(");");
            for (int i = 0; i < partial.Declarations.Count; i++)
            {
                Declaration d = partial.Declarations[i];
                b.Append("            ").Append(ensureTargetName).Append("(scopes_").Append(p).Append("[0], partialTarget_").Append(p).Append('_').Append(i).Append(", partialTargetCapture_").Append(p).Append('_').Append(i).Append(", ").Append(Literal(d.TargetId)).AppendLine(");");
            }
        }
        b.AppendLine("            return state;");
        b.AppendLine("        }");
        b.AppendLine("        catch (global::System.Exception setup)");
        b.AppendLine("        {");
        b.AppendLine("            try { state.Dispose(); } catch (global::System.Exception cleanup) { throw new global::System.AggregateException(setup, cleanup); }");
        b.AppendLine("            throw;");
        b.AppendLine("        }");
        b.AppendLine("    }");
        b.Append("    private static void ").Append(ensureTargetName).AppendLine("<T>(global::Gubb.Ui.UiInstance scope, T target, global::Gubb.Ui.GeneratedBindingCapture capture, string id) where T : global::Gubb.Ui.UiElement");
        b.AppendLine("    {");
        b.AppendLine("        if (!capture.IsCurrent(scope, target)) throw new global::System.InvalidOperationException(\"Binding target '\" + id + \"' is no longer the captured target in the prepared form.\");");
        b.AppendLine("    }");
        if (Partials.Count != 0)
        {
            b.Append("    private static void ").Append(ensureScopeName).AppendLine("(global::Gubb.Ui.UiInstance form, global::System.Collections.Generic.IReadOnlyList<global::Gubb.Ui.UiInstance> scopes, global::Gubb.Ui.GeneratedBindingCapture capture, string id)");
            b.AppendLine("    {");
            b.AppendLine("        var current = form.FindAll<global::Gubb.Ui.UiInstance>(id);");
            b.Append("        if (scopes.Count != 1 || current.Count != 1 || !global::System.Object.ReferenceEquals(current[0], scopes[0]) || !global::System.Object.ReferenceEquals(").Append(nearestScopeName).AppendLine("(scopes[0]), form) || !capture.IsCurrent(form, scopes[0]))");
            b.AppendLine("            throw new global::System.InvalidOperationException(\"Partial binding scope '\" + id + \"' is no longer the captured scope in the prepared form.\");");
            b.AppendLine("    }");
            b.Append("    private static global::Gubb.Ui.UiInstance? ").Append(nearestScopeName).AppendLine("(global::Gubb.Ui.UiInstance scope)");
            b.AppendLine("    {");
            b.AppendLine("        for (global::Gubb.Ui.UiNode? node = scope.Parent; node is not null; node = node.Parent) if (node is global::Gubb.Ui.UiInstance instance) return instance;");
            b.AppendLine("        return null;");
            b.AppendLine("    }");
        }
        b.AppendLine("}");
        return b.ToString();
    }

    private static bool IsIdentifier(string value) => value.Length > 0 && IdentifierStart(value[0]) && value.Skip(1).All(IdentifierPart);
    private static string UniqueName(string candidate, HashSet<string> used)
    {
        string name = candidate;
        for (int suffix = 2; !used.Add(name); suffix++) name = candidate + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return name;
    }
    private static void AppendLineDirective(StringBuilder builder, int line, int startColumn, int endColumn, string file) =>
        builder.Append("            #line (").Append(line).Append(',').Append(startColumn).Append(")-(").Append(line).Append(',').Append(Math.Max(startColumn + 1, endColumn)).Append(") \"").Append(DirectiveFile(file)).AppendLine("\"");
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
