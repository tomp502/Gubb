using Gubb.Controls;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Playground;

internal sealed class StyleFormSample : IDisposable
{
    private static readonly RgbaColor Blue = new(80, 170, 255, 255);
    private static readonly RgbaColor Red = new(255, 105, 105, 255);
    private static readonly RgbaColor Green = new(110, 225, 150, 255);
    private static readonly RgbaColor Purple = new(205, 150, 255, 255);
    private static readonly RgbaColor Teal = new(70, 210, 195, 255);
    private static readonly RgbaColor Gold = new(255, 210, 90, 255);
    private static readonly RgbaColor Gray = new(150, 155, 165, 255);

    private readonly UiRoot _root = new();
    private readonly UiElement _groupA = new();
    private readonly UiElement _groupB = new();
    private readonly UiElement _movingPanel = new();
    private readonly Label _movingLabel = new() { Text = "Inherited color moves with this subtree." };
    private readonly Label _childDeclaration = new() { Text = "Child rule beats its parent's local color." };
    private readonly Label _nestedLabel = new() { Text = "Descendant selector: teal in group A, inherited purple in group B." };
    private readonly Button _target = new("Click / hold / Space");
    private readonly Label _clickCount = new() { Text = "Clicks: 0" };
    private readonly Label _title = new() { Text = "Gubb style form — local values, author rules, inherited color and input states" };
    private readonly UiElement _fieldPanel = new();
    private readonly TextBox _textBox = new() { Text = "Type printable ASCII" };
    private readonly Button _readButton = new("Read Text");
    private readonly Label _echo = new() { Text = "Read Text copies the field here." };
    private readonly Label _inlineNormal = new() { Text = "Normal inline beats a normal selector rule." };
    private readonly Label _authorImportant = new() { Text = "Author !important beats normal inline." };
    private readonly Label _inlineImportant = new() { Text = "Important inline beats author !important." };
    private readonly Label _localImportant = new() { Text = "Local C# value beats author !important." };
    private readonly Label _matchingList = new() { Text = "Only matching list branch counts; later class rule wins blue." };
    private readonly Label _sourceOrder = new() { Text = "Equal specificity: later .source-order rule is blue." };
    private readonly Label _examplesTitle = new() { Text = "Cascade examples (text colors are the results):" };
    private readonly Button _equalLocalButton = new("Set local = visible");
    private readonly Button _clearLocalButton = new("Clear target local");
    private readonly Button _changeAuthorButton = new("Change authored color");
    private readonly Button _toggleClassButton = new("Toggle moving class");
    private readonly Button _moveButton = new("Move subtree");
    private readonly Button _fontButton = new("Change font size");
    private readonly Button _targetEnabledButton = new("Toggle target enabled");
    private readonly Button _textEnabledButton = new("Toggle field enabled");
    private readonly Button _fieldTreeButton = new("Detach / restore field");
    private readonly Button _resetCountButton = new("Clear click count");
    private bool _alternateAuthorColor;
    private bool _largeTargetFont;
    private bool _movingClass;
    private bool _fieldDetached;
    private int _clicks;

    internal UiRoot Root => _root;
    internal IReadOnlyList<ControlPlacement> InitialPlacements { get; }

