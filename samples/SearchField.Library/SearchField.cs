using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.SearchField;

[GubbComponent("example.search-field")]
public sealed class SearchField : UiElement
{
    private sealed record CompiledAsset(CompiledUiDescription Tree, IReadOnlyList<StyleSheet> DefaultStyleSheets);

    private static readonly Lazy<CompiledAsset> Asset = new(LoadAsset);
    private readonly TextBox _query;
    private readonly Button _submit;
    private readonly Button _previous;
    private readonly Button _next;

    public SearchField()
    {
        CompiledAsset asset = Asset.Value;
        SetComponentStyleSheets(asset.DefaultStyleSheets);
        DisablesChildrenWhenDisabled = true;
        AddClass("search-field-host");
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        PreparedUi prepared = CompiledUiLoader.Prepare(asset.Tree, registry: registry);
        try
        {
            var controls = new SearchFieldControls(prepared.Instance);
            _query = controls.Query;
            _submit = controls.Submit;
            _previous = controls.Previous;
            _next = controls.Next;
            AddChild(prepared.Instance);
            _submit.Click += OnSubmit;
            _previous.Click += OnPrevious;
            _next.Click += OnNext;
        }
        catch (Exception primaryError)
        {
            try { prepared.Dispose(); }
            catch (Exception cleanupError)
            {
                throw new AggregateException("SearchField construction and private UI cleanup both failed.", primaryError, cleanupError);
            }
            throw;
        }
    }

    public string Query
    {
        get => _query.Text;
        set => _query.Text = value ?? throw new ArgumentNullException(nameof(value));
    }

    public event EventHandler? Submitted;
    public event EventHandler? Previous;
    public event EventHandler? Next;

    public static IReadOnlyList<StyleSheet> DefaultStyleSheets => Asset.Value.DefaultStyleSheets;
    public static CompiledComponentRegistration ComponentRegistration { get; } = new(
        "example.search-field", static () => new SearchField());

    protected override Control GetFocusTarget() => _query;

    protected override void DisposeCore()
    {
        Submitted = null;
        Previous = null;
        Next = null;
        base.DisposeCore();
    }

    private static CompiledAsset LoadAsset()
    {
        using Stream stream = typeof(SearchField).Assembly.GetManifestResourceStream("Gubb.SearchField.SearchField.gubb")
            ?? throw new InvalidOperationException("The compiled SearchField asset was not embedded.");
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        CompiledUiDescription description = CompiledUiCodec.Read(stream, registry);
        StyleSheet defaultStyleSheet = CompiledUiLoader.LoadStyleSheet(description, registry);
        CompiledSourceMap? sourceMap = description.SourceMap is null
            ? null
            : new CompiledSourceMap(description.SourceMap.Locations.Where(location =>
                location.Kind is CompiledSourceRecordKind.Node or CompiledSourceRecordKind.InlineDeclaration or CompiledSourceRecordKind.EventBinding).ToArray());
        var tree = new CompiledUiDescription(description.Nodes, rootNodeIndex: description.RootNodeIndex,
            sourceMap: sourceMap);
        return new(tree, Array.AsReadOnly(new[] { defaultStyleSheet }));
    }

    private void OnSubmit(object? sender, EventArgs args) => Submitted?.Invoke(this, EventArgs.Empty);
    private void OnPrevious(object? sender, EventArgs args) => Previous?.Invoke(this, EventArgs.Empty);
    private void OnNext(object? sender, EventArgs args) => Next?.Invoke(this, EventArgs.Empty);
}
