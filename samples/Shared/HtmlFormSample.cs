using Gubb.Compilation;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground.Shared;

internal sealed class HtmlFormSample : IDisposable
{
    readonly PreparedUi prepared;
    internal UiRoot Root { get; } = new();
    private readonly UiElement _dragSection = new();
    private readonly Button _dragHandle = new("Drag first field value") { Id = "html-form-drag-source" };
    private readonly UiElement _dragTarget = new();
    private readonly Label _assignedValueLabel = new() { Id = "html-form-assigned-value", Text = "Assigned value: (nothing yet)" };
    private readonly Label _fileDropLabel = new() { Text = "Drop a file on the image or elsewhere in the panel." };
    private readonly Button _assignmentDragRepresentation;
    private Image? _fileDropTargetImage;
    private TextBox? _dragSourceField;
    private IDisposable? _dragSourceRegistration;
    private IDisposable? _dragTargetRegistration;
    private IDisposable? _edgeScrollRegistration;
    private readonly List<IDisposable> _fileDropRegistrations = [];
    private ScrollPanel? _viewport;

    private string _assignedValue = "(nothing yet)";
    private readonly bool _fileDropProof;
    private bool _disposed;
    private sealed record FieldPayload(HtmlFormSample Owner, TextBox Field, string Value);
    private sealed class AssignmentDragButton(SvgImage icon) : Button(string.Empty)
    {
        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing) =>
            drawing.DrawImage(icon, input.ContentBounds);
    }

    internal HtmlFormSample(bool datePickerProof = false, bool fileDropProof = false)
    {
        _fileDropProof = fileDropProof;
        _assignmentDragRepresentation = new AssignmentDragButton(
            VerifiedSampleResource.LoadSvg("Gubb.Playground.DragAssignment.svg"));
        var registry = CompiledUiRegistry.CreateDefault();
        HtmlFormResourceResult resource = HtmlFormResource.Read(registry);
        CompiledUiDescription description = resource.Description;
        UiInstance? instance = null;
        bool changed = false;
        prepared = CompiledUiLoader.Prepare(description, new Dictionary<string, EventHandler>(StringComparer.Ordinal)
        {
            ["field-changed"] = (sender, _) =>
            {
                var field = sender as TextBox ?? throw new InvalidOperationException("Field change requires its sender.");
                var scope = FindScope(field);
                var echo = scope.Find<Label>("echo") ?? throw new InvalidOperationException("Echo is missing from this scope.");
                echo.Text = field.Text.Length == 0 ? $"{scope.Id}: enter a value." : $"{scope.Id}: ready to read.";
            },
            ["selection-changed"] = (sender, args) =>
            {
                var choice = sender as DropDownList ?? throw new InvalidOperationException("Selection change requires its sender.");
                var scope = FindScope(choice);
                var echo = scope.Find<Label>("selection-echo") ?? throw new InvalidOperationException("Selection readout is missing from this scope.");
                var selection = args as DropDownListSelectionChangedEventArgs ?? throw new InvalidOperationException("Selection change requires its typed arguments.");
                echo.Text = $"{scope.Id}: {FormatSelection(selection.OldIndex, selection.OldValue)} -> {FormatSelection(selection.NewIndex, selection.NewValue)}";
            },
            ["read-field"] = (sender, _) =>
            {
                var scope = FindScope(sender as UiElement ?? throw new InvalidOperationException("Read requires its sender."));
                var field = scope.Find<TextBox>("field") ?? throw new InvalidOperationException("Field is missing from this scope.");
                var echo = scope.Find<Label>("echo") ?? throw new InvalidOperationException("Echo is missing from this scope.");
                echo.Text = $"{scope.Id}: {field.Text}";
                Root.UpdateLayout();
                Report(instance!, scope, (UiElement)sender!);
            },
            ["change-layout"] = (_, _) =>
            {
                changed = !changed;
                var layout = instance!.Find<UiElement>("layout")!;
                var paragraph = instance.Find<UiElement>("paragraph")!;
                if (changed)
                {
                    paragraph.LocalStyle.Set(StyleProperties.FontSize, 20d);
                    paragraph.LocalStyle.Set(StyleProperties.TextAlign, TextAlignment.Right);
                    layout.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(520));
                }
                else
                {
                    paragraph.LocalStyle.Clear(StyleProperties.FontSize);
                    paragraph.LocalStyle.Clear(StyleProperties.TextAlign);
                    layout.LocalStyle.Clear(LayoutProperties.Width);
                }
                Root.UpdateLayout();
                Report(instance, layout, paragraph);
            },
            ["advance-progress"] = (_, _) =>
            {
                var progress = instance!.Find<ProgressBar>("progress") ?? throw new InvalidOperationException("Progress control is missing.");
                progress.Value = progress.Value >= 100 ? 0 : Math.Min(100, progress.Value + 25);
            }
        }, registry);
        instance = prepared.Instance;
        Root.SetStyleSheets([prepared.StyleSheet]);
        _dragSection.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _dragHandle.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _dragSection.LocalStyle.Set(LayoutProperties.PaddingLeft, 8d);
        _dragSection.LocalStyle.Set(LayoutProperties.PaddingRight, 8d);
        _dragSection.LocalStyle.Set(LayoutProperties.PaddingTop, 6d);
        _dragSection.LocalStyle.Set(LayoutProperties.PaddingBottom, 6d);
        _dragTarget.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _dragTarget.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(520));
        _dragTarget.LocalStyle.Set(LayoutProperties.PaddingLeft, 8d);
        _dragTarget.LocalStyle.Set(LayoutProperties.PaddingTop, 6d);
        _assignedValueLabel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _fileDropLabel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _dragTarget.AddChild(_assignedValueLabel);
        _dragSection.AddChild(_dragHandle);
        if (_fileDropProof)
        {
            using (MemoryStream stream = VerifiedSampleResource.ReadRaster(typeof(HtmlFormSample).Assembly, "Gubb.Playground.RasterA.png"))
                _fileDropTargetImage = new Image { Source = RasterImage.LoadPng(stream), Id = "file-drop-image" };
            _fileDropTargetImage.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            _fileDropTargetImage.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
            _fileDropTargetImage.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            _dragSection.AddChild(_fileDropLabel);
            _dragSection.AddChild(_fileDropTargetImage);
        }
        _dragSection.AddChild(_dragTarget);
        _dragSourceField = instance.FindAll<TextBox>("field").FirstOrDefault()
            ?? throw new InvalidDataException("The HTML form does not contain a scoped field for the drag and drop sample.");
        var viewport = _viewport = new ScrollPanel(430, horizontalScrollBar: true);
        viewport.Viewport.Id = "html-form-drag-viewport";
        bool compactViewport = false;
        var resizeViewport = new Button("Use 300px viewport");
        resizeViewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        resizeViewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        resizeViewport.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(32));
        resizeViewport.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(32));
        resizeViewport.LocalStyle.Set(LayoutProperties.FlexShrink, 0);
        resizeViewport.Click += (_, _) =>
        {
            compactViewport = !compactViewport;
            viewport.ViewportHeight = compactViewport ? 300 : 430;
            resizeViewport.Caption = compactViewport ? "Use 430px viewport" : "Use 300px viewport";
        };
        instance.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(1100));
        viewport.Content.AddChild(_dragSection);
        viewport.Content.AddChild(instance);
        Root.AddChild(resizeViewport);
        if (datePickerProof)
        {
            var revealCalendar = new Button("Reveal Calendar fixture") { Id = "calendar-date-reveal" };
            revealCalendar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            revealCalendar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            revealCalendar.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(32));
            revealCalendar.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(32));
            revealCalendar.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            revealCalendar.Click += (_, _) =>
            {
                Root.UpdateLayout();
                Calendar target = instance!.Find<Calendar>("calendar-date-picker-proof")
                    ?? throw new InvalidOperationException("The opt-in Calendar fixture is missing.");
                if (!Root.TryGetLayoutBounds(target, viewport.Viewport, out LayoutBox box))
                    throw new InvalidOperationException("The Calendar fixture has no completed viewport placement.");
                // Keep the proof-only actions below the Calendar inside the reduced viewport.
                viewport.Viewport.ScrollTo(Math.Max(0, box.BorderBox.Y + 100));
                Root.UpdateLayout();
            };
            var revealDatePicker = new Button("Reveal DatePicker fixture") { Id = "date-picker-reveal" };
            revealDatePicker.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            revealDatePicker.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            revealDatePicker.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(32));
            revealDatePicker.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(32));
            revealDatePicker.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            revealDatePicker.Click += (_, _) =>
            {
                Root.UpdateLayout();
                DatePicker target = instance!.Find<DatePicker>("date-picker-proof")
                    ?? throw new InvalidOperationException("The opt-in DatePicker fixture is missing.");
                if (!Root.TryGetLayoutBounds(target, viewport.Viewport, out LayoutBox box))
                    throw new InvalidOperationException("The DatePicker fixture has no completed viewport placement.");
                viewport.Viewport.ScrollTo(Math.Max(0, box.BorderBox.Y - 12));
                Root.UpdateLayout();
            };
            Root.AddChild(revealCalendar);
            Root.AddChild(revealDatePicker);
        }
        Root.AddChild(viewport);
        AddCalendarSample(instance, datePickerProof);
        foreach (var choice in instance.FindAll<DropDownList>("choice"))
        {
            var scope = FindScope(choice);
            var echo = scope.Find<Label>("selection-echo") ?? throw new InvalidOperationException("Selection readout is missing from this scope.");
            echo.Text = $"{scope.Id}: current {FormatSelection(choice.SelectedIndex, choice.SelectedValue)}";
        }
        Console.WriteLine($"HTML layout form: {resource.AcceptedByteCount} verified bytes loaded once; {instance.FindAll<TextBox>("field").Count} independent scoped fields.");
    }

    internal void AttachDragDrop(UiDragDrop dragDrop)
    {
        ArgumentNullException.ThrowIfNull(dragDrop);
        if (_disposed) throw new ObjectDisposedException(nameof(HtmlFormSample));
        if (_dragSourceRegistration is not null || _dragTargetRegistration is not null || _edgeScrollRegistration is not null)
            throw new InvalidOperationException("The HTML form drag and drop consumer is already attached to a window.");
        TextBox field = _dragSourceField ?? throw new InvalidOperationException("The HTML form field is unavailable.");
        ScrollPanel viewport = _viewport ?? throw new InvalidOperationException("The HTML form scroll panel is unavailable.");
        _dragSourceRegistration = dragDrop.RegisterSource(_dragHandle, () => new FieldPayload(this, field, field.Text),
            completed: null, representation: new ControlPlacement(_assignmentDragRepresentation, new LogicalBounds(12, 12, 24, 24)));
        try
        {
            _dragTargetRegistration = dragDrop.RegisterTarget(_dragTarget, CanAcceptField, TryAssignField);
            _edgeScrollRegistration = dragDrop.RegisterEdgeScroll(viewport);
        }
        catch
        {
            _edgeScrollRegistration?.Dispose();
            _edgeScrollRegistration = null;
            _dragTargetRegistration?.Dispose();
            _dragTargetRegistration = null;
            _dragSourceRegistration.Dispose();
            _dragSourceRegistration = null;
            throw;
        }
    }

    internal void AttachFileDrop(Gubb.Hosting.UiWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (_disposed) throw new ObjectDisposedException(nameof(HtmlFormSample));
        if (!_fileDropProof) throw new InvalidOperationException("The HTML form file-drop witness was not enabled.");
        if (_fileDropRegistrations.Count != 0)
            throw new InvalidOperationException("The HTML form file-drop consumer is already attached to a window.");
        ScrollPanel viewport = _viewport ?? throw new InvalidOperationException("The HTML form scroll panel is unavailable.");
        Image image = _fileDropTargetImage ?? throw new InvalidOperationException("The HTML form image drop target is unavailable.");
        static string DescribePaths(IReadOnlyList<string> paths) => paths.Count == 0
            ? "(none)" : string.Join(" | ", paths);
        var registrations = new List<IDisposable>();
        try
        {
            registrations.Add(window.RegisterFileDrop(paths => _fileDropLabel.Text =
                $"Window fallback: {DescribePaths(paths)}"));
            registrations.Add(window.RegisterFileDrop(viewport, paths => _fileDropLabel.Text =
                $"Scroll panel: {DescribePaths(paths)}"));
            registrations.Add(window.RegisterFileDrop(image, paths => _fileDropLabel.Text =
                $"Image: {DescribePaths(paths)}"));
            _fileDropRegistrations.AddRange(registrations);
        }
        catch
        {
            foreach (IDisposable registration in registrations.AsEnumerable().Reverse()) registration.Dispose();
            throw;
        }
    }

    private bool CanAcceptField(DragContext context) =>
        !_disposed && !Root.IsDisposed && context.Payload is FieldPayload payload && ReferenceEquals(payload.Owner, this) &&
        ReferenceEquals(payload.Field, _dragSourceField) && ReferenceEquals(context.Source, _dragHandle) &&
        ReferenceEquals(context.Target, _dragTarget) && !payload.Field.IsDisposed &&
        !_dragHandle.IsDisposed && !_dragTarget.IsDisposed && _dragHandle.Parent == _dragSection &&
        _dragTarget.Parent == _dragSection && IsInPreparedInstance(payload.Field);

    private bool IsInPreparedInstance(UiElement element)
    {
        for (UiNode? current = element; current is not null; current = current.Parent)
            if (ReferenceEquals(current, prepared.Instance)) return true;
        return false;
    }

    private bool TryAssignField(DragContext context)
    {
        if (!CanAcceptField(context) || context.Payload is not FieldPayload payload) return false;
        _assignedValue = payload.Value;
        _assignedValueLabel.Text = $"Assigned value: {_assignedValue}";
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        List<Exception>? errors = null;
        try { _dragSourceRegistration?.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
        _dragSourceRegistration = null;
        try { _dragTargetRegistration?.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
        _dragTargetRegistration = null;
        try { _edgeScrollRegistration?.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
        _edgeScrollRegistration = null;
        foreach (IDisposable registration in _fileDropRegistrations.AsEnumerable().Reverse())
            try { registration.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
        _fileDropRegistrations.Clear();
        try { _assignmentDragRepresentation.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
        try { prepared.Dispose(); } catch (Exception error) { (errors ??= []).Add(error); }
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("The HTML form sample and its drag registrations failed to dispose cleanly.", errors);
    }

    private static void AddCalendarSample(UiInstance instance, bool datePickerProof)
    {
        var layout = instance.Find<UiElement>("layout") ?? throw new InvalidOperationException("Layout is missing.");
        layout.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(1090));
        var sample = new UiElement();
        sample.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        sample.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        sample.LocalStyle.Set(LayoutProperties.Gap, 4d);
        sample.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(300));
        sample.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(650));
        sample.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(650));
        sample.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(650));
        sample.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var calendar = new Calendar(new DateOnly(2026, 11, 1));
        if (datePickerProof) calendar.Id = "calendar-date-picker-proof";
        calendar.SetRange(new DateOnly(2024, 2, 1), new DateOnly(2027, 1, 31));
        var current = new Label { Text = "Current: <empty>" };
        if (datePickerProof) current.Id = "calendar-date-picker-current";
        current.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        current.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(32));
        current.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(32));
        current.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var lastEvent = new Label { Text = "Last event: (none)" };
        if (datePickerProof) lastEvent.Id = "calendar-date-picker-event";
        lastEvent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(64));
        lastEvent.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(64));
        lastEvent.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(64));
        lastEvent.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        calendar.SelectionChanged += (_, args) =>
            lastEvent.Text = $"Last event: {FormatCalendarDate(args.OldDate)} -> {FormatCalendarDate(args.NewDate)}";
        void Read() => current.Text = $"Current: {FormatCalendarDate(calendar.SelectedDate)}";
        var actions = new UiElement();
        actions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        actions.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        actions.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        actions.LocalStyle.Set(LayoutProperties.Gap, 3d);
        actions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(67));
        actions.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(67));
        actions.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(67));
        actions.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var read = new Button("Read"); read.Click += (_, _) => Read();
        var set = new Button("Set sample date");
        if (datePickerProof) set.Id = "calendar-date-set-sample";
        set.Click += (_, _) => calendar.SelectedDate = new DateOnly(2024, 2, 29);
        var clear = new Button("Clear"); clear.Click += (_, _) => calendar.SelectedDate = null;
        var toggle = new Button("Disable");
        foreach (var button in new[] { read, set, clear, toggle })
        {
            button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            button.LocalStyle.Set(LayoutProperties.PaddingTop, 0d);
            button.LocalStyle.Set(LayoutProperties.PaddingBottom, 0d);
            button.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        }
        toggle.Click += (_, _) => { calendar.IsEnabled = !calendar.IsEnabled; toggle.Caption = calendar.IsEnabled ? "Disable" : "Enable"; };
        actions.AddChild(read); actions.AddChild(set); actions.AddChild(clear); actions.AddChild(toggle);
        sample.AddChild(calendar); sample.AddChild(current); sample.AddChild(lastEvent); sample.AddChild(actions);

        var pickerTitle = new Label { Text = "DatePicker" };
        pickerTitle.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        pickerTitle.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(24));
        pickerTitle.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(24));
        pickerTitle.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var picker = new DatePicker(new DateOnly(2026, 11, 3));
        if (datePickerProof) picker.Id = "date-picker-proof";
        if (datePickerProof) picker.Part.Id = "date-picker-proof-disclosure";
        picker.SetRange(new DateOnly(2024, 2, 1), new DateOnly(2027, 1, 31));
        picker.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        picker.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(36));
        picker.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(36));
        picker.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var pickerCurrent = new Label { Text = $"Current: {FormatCalendarDate(picker.SelectedDate)}" };
        if (datePickerProof) pickerCurrent.Id = "date-picker-current";
        pickerCurrent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        pickerCurrent.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(24));
        pickerCurrent.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(24));
        pickerCurrent.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var pickerEvent = new Label { Text = "Last event: (none)" };
        if (datePickerProof) pickerEvent.Id = "date-picker-event";
        pickerEvent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        pickerEvent.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(40));
        pickerEvent.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(40));
        pickerEvent.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        picker.SelectionChanged += (_, args) =>
            pickerEvent.Text = $"Last event: {FormatCalendarDate(args.OldDate)} -> {FormatCalendarDate(args.NewDate)}";
        void ReadPicker() => pickerCurrent.Text = $"Current: {FormatCalendarDate(picker.SelectedDate)}";
        var pickerActions = new UiElement();
        pickerActions.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        pickerActions.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        pickerActions.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.Wrap);
        pickerActions.LocalStyle.Set(LayoutProperties.Gap, 3d);
        pickerActions.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(64));
        pickerActions.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(64));
        pickerActions.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(64));
        pickerActions.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        var pickerRead = new Button("Read"); pickerRead.Click += (_, _) => ReadPicker();
        var pickerSet = new Button("Set date");
        if (datePickerProof) pickerSet.Id = "date-picker-set";
        pickerSet.Click += (_, _) => picker.SelectedDate = new DateOnly(2026, 11, 15);
        var pickerClear = new Button("Clear"); pickerClear.Click += (_, _) => picker.SelectedDate = null;
        var pickerRange = new Button("Narrow range");
        bool narrow = false;
        pickerRange.Click += (_, _) =>
        {
            narrow = !narrow;
            picker.SetRange(narrow ? new DateOnly(2026, 11, 1) : new DateOnly(2024, 2, 1),
                narrow ? new DateOnly(2026, 11, 30) : new DateOnly(2027, 1, 31));
            pickerRange.Caption = narrow ? "Restore range" : "Narrow range";
        };
        foreach (Button button in new[] { pickerRead, pickerSet, pickerClear, pickerRange })
        {
            button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
            button.LocalStyle.Set(LayoutProperties.PaddingTop, 0d);
            button.LocalStyle.Set(LayoutProperties.PaddingBottom, 0d);
            button.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            pickerActions.AddChild(button);
        }
        sample.AddChild(pickerTitle); sample.AddChild(picker); sample.AddChild(pickerCurrent); sample.AddChild(pickerEvent); sample.AddChild(pickerActions);
        layout.AddChild(sample);
    }

    private static string FormatCalendarDate(DateOnly? date) => date?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "<empty>";

    private void Report(UiInstance rootInstance, UiElement relativeTo, UiElement element)
    {
        var paragraph = rootInstance.Find<UiElement>("paragraph")!;
        var inner = rootInstance.Find<UiElement>("inner-span")!;
        int fragments = Root.TryGetLayoutFragments(inner, out var spanFragments) ? spanFragments.Count : 0;
        if (Root.TryGetLayoutBounds(element, relativeTo, out LayoutBox box))
        {
            rootInstance.Find<Label>("status")!.Text =
                $"{relativeTo.Id}: border {Bounds(box.BorderBox)}; content {Bounds(box.ContentBox)}; span fragments {fragments}.";
            Console.WriteLine($"Relative to {relativeTo.Id}: border {Bounds(box.BorderBox)}, padding {Bounds(box.PaddingBox)}, content {Bounds(box.ContentBox)}, margin {Bounds(box.MarginBox)}; inner span fragments {fragments}.");
        }
        else
            rootInstance.Find<Label>("status")!.Text = "No geometry in the completed snapshot.";

        var alignment = paragraph.TryGetEffectiveStyle(StyleProperties.TextAlign, out EffectiveStyle<TextAlignment> effectiveAlignment)
            ? effectiveAlignment.Value : TextAlignment.Left;
        var fontSize = paragraph.TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> effectiveFontSize)
            ? effectiveFontSize.Value : 16d;
        var fontFamily = paragraph.TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> effectiveFontFamily)
            ? effectiveFontFamily.Value ?? "(default)" : "(default)";
        if (Root.TryGetLayoutBounds(paragraph, paragraph, out LayoutBox paragraphBox))
            Console.WriteLine($"Paragraph content relative to paragraph: {Bounds3(paragraphBox.ContentBox)}; text-align {alignment}; font-family {fontFamily}; font-size {fontSize:0.000}.");
        ReportFragments("paragraph", paragraph, paragraph);
        ReportFragments("outer-span", rootInstance.Find<UiElement>("outer-span")!, paragraph);
        ReportFragments("inner-span", inner, paragraph);
        ReportFragments("last-span", rootInstance.Find<UiElement>("last-span")!, paragraph);
    }

    private static string Bounds(LogicalBounds bounds) => $"({bounds.X:0},{bounds.Y:0} {bounds.Width:0}x{bounds.Height:0})";
    private static string FormatSelection(int index, string? value) => $"index {index}, value {(value is null ? "null" : $"\"{value}\"")}";
    private static string Bounds3(LogicalBounds bounds) => $"({bounds.X:0.000},{bounds.Y:0.000} {bounds.Width:0.000}x{bounds.Height:0.000})";

    private void ReportFragments(string name, UiElement element, UiElement paragraph)
    {
        if (!Root.TryGetLayoutFragments(element, paragraph, out var fragments) || fragments.Count == 0)
        {
            Console.WriteLine($"{name} fragments relative to paragraph: none.");
            return;
        }
        for (int i = 0; i < fragments.Count; i++)
            Console.WriteLine($"{name} fragment[{i}] relative to paragraph: {Bounds3(fragments[i])}.");
    }

    private static UiInstance FindScope(UiElement element)
    {
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (current is UiInstance instance) return instance;
        throw new InvalidOperationException("Control is not inside a compiled instance.");
    }
}