    internal StyleFormSample()
    {
        _title.FontSize = 16;
        foreach (var label in new[] { _inlineNormal, _authorImportant, _inlineImportant, _localImportant, _matchingList, _sourceOrder, _examplesTitle, _childDeclaration, _movingLabel, _nestedLabel, _echo, _clickCount })
            label.FontSize = 14;

        _target.Id = "target";
        _target.SetClasses(["candidate"]);
        _groupA.AddClass("group-a");
        _textBox.Tag = "input";
        _textBox.Id = "field";
        _matchingList.AddClass("candidate");
        _childDeclaration.AddClass("child-rule");
        _nestedLabel.AddClass("nested");
        _readButton.Tag = "button";

        _groupA.LocalStyle.Set(StyleProperties.Color, new RgbaColor(110, 225, 150, 255));
        _groupB.LocalStyle.Set(StyleProperties.Color, Purple);
        _movingPanel.AddChild(_movingLabel);
        _movingPanel.AddChild(_nestedLabel);
        _movingPanel.AddChild(new UiText("This text node inherits the same computed color."));
        _groupA.AddChild(_movingPanel);
        _groupA.AddChild(_childDeclaration);

        _fieldPanel.AddChild(_textBox);
        _fieldPanel.AddChild(_readButton);
        _fieldPanel.AddChild(_echo);

        var examples = new UiElement();
        foreach (var control in new Control[] { _inlineNormal, _authorImportant, _inlineImportant, _localImportant, _matchingList, _sourceOrder })
            examples.AddChild(control);

        var actions = new UiElement();
        foreach (var button in new[] { _equalLocalButton, _clearLocalButton, _changeAuthorButton, _toggleClassButton, _moveButton,
                     _fontButton, _targetEnabledButton, _textEnabledButton, _fieldTreeButton, _resetCountButton })
            actions.AddChild(button);

        _root.AddChild(_groupA);
        _root.AddChild(_groupB);
        _root.AddChild(_target);
        _root.AddChild(_clickCount);
        _root.AddChild(_title);
        _root.AddChild(_fieldPanel);
        _root.AddChild(_examplesTitle);
        _root.AddChild(examples);
        _root.AddChild(actions);

        _inlineNormal.InlineStyle.Set(StyleProperties.Color, StyleValue<RgbaColor>.From(Blue));
        _authorImportant.InlineStyle.Set(StyleProperties.Color, StyleValue<RgbaColor>.From(Blue));
        _inlineImportant.InlineStyle.Set(StyleProperties.Color, StyleValue<RgbaColor>.From(Blue), important: true);
        _localImportant.LocalStyle.Set(StyleProperties.Color, Blue);

        _target.Click += (_, _) => { _clicks++; _clickCount.Text = $"Clicks: {_clicks}"; };
        _readButton.Click += (_, _) => _echo.Text = $"Field value: {_textBox.Text}";
        _equalLocalButton.Click += (_, _) =>
        {
            if (_target.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> visible))
                _target.LocalStyle.Set(StyleProperties.Color, visible.Value);
        };
        _clearLocalButton.Click += (_, _) => _target.LocalStyle.Clear(StyleProperties.Color);
        _changeAuthorButton.Click += (_, _) => { _alternateAuthorColor = !_alternateAuthorColor; SetStyleSheet(); };
        _toggleClassButton.Click += (_, _) =>
        {
            _movingClass = !_movingClass;
            if (_movingClass) _movingLabel.AddClass("flip"); else _movingLabel.RemoveClass("flip");
        };
        _moveButton.Click += (_, _) =>
        {
            UiElement next = ReferenceEquals(_movingPanel.Parent, _groupA) ? _groupB : _groupA;
            _movingPanel.Parent!.RemoveChild(_movingPanel);
            next.AddChild(_movingPanel);
        };
        _fontButton.Click += (_, _) => { _largeTargetFont = !_largeTargetFont; SetStyleSheet(); };
        _targetEnabledButton.Click += (_, _) => _target.IsEnabled = !_target.IsEnabled;
        _textEnabledButton.Click += (_, _) => _textBox.IsEnabled = !_textBox.IsEnabled;
        _fieldTreeButton.Click += (_, _) =>
        {
            _fieldDetached = !_fieldDetached;
            if (_fieldDetached)
            {
                _root.RemoveChild(_fieldPanel);
                _echo.Text = "Field subtree detached; its text and handlers are retained.";
            }
            else
            {
                _root.AddChild(_fieldPanel);
                _echo.Text = "Field subtree restored with its previous text and handler.";
            }
        };
        _resetCountButton.Click += (_, _) => { _clicks = 0; _clickCount.Text = "Clicks: 0"; };

