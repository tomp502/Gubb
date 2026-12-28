using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Playground.Shared;

internal sealed class TechnicalTablePlaygroundSample : IDisposable
{
    private const string FixedResourceName = "Gubb.Playground.TechnicalTable.Fixed.gubb";
    private const string AutomaticResourceName = "Gubb.Playground.TechnicalTable.Automatic.gubb";
    private const string ReferenceResourceName = "Gubb.Playground.TechnicalTable.Reference.gubb";

    private readonly PreparedUi _prepared;
    private int _inspectClicks;

    internal UiRoot Root { get; } = new();

    internal static bool TryParseArguments(string[] args, out string resourceName)
    {
        resourceName = string.Empty;
        if (args.Length != 2 || args[0] != "--technical-table") return false;

        resourceName = args[1] switch
        {
            "fixed" => FixedResourceName,
            "auto" => AutomaticResourceName,
            "reference" => ReferenceResourceName,
            _ => string.Empty
        };
        return resourceName.Length > 0;
    }

    internal TechnicalTablePlaygroundSample(string resourceName)
    {
        var registry = CompiledUiRegistry.CreateDefault();
        using Stream stream = typeof(TechnicalTablePlaygroundSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The compiled technical table sample '{resourceName}' is missing.");

        Button? inspectAction = null;
        _prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(stream, registry), new Dictionary<string, EventHandler>
        {
            ["designer-noop"] = (_, _) =>
            {
                Button button = inspectAction
                    ?? throw new InvalidOperationException("The technical table Inspect action was not prepared.");
                _inspectClicks++;
                button.Caption = $"Seen {_inspectClicks}";
            }
        }, registry: registry);

        try
        {
            inspectAction = _prepared.Instance.Find<Button>("inspect-action")
                ?? throw new InvalidOperationException("The technical table Inspect action is missing.");
            Root.SetStyleSheets([_prepared.StyleSheet]);
            Root.AddChild(_prepared.Instance);
        }
        catch
        {
            _prepared.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Root.Dispose();
        _prepared.Dispose();
    }
}
