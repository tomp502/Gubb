using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Junction;

public abstract class JunctionFormBase : UiForm
{
    private static readonly IReadOnlyList<CompiledComponentRegistration> Components =
        Array.AsReadOnly(new[] { JunctionControl.ComponentRegistration });

    protected JunctionFormBase()
        : base("Gubb.Junction.junction.gubb", new UiWindowOptions("Junction drawing", 960, 650)) { }

    protected JunctionFormBase(bool createInCSharp)
        : base(new UiWindowOptions("Junction drawing (C#)", 960, 650), CreateContent, LoadApplicationStyleSheet()) { }

    protected override IReadOnlyList<CompiledComponentRegistration> GetCompiledComponents() => Components;

    protected override void OnLoad(UiWindow window)
    {
        JunctionControl junction = Instance.Find<JunctionControl>("junction")
            ?? throw new InvalidOperationException("The junction control was not created.");
        Button pause = Instance.Find<Button>("pause-resume")
            ?? throw new InvalidOperationException("The pause button was not created.");
        Label status = Instance.Find<Label>("selection-status")
            ?? throw new InvalidOperationException("The selection readout was not created.");

        void UpdateStatus()
        {
            pause.Caption = junction.IsPaused ? "Resume" : "Pause";
            status.Text = $"Selected: {junction.SelectedService} service · " +
                (junction.IsPaused ? "Paused" : "Moving");
        }

        junction.SelectionChanged += (_, _) => UpdateStatus();
        pause.Click += (_, _) =>
        {
            junction.TogglePaused();
            UpdateStatus();
        };
        UpdateStatus();

        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null)
            Own(testing);
    }

    private static UiInstance CreateContent()
    {
        var root = new UiInstance { Tag = "div", Id = "junction-form" };
        root.AddClass("junction-page");
        root.AddChild(new Label { Id = "title", Text = "Junction services" });
        var junction = new JunctionControl { Id = "junction" };
        root.AddChild(junction);

        var actions = new UiElement { Tag = "div", Id = "actions" };
        actions.AddClass("junction-actions");
        actions.AddChild(new Button { Id = "pause-resume", Caption = "Resume" });
        actions.AddChild(new Label { Id = "selection-status", Text = "Selected: North service · Paused" });
        root.AddChild(actions);
        return root;
    }

    private static StyleSheet LoadApplicationStyleSheet()
    {
        using Stream stream = typeof(JunctionFormBase).Assembly.GetManifestResourceStream(
            "Gubb.Junction.junction.gubb")
            ?? throw new InvalidOperationException("The compiled junction form was not embedded.");
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        foreach (CompiledComponentRegistration component in Components)
            registry.RegisterComponent(component);
        CompiledUiDescription description = CompiledUiCodec.Read(stream, registry);
        return CompiledUiLoader.LoadStyleSheet(description, registry);
    }
}

public sealed class JunctionForm() : JunctionFormBase { }

public sealed class JunctionCSharpForm() : JunctionFormBase(createInCSharp: true) { }