        SetStyleSheet();
        InitialPlacements = Layout(new LogicalBounds(0, 0, 800, 500));
    }

    internal IReadOnlyList<ControlPlacement> Layout(LogicalBounds viewport)
    {
        double x = 20;
        double width = Math.Max(1, viewport.Width - 40);
        double gap = 16;
        double columnWidth = Math.Max(1, (width - gap) / 2);
        double rightX = x + columnWidth + gap;
        var bounds = new Dictionary<Control, LogicalBounds>(ReferenceEqualityComparer.Instance);
        void Put(Control control, double left, double top, double itemWidth, double itemHeight) =>
            bounds[control] = new LogicalBounds(left, top, Math.Max(0, itemWidth), Math.Max(0, itemHeight));

        Put(_title, x, 12, width, 25);
        double targetY = 44;
        double targetWidth = Math.Min(260, columnWidth);
        double targetHeight = _target.Measure(targetWidth).Height;
        Put(_target, x, targetY, targetWidth, targetHeight);
        Put(_clickCount, x + Math.Min(276, columnWidth), targetY, Math.Max(1, columnWidth - 276), 28);

        double moveY = targetY + targetHeight + 6;
        Put(_movingLabel, x, moveY, columnWidth, 24);
        Put(_nestedLabel, x, moveY + 22, columnWidth, 24);
        Put(_childDeclaration, rightX, moveY, columnWidth, 46);

        double fieldY = moveY + 54;
        double textWidth = Math.Max(1, width * 0.43);
        double readWidth = Math.Min(120, Math.Max(1, width - textWidth - gap));
        double echoX = x + textWidth + readWidth + gap;
        double echoWidth = Math.Max(1, width - (echoX - x));
        double fieldHeight = _textBox.Measure(textWidth).Height;
        Put(_textBox, x, fieldY, textWidth, fieldHeight);
        Put(_readButton, x + textWidth + 8, fieldY, readWidth, 36);
        Put(_echo, echoX, fieldY, echoWidth, fieldHeight);

        double examplesY = fieldY + Math.Max(fieldHeight, 36) + 8;
        Put(_examplesTitle, x, examplesY, width, 21);
        double demoY = examplesY + 23;
        var demos = new[] { _inlineNormal, _authorImportant, _inlineImportant, _localImportant, _matchingList, _sourceOrder };
        for (int i = 0; i < demos.Length; i++)
        {
            double left = i % 2 == 0 ? x : rightX;
            double top = demoY + (i / 2) * 23;
            Put(demos[i], left, top, columnWidth, 22);
        }

        double actionY = demoY + 3 * 23 + 6;
        var actions = new[] { _equalLocalButton, _clearLocalButton, _changeAuthorButton, _toggleClassButton, _moveButton,
            _fontButton, _targetEnabledButton, _textEnabledButton, _fieldTreeButton, _resetCountButton };
        double actionGap = 8;
        double actionWidth = Math.Max(1, (width - 3 * actionGap) / 4);
        for (int i = 0; i < actions.Length; i++)
            Put(actions[i], x + (i % 4) * (actionWidth + actionGap), actionY + (i / 4) * 39, actionWidth, 34);

        var result = new List<ControlPlacement>();
        foreach (var control in EnumerateControls(_root))
            if (bounds.TryGetValue(control, out var controlBounds)) result.Add(new ControlPlacement(control, controlBounds));
        return Array.AsReadOnly(result.ToArray());
    }

    private void SetStyleSheet()
    {
        var targetColor = _alternateAuthorColor ? Green : Purple;
        double targetFont = _largeTargetFont ? 30 : 22;
        _root.SetStyleSheets([
            new StyleSheet([
                new StyleRule("#target",
                    new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(targetColor)),
                    new StyleDeclaration<double>(StyleProperties.FontSize, StyleValue<double>.From(targetFont))),
                new StyleRule(".candidate, #unused", Color(Teal)),
                new StyleRule(".candidate", Color(Blue)),
                new StyleRule(".group-a > label.child-rule", Color(Gold)),
                new StyleRule(".group-a .nested", Color(Teal)),
                new StyleRule("#target:hover", Color(Gold)),
                new StyleRule("#target:active", Color(Red)),
                new StyleRule("#target:active:focus", Color(Red)),
                new StyleRule("#target:focus", Color(Blue)),
                new StyleRule("#target:disabled", Color(Gray)),
                new StyleRule("input:enabled", Color(Green)),
                new StyleRule("#field:focus", Color(Teal)),
                new StyleRule("#field:disabled", Color(Gray)),
                new StyleRule(".flip", Color(Blue)),
                new StyleRule(".inline-normal", Color(Red)),
                new StyleRule(".author-important", Color(Red, important: true)),
                new StyleRule(".inline-important", Color(Red, important: true)),
                new StyleRule(".local-important", Color(Red, important: true)),
                new StyleRule(".source-order", Color(Red)),
                new StyleRule(".source-order", Color(Blue))
            ])
        ]);

        _inlineNormal.AddClass("inline-normal");
        _authorImportant.AddClass("author-important");
        _inlineImportant.AddClass("inline-important");
        _localImportant.AddClass("local-important");
        _sourceOrder.AddClass("source-order");
        _childDeclaration.Id = "child-declaration";
    }

    private static StyleDeclaration<RgbaColor> Color(RgbaColor value, bool important = false) =>
        new(StyleProperties.Color, StyleValue<RgbaColor>.From(value), important);

    private static IEnumerable<Control> EnumerateControls(UiNode node)
    {
        if (node is Control control) yield return control;
        foreach (var child in node.Children)
            foreach (var descendant in EnumerateControls(child)) yield return descendant;
    }

    public void Dispose() => _root.Dispose();
}
