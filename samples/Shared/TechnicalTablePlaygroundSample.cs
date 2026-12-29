using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Playground.Shared;

internal sealed class TechnicalTablePlaygroundSample : IDisposable
{
    private const string FixedResourceName = "fixed-technical-table.gubb";
    private const string AutomaticResourceName = "automatic-technical-table.gubb";
    private const string ReferenceResourceName = "technical-reference.gubb";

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
        Button? inspectAction = null;
        _prepared = CompiledUiLoader.Prepare(resourceName, new Dictionary<string, EventHandler>
        {
            ["designer-noop"] = (_, _) =>
            {
                Button button = inspectAction
                    ?? throw new InvalidOperationException("The technical table Inspect action was not prepared.");
                _inspectClicks++;
                button.Caption = $"Seen {_inspectClicks}";
            }
        }, assembly: typeof(TechnicalTablePlaygroundSample).Assembly);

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
