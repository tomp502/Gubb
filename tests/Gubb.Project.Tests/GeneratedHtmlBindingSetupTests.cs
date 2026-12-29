using System.ComponentModel;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.CustomControls;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.Qt;
using Gubb.Ui;
using Gubb.Xaml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class GeneratedHtmlBindingSetupTests
{
    [Test]
    public void Html_and_xaml_button_captions_replace_the_factory_caption()
    {
        CompiledUiDescription html = HtmlUiCompiler.Compile("""
            <div id="form">
              <button id="save">Save</button>
              <input id="apply" type="button" value="Apply" on-click="apply" />
              <input id="empty" type="button" on-click="empty" />
            </div>
            """);
        CompiledUiDescription xaml = XamlUiCompiler.Compile("""
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Button x:Name="save" Text="Save" />
              <Button x:Name="empty" />
            </View>
            """);
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .UseControlFactory<Button>("button", static _ => new Button("Factory caption"));

        int applyClicks = 0;
        var handlers = new Dictionary<string, EventHandler>
        {
            ["apply"] = (_, _) => applyClicks++,
            ["empty"] = static (_, _) => { }
        };
        using PreparedUi htmlUi = CompiledUiLoader.Prepare(html, handlers, registry);
        using PreparedUi xamlUi = CompiledUiLoader.Prepare(xaml, registry: registry);

        Assert.That(htmlUi.Instance.Find<Button>("save")!.Caption, Is.EqualTo("Save"));
        Assert.That(htmlUi.Instance.Find<Button>("apply")!.Caption, Is.EqualTo("Apply"));
        Assert.That(htmlUi.Instance.Find<Button>("empty")!.Caption, Is.Empty);
        htmlUi.Instance.Find<Button>("apply")!.DispatchClick();
        Assert.That(applyClicks, Is.EqualTo(1));
        Assert.That(xamlUi.Instance.Find<Button>("save")!.Caption, Is.EqualTo("Save"));
        Assert.That(xamlUi.Instance.Find<Button>("empty")!.Caption, Is.Empty);
    }

    [Test]
    public void Embedded_prepare_uses_the_selected_assembly_and_keeps_registered_controls_and_events()
    {
        const string resourceName = "Forms/Customer.gubb";
        CompiledUiDescription firstDescription = HtmlUiCompiler.Compile("""
            <div id="customer">
              <button id="action" on-click="activate">First</button>
            </div>
            """, "customer.html");
        CompiledUiDescription secondDescription = HtmlUiCompiler.Compile("""
            <div id="customer"><label id="caption">Second</label></div>
            """, "customer.html");
        Assembly firstAssembly = CompileEmbeddedResource(Resource(resourceName, firstDescription));
        Assembly secondAssembly = CompileEmbeddedResource(Resource(resourceName, secondDescription));

        int factoryCalls = 0;
        var registry = CompiledUiRegistry.CreateDefault().UseControlFactory<Button>("button", _ =>
        {
            factoryCalls++;
            return new Button();
        });
        int clicks = 0;
        IReadOnlyDictionary<string, EventHandler> handlers = new Dictionary<string, EventHandler>
        {
            ["activate"] = (_, _) => clicks++
        };

        using PreparedUi first = CompiledUiLoader.Prepare(resourceName, handlers, registry, firstAssembly);
        using PreparedUi second = CompiledUiLoader.Prepare(resourceName, registry: registry, assembly: secondAssembly);
        using PreparedUi secondCopy = CompiledUiLoader.Prepare(resourceName, registry: registry, assembly: secondAssembly);

        Button action = first.Instance.GetControl<Button>("action");
        Assert.That(action.Caption, Is.EqualTo("First"));
        Assert.That(second.Instance.GetControl<Label>("caption").Text, Is.EqualTo("Second"));
        Assert.That(secondCopy.Instance.GetControl<Label>("caption"), Is.Not.SameAs(second.Instance.GetControl<Label>("caption")));
        Assert.That(factoryCalls, Is.EqualTo(1));

        action.DispatchClick();
        Assert.That(clicks, Is.EqualTo(1));

        foreach (string unavailableName in new[]
        {
            "Forms/Missing.gubb",
            "forms/Customer.gubb",
            "Customer.gubb"
        })
        {
            InvalidOperationException unavailable = Assert.Throws<InvalidOperationException>(() =>
                CompiledUiLoader.Prepare(unavailableName, assembly: firstAssembly))!;
            Assert.That(unavailable.Message,
                Does.Contain(unavailableName).And.Contains(firstAssembly.GetName().Name!));
        }

        Assembly invalidAssembly = CompileEmbeddedResource(new ResourceDescription(
            "Forms/Invalid.gubb", static () => new MemoryStream([0, 1, 2]), isPublic: false));
        InvalidDataException invalid = Assert.Throws<InvalidDataException>(() =>
            CompiledUiLoader.Prepare("Forms/Invalid.gubb", assembly: invalidAssembly))!;
        Assert.That(invalid.Message, Does.Contain("Forms/Invalid.gubb"));
    }

    [Test]
    public void Embedded_prepare_for_root_uses_the_selected_assembly_for_radio_groups()
    {
        const string resourceName = "Forms/Choice.gubb";
        CompiledUiDescription description = XamlUiCompiler.Compile("""
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <RadioButton x:Name="standard" Group="mode" IsChecked="true" />
              <RadioButton x:Name="express" Group="mode" />
            </View>
            """, "choice.xaml");
        Assembly assembly = CompileEmbeddedResource(Resource(resourceName, description));

        using var owner = new UiRoot();
        using var secondOwner = new UiRoot();
        using PreparedUi prepared = CompiledUiLoader.PrepareForRoot(owner, resourceName, assembly: assembly);
        using PreparedUi secondPrepared = CompiledUiLoader.PrepareForRoot(secondOwner, resourceName, assembly: assembly);
        RadioButton standard = prepared.Instance.GetControl<RadioButton>("standard");
        RadioButton express = prepared.Instance.GetControl<RadioButton>("express");
        RadioButton secondStandard = secondPrepared.Instance.GetControl<RadioButton>("standard");
        RadioButton secondExpress = secondPrepared.Instance.GetControl<RadioButton>("express");

        Assert.That(standard.Group, Is.SameAs(express.Group));
        Assert.That(secondStandard.Group, Is.SameAs(secondExpress.Group));
        Assert.That(secondStandard.Group, Is.Not.SameAs(standard.Group));
        Assert.That(standard.IsChecked, Is.True);
        Assert.That(secondStandard.IsChecked, Is.True);

        secondStandard.Group.SelectedButton = secondExpress;
        Assert.That(secondExpress.IsChecked, Is.True);
        Assert.That(secondStandard.IsChecked, Is.False);
        Assert.That(standard.IsChecked, Is.True);

        standard.Group.SelectedButton = express;
        Assert.That(express.IsChecked, Is.True);
        Assert.That(standard.IsChecked, Is.False);
        Assert.That(secondExpress.IsChecked, Is.True);
    }

    [Test]
    public void Embedded_prepare_resolves_same_named_child_resources_per_assembly_with_a_shared_registry()
    {
        const string parentResourceName = "Forms/Parent.gubb";
        const string childResourceName = "Forms/Child.gubb";
        const string parentHtml = "<div id=\"parent\"><div id=\"notice\" gubb-src=\"Child.gubb\"></div></div>";
        CompiledUiDescription CompileChild(string text) => HtmlUiCompiler.Compile($$"""
            <div><label id="status">{{text}}</label></div>
            """);
        CompiledUiDescription childA = CompileChild("Assembly A");
        CompiledUiDescription childB = CompileChild("Assembly B");
        CompiledUiDescription parent = HtmlUiCompiler.CompileWithBindings(parentHtml, "Parent.html", includeSourceMap: false,
            bindings: null, resolveAsset: (_, _) => (childResourceName, childA));
        Assembly assemblyA = CompileEmbeddedResource(
            Resource(parentResourceName, parent), Resource(childResourceName, childA));
        Assembly assemblyB = CompileEmbeddedResource(
            Resource(parentResourceName, parent), Resource(childResourceName, childB));
        var registry = CompiledUiRegistry.CreateDefault();

        string ReadChildText(Assembly assembly)
        {
            using PreparedUi prepared = CompiledUiLoader.Prepare(parentResourceName, registry: registry, assembly: assembly);
            return prepared.Instance.FindAll<Label>("status").Single().Text;
        }

        Assert.That(ReadChildText(assemblyA), Is.EqualTo("Assembly A"));
        Assert.That(ReadChildText(assemblyB), Is.EqualTo("Assembly B"));
        Assert.That(ReadChildText(assemblyA), Is.EqualTo("Assembly A"));
    }

    [TestCase("html")]
    [TestCase("xaml")]
    public void Generated_panel_observes_replacement_and_keeps_the_surviving_editor(string language)
    {
        using var directory = new TemporaryDirectory();
        string file = Path.Combine(directory.Path, "Order." + language);
        File.WriteAllText(file, language == "html" ? """
            <div id="order" gubb-model="Samples.RootModel">
              <div id="lines" bind-items="Lines" gubb-item-template="Line.gubb"> </div>
            </div>
            """ : """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="order" Model="Samples.RootModel">
              <Panel x:Name="lines" BindItems="Lines" ItemTemplate="Line.gubb" />
            </View>
            """);
        const string resource = "Store.CustomLine.gubb";
        HtmlBindingPlan.Card Resolve(string owner, string reference)
        {
            Assert.That(reference, Is.EqualTo("Line.gubb"));
            return new(resource, "Samples.Line", "Samples.LineView");
        }

        HtmlBindingPlan? plan = null;
        var host = language == "html"
            ? HtmlUiCompiler.CompileRelativeHtmlFile(file, file, false, directory.Path,
                bindings: observed => plan = observed, resolveCard: Resolve).Description
            : XamlUiCompiler.CompileRelativeXamlFile(file, file, false, directory.Path,
                bindings: observed => plan = observed, resolveCard: Resolve).Description;
        HtmlBindingPlan? child = null;
        var card = HtmlUiCompiler.CompileWithBindings("""
            <div id="card" gubb-model="Samples.Line">
              <input id="quantity" type="number" min="1" bind-value="Quantity">
            </div>
            """, "Line.html", false, observed => child = observed);
        const string models = """
            using System;
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            namespace Samples;
            public sealed class Line : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public int Quantity { get; set; } = 1;
                public bool Connected => PropertyChanged is not null;
            }
            public sealed class RootModel : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                private ObservableCollection<Line> _lines = new();
                private ObservableCollection<Line>? _retiredLines;
                private Action? _onLinesRead;
                private System.Collections.Generic.IReadOnlyList<Line> _source;

                public RootModel() => _source = _lines;

                public System.Collections.Generic.IReadOnlyList<Line> Lines
                {
                    get
                    {
                        Action? onRead = _onLinesRead;
                        _onLinesRead = null;
                        onRead?.Invoke();
                        return _source;
                    }
                    private set => _source = value;
                }

                public void Load()
                {
                    _lines.Add(new Line());
                    _lines.Add(new Line());
                }

                public void FailRead(bool notifyAgain)
                {
                    _retiredLines = _lines;
                    _lines = new() { _retiredLines[0] };
                    Lines = _lines;
                    _onLinesRead = () =>
                    {
                        if (notifyAgain)
                            PropertyChanged?.Invoke(this, new(nameof(Lines)));
                        throw new InvalidOperationException("lines getter failed");
                    };
                    PropertyChanged?.Invoke(this, new(nameof(Lines)));
                }

                public void MutateRetiredLines() => _retiredLines!.Add(new Line());

                public void Reconnect()
                {
                    _lines.Add(new Line());
                    PropertyChanged?.Invoke(this, new(nameof(Lines)));
                }

                public void Disconnect()
                {
                    Lines = System.Array.Empty<Line>();
                    try { PropertyChanged?.Invoke(this, new(nameof(Lines))); }
                    finally { _lines.Add(new Line()); }
                }
                public bool Replace()
                {
                    var old = _lines;
                    _lines = new() { old[1] };
                    Lines = _lines;
                    PropertyChanged?.Invoke(this, new(nameof(Lines)));
                    bool disconnected = !old[0].Connected;
                    old.Clear();
                    return disconnected;
                }
                public bool Connected => PropertyChanged is not null || Lines[0].Connected;
            }
            """;
        GeneratedWitness witness = CompileGenerated(plan!.GenerateCSharp("Samples.Bindings", "Order.gubb"),
            models + Environment.NewLine + child!.GenerateCSharp("LineView", resource),
            Resource("Order.gubb", host), Resource(resource, card));
        using var parent = new UiElement();
        var faults = new List<UiBindingFault>();
        MethodInfo bind = witness.Bindings.GetMethod("BindWithDiagnostics", BindingFlags.Static | BindingFlags.NonPublic)!;
        using var attachment = CompiledUiLoader.CreateIn(parent, witness.Bindings.Assembly, "Order.gubb", witness.Model,
            (form, model) => (IUiEditBinding)Invoke(bind,
                [form, model, new Action<UiBindingFault>(faults.Add)])!);
        var panel = ((UiInstance)parent.Children.Single()).Find<UiElement>("lines")!;
        Assert.That(panel.Children, Is.Empty);

        Type type = witness.Model.GetType();
        type.GetMethod("Load")!.Invoke(witness.Model, null);
        var first = (UiInstance)panel.Children[0];
        var second = (UiInstance)panel.Children[1];
        var quantity = second.GetControl<TextBox>("quantity");
        quantity.Text = "-";
        var refusal = Assert.Throws<TargetInvocationException>(() => type.GetMethod("Disconnect")!.Invoke(witness.Model, null));
        Assert.That(refusal!.InnerException, Is.TypeOf<ArgumentException>());
        Assert.That(panel.Children, Has.Count.EqualTo(2));
        Assert.That(attachment.TryCommitEdits(out var unavailable), Is.False);
        Assert.That(unavailable!.Control, Is.SameAs(panel));
        Assert.That(type.GetMethod("Replace")!.Invoke(witness.Model, null), Is.True);
        Assert.That(first.IsDisposed, Is.True);
        Assert.That(panel.Children.Single(), Is.SameAs(second));
        Assert.That(quantity.Text, Is.EqualTo("-"));
        Assert.That(attachment.HasPendingEdits, Is.True);
        Assert.That(attachment.TryCommitEdits(out var error), Is.False);
        Assert.That(error!.Control, Is.SameAs(quantity));

        quantity.Text = "7";
        Assert.That(attachment.TryCommitEdits(out _), Is.True);
        MethodInfo failRead = type.GetMethod("FailRead")!;
        var failure = Assert.Throws<TargetInvocationException>(() => failRead.Invoke(witness.Model, [false]))!;
        Assert.That(failure.InnerException, Is.TypeOf<InvalidOperationException>());
        UiBindingFault fault = faults.Single();
        Assert.That(fault.Error, Is.SameAs(failure.InnerException));
        Assert.That(fault.TargetId, Is.EqualTo("lines"));
        Assert.That(fault.MemberName, Is.EqualTo("Lines"));
        Assert.That(fault.Direction, Is.EqualTo(UiBindingFaultDirection.ModelToTarget));
        type.GetMethod("MutateRetiredLines")!.Invoke(witness.Model, null);
        Assert.That(panel.Children, Has.Count.EqualTo(1));
        Assert.That(attachment.TryCommitEdits(out unavailable), Is.False);
        Assert.That(unavailable!.Control, Is.SameAs(panel));

        type.GetMethod("Reconnect")!.Invoke(witness.Model, null);
        Assert.That(panel.Children, Has.Count.EqualTo(2));
        Assert.That(panel.Children[0], Is.SameAs(second));
        Assert.That(second.IsDisposed, Is.False);
        Assert.That(quantity.Text, Is.EqualTo("7"));
        Assert.That(attachment.TryCommitEdits(out _), Is.True);

        var nested = Assert.Throws<TargetInvocationException>(() => failRead.Invoke(witness.Model, [true]))!;
        Assert.That(faults, Has.Count.EqualTo(2));
        Assert.That(faults[1].Error, Is.SameAs(nested.InnerException));
        Assert.That(panel.Children.Single(), Is.SameAs(second));
        quantity.Text = "8";
        Assert.That(attachment.TryCommitEdits(out _), Is.True);
        attachment.Dispose();
        Assert.That(type.GetProperty("Connected")!.GetValue(witness.Model), Is.False);
    }

    [Test]
    public void Mixed_cards_match_derived_models_first_and_report_the_unreachable_arm_at_its_declaration()
    {
        using var folder = new TemporaryDirectory();
        string file = Path.Combine(folder.Path, "Feed.html");
        const string feed = """
            <div id="form" gubb-model="Samples.RootModel">
              <div id="activities" bind-items="Items">
                <gubb-item-template src="Alert.gubb"></gubb-item-template>
                <!-- Keep the specific model above its base. -->
                <gubb-item-template src="Message.gubb"></gubb-item-template>
              </div>
              <label id="loading" bind-visible="Loading">Loading</label>
              <label id="empty" bind-visible="Empty">No activities</label>
              <button id="retry" bind-visible="Failed" bind-command="Retry">Retry</button>
            </div>
            """;
        const string models = """
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            namespace Samples;
            public class Message : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public int Count { get; set; } = 3;
            }
            public sealed class Alert : Message { }
            public sealed class RootModel : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public ObservableCollection<object> Items { get; } = [];
                public System.Windows.Input.ICommand Retry { get; set; } = null!;
                public bool Loading { get; private set; } = true;
                public bool Failed { get; private set; }
                public bool Empty => !Loading && !Failed && Items.Count == 0;
                public void Complete()
                {
                    Loading = false;
                    Failed = false;
                    PropertyChanged?.Invoke(this, new(null));
                }
                public void Load()
                {
                    Items.Add(new Message());
                    Items.Add(new Alert());
                    Complete();
                }
                public void Fail()
                {
                    Failed = true;
                    PropertyChanged?.Invoke(this, new(null));
                }
                public void Move() => Items.Move(0, 1);
                public void Unknown() => Items.Add(new object());
                public void Correct() => Items[2] = new Alert();
            }
            """;

        var cards = new Dictionary<string, HtmlBindingPlan.Card>();
        var resources = new List<ResourceDescription>();
        string source = models;
        foreach (string name in new[] { "Message", "Alert" })
        {
            string resource = "Shop." + name + ".gubb";
            HtmlBindingPlan? plan = null;
            int width = name == "Message" ? 124 : 176;
            var view = HtmlUiCompiler.CompileWithBindings($$"""
                <style>.activity { display: block; width: {{width}}px; }</style>
                <div id="{{name}}" class="activity" gubb-model="Samples.{{name}}">
                  <input id="value" type="number" bind-value="Count">
                </div>
                """, name + ".html", false, captured => plan = captured);
            cards.Add(name + ".gubb", plan!.ToCard(resource, "Samples." + name + "View"));
            source += Environment.NewLine + plan.GenerateCSharp(name + "View", resource);
            resources.Add(Resource(resource, view));
        }

        HtmlBindingPlan? host = null;
        CompiledUiDescription Compile(string html)
        {
            File.WriteAllText(file, html);
            return HtmlUiCompiler.CompileRelativeHtmlFile(file, file, false, folder.Path,
                bindings: plan => host = plan, resolveCard: (_, name) => cards[name]).Description;
        }

        Compile(feed.Replace("Alert.gubb", "Base.gubb").Replace("Message.gubb", "Alert.gubb")
            .Replace("Base.gubb", "Message.gubb"));
        var compilation = CreateCompilation(host!.GenerateCSharp("Samples.Bindings"), source);
        var unreachable = compilation.GetDiagnostics().Single(diagnostic => diagnostic.Id == "CS8510");
        var location = unreachable.Location.GetMappedLineSpan();
        Assert.That((Path.GetFullPath(location.Path), location.StartLinePosition.Line + 1), Is.EqualTo((file, 5)));

        var tree = Compile(feed);
        var encoded = CardBuildData.Encode(tree, host, "Samples.Bindings");
        var (definition, data) = CardBuildData.Read(new MemoryStream(encoded));
        var imported = data!.Validate(definition, "Feed.gubb", null,
            resolveCard: name => cards.Values.Single(card => card.ResourceName == name));
        resources.Add(Resource("Feed.gubb", definition));
        var witness = CompileGenerated(imported.GenerateCSharp(data.BindingClass, "Feed.gubb"), source, resources.ToArray());
        void Change(string method) => Invoke(witness.Model.GetType().GetMethod(method)!, witness.Model);
        witness.Model.GetType().GetProperty("Retry")!.SetValue(witness.Model, new TestCommand(() => Change("Complete")));
        using var hostRoot = new UiRoot();
        var parent = new UiElement { Tag = "div" };
        hostRoot.AddChild(parent);
        using var repeat = CompiledUiLoader.CreateIn(parent, witness.Bindings.Assembly, "Feed.gubb", witness.Model,
            (form, _) => (IUiEditBinding)Attach(witness, form));
        var form = (UiInstance)parent.Children.Single();
        var panel = form.GetControl<UiElement>("activities");
        var empty = form.GetControl<Label>("empty");
        var retry = form.GetControl<Button>("retry");
        Assert.That(form.GetControl<Label>("loading").HasBindingVisibilityHide, Is.False);
        Assert.That(empty.HasBindingVisibilityHide, Is.True);
        Change("Complete");
        Assert.That(empty.HasBindingVisibilityHide, Is.False);
        Change("Load");
        Assert.That(empty.HasBindingVisibilityHide, Is.True);
        using var layout = new ControlCoordinator(hostRoot, static () => { },
            measureText: static (text, _, size, _, _, _, _, _) =>
                new Gubb.Layout.TextContentMetrics(text.Length * 7, text.Length * 7, size * 1.2));
        layout.Update(new LogicalBounds(0, 0, 600, 400));
        var message = (UiInstance)panel.Children[0];
        Assert.That(layout.TryGetObservationPlacement(message, out var first, out _), Is.True);
        Assert.That(layout.TryGetObservationPlacement((UiInstance)panel.Children[1], out var second, out _), Is.True);
        Assert.That((first.Width, second.Width), Is.EqualTo((124d, 176d)));
        Assert.That(message.Id, Is.EqualTo("Message"));
        Assert.That(((UiInstance)panel.Children[1]).Id, Is.EqualTo("Alert"));
        var editor = message.GetControl<TextBox>("value");
        editor.Text = "-";
        Change("Fail");
        Assert.That(retry.HasBindingVisibilityHide, Is.False);
        retry.DispatchClick();
        Assert.That(retry.HasBindingVisibilityHide, Is.True);
        Assert.That(panel.Children[0], Is.SameAs(message));
        Assert.That(editor.Text, Is.EqualTo("-"));

        Change("Move");
        var failure = Assert.Throws<NotSupportedException>(() => Change("Unknown"));
        Assert.That(failure!.Message, Does.Contain("activities").And.Contain("System.Object"));
        Assert.That(panel.Children, Has.Count.EqualTo(2));
        Change("Correct");
        Assert.That(((UiInstance)panel.Children[2]).Id, Is.EqualTo("Alert"));
        Assert.That(panel.Children[1], Is.SameAs(message));
        Assert.That(repeat.TryCommitEdits(out var error), Is.False);
        Assert.That(error!.Control, Is.SameAs(editor));
    }

    [Test]
    public void Nested_repeats_follow_their_owner_and_keep_the_moved_editor()
    {
        using var folder = new TemporaryDirectory();
        const string rootResource = "Orders.gubb";
        const string orderResource = "Order.gubb";
        const string lineResource = "Line.gubb";
        HtmlBindingPlan? line = null;
        var lineTree = HtmlUiCompiler.CompileWithBindings("""
            <div id="line" gubb-model="Samples.Line">
              <label id="product" bind-text="Product"></label>
              <input id="quantity" type="number" bind-value="Quantity">
              <button id="remove" bind-command="$parent.RemoveCommand" bind-command-parameter="$item">Remove</button>
            </div>
            """, "Line.html", false, value => line = value);
        var (order, orderTree) = CompileHost("Order", "Lines", line!.ToCard(lineResource, "Samples.LineView"));
        var (root, rootTree) = CompileHost("RootModel", "Orders", order.ToCard(orderResource, "Samples.OrderView"));

        (HtmlBindingPlan, CompiledUiDescription) CompileHost(string type, string member, HtmlBindingPlan.Card child)
        {
            string file = Path.Combine(folder.Path, type + ".html");
            File.WriteAllText(file, $"""
                <div id="form" gubb-model="Samples.{type}">
                  <div id="items" bind-items="{member}" gubb-item-template="{child.ResourceName}"></div>
                </div>
                """);
            HtmlBindingPlan? host = null;
            var result = HtmlUiCompiler.CompileRelativeHtmlFile(file, file, false, folder.Path,
                bindings: value => host = value, resolveCard: (_, _) => child);
            return (host!, result.Description);
        }

        const string models = """
            using System;
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            using System.Windows.Input;
            namespace Samples;
            public sealed class Line : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public bool Connected => PropertyChanged is not null;
                public string Product => "Tea";
                public int Quantity { get; set; } = 2;
            }

            public sealed class Remove(Order order, bool enabled) : ICommand
            {
                public event EventHandler? CanExecuteChanged { add { } remove { } }
                public bool CanExecute(object? parameter) => enabled;
                public void Execute(object? parameter)
                {
                    order.Calls++;
                    order.Lines.Remove((Line)parameter!);
                }
            }

            public sealed class Order : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public ObservableCollection<Line> Lines { get; private set; } = [new()];
                public int Calls;
                private ICommand _remove;
                public bool Reject { get; set; }
                public ICommand RemoveCommand => Reject ? throw new InvalidOperationException("Unavailable") : _remove;
                public Order() => _remove = new Remove(this, false);
                public void AddWithoutCommand()
                {
                    Reject = true;
                    try { Lines.Add(new Line()); }
                    finally { Reject = false; }
                }
                public bool FailedLineConnected => Lines[1].Connected;
                public void Correct() => Lines.RemoveAt(1);
                public void Enable()
                {
                    _remove = new Remove(this, true);
                    PropertyChanged?.Invoke(this, new(nameof(RemoveCommand)));
                }
                public void Replace()
                {
                    var old = Lines;
                    Lines = [old[0]];
                    PropertyChanged?.Invoke(this, new(nameof(Lines)));
                    old.Clear();
                }
                public void ReplaceWithoutDelivery() => Lines = [Lines[0]];
                public void NotifyLines() => PropertyChanged?.Invoke(this, new(nameof(Lines)));
                public bool Connected => PropertyChanged is not null || (Lines.Count != 0 && Lines[0].Connected);
            }

            public sealed class RootModel : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public Order North { get; } = new();
                public Order South { get; } = new();
                public ObservableCollection<Order> Orders { get; }
                public RootModel() => Orders = [North, South];
                public void Move() => Orders.Move(1, 0);
                public bool Connected => PropertyChanged is not null || North.Connected || South.Connected;
            }
            """;
        GeneratedWitness witness = CompileGenerated(root.GenerateCSharp("Samples.Bindings", rootResource),
            models + Environment.NewLine + order.GenerateCSharp("OrderView", orderResource)
                + Environment.NewLine + line.GenerateCSharp("LineView", lineResource),
            Resource(rootResource, rootTree), Resource(orderResource, orderTree), Resource(lineResource, lineTree));
        using var parent = new UiElement();
        var faults = new List<UiBindingFault>();
        MethodInfo bind = witness.Bindings.GetMethod("BindWithDiagnostics", BindingFlags.Static | BindingFlags.NonPublic)!;
        IUiEditBinding AttachDesk() => CompiledUiLoader.CreateIn(parent, witness.Bindings.Assembly, rootResource, witness.Model,
            (form, model) => (IUiEditBinding)Invoke(bind, [form, model, new Action<UiBindingFault>(faults.Add)])!);

        object north = GetPropertyObject(witness.Model, "North");
        PropertyInfo reject = north.GetType().GetProperty("Reject")!;
        reject.SetValue(north, true);
        var failure = Assert.Throws<InvalidOperationException>(() => AttachDesk());
        Assert.That(faults, Has.Count.EqualTo(1));
        Assert.That(faults[0].Error, Is.SameAs(failure));
        Assert.That(faults[0].MemberName, Is.EqualTo("RemoveCommand"));
        Assert.That(parent.Children, Is.Empty);
        Assert.That(GetPropertyObject(witness.Model, "Connected"), Is.False);
        reject.SetValue(north, false);
        using var attachment = AttachDesk();

        var orders = ((UiInstance)parent.Children.Single()).GetControl<UiElement>("items");
        UiElement Lines(int index) => ((UiInstance)orders.Children[index]).GetControl<UiElement>("items");
        var northLines = Lines(0);
        var southLines = Lines(1);
        var southLine = (UiInstance)southLines.Children.Single();
        var editor = southLine.GetControl<TextBox>("quantity");
        var button = ((UiInstance)northLines.Children.Single()).GetControl<Button>("remove");
        object south = GetPropertyObject(witness.Model, "South");

        Assert.Throws<InvalidOperationException>(() =>
            Invoke(north.GetType().GetMethod("AddWithoutCommand")!, north));
        Assert.That(GetPropertyObject(north, "FailedLineConnected"), Is.False);
        Assert.That(northLines.Children, Has.Count.EqualTo(1));
        Assert.That(attachment.HasPendingEdits, Is.False);
        Assert.That(attachment.TryCommitEdits(out var missing), Is.False);
        Assert.That(missing!.Control, Is.SameAs(northLines));
        north.GetType().GetMethod("Correct")!.Invoke(north, null);
        Assert.That(attachment.TryCommitEdits(out _), Is.True);

        // A later setter catches a failed child binding after the desk has accepted its rows.
        var later = new TestEdits(() => Assert.Throws<InvalidOperationException>(() =>
            Invoke(north.GetType().GetMethod("AddWithoutCommand")!, north)));
        GeneratedEdit[] edits =
        [
            new(0, "form", null, orders, attachment),
            new(1, "form", null, orders, later)
        ];
        Assert.That(GeneratedEdit.TryCommitEdits(edits, orders, () => true, out var nestedMissing), Is.False);
        Assert.That(nestedMissing!.Control, Is.SameAs(orders));
        north.GetType().GetMethod("Correct")!.Invoke(north, null);
        Assert.That(attachment.TryCommitEdits(out _), Is.True);

        // Simulate a notification interrupted by another subscriber. Even the same line can be in a new list.
        south.GetType().GetMethod("ReplaceWithoutDelivery")!.Invoke(south, null);
        Assert.That(southLines.Children.Single(), Is.SameAs(southLine));
        Assert.That(attachment.TryCommitEdits(out var missedList), Is.False);
        Assert.That(missedList!.Control, Is.SameAs(southLines));
        south.GetType().GetMethod("NotifyLines")!.Invoke(south, null);
        Assert.That(southLines.Children.Single(), Is.SameAs(southLine));
        Assert.That(attachment.TryCommitEdits(out _), Is.True);

        editor.Text = "";
        witness.Model.GetType().GetMethod("Move")!.Invoke(witness.Model, null);
        Assert.That(Lines(0), Is.SameAs(southLines));
        button.DispatchClick();
        Assert.That(northLines.Children, Has.Count.EqualTo(1));
        north.GetType().GetMethod("Enable")!.Invoke(north, null);
        button.DispatchClick();
        Assert.That(GetInt(north, "Calls"), Is.EqualTo(1));
        Assert.That(GetInt(south, "Calls"), Is.Zero);
        Assert.That(northLines.Children, Is.Empty);
        Assert.That(button.IsDisposed, Is.True);

        south.GetType().GetMethod("Replace")!.Invoke(south, null);
        Assert.That(southLines.Children.Single(), Is.SameAs(southLine));
        Assert.That(attachment.TryCommitEdits(out var error), Is.False);
        Assert.That(error!.Control, Is.SameAs(editor));
        Assert.That(editor.Text, Is.Empty);
        attachment.Dispose();
        Assert.That(southLine.IsDisposed, Is.True);
        Assert.That(GetPropertyObject(witness.Model, "Connected"), Is.False);
    }

    [Test]
    public void Generated_For_defers_creation_and_the_repeat_commits_the_actual_editor_in_panel_order()
    {
        const string name = "Cart.Line.gubb";
        HtmlBindingPlan? plan = null;
        var description = HtmlUiCompiler.CompileWithBindings("""
            <style>.amount { padding-left: 17px; }</style>
            <div id="line" gubb-model="Samples.RootModel">
              <label id="caption" for="quantity">Quantity</label>
              <input id="quantity" class="amount" type="number" bind-value="Quantity">
            </div>
            """, "Line.html", includeSourceMap: false, bindings: value => plan = value);
        const string source = """
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            using Gubb.Controls;
            using Gubb.Ui;
            namespace Samples;
            public sealed class RootModel : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public int Quantity { get; set; } = 3;
                public readonly ObservableCollection<RootModel> Items = new();
                public IUiEditBinding Repeat(UiElement panel) => UiBinding.BindRepeated(panel, Items, Bindings.For);
                public void AddPair()
                {
                    Items.Add(this);
                    Items.Add(new RootModel());
                }
                public void MoveSecond() => Items.Move(1, 0);
                public void RemoveFirst() => Items.RemoveAt(0);
                public bool HasListeners => PropertyChanged is not null;
            }
            """;
        GeneratedWitness witness = CompileGenerated(plan!.GenerateCSharp("Samples.Bindings", name), source,
            Resource(name, description));
        Type type = witness.Model.GetType();
        witness.Bindings.GetMethod("For", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [witness.Model]);
        Assert.That(type.GetProperty("HasListeners")!.GetValue(witness.Model), Is.False);

        using var root = new UiRoot();
        var panel = new UiElement { Tag = "div" };
        root.AddChild(panel);
        using var repeat = (IUiEditBinding)type.GetMethod("Repeat")!.Invoke(witness.Model, [panel])!;
        Assert.That(panel.Children, Is.Empty);
        type.GetMethod("AddPair")!.Invoke(witness.Model, null);
        var first = (UiInstance)panel.Children[0];
        var second = (UiInstance)panel.Children[1];
        var quantity = second.GetControl<TextBox>("quantity");
        new Gubb.Styling.StyleResolver().Update(root);
        Assert.That(quantity.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.PaddingLeft, out var padding), Is.True);
        Assert.That(padding.Value, Is.EqualTo(17));
        quantity.Text = "";
        first.GetControl<TextBox>("quantity").Text = "-";
        type.GetMethod("MoveSecond")!.Invoke(witness.Model, null);
        Assert.That(panel.Children[0], Is.SameAs(second));
        Assert.That(second.GetControl<Label>("caption").Target, Is.SameAs(quantity));
        Assert.That(repeat.HasPendingEdits, Is.True);
        Assert.That(repeat.TryCommitEdits(out var error), Is.False);
        Assert.That(error!.Control, Is.SameAs(quantity));
        type.GetMethod("RemoveFirst")!.Invoke(witness.Model, null);
        Assert.That(second.IsDisposed, Is.True);
        first.GetControl<TextBox>("quantity").Text = "9";
        Assert.That(repeat.TryCommitEdits(out _), Is.True);
        Assert.That(type.GetProperty("Quantity")!.GetValue(witness.Model), Is.EqualTo(9));
        repeat.Dispose();
        Assert.That(type.GetProperty("HasListeners")!.GetValue(witness.Model), Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void An_owned_photo_reports_missing_files_and_stops_reporting_after_removal(bool repeated)
    {
        const string name = "Gallery.Photo.gubb";
        HtmlBindingPlan? plan = null;
        var description = HtmlUiCompiler.CompileWithBindings("""
            <div id="card" gubb-model="Samples.RootModel">
              <img id="preview" bind-source-path="PhotoPath">
            </div>
            """, "Photo.html", includeSourceMap: false, bindings: value => plan = value);
        const string source = """
            using System;
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            using Gubb.Controls;
            using Gubb.Ui;
            namespace Samples;
            public sealed class RootModel : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public string PhotoPath { get; private set; } = "missing-first-photo.jpg";
                private readonly ObservableCollection<RootModel> photos = new();

                public IUiEditBinding Show(UiElement parent, bool repeated, Action<UiBindingFault> report)
                {
                    if (!repeated)
                        return Bindings.CreateIn(parent, this, onFault: report);

                    photos.Add(new RootModel { PhotoPath = string.Empty });
                    photos.Add(this);
                    return UiBinding.BindRepeated(parent, photos, Bindings.For, onFault: report);
                }

                public void ReplacePhoto()
                {
                    PhotoPath = "missing-next-photo.jpg";
                    PropertyChanged?.Invoke(this, new(nameof(PhotoPath)));
                }

                public void Remove() => photos.RemoveAt(1);
            }
            """;
        var witness = CompileGenerated(plan!.GenerateCSharp("Samples.Bindings", name), source, Resource(name, description));
        var model = witness.Model;
        using var posts = new WindowPostQueueContractTests.ImageBindingPosts();
        using var context = new UiSynchronizationContextScope(posts.Context);
        using var panel = new UiElement { Tag = "div" };
        var faults = new List<UiBindingFault>();
        using var binding = (IUiEditBinding)model.GetType().GetMethod("Show")!.Invoke(model,
            [panel, repeated, (Action<UiBindingFault>)faults.Add])!;

        posts.RunNext();
        var fault = faults.Single();
        Assert.That(fault.Error, Is.TypeOf<FileNotFoundException>());
        Assert.That(((FileNotFoundException)fault.Error).FileName, Does.EndWith("missing-first-photo.jpg"));
        Assert.That((fault.TargetId, fault.MemberName, fault.Direction),
            Is.EqualTo(("preview", "PhotoPath", UiBindingFaultDirection.ModelToTarget)));

        model.GetType().GetMethod("ReplacePhoto")!.Invoke(model, null);
        var lateFailure = posts.CaptureNext();
        if (repeated)
            model.GetType().GetMethod("Remove")!.Invoke(model, null);
        else
            binding.Dispose();
        lateFailure();
        Assert.That(faults, Has.Count.EqualTo(1));
    }

    [Test]
    public void Embedded_view_uses_its_own_resource_and_releases_only_the_child_it_created()
    {
        const string name = "Shop.Views.CustomReports";
        const string noticeName = "Shared.Notice.gubb";
        var notice = HtmlUiCompiler.Compile("""<div><label id="status">Report</label></div>""");
        HtmlBindingPlan? plan = null;
        var description = HtmlUiCompiler.CompileWithBindings("""
            <div id="reports" gubb-model="Samples.RootModel">
              <div id="notice" gubb-src="Notice.gubb"></div>
              <div id="section" gubb-component="shop.section" heading="Filters"></div>
              <gubb-scroll-panel id="scroll" viewport-height="80">
                <div style="height: 300px"><input id="filter" bind-value="First"></div>
              </gubb-scroll-panel>
              <button id="apply" on-click="apply">Apply</button>
            </div>
            """, "Reports.html", includeSourceMap: false, bindings: value => plan = value,
            resolveAsset: (_, _) => (noticeName, notice));
        GeneratedWitness witness = CompileEmbedded(plan!, description, name, Resource(noticeName, notice));
        MethodInfo create = witness.Bindings.GetMethod("CreateIn", BindingFlags.Static | BindingFlags.NonPublic)!;
        using var root = new UiRoot();
        using var parent = new UiInstance { Tag = "div" };
        var reports = new UiElement { Tag = "div" };
        reports.AddChild(parent);
        var tabs = new TabView([("Orders", new UiElement { Tag = "div" }), ("Reports", reports)]);
        root.AddChild(tabs);
        tabs.SelectedIndex = 1;
        var heading = new Label { Text = "Reports" };
        parent.AddChild(heading);
        var registry = CompiledUiRegistry.CreateDefault();
        var shellNotice = HtmlUiCompiler.Compile("""<div><label id="status">Shell</label></div>""");
        registry.RegisterTemplateResource(noticeName, CompiledUiLoader.LoadTemplate(shellNotice));
        int clicks = 0;
        var handlers = new Dictionary<string, EventHandler> { ["apply"] = (_, _) => clicks++ };

        IUiEditBinding Create(object model) => (IUiEditBinding)create.Invoke(null, [parent, model, handlers, registry, null])!;

        Assert.That(Assert.Throws<TargetInvocationException>(() => Create(witness.Model))!.InnerException!.Message,
            Does.Contain("shop.section"));
        registry.RegisterComponent(new CompiledComponentRegistration("shop.section",
            new Dictionary<string, string> { ["heading"] = "Default" },
            values => new Label { Text = values["heading"] }));
        Assert.That(Assert.Throws<TargetInvocationException>(() =>
            create.Invoke(null, [parent, witness.Model, null, registry, null]))!.InnerException!.Message,
            Does.Contain(name).And.Contain("apply"));
        SetField(witness.Model, "OnFirstGet", (Action)(() => throw new InvalidOperationException("filter failed")));
        Assert.That(Assert.Throws<TargetInvocationException>(() => Create(witness.Model))!.InnerException!.Message,
            Does.Contain("filter failed"));
        Assert.That(parent.Children, Is.EqualTo(new[] { heading }));

        using var first = Create(witness.Model);
        object secondModel = Activator.CreateInstance(witness.Model.GetType())!;
        using var second = Create(secondModel);
        var left = (UiInstance)parent.Children[1];
        var right = (UiInstance)parent.Children[2];
        Assert.That(left.GetControl<Label>("section").Text, Is.EqualTo("Filters"));
        Assert.That(right.FindAll<Label>("status").Single().Text, Is.EqualTo("Report"));
        left.GetControl<Button>("apply").DispatchClick();
        Assert.That(clicks, Is.EqualTo(1));

        left.GetControl<TextBox>("filter").Text = "Left";
        Assert.That(GetProperty(witness.Model, "First"), Is.EqualTo("Left"));
        Assert.That(right.GetControl<TextBox>("filter").Text, Is.EqualTo("First"));
        first.Dispose();
        Assert.That(left.IsDisposed, Is.True);
        Assert.That(parent.Children, Is.EqualTo(new UiElement[] { heading, right }));
        SetProperty(secondModel, "First", "Still active");
        Assert.That(right.GetControl<TextBox>("filter").Text, Is.EqualTo("Still active"));

        var viewport = right.GetControl<ScrollPanel>("scroll").Viewport;
        using var coordinator = new ControlCoordinator(root, static () => { },
            measureText: static (text, _, size, _, _, _, _, _) =>
                new Gubb.Layout.TextContentMetrics(text.Length * 7, text.Length * 7, size * 1.2));
        LogicalBounds bounds = new(0, 0, 480, 360);
        coordinator.Update(bounds);
        viewport.ScrollTo(45);
        tabs.SelectedIndex = 0;
        coordinator.Update(bounds);
        tabs.SelectedIndex = 1;
        coordinator.Update(bounds);
        Assert.That(viewport.Offset, Is.EqualTo(45));

        reports.RemoveChild(parent);
        parent.Dispose();
        Assert.That(GetInt(secondModel, "Removes"), Is.EqualTo(GetInt(secondModel, "Adds")));
        second.Dispose();
    }

    [Test]
    public void Embedded_view_rolls_back_a_failed_insertion_and_respects_a_transfer()
    {
        const string name = "Shop.Custom.gubb";
        HtmlBindingPlan? plan = null;
        var description = HtmlUiCompiler.CompileWithBindings("""
            <div id="view" gubb-model="Samples.RootModel">
              <label id="field" bind-text="First"></label>
            </div>
            """, "View.html", includeSourceMap: false, bindings: value => plan = value);
        GeneratedWitness witness = CompileEmbedded(plan!, description, name);
        MethodInfo create = witness.Bindings.GetMethod("CreateIn", BindingFlags.Static | BindingFlags.NonPublic)!;
        using var container = new UiInstance();
        using var other = new UiInstance();
        var insertionError = new InvalidOperationException("insertion failed");
        var removalError = new InvalidOperationException("disconnection failed");
        SetField(witness.Model, "RemoveError", removalError);
        SetField(witness.Model, "ThrowOnRemove", true);
        UiInstance? observed = null;
        container.AttachTreeWithChangeDetails((_, kind) =>
        {
            if (kind != UiChangeKind.Structure || container.Children.Count == 0) return;
            observed = (UiInstance)container.Children.Single();
            throw insertionError;
        });
        try
        {
            var failure = Assert.Throws<TargetInvocationException>(() =>
                create.Invoke(null, [container, witness.Model, null, null, null]))!;
            var errors = ((AggregateException)failure.InnerException!).Flatten().InnerExceptions;
            Assert.That(errors, Is.EqualTo(new[] { insertionError, removalError }));
            Assert.That(container.Children, Is.Empty);
            Assert.That(observed!.IsDisposed, Is.True);
        }
        finally
        {
            container.DetachTree();
        }

        SetField(witness.Model, "ThrowOnRemove", false);
        using var view = (IUiEditBinding)create.Invoke(null, [container, witness.Model, null, null, null])!;
        var transferred = (UiInstance)container.Children.Single();
        container.RemoveChild(transferred);
        other.AddChild(transferred);
        view.Dispose();
        Assert.That(other.Children.Single(), Is.SameAs(transferred));
        Assert.That(transferred.IsDisposed, Is.False);
        Assert.That(GetInt(witness.Model, "Removes"), Is.EqualTo(GetInt(witness.Model, "Adds")));
    }

    [Test]
    public void A_window_can_bind_again_but_its_autofocus_cannot_be_embedded()
    {
        const string name = "Shop.Window.gubb";
        HtmlBindingPlan? plan = null;
        var description = HtmlUiCompiler.CompileWithBindings("""
            <div id="reports" gubb-model="Samples.RootModel">
              <input id="field" autofocus bind-value="First">
            </div>
            """, "Window.html", includeSourceMap: false, bindings: value => plan = value);
        GeneratedWitness witness = CompileEmbedded(plan!, description, name);
        using var form = CompiledUiLoader.Prepare(description);
        var field = form.Instance.GetControl<TextBox>("field");
        var originalChildren = form.Instance.Children;
        Attach(witness, form.Instance).Dispose();
        SetProperty(witness.Model, "First", "Current");
        using var binding = Attach(witness, form.Instance);
        Assert.That(field.Text, Is.EqualTo("Current"));

        MethodInfo create = witness.Bindings.GetMethod("CreateIn", BindingFlags.Static | BindingFlags.NonPublic)!;
        var failure = Assert.Throws<TargetInvocationException>(() =>
            create.Invoke(null, [form.Instance, witness.Model, null, null, null]))!;
        Assert.That(failure.InnerException!.Message, Does.Contain(name).And.Contain("autofocus"));
        Assert.That(form.Instance.Children, Is.EqualTo(originalChildren));

        const string missing = "Shop.Missing.gubb";
        var error = Assert.Throws<InvalidOperationException>(() => CompiledUiLoader.CreateIn(
            form.Instance, witness.Bindings.Assembly, missing, witness.Model, (_, _) => throw new AssertionException("A missing resource reached the binder.")))!;
        Assert.That(error.Message, Does.Contain(missing));
    }

    private static GeneratedWitness CompileEmbedded(HtmlBindingPlan plan, CompiledUiDescription description,
        string name, params ResourceDescription[] dependencies) =>
        CompileGenerated(plan.GenerateCSharp("Samples.Bindings", name), ModelSource,
            [Resource(name, description), .. dependencies]);

    private static ResourceDescription Resource(string name, CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        byte[] bytes = stream.ToArray();
        return new ResourceDescription(name, () => new MemoryStream(bytes), isPublic: false);
    }

    private static Assembly CompileEmbeddedResource(params ResourceDescription[] resources)
    {
        return EmitAssembly(CreateCompilation("", ""), resources);
    }

    [TestCase("html")]
    [TestCase("xaml")]
    public void Generated_integer_fields_update_the_order_and_report_the_first_unaccepted_edit(string language)
    {
        using var directory = new TemporaryDirectory();
        string file = Path.Combine(directory.Path, "Order." + language);
        File.WriteAllText(file, language == "html" ? """
            <div id="order" gubb-model="Samples.RootModel">
              <label id="caption" for="quantity">Quantity</label>
              <input id="quantity" type="number" min="1" max="20" step="1" placeholder="Enter quantity" bind-value="Quantity">
              <input id="copy" type="number" bind-value.one-way="Quantity">
              <label id="total" bind-text="Total"></label>
            </div>
            """ : """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="order" Model="Samples.RootModel">
              <Label x:Name="caption" For="quantity" Text="Quantity"/>
              <TextBox x:Name="quantity" ValueType="Int32" Minimum="1" Maximum="20" Placeholder="Enter quantity" BindValue="Quantity"/>
              <TextBox x:Name="copy" ValueType="Int32" BindValue.OneWay="Quantity"/>
              <Label x:Name="total" BindText="Total"/>
            </View>
            """);
        HtmlBindingPlan? plan = null;
        CompiledUiDescription description = language == "html"
            ? HtmlUiCompiler.CompileRelativeHtmlFile(file, file, includeSourceMap: true,
                projectRoot: directory.Path, bindings: value => plan = value).Description
            : XamlUiCompiler.CompileRelativeXamlFile(file, file, includeSourceMap: true,
                projectRoot: directory.Path, bindings: value => plan = value).Description;
        const string order = """
            using System.ComponentModel;
            using System.Globalization;
            namespace Samples;
            public sealed class RootModel : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public int Writes;
                private int quantity;
                public int Quantity
                {
                    get => quantity;
                    set
                    {
                        Writes++;
                        quantity = value;
                        PropertyChanged?.Invoke(this, new(nameof(Quantity)));
                        PropertyChanged?.Invoke(this, new(nameof(Total)));
                    }
                }
                public string Total => (Quantity * 12.50m * 0.9m).ToString("C", CultureInfo.GetCultureInfo("en-GB"));
            }
            """;
        string generated = plan!.GenerateCSharp("Samples.Bindings");
        GeneratedWitness witness = CompileGenerated(generated, order);
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        var quantity = prepared.Instance.GetControl<TextBox>("quantity");
        var copy = prepared.Instance.GetControl<TextBox>("copy");
        Assert.That(prepared.Instance.GetControl<Label>("caption").Target, Is.SameAs(quantity));
        Assert.That((quantity.Text, quantity.Placeholder), Is.EqualTo(("", "Enter quantity")));

        using var edits = (IUiEditBinding)Attach(witness, prepared.Instance);
        Assert.That(quantity.Text, Is.EqualTo("0"));
        Assert.That(edits.TryCommitEdits(out _), Is.True, "An untouched model value is the application's responsibility.");
        Assert.That(GetInt(witness.Model, "Writes"), Is.Zero);

        quantity.Text = "";
        quantity.Text = "005";
        Assert.That(quantity.Text, Is.EqualTo("005"));
        Assert.That(copy.Text, Is.EqualTo("5"));
        Assert.That(prepared.Instance.GetControl<Label>("total").Text, Is.EqualTo("£56.25"));
        copy.Text = "one-way";
        Assert.That(edits.HasPendingEdits, Is.False);
        quantity.Text += "x";
        Assert.That(edits.HasPendingEdits, Is.True);
        Assert.That(edits.TryCommitEdits(out var error), Is.False);
        Assert.That(error!.Control, Is.SameAs(quantity));
        Assert.That(error.Message, Does.Contain("whole").IgnoreCase);
        Assert.That(quantity.Text, Is.EqualTo("005x"));
        quantity.Text = "21";
        Assert.That(edits.TryCommitEdits(out error), Is.False);
        Assert.That(error!.Message, Does.Contain("20"));
        quantity.Text = "5";
        Assert.That(edits.TryCommitEdits(out error), Is.True);
        Assert.That(error, Is.Null);
        Assert.That(GetInt(witness.Model, "Writes"), Is.EqualTo(1));

        edits.Dispose();
        Assert.Throws<ObjectDisposedException>(() => edits.TryCommitEdits(out _));

        // A smaller member type would silently widen in the one-way getter.
        var wrongType = CreateCompilation(generated, order.Replace("int Quantity", "short Quantity")
            .Replace("int quantity", "short quantity"));
        Assert.That(wrongType.GetDiagnostics().Any(diagnostic =>
            diagnostic.Severity == DiagnosticSeverity.Error &&
            Path.GetFullPath(diagnostic.Location.GetMappedLineSpan().Path) == file &&
            diagnostic.Location.GetMappedLineSpan().StartLinePosition.Line == 3), Is.True);
    }

    [Test]
    public void Save_checks_an_earlier_include_first_and_never_reports_a_retired_editor()
    {
        using var directory = new TemporaryDirectory();
        const string html = """
            <div id="form" gubb-model="Samples.RootModel">
              <div id="shipping" gubb-include="address.html" gubb-bind-model="ShippingAddress"></div>
              <input id="root-postcode" bind-value="RootPostcode">
            </div>
            """;
        File.WriteAllText(Path.Combine(directory.Path, "address.html"), """
            <div gubb-model="Samples.Address"><input id="postcode" bind-value="Postcode"></div>
            """);
        HtmlBindingPlan? plan = null;
        string path = Path.Combine(directory.Path, "order.html");
        File.WriteAllText(path, html);
        var description = HtmlUiCompiler.CompileRelativeHtmlFile(path, "order.html",
            includeSourceMap: true, projectRoot: directory.Path, bindings: value => plan = value).Description;
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        UiInstance form = prepared.Instance;
        GeneratedWitness witness = CompileGenerated(plan!.GenerateCSharp("Samples.Bindings"));
        var root = form.GetControl<TextBox>("root-postcode");
        var shipping = form.FindAll<UiInstance>("shipping").Single().GetControl<TextBox>("postcode");
        var invalid = new UiTextDraftPolicy(parseAndValidate: _ => UiTextDraftResult.Reject("Enter a postcode."));
        var retire = new UiTextDraftPolicy(parseAndValidate: value =>
        {
            root.Dispose();
            return UiTextDraftResult.Accept(value);
        });
        using var attached = AttachDraft(witness, form, ("Draft_root_postcode", retire), ("Draft_shipping_postcode", invalid));
        var edits = (IUiEditBinding)attached.Attachment;
        root.Text = "new";
        shipping.Text = "invalid";
        Assert.That(edits.TryCommitEdits(out var error), Is.False);
        Assert.That(error!.Control, Is.SameAs(shipping));
        GetDraft(attached.Attachment, "Draft_shipping_postcode")!.Cancel();
        Assert.That(edits.TryCommitEdits(out error), Is.False);
        Assert.That(error!.Control, Is.SameAs(form));
    }

    [Test]
    public void Save_stops_when_validation_replaces_another_editable_scope()
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated);
        GeneratedWitness witness = CompileGenerated(generated);
        UiInstance form = prepared.Instance;
        var original = GetPropertyObject(witness.Model, "ShippingAddress");
        var replacement = Activator.CreateInstance(original.GetType(),
            ["next", GetPropertyObject(witness.Model, "RemovalLog"), "S1"])!;
        Action? replace = null;
        var policy = new UiTextDraftPolicy(parseAndValidate: value =>
        {
            replace?.Invoke();
            return UiTextDraftResult.Accept(value);
        });
        using var attachment = AttachWithPolicies(witness, form, "BindReplaceable",
            ("Draft_root_postcode", policy), ("Draft_shipping_postcode", UiTextDraftPolicy.Identity));
        var edits = (IUiEditBinding)attachment.Attachment;
        MethodInfo replaceShipping = edits.GetType().GetMethod("TryReplacePartial_ShippingAddress",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        form.GetControl<TextBox>("root-postcode").Text = "R1";
        replace = () => Assert.That(InvokeBool(replaceShipping, edits, replacement), Is.True);

        Assert.That(edits.TryCommitEdits(out var error), Is.False);
        Assert.That(error!.Control, Is.SameAs(form));
        Assert.That(GetProperty(witness.Model, "RootPostcode"), Is.EqualTo("R1"));
        Assert.That(edits.TryCommitEdits(out _), Is.True);
        Assert.That(GetInt(witness.Model, "RootPostcodeSets"), Is.EqualTo(1));
    }

    [Test]
    public void Save_refuses_when_a_later_commit_changes_an_earlier_draft()
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated);
        GeneratedWitness witness = CompileGenerated(generated);
        UiInstance form = prepared.Instance;
        TextBox shipping = form.FindAll<UiInstance>("shipping").Single().Find<TextBox>("postcode")!;
        TextBox billing = form.FindAll<UiInstance>("billing").Single().Find<TextBox>("postcode")!;
        UiTextDraftPolicy billingPolicy = new(parseAndValidate: value =>
        {
            shipping.Text = "S2";
            return UiTextDraftResult.Accept(value);
        });
        using DraftWitness attached = AttachDraft(witness, form,
            ("Draft_shipping_postcode", UiTextDraftPolicy.Identity),
            ("Draft_billing_postcode", billingPolicy));
        var edits = (IUiEditBinding)attached.Attachment;
        shipping.Text = "S1";
        billing.Text = "B1";

        Assert.That(edits.TryCommitEdits(out var error), Is.False);
        Assert.That(error!.Control, Is.SameAs(shipping));
        Assert.That(shipping.Text, Is.EqualTo("S2"));
        Assert.That(GetProperty(GetPropertyObject(witness.Model, "ShippingAddress"), "Postcode"), Is.EqualTo("S1"));
        Assert.That(GetInt(GetPropertyObject(witness.Model, "ShippingAddress"), "PostcodeSets"), Is.EqualTo(1));
        Assert.That(GetProperty(GetPropertyObject(witness.Model, "BillingAddress"), "Postcode"), Is.EqualTo("B1"));
        Assert.That(GetInt(GetPropertyObject(witness.Model, "BillingAddress"), "PostcodeSets"), Is.EqualTo(1));

        Assert.That(edits.TryCommitEdits(out _), Is.True);
        Assert.That(GetProperty(GetPropertyObject(witness.Model, "ShippingAddress"), "Postcode"), Is.EqualTo("S2"));
        Assert.That(GetInt(GetPropertyObject(witness.Model, "ShippingAddress"), "PostcodeSets"), Is.EqualTo(2));
    }

    [Test]
    public void Removing_a_row_during_draft_validation_reports_the_surviving_panel()
    {
        HtmlBindingPlan? plan = null;
        var card = HtmlUiCompiler.CompileWithBindings("""
            <div id="card" gubb-model="Samples.RootModel">
              <input id="postcode" bind-value="RootPostcode">
            </div>
            """, "Card.html", includeSourceMap: false, bindings: value => plan = value);
        var witness = CompileGenerated(plan!.GenerateCSharp("Samples.Bindings"));
        using var panel = new UiElement();
        var rows = new System.Collections.ObjectModel.ObservableCollection<object> { witness.Model };
        var remove = new UiTextDraftPolicy(parseAndValidate: value =>
        {
            rows.Clear();
            return UiTextDraftResult.Accept(value);
        });
        using var repeat = UiBinding.BindRepeated(panel, rows, card, (instance, _) =>
            (IUiEditBinding)AttachDraft(witness, instance, ("Draft_postcode", remove)).Attachment);
        var editor = ((UiInstance)panel.Children.Single()).GetControl<TextBox>("postcode");
        editor.Text = "updated";

        Assert.That(repeat.TryCommitEdits(out var error), Is.False);
        Assert.That(editor.IsDisposed, Is.True);
        Assert.That(error!.Control, Is.SameAs(panel));
        Assert.That(repeat.TryCommitEdits(out _), Is.True);
    }

    [Test]
    public void Repeated_save_detects_a_replacement_missed_after_another_panel_failed()
    {
        using var root = new UiRoot();
        var firstPanel = new UiElement { Tag = "div" };
        var secondPanel = new UiElement { Tag = "div" };
        root.AddChild(firstPanel);
        root.AddChild(secondPanel);
        var original = new RepeatedSaveItem();
        var items = new System.Collections.ObjectModel.ObservableCollection<RepeatedSaveItem> { original };
        CompiledUiDescription card = HtmlUiCompiler.Compile("<div id=\"card\"></div>");

        using IUiEditBinding first = UiBinding.BindRepeated(firstPanel, items, card, (view, item) =>
        {
            if (item.FailOnBind)
                throw new InvalidOperationException("The first panel could not bind the replacement.");
            return new TestEdits();
        });
        using IUiEditBinding second = UiBinding.BindRepeated(secondPanel, items, card, static (_, _) => new TestEdits());
        UiInstance firstOriginal = (UiInstance)firstPanel.Children.Single();
        UiInstance secondOriginal = (UiInstance)secondPanel.Children.Single();
        var replacement = new RepeatedSaveItem { FailOnBind = true };

        // A later editor changes the list after the second panel has already approved its rows.
        var later = new TestEdits(() => Assert.Throws<InvalidOperationException>(() => items[0] = replacement));
        GeneratedEdit[] edits =
        [
            new(0, "form", null, secondPanel, second),
            new(1, "form", null, firstPanel, later)
        ];
        Assert.That(GeneratedEdit.TryCommitEdits(edits, secondPanel, () => true, out var stale), Is.False);
        Assert.That(stale!.Control, Is.SameAs(secondPanel));
        Assert.That(firstPanel.Children.Single(), Is.SameAs(firstOriginal));
        Assert.That(secondPanel.Children.Single(), Is.SameAs(secondOriginal));
        Assert.That(first.TryCommitEdits(out _), Is.False);
        Assert.That(second.TryCommitEdits(out var error), Is.False);
        Assert.That(error!.Control, Is.SameAs(secondPanel));

        // A different notification must repair the replacement that the second panel missed.
        replacement.FailOnBind = false;
        items.Add(new RepeatedSaveItem());
        Assert.That(firstPanel.Children[0], Is.Not.SameAs(firstOriginal));
        Assert.That(secondPanel.Children[0], Is.Not.SameAs(secondOriginal));
        Assert.That(first.TryCommitEdits(out _), Is.True);
        Assert.That(second.TryCommitEdits(out _), Is.True);
    }

    [Test]
    public void Qt_section_fields_recover_from_a_failed_second_binding_and_share_the_callers_lifetime()
    {
        const string policy = """<property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>""";
        const string ui = $$"""
            <ui version="4.0">
             <class>Addresses</class>
             <widget class="QWidget" name="form">
              <property name="gubbModelType"><string>Samples.RootModel</string></property>
              <layout class="QGridLayout" name="layout">
               <item row="0" column="0">
                <widget class="SettingsSection" name="shipping">
                 {{policy}}
                 <property name="gubbParamCaption"><string>Shipping</string></property>
                 <widget class="QLabel" name="caption">
                  {{policy}}
                  <property name="text"><string>Postcode</string></property>
                  <property name="buddy"><cstring>postcode</cstring></property>
                 </widget>
                 <widget class="QLineEdit" name="postcode">
                  {{policy}}
                  <property name="gubbBindValue"><string>RootPostcode</string></property>
                 </widget>
                </widget>
               </item>
               <item row="1" column="0">
                <widget class="SettingsSection" name="billing">
                 {{policy}}
                 <property name="gubbParamCaption"><string>Billing</string></property>
                 <widget class="QLineEdit" name="address">
                  {{policy}}
                  <property name="gubbBindValue"><string>First</string></property>
                 </widget>
                </widget>
               </item>
              </layout>
             </widget>
             <customwidgets>
              <customwidget><class>SettingsSection</class><extends>QWidget</extends><container>1</container></customwidget>
             </customwidgets>
            </ui>
            """;
        var declarations = GubbComponentDeclarations.ReadAssemblies([typeof(SettingsSection).Assembly.Location]);
        using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ui));
        var (description, result) = QtUiCompiler.CompileForBuild(input, "Addresses.ui", projectRoot: null,
            componentDeclarations: declarations);
        var plan = result.ValidateAndCreateBindingPlan(description, componentDeclarations: declarations)!;
        GeneratedWitness witness = CompileGenerated(plan.GenerateCSharp("Samples.Bindings"));
        var registry = CompiledUiRegistry.CreateDefault().RegisterComponent(SettingsSection.ComponentRegistration);
        using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);
        UiInstance instance = prepared.Instance;
        var shipping = instance.GetControl<SettingsSection>("shipping");
        var billing = instance.GetControl<SettingsSection>("billing");
        var postcode = instance.GetControl<TextBox>("postcode");
        var address = instance.GetControl<TextBox>("address");
        Assert.That((shipping.Caption, billing.Caption), Is.EqualTo(("Shipping", "Billing")));
        Assert.That(instance.GetControl<Label>("caption").Target, Is.SameAs(postcode));
        Assert.That(postcode.Parent, Is.SameAs(shipping.Content));
        Assert.That(address.Parent, Is.SameAs(billing.Content));

        var failure = new InvalidOperationException("Billing unavailable");
        SetCallback(witness.Model, "OnFirstGet", () => throw failure);
        Assert.That(Assert.Throws<InvalidOperationException>(() => Attach(witness, instance)), Is.SameAs(failure));
        Assert.That(GetInt(witness.Model, "Removes"), Is.EqualTo(GetInt(witness.Model, "Adds")));
        postcode.Text = "detached";
        Assert.That(GetInt(witness.Model, "RootPostcodeSets"), Is.Zero);

        var form = new HostedBindingFixtureForm(() => instance, Attach(witness, instance));
        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            window.HandleInput(input => input.SetKeyboardFocus(true));
            Assert.That(window.TryFocus(postcode), Is.True);
            postcode.Text = "AB1 2CD";
            shipping.HeaderButton.DispatchClick();
            Assert.That(shipping.IsExpanded, Is.False);
            Assert.That(billing.IsExpanded, Is.True);
            Assert.That(window.TryFocus(address), Is.True);
            address.Text = "London";
            Assert.That(GetProperty(witness.Model, "RootPostcode"), Is.EqualTo("AB1 2CD"));
            Assert.That(GetProperty(witness.Model, "First"), Is.EqualTo("London"));
        });
        Assert.That(GetInt(witness.Model, "Removes"), Is.EqualTo(GetInt(witness.Model, "Adds")));
    }

    [TestCase("html", "registered")]
    [TestCase("xaml", "registered")]
    [TestCase("html", "html")]
    [TestCase("xaml", "html")]
    [TestCase("html", "xaml")]
    [TestCase("html", "compiled")]
    [TestCase("xaml", "compiled")]
    public void Caller_fields_in_sections_share_the_form_binding_lifetime(string language, string implementation)
    {
        using var directory = new TemporaryDirectory();
        string file = "Preferences." + language;
        string path = Path.Combine(directory.Path, file);
        string editorTag = implementation == "registered" ? "Component" : "SettingsSection";
        string key = implementation == "registered" ? " Key=\"example.settings-section\"" : "";
        File.WriteAllText(path, language == "xaml" ? $$"""
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="form" Model="Samples.RootModel">
              <View.Stylesheet>.compact .settings-section-content { padding-left: 4px; }</View.Stylesheet>
              <SettingsSection x:Name="account">
                <Parameter Name="caption" Value="Account &amp; &lt;team&gt;"/>
                <Label x:Name="postcode-label" For="postcode" Text="Postcode"/>
                <TextBox x:Name="postcode" BindValue="RootPostcode"/>
              </SettingsSection>
              <{{editorTag}} x:Name="editor"{{key}} Class="compact">
                <TextBox x:Name="name" BindValue="First"/>
                <Component x:Name="indicator" Key="example.indicator-button"/>
                <Button x:Name="apply" Click="Apply" Text="Apply"/>
              </{{editorTag}}>
            </View>
            """ : """
            <style>.compact .settings-section-content { padding-left: 4px; }</style>
            <div id="form" gubb-model="Samples.RootModel">
              <settings-section id="account" caption="Account &amp; &lt;team&gt;">
                <label id="postcode-label" for="postcode">Postcode</label>
                <input id="postcode" bind-value="RootPostcode">
              </settings-section>
              <settings-section id="editor" class="compact">
                <input id="name" bind-value="First">
                <example-indicator-button id="indicator"></example-indicator-button>
                <button id="apply" on-click="Apply">Apply</button>
              </settings-section>
            </div>
            """);

        var declarations = GubbComponentDeclarations.ReadAssemblies([typeof(SettingsSection).Assembly.Location]);
        var registry = CompiledUiRegistry.CreateDefault().RegisterComponent(IndicatorButton.ComponentRegistration);
        WrapperCatalogue? wrappers = null;
        if (implementation == "registered")
        {
            registry.RegisterComponent(SettingsSection.ComponentRegistration);
        }
        else
        {
            declarations = new GubbComponentDeclarations(declarations.Components
                .Where(component => component.Key != SettingsSection.ComponentKey).ToArray());
            bool xamlDefinition = implementation == "xaml";
            string definition = Path.Combine(directory.Path, xamlDefinition ? "SettingsSection.xaml" : "SettingsSection.html");
            string css = Path.Combine(directory.Path, "Section.css");
            File.WriteAllText(css, ".settings-section-content { padding-left: 12px; }");
            File.WriteAllText(definition, xamlDefinition ? """
                <View xmlns="urn:gubb" Css="Section.css">
                  <Expander Class="settings-section" Caption="Settings" CaptionFrom="caption" IsExpanded="true">
                    <Panel Class="settings-section-content" GubbContent="true"/>
                  </Expander>
                </View>
                """ : """
                <link rel="stylesheet" href="Section.css">
                <details open class="settings-section">
                  <summary gubb-param="caption">Settings</summary>
                  <div class="settings-section-content" gubb-content><!-- caller fields --></div>
                </details>
                """);
            CompiledUiDescription section = xamlDefinition
                ? XamlUiCompiler.CompileRelativeXamlFile(definition, definition, includeSourceMap: true,
                    projectRoot: directory.Path, wrapperDefinition: true).Description
                : HtmlUiCompiler.CompileRelativeHtmlFile(definition, definition, includeSourceMap: true,
                    projectRoot: directory.Path, wrapperDefinition: true).Description;
            if (implementation == "compiled")
            {
                using var bytes = new MemoryStream();
                CompiledUiCodec.Write(bytes, section);
                File.Delete(definition);
                File.Delete(css);
                definition = Path.ChangeExtension(definition, ".gubb");
                bytes.Position = 0;
                section = CompiledUiCodec.Read(bytes);
            }
            wrappers = new WrapperCatalogue([new FormWrapper(definition, section)], declarations);
        }

        HtmlBindingPlan? plan = null;
        CompiledUiDescription form = language == "xaml"
            ? XamlUiCompiler.CompileRelativeXamlFile(path, file, includeSourceMap: true, projectRoot: directory.Path,
                bindings: value => plan = value, componentDeclarations: declarations, wrappers: wrappers).Description
            : HtmlUiCompiler.CompileRelativeHtmlFile(path, file, includeSourceMap: true, projectRoot: directory.Path,
                bindings: value => plan = value, componentDeclarations: declarations, wrappers: wrappers).Description;
        if (wrappers is not null)
        {
            Assert.That(form.Rules, Has.Count.EqualTo(2));
            Assert.That(form.Nodes.Select(node => node.Id).OfType<string>(),
                Is.EquivalentTo(new[] { "form", "account", "postcode-label", "postcode", "editor", "name", "indicator", "apply" }));
            Assert.That(form.SourceMap!.Locations.Any(item =>
                item.Kind == CompiledSourceRecordKind.Rule && item.OwnerIndex == 0 && item.File.EndsWith("Section.css")), Is.True);
        }

        GeneratedWitness witness = CompileGenerated(plan!.GenerateCSharp("Samples.Bindings"));
        int clicks = 0;
        var handlers = new Dictionary<string, EventHandler> { ["Apply"] = (_, _) => clicks++ };
        using PreparedUi prepared = CompiledUiLoader.Prepare(form, handlers, registry);
        UiInstance instance = prepared.Instance;
        using var root = new UiRoot();
        root.AddChild(instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new Gubb.Styling.StyleResolver().Update(root);

        var account = instance.GetControl<Expander>("account");
        var editor = instance.GetControl<Expander>("editor");
        UiElement accountFields = Body(account);
        UiElement editorFields = Body(editor);
        var postcode = instance.GetControl<TextBox>("postcode");
        var name = instance.GetControl<TextBox>("name");
        Assert.That((account.Caption, editor.Caption), Is.EqualTo(("Account & <team>", "Settings")));
        Assert.That(postcode.Parent, Is.SameAs(accountFields));
        Assert.That(instance.GetControl<Label>("postcode-label").Target, Is.SameAs(postcode));
        Assert.That(instance.GetControl<IndicatorButton>("indicator").Parent, Is.SameAs(editorFields));

        Assert.That(accountFields.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.PaddingLeft, out var defaultInset), Is.True);
        Assert.That(editorFields.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.PaddingLeft, out var appInset), Is.True);
        Assert.That((defaultInset.Value, appInset.Value), Is.EqualTo((12d, 4d)));

        using (Attach(witness, instance))
        {
            Assert.That((postcode.Text, name.Text), Is.EqualTo(("R0", "First")));
            postcode.Text = "AB1 2CD";
            Assert.That(GetInt(witness.Model, "RootPostcodeSets"), Is.EqualTo(1));
            account.HeaderButton.DispatchClick();
            Assert.That(account.IsExpanded, Is.False);
            Assert.That(editor.IsExpanded, Is.True);
            name.Text = "Avery";
            instance.GetControl<Button>("apply").DispatchClick();
            Assert.That(clicks, Is.EqualTo(1));
            Assert.That(GetProperty(witness.Model, "First"), Is.EqualTo("Avery"));
            account.HeaderButton.DispatchClick();
            Assert.That(account.IsExpanded, Is.True);
            Assert.That(postcode.Text, Is.EqualTo("AB1 2CD"));
        }

        SetProperty(witness.Model, "RootPostcode", "new value");
        Assert.That(postcode.Text, Is.EqualTo("AB1 2CD"));
        Assert.That(GetInt(witness.Model, "Removes"), Is.EqualTo(GetInt(witness.Model, "Adds")));

        static UiElement Body(Expander expander) => expander is SettingsSection
            ? expander.Content
            : expander.Content.Children.OfType<UiElement>().Single();
    }

    [Test]
    public void Generated_controls_resolve_named_stock_and_declared_controls_with_lazy_per_instance_lookup()
    {
        using var directory = new TemporaryDirectory();
        GubbComponentDeclarations declarations = GubbComponentDeclarations.ReadAssemblies(
            [typeof(IndicatorButton).Assembly.Location]);
        string htmlPath = Path.Combine(directory.Path, "form.html");
        string partialPath = Path.Combine(directory.Path, "parts", "details.html");
        Directory.CreateDirectory(Path.GetDirectoryName(partialPath)!);
        const string html = """
            <div id="form">
              <label id="contact-name">Name</label>
              <button id="save-now">Save</button>
              <label id="equals">Equals</label>
              <label id="status">Status</label>
              <div id="rating-card" gubb-component="example.rating"></div>
              <div id="details" gubb-include="parts/details.html"></div>
            </div>
            """;
        File.WriteAllText(htmlPath, html);
        File.WriteAllText(partialPath, "<div><label id=\"private-label\">Inside</label><label id=\"contact-name\">Nested name</label></div>");
        CompiledUiDescription description = HtmlUiCompiler.CompileRelativeHtmlFile(htmlPath, "form.html",
            includeSourceMap: true, projectRoot: directory.Path, componentDeclarations: declarations).Description;
        string generated = ControlsClassEmitter.Generate(description, "Samples.FormControls", "form.html", declarations);
        CSharpCompilation compilation = CreateCompilation(generated, "namespace Samples; public sealed class EmptyModel { }",
            typeof(IndicatorButton).Assembly.Location);
        HtmlCompilationException classNameCollision = Assert.Throws<HtmlCompilationException>(() =>
            ControlsClassEmitter.Generate(description, "Samples.ContactName", "form.html", declarations))!;
        Assert.That(classNameCollision.Message, Does.Contain("contact-name").And.Contain("ContactName"));
        Assert.That(generated, Does.Contain("public new global::Gubb.Controls.Label Equals")
            .And.Contain("public global::Gubb.Controls.Label Status"));
        compilation = compilation.WithOptions(compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(image);
        Assert.That(emitted.Success, Is.True, string.Join(Environment.NewLine,
            emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));

        image.Position = 0;
        Assembly generatedAssembly = Assembly.Load(image.ToArray());
        Type controlsType = generatedAssembly.GetType("Samples.FormControls", throwOnError: true)!;
        Assert.That(controlsType.GetProperty("PrivateLabel"), Is.Null,
            "A nested component owns its child IDs, so the outer helper does not expose them.");
        Assert.That(controlsType.GetProperty("ContactName")!.PropertyType, Is.EqualTo(typeof(Label)));
        Assert.That(controlsType.GetProperty("SaveNow")!.PropertyType, Is.EqualTo(typeof(Button)));
        Assert.That(controlsType.GetProperty("RatingCard")!.PropertyType, Is.EqualTo(typeof(RatingControl)));

        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault()
            .RegisterComponent(RatingControl.ComponentRegistration);
        using PreparedUi first = CompiledUiLoader.Prepare(description, registry: registry);
        using PreparedUi second = CompiledUiLoader.Prepare(description, registry: registry);
        object firstControls = Activator.CreateInstance(controlsType, first.Instance)!;
        object secondControls = Activator.CreateInstance(controlsType, second.Instance)!;
        Label firstLabel = (Label)controlsType.GetProperty("ContactName")!.GetValue(firstControls)!;
        IReadOnlyList<Label> repeatedLabels = first.Instance.FindAll<Label>("contact-name");
        Assert.That(repeatedLabels.Select(label => label.Text), Is.EquivalentTo(new[] { "Name", "Nested name" }));
        Assert.That(firstLabel, Is.SameAs(first.Instance.GetControl<Label>("contact-name")));
        Assert.That(firstLabel.Text, Is.EqualTo("Name"),
            "The generated outer-scope member resolves its own control despite the nested duplicate ID.");
        Assert.That(controlsType.GetProperty("Form")!.GetValue(firstControls), Is.SameAs(first.Instance));
        Assert.That(controlsType.GetProperty("SaveNow")!.GetValue(firstControls),
            Is.SameAs(first.Instance.Find<Button>("save-now")));
        Assert.That(controlsType.GetProperty("RatingCard")!.GetValue(firstControls),
            Is.SameAs(first.Instance.Find<RatingControl>("rating-card")));
        Assert.That(controlsType.GetProperty("ContactName")!.GetValue(secondControls),
            Is.SameAs(second.Instance.Find<Label>("contact-name")));

        Assert.That(first.Instance.RemoveChild(firstLabel), Is.True);
        var replacement = new Label { Id = "contact-name" };
        first.Instance.AddChild(replacement);
        Assert.That(controlsType.GetProperty("ContactName")!.GetValue(firstControls), Is.SameAs(firstLabel),
            "A resolved helper member keeps its current control reference.");
        object freshControls = Activator.CreateInstance(controlsType, first.Instance)!;
        Assert.That(controlsType.GetProperty("ContactName")!.GetValue(freshControls), Is.SameAs(replacement),
            "A new helper resolves the current control in the supplied instance.");

        using PreparedUi missingPrepared = CompiledUiLoader.Prepare(description, registry: registry);
        Label missingTarget = missingPrepared.Instance.Find<Label>("contact-name")!;
        Assert.That(missingPrepared.Instance.RemoveChild(missingTarget), Is.True);
        object missingControls = Activator.CreateInstance(controlsType, missingPrepared.Instance)!;
        PropertyInfo contactName = controlsType.GetProperty("ContactName")!;
        TargetInvocationException missing = Assert.Throws<TargetInvocationException>(
            () => contactName.GetValue(missingControls))!;
        Assert.That(missing.InnerException, Is.TypeOf<InvalidOperationException>());
        var wrongType = new Button { Id = "contact-name" };
        missingPrepared.Instance.AddChild(wrongType);
        TargetInvocationException wrong = Assert.Throws<TargetInvocationException>(
            () => contactName.GetValue(missingControls))!;
        Assert.That(wrong.InnerException, Is.TypeOf<InvalidOperationException>());
        Assert.That(missingPrepared.Instance.RemoveChild(wrongType), Is.True);
        var restored = new Label { Id = "contact-name" };
        missingPrepared.Instance.AddChild(restored);
        Assert.That(contactName.GetValue(missingControls), Is.SameAs(restored),
            "A failed lookup is not cached, so adding the expected control allows a later access.");
    }

    [Test]
    public void Generated_dropdown_and_grid_bindings_attach_from_the_authored_items_metadata()
    {
        const string html = """
            <div id="form" gubb-model="Samples.Model">
              <select id="choice" bind-items="Choices" gubb-option-text="Name" gubb-option-value="Id" bind-selected-value="SelectedId"></select>
              <select id="selector" bind-items="Choices" gubb-option-selector="ChoiceOption"></select>
              <gubb-data-grid id="grid" bind-items="Rows"
                bind-columns="Columns" row-key="Id" bind-selected-row-key="SelectedRow">
                <gubb-column header="Name" width="100" binding="EditableName"></gubb-column>
                <gubb-column header="Code" width="80"></gubb-column>
              </gubb-data-grid>
            </div>
            """;
        const string modelSource = """
            using System;
            using System.Collections.ObjectModel;
            using System.Collections.Generic;
            using System.ComponentModel;
            using Gubb.Controls;
            namespace Samples;
            public sealed class Choice(string name, string id) { public string Name { get; } = name; public string Id { get; } = id; }
            public sealed class Row(string id, string name, string code) { public string Id { get; } = id; public string Name { get; set; } = name; public string Code { get; } = code; }
            public sealed class Model : INotifyPropertyChanged
            {
                private static readonly UiWritableSourceProperty<Row, string> NameProperty = new("Name", row => row.Name, (row, value) => row.Name = value);
                private string? _selectedId = "C1", _selectedRow;
                private readonly DataGridColumnBinding<Row>[] _columns = new[]
                {
                    DataGridColumnBinding<Row>.ReadOnly(NameProperty, value => value),
                    DataGridColumnBinding<Row>.ReadOnly(new UiSourceProperty<Row, string>("Code", row => row.Code), value => value)
                };
                private readonly DataGridColumnBinding<Row>[] _shortColumns = new[]
                {
                    DataGridColumnBinding<Row>.ReadOnly(NameProperty, value => value)
                };
                public int ProjectionReads { get; private set; }
                public int ColumnReads { get; private set; }
                public bool WrongColumnCount { get; set; }
                public bool NullColumns { get; set; }
                public event PropertyChangedEventHandler? PropertyChanged;
                public ObservableCollection<Choice> Choices { get; } = new() { new("One", "C1"), new("Two", "C2") };
                public ObservableCollection<Row> Rows { get; } = new() { new("R1", "first", "A") };
                public DataGridColumnBinding<Row>[]? Columns
                {
                    get
                    {
                        ColumnReads++;
                        return NullColumns ? null : WrongColumnCount ? _shortColumns : _columns;
                    }
                }
                public DataGridColumnBinding<Row> EditableName => DataGridColumnBinding<Row>.Editable(NameProperty, value => value,
                    text => (text, (string?)null));
                public Func<Choice, DropDownOption> ChoiceOption { get { ProjectionReads++; return choice => new DropDownOption(choice.Name + " (ID)", choice.Id); } }
                public string? SelectedId { get => _selectedId; set { _selectedId = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedId))); } }
                public string? SelectedRow { get => _selectedRow; set { _selectedRow = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRow))); } }
            }
            """;

        const string xaml = """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="form" Model="Samples.Model">
              <DropDownList x:Name="choice" BindItems="Choices" OptionText="Name" OptionValue="Id" BindSelectedValue="SelectedId"/>
              <DropDownList x:Name="selector" BindItems="Choices" OptionSelector="ChoiceOption"/>
              <DataGrid x:Name="grid" BindItems="Rows"
                  BindColumns="Columns" RowKey="Id" BindSelectedRowKey="SelectedRow">
                <Column Header="Name" Width="100" Binding="EditableName"/>
                <Column Header="Code" Width="80"/>
              </DataGrid>
            </View>
            """;
        var forms = new List<(CompiledUiDescription Description, HtmlBindingPlan Plan, string Markup, string File)>();
        HtmlBindingPlan? htmlPlan = null;
        CompiledUiDescription htmlDescription = HtmlUiCompiler.CompileWithBindings(html, "form.html", includeSourceMap: true,
            bindings: value => htmlPlan = value);
        forms.Add((htmlDescription, htmlPlan!, html, "form.html"));

        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-generated-items-");
        try
        {
            string xamlPath = Path.Combine(directory.FullName, "form.xaml");
            File.WriteAllText(xamlPath, xaml);
            HtmlBindingPlan? xamlPlan = null;
            CompiledUiDescription xamlDescription = XamlUiCompiler.CompileRelativeXamlFile(xamlPath, "form.xaml",
                includeSourceMap: true, projectRoot: directory.FullName, bindings: value => xamlPlan = value).Description;
            forms.Add((xamlDescription, xamlPlan!, xaml, "form.xaml"));
        }
        finally { directory.Delete(recursive: true); }

        const string ui = """
            <ui version="4.0">
             <class>Form</class>
             <widget class="QWidget" name="form">
              <property name="gubbModelType" stdset="0"><string>Samples.Model</string></property>
              <layout class="QGridLayout" name="layout">
               <item row="0" column="0">
                <widget class="QComboBox" name="choice">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbBindSelectedValue" stdset="0"><string>SelectedId</string></property>
                 <property name="gubbBindItems" stdset="0"><string>Choices</string></property>
                 <property name="gubbOptionText" stdset="0"><string>Name</string></property>
                 <property name="gubbOptionValue" stdset="0"><string>Id</string></property>
                </widget>
               </item>
               <item row="1" column="0">
                <widget class="QComboBox" name="selector">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbBindItems" stdset="0"><string>Choices</string></property>
                 <property name="gubbOptionSelector" stdset="0"><string>ChoiceOption</string></property>
                </widget>
               </item>
               <item row="2" column="0">
                <widget class="QTableWidget" name="grid">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbBindSelectedRowKey" stdset="0"><string>SelectedRow</string></property>
                 <property name="gubbRowKey" stdset="0"><string>Id</string></property>
                 <property name="gubbBindItems" stdset="0"><string>Rows</string></property>
                 <property name="gubbBindColumns" stdset="0"><string>Columns</string></property>
                 <property name="gubbColumn1Width" stdset="0"><number>100</number></property>
                 <property name="gubbColumn1Binding" stdset="0"><string>EditableName</string></property>
                 <property name="gubbColumn2Width" stdset="0"><number>80</number></property>
                 <column><property name="text"><string>Name</string></property></column>
                 <column><property name="text"><string>Code</string></property></column>
                </widget>
               </item>
              </layout>
             </widget>
            </ui>
            """;
        using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ui));
        var (qt, result) = QtUiCompiler.CompileForBuild(input, "form.ui", "project");
        using var report = new MemoryStream();
        result.Write(report, qt);
        report.Position = 0;
        forms.Add((qt, FormBuildResult.Read(report).ValidateAndCreateBindingPlan(qt)!, ui, "form.ui"));

        string missingMembers = modelSource.Replace(" Columns", " MissingColumns").Replace(" EditableName", " MissingOverride");
        foreach (var (description, plan, markup, file) in forms)
        {
            string generated = plan.GenerateCSharp("Samples.Bindings");
            var diagnostics = CreateCompilation(generated, missingMembers).GetDiagnostics()
                .Where(error => error.Id == "CS1061").ToArray();
            foreach (string member in new[] { "Columns", "EditableName" })
            {
                int expectedLine = Array.FindIndex(markup.Split('\n'), line => line.Contains(member, StringComparison.Ordinal));
                Assert.That(diagnostics.Any(error =>
                {
                    var location = error.Location.GetMappedLineSpan();
                    return error.GetMessage().Contains(member, StringComparison.Ordinal) &&
                        Path.GetFileName(location.Path) == file && location.StartLinePosition.Line == expectedLine;
                }), Is.True, $"{file} should report {member} on line {expectedLine + 1}. {string.Join("; ", diagnostics.Select(error => error.ToString()))}");
            }

            CSharpCompilation compilation = CreateCompilation(generated, modelSource);
            using var image = new MemoryStream();
            Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(image);
            Assert.That(emitted.Success, Is.True, string.Join(Environment.NewLine,
                emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
            image.Position = 0;
            Assembly generatedAssembly = Assembly.Load(image.ToArray());
            object model = Activator.CreateInstance(generatedAssembly.GetType("Samples.Model", throwOnError: true)!)!;
            object[] sourceColumns = ((System.Collections.IEnumerable)GetPropertyObject(model, "Columns"))
                .Cast<object>().ToArray();
            int columnReadsBeforeAttach = (int)GetPropertyObject(model, "ColumnReads");
            Type bindingType = generatedAssembly.GetType("Samples.Bindings", throwOnError: true)!;
            MethodInfo attachMethod = bindingType.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
                .Single(method => method.Name == "Bind" && method.GetParameters().Length == 2);

            using PreparedUi prepared = CompiledUiLoader.Prepare(description);
            DropDownList choice = prepared.Instance.Find<DropDownList>("choice")!;
            DropDownList selector = prepared.Instance.Find<DropDownList>("selector")!;
            DataGrid grid = prepared.Instance.Find<DataGrid>("grid")!;
            using (IDisposable attachment = (IDisposable)Invoke(attachMethod, null, prepared.Instance, model)!)
            {
                Assert.That(GetPropertyObject(model, "ColumnReads"), Is.EqualTo(columnReadsBeforeAttach + 1),
                    "The model supplies its columns once before the private override copy is checked and updated.");
                Assert.That(choice.Options.Select(option => (option.Text, option.Value)), Is.EqualTo(new[] { ("One", "C1"), ("Two", "C2") }));
                Assert.That(choice.SelectedValue, Is.EqualTo("C1"));
                choice.SelectedIndex = 1;
                Assert.That(GetPropertyObject(model, "SelectedId"), Is.EqualTo("C2"));
                SetProperty(model, "SelectedId", "C1");
                Assert.That(choice.SelectedValue, Is.EqualTo("C1"));
                Assert.That(selector.Options.Select(option => (option.Text, option.Value)),
                    Is.EqualTo(new[] { ("One (ID)", "C1"), ("Two (ID)", "C2") }));
                Assert.That(GetPropertyObject(model, "ProjectionReads"), Is.EqualTo(1));

                Assert.That(grid.RowCount, Is.EqualTo(1));
                Assert.That(((System.Collections.IEnumerable)GetPropertyObject(model, "Columns")).Cast<object>(),
                    Is.EqualTo(sourceColumns), "Applying an authored override leaves the model's array unchanged.");
                Assert.That(grid.GetCellText(0, 0), Is.EqualTo("first"));
                Assert.That(grid.GetCellText(0, 1), Is.EqualTo("A"));
                Assert.That(grid.TrySelectCell("R1", 0), Is.True);
                Assert.That(GetPropertyObject(model, "SelectedRow"), Is.EqualTo("R1"));
                Assert.That(grid.HandleGridKey(EditorKey.Enter, shift: false, continuationCurrent: static () => true), Is.True);
                TextBox editor = grid.GetFocusCellEditor(0, 0)!;
                Assert.That(editor, Is.Not.Null);
                Assert.That(editor.IsReadOnly, Is.False);
                editor.Text = "edited";
                Assert.That(grid.TryCommitEdit(), Is.True);
                Assert.That(grid.GetCellText(0, 0), Is.EqualTo("edited"));
                object row = ((System.Collections.IEnumerable)GetPropertyObject(model, "Rows")).Cast<object>().Single();
                Assert.That(GetPropertyObject(row, "Name"), Is.EqualTo("edited"));

                Assert.That(grid.TrySelectCell("R1", 1), Is.True);
                Assert.That(grid.HandleGridKey(EditorKey.Enter, shift: false, continuationCurrent: static () => true), Is.True);
                Assert.That(grid.GetFocusCellEditor(0, 1), Is.Null);
                model.GetType().GetProperty("SelectedRow")!.SetValue(model, null);
                Assert.That(grid.SelectedRowKey, Is.Null);
            }
            Assert.That(grid.RowCount, Is.EqualTo(1), "Detaching leaves the last grid rows usable.");

            object invalidModel = Activator.CreateInstance(generatedAssembly.GetType("Samples.Model", throwOnError: true)!)!;
            invalidModel.GetType().GetProperty("WrongColumnCount")!.SetValue(invalidModel, true);
            using PreparedUi invalidPrepared = CompiledUiLoader.Prepare(description);
            DropDownList invalidChoice = invalidPrepared.Instance.Find<DropDownList>("choice")!;
            DataGrid invalidGrid = invalidPrepared.Instance.Find<DataGrid>("grid")!;
            InvalidOperationException mismatch = Assert.Throws<InvalidOperationException>(() =>
                Invoke(attachMethod, null, invalidPrepared.Instance, invalidModel))!;
            Assert.That(mismatch.Message, Does.Contain("column binding count"));

            string? selectionAfterFailure = invalidChoice.SelectedValue;
            SetProperty(invalidModel, "SelectedId", "C2");
            Assert.That(invalidChoice.SelectedValue, Is.EqualTo(selectionAfterFailure),
                "A failed grid attachment must stop the earlier selection following the model.");

            invalidModel.GetType().GetProperty("WrongColumnCount")!.SetValue(invalidModel, false);
            using (IDisposable retry = (IDisposable)Invoke(attachMethod, null, invalidPrepared.Instance, invalidModel)!)
            {
                Assert.That(invalidChoice.SelectedValue, Is.EqualTo("C2"));
                Assert.That(invalidGrid.RowCount, Is.EqualTo(1));
            }

            object nullColumnsModel = Activator.CreateInstance(generatedAssembly.GetType("Samples.Model", throwOnError: true)!)!;
            nullColumnsModel.GetType().GetProperty("NullColumns")!.SetValue(nullColumnsModel, true);
            using PreparedUi nullColumnsPrepared = CompiledUiLoader.Prepare(description);
            InvalidOperationException missingColumns = Assert.Throws<InvalidOperationException>(() =>
                Invoke(attachMethod, null, nullColumnsPrepared.Instance, nullColumnsModel))!;
            Assert.That(missingColumns.Message, Does.Contain("column binding count"));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Generated_partial_replacement_rebinds_dropdown_and_grid_and_retires_the_old_model(bool xaml)
    {
        using PreparedUi prepared = PrepareGeneratedCatalog(xaml, out string generated);
        GeneratedWitness witness = CompileGenerated(generated, CatalogModelSource);
        using IDisposable attachment = AttachReplaceable(witness, prepared.Instance);

        UiInstance catalogScope = prepared.Instance.FindAll<UiInstance>("catalog").Single();
        DropDownList choice = catalogScope.Find<DropDownList>("choice")!;
        DataGrid grid = catalogScope.Find<DataGrid>("grid")!;
        object originalCatalog = GetPropertyObject(witness.Model, "Catalog");

        Assert.That(choice.Options.Select(option => (option.Text, option.Value)),
            Is.EqualTo(new[] { ("old choice one", "old-1"), ("old choice two", "old-2") }));
        Assert.That(choice.SelectedValue, Is.EqualTo("old-2"));
        Assert.That(grid.RowCount, Is.EqualTo(1));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("old row"));
        Assert.That(grid.SelectedRowKey, Is.EqualTo("old-row"));

        Type catalogType = originalCatalog.GetType();
        object replacementCatalog = Activator.CreateInstance(catalogType, "new")!;
        MethodInfo replaceCatalog = attachment.GetType().GetMethod("TryReplacePartial_Catalog",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

        Assert.That(InvokeBool(replaceCatalog, attachment, replacementCatalog), Is.True);
        Assert.That(choice.Options.Select(option => (option.Text, option.Value)),
            Is.EqualTo(new[] { ("new choice one", "new-1"), ("new choice two", "new-2") }));
        Assert.That(choice.SelectedValue, Is.EqualTo("new-2"));
        Assert.That(grid.RowCount, Is.EqualTo(1));
        Assert.That(grid.GetCellText(0, 0), Is.EqualTo("new row"));
        Assert.That(grid.SelectedRowKey, Is.EqualTo("new-row"));

        AddChoice(originalCatalog, "old-3");
        AddRow(originalCatalog, "old-row-2", "retired row");
        Assert.That(choice.Options.Select(option => option.Value), Is.EqualTo(new[] { "new-1", "new-2" }));
        Assert.That(grid.RowCount, Is.EqualTo(1));

        AddRow(replacementCatalog, "new-row-2", "second new row");
        Assert.That(grid.RowCount, Is.EqualTo(2));
        Assert.That(grid.GetCellText(1, 0), Is.EqualTo("second new row"));
        choice.SelectedIndex = 0;
        Assert.That(GetPropertyObject(originalCatalog, "SelectedChoiceId"), Is.EqualTo("old-2"));
        Assert.That(GetPropertyObject(replacementCatalog, "SelectedChoiceId"), Is.EqualTo("new-1"));

        Assert.That(grid.TrySelectCell("new-row-2", 0), Is.True);
        Assert.That(GetPropertyObject(originalCatalog, "SelectedRowKey"), Is.EqualTo("old-row"));
        Assert.That(GetPropertyObject(replacementCatalog, "SelectedRowKey"), Is.EqualTo("new-row-2"));
        Assert.That(choice.SelectedValue, Is.EqualTo("new-1"));
        Assert.That(grid.SelectedRowKey, Is.EqualTo("new-row-2"));

        AddChoice(replacementCatalog, "new-3");
        AddRow(replacementCatalog, "new-row-3", "another new row");
        Assert.That(choice.Options.Select(option => option.Value), Is.EqualTo(new[] { "new-1", "new-2", "new-3" }));
        Assert.That(grid.RowCount, Is.EqualTo(3));
        Assert.That(grid.GetCellText(2, 0), Is.EqualTo("another new row"));
    }

    [Test]
    public void Generated_replacement_checks_a_hosted_bound_grid_draft_before_retiring_its_model()
    {
        using PreparedUi prepared = PrepareGeneratedCatalog(xaml: false, out string generated);
        GeneratedWitness witness = CompileGenerated(generated, CatalogModelSource);
        object attachment = AttachReplaceable(witness, prepared.Instance);
        object originalCatalog = GetPropertyObject(witness.Model, "Catalog");
        UiInstance catalogScope = prepared.Instance.FindAll<UiInstance>("catalog").Single();
        DataGrid grid = catalogScope.Find<DataGrid>("grid")!;

        var form = new HostedBindingFixtureForm(() => prepared.Instance, (IDisposable)attachment);
        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            window.HandleInput(input => input.SetKeyboardFocus(true));
            Assert.That(grid.RowCount, Is.EqualTo(1));
            Assert.That(grid.TrySelectCell("old-row", 0), Is.True);
            Control initialCell = grid.GetFocusCellTarget(0, 0)!;
            Assert.That(window.Coordinator!.SetKeyboardTarget(initialCell), Is.True);
            bool editStarted = false;
            window.HandleInput(coordinator => editStarted = coordinator.HandleFocusedKey(EditorKey.Enter,
                repeat: false, shift: false, control: false, alt: false, super: false, shortcut: false));
            Assert.That(editStarted, Is.True);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            TextBox editor = grid.GetFocusCellEditor(0, 0)
                ?? throw new AssertionException("The hosted grid must mount its actual cell editor.");
            Assert.That(window.Coordinator.FocusedControlForOwner, Is.SameAs(editor));
            editor.Text = "bad";
            var edits = (IUiEditBinding)attachment;
            Assert.That(edits.HasPendingEdits, Is.True);
            Assert.That(edits.TryCommitEdits(out var error), Is.False);
            Assert.That(error!.Control, Is.SameAs(grid));
            Assert.That(grid.HasPendingEdit, Is.True);

            object otherCatalog = Activator.CreateInstance(originalCatalog.GetType(), "other")!;
            MethodInfo replaceOther = attachment.GetType().GetMethod("TryReplacePartial_OtherCatalog",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
            Assert.That(InvokeBool(replaceOther, attachment, otherCatalog), Is.True,
                "An unrelated group remains replaceable while the grid editor is dirty.");
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(window.Coordinator.FocusedControlForOwner, Is.SameAs(editor));

            object replacementCatalog = Activator.CreateInstance(originalCatalog.GetType(), "new")!;
            MethodInfo replaceCatalog = attachment.GetType().GetMethod("TryReplacePartial_Catalog",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
            Assert.That(InvokeBool(replaceCatalog, attachment, replacementCatalog), Is.False,
                "Replacing the grid's own group must refuse a dirty cell.");
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.GetFocusCellEditor(0, 0), Is.SameAs(editor));
            Assert.That(editor.Text, Is.EqualTo("bad"));
            AddRow(originalCatalog, "old-row-2", "still connected");
            Assert.That(grid.RowCount, Is.EqualTo(2), "The retained binding continues after replacement is refused.");

            editor.Text = "accepted";
            Assert.That(edits.TryCommitEdits(out _), Is.True);
            Assert.That(edits.HasPendingEdits, Is.False);
            object activeCatalog = Activator.CreateInstance(originalCatalog.GetType(), "committed")!;
            Assert.That(InvokeBool(replaceCatalog, attachment, activeCatalog), Is.True,
                "Committing the draft permits replacement of its group.");

            Assert.That(grid.TrySelectCell("committed-row", 0), Is.True);
            Control committedCell = grid.GetFocusCellTarget(0, 0)!;
            Assert.That(window.Coordinator!.SetKeyboardTarget(committedCell), Is.True);
            window.HandleInput(coordinator => editStarted = coordinator.HandleFocusedKey(EditorKey.Enter,
                repeat: false, shift: false, control: false, alt: false, super: false, shortcut: false));
            Assert.That(editStarted, Is.True);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            TextBox rootEditor = grid.GetFocusCellEditor(0, 0)
                ?? throw new AssertionException("The hosted grid must mount its second actual cell editor.");
            Assert.That(window.Coordinator.FocusedControlForOwner, Is.SameAs(rootEditor));
            rootEditor.Text = "bad";
            Assert.That(grid.TryCommitEdit(), Is.False);
            MethodInfo replaceRoot = attachment.GetType().GetMethod("TryReplaceModel",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
            Assert.That(InvokeBool(replaceRoot, attachment, Activator.CreateInstance(witness.Model.GetType())!), Is.False,
                "Root replacement must refuse a dirty bound grid cell.");
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(grid.GetFocusCellEditor(0, 0), Is.SameAs(rootEditor));
            Assert.That(rootEditor.Text, Is.EqualTo("bad"));
            Assert.That(window.Coordinator.FocusedControlForOwner, Is.SameAs(rootEditor));
            AddRow(activeCatalog, "committed-row-2", "root still connected");
            Assert.That(grid.RowCount, Is.EqualTo(2), "The root binding continues after replacement is refused.");

            grid.CancelEdit();
            Assert.That(InvokeBool(replaceRoot, attachment, Activator.CreateInstance(witness.Model.GetType())!), Is.True,
                "Cancelling the draft permits root replacement.");
        });
    }

    private const string CatalogModelSource = """
        using System.Collections.ObjectModel;
        using System.Collections.Generic;
        using System.ComponentModel;
        using Gubb.Controls;
        namespace Samples;
        public sealed class Choice(string name, string id) { public string Name { get; } = name; public string Id { get; } = id; }
        public sealed class Row(string id, string name) { public string Id { get; } = id; public string Name { get; set; } = name; }
        public sealed class Catalog : INotifyPropertyChanged
        {
            private static readonly UiWritableSourceProperty<Row, string> NameProperty = new("Name", row => row.Name,
                (row, value) => row.Name = value);
            private static readonly IReadOnlyList<DataGridColumnBinding<Row>> RowColumns =
                new[] { DataGridColumnBinding<Row>.Editable(NameProperty, value => value,
                    text => text == "bad" ? (text, "Invalid value.") : (text, (string?)null)) };
            private string? _selectedChoiceId;
            private string? _selectedRowKey;

            public Catalog(string prefix)
            {
                Choices = new ObservableCollection<Choice> { new(prefix + " choice one", prefix + "-1"), new(prefix + " choice two", prefix + "-2") };
                Rows = new ObservableCollection<Row> { new(prefix + "-row", prefix + " row") };
                _selectedChoiceId = prefix + "-2";
                _selectedRowKey = prefix + "-row";
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            public ObservableCollection<Choice> Choices { get; }
            public ObservableCollection<Row> Rows { get; }
            public IReadOnlyList<DataGridColumnBinding<Row>> Columns => RowColumns;
            public string? SelectedChoiceId
            {
                get => _selectedChoiceId;
                set { _selectedChoiceId = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedChoiceId))); }
            }
            public string? SelectedRowKey
            {
                get => _selectedRowKey;
                set { _selectedRowKey = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRowKey))); }
            }
        }
        public sealed class RootModel
        {
            public Catalog Catalog { get; } = new("old");
            public Catalog OtherCatalog { get; } = new("other");
        }
        """;

    private const string ModelSource = """
        using System;
        using System.Collections.Generic;
        using System.ComponentModel;
        namespace Samples
        {
        public sealed class Address : INotifyPropertyChanged
        {
            private PropertyChangedEventHandler? _changed;
            private string _postcode;
            public Address(string name, List<string> removalLog, string postcode) { Name = name; RemovalLog = removalLog; _postcode = postcode; }
            public string Name { get; }
            public List<string> RemovalLog { get; }
            public bool ThrowOnRemove;
            public Exception? RemoveError;
            public int Adds, Removes, PostcodeSets;
            public Action? OnPostcodeGet;
            public event PropertyChangedEventHandler? PropertyChanged
            {
                add { Adds++; _changed += value; }
                remove { Removes++; _changed -= value; RemovalLog.Add(Name); if (ThrowOnRemove) throw RemoveError!; }
            }
            public string Postcode { get { var action = OnPostcodeGet; OnPostcodeGet = null; action?.Invoke(); return _postcode; } set { PostcodeSets++; _postcode = value; _changed?.Invoke(this, new PropertyChangedEventArgs(nameof(Postcode))); } }
            public string City => "London";
            private bool _visible;
            public bool Visible
            {
                get => _visible;
                set
                {
                    if (_visible == value) return;
                    _visible = value;
                    _changed?.Invoke(this, new PropertyChangedEventArgs(nameof(Visible)));
                }
            }
        }
        public sealed class RootModel : INotifyPropertyChanged
        {
            private PropertyChangedEventHandler? _handlers;
            private string _first = "First", _second = "Second", _rootPostcode = "R0";
            private bool _showShipping;
            private bool _showBilling;
            public RootModel() { _shippingAddress = new Address("shipping", RemovalLog, "S0"); _billingAddress = new Address("billing", RemovalLog, "B0"); }
            private readonly Address _shippingAddress, _billingAddress;
            public List<string> RemovalLog { get; } = new();
            public Action? OnFirstGet;
            public Action? OnSecondGet;
            public Action? OnShippingGet;
            public Action? OnSubscribe;
            public int Adds, Removes, RootPostcodeSets;
            public bool ThrowOnRemove;
            public Exception? RemoveError;
            public Address ShippingAddress { get { var action = OnShippingGet; OnShippingGet = null; action?.Invoke(); return _shippingAddress; } }
            public Address BillingAddress => _billingAddress;
            public event PropertyChangedEventHandler? PropertyChanged
            {
                add { Adds++; _handlers += value; var action = OnSubscribe; OnSubscribe = null; action?.Invoke(); }
                remove { Removes++; _handlers -= value; RemovalLog.Add("root"); if (ThrowOnRemove) throw RemoveError!; }
            }
            public string First { get { var action = OnFirstGet; OnFirstGet = null; action?.Invoke(); return _first; } set { _first = value; _handlers?.Invoke(this, new PropertyChangedEventArgs(nameof(First))); } }
            public string Second
            {
                get
                {
                    var action = OnSecondGet;
                    OnSecondGet = null;
                    action?.Invoke();
                    return _second;
                }
                set
                {
                    _second = value;
                    _handlers?.Invoke(this, new PropertyChangedEventArgs(nameof(Second)));
                }
            }
            public string RootPostcode { get => _rootPostcode; set { RootPostcodeSets++; _rootPostcode = value; _handlers?.Invoke(this, new PropertyChangedEventArgs(nameof(RootPostcode))); } }
            public Action? OnShowShippingGet;
            public bool ShowShipping
            {
                get { var action = OnShowShippingGet; OnShowShippingGet = null; action?.Invoke(); return _showShipping; }
                set { _showShipping = value; _handlers?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowShipping))); }
            }
            public bool ShowBilling
            {
                get => _showBilling;
                set
                {
                    _showBilling = value;
                    _handlers?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowBilling)));
                }
            }
            public void Raise() => _handlers?.Invoke(this, new PropertyChangedEventArgs(nameof(First)));
        }
        }
        """;

    [TestCase("html")]
    [TestCase("xaml")]
    public void Generated_library_component_binding_attaches_and_disposes_its_typed_descriptor(string language)
    {
        using var directory = new TemporaryDirectory();
        string file = "rating." + language;
        string path = Path.Combine(directory.Path, file);
        string source = language == "xaml" ? """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="form" Model="Samples.Model">
              <Component x:Name="rating" Key="sample.observable-rating"
                         BindValue.TwoWay="Count" BindDisplay="Title" BindDisplayMode.OneWay="Mode" BindClass.isRated="Rated"/>
            </View>
            """ : """
            <div id="form" gubb-model="Samples.Model">
              <div id="rating" gubb-component="sample.observable-rating"
                   bind-value="Count" bind-display="Title" bind-display-mode.one-way="Mode" bind-class.isRated="Rated"></div>
            </div>
            """;
        File.WriteAllText(path, source);
        var declarations = new GubbComponentDeclarations(
        [
            new("sample.observable-rating", "Example", "Samples.ObservableRatingLike", [],
                [new("Value", "ValueProperty"), new("Display", null), new("DisplayMode", null)])
        ]);
        HtmlBindingPlan? plan = null;
        CompiledUiDescription description = language == "xaml"
            ? XamlUiCompiler.CompileRelativeXamlFile(path, file, includeSourceMap: false, projectRoot: directory.Path,
                bindings: observed => plan = observed, componentDeclarations: declarations).Description
            : HtmlUiCompiler.CompileRelativeHtmlFile(path, file, includeSourceMap: false, projectRoot: directory.Path,
                bindings: observed => plan = observed, componentDeclarations: declarations).Description;
        string generated = plan!.GenerateCSharp("Samples.ComponentBindings");
        const string componentModelSource = """
            using System;
            using System.ComponentModel;
            using Gubb.Controls;
            using Gubb.Drawing;
            using Gubb.Ui;
            namespace Samples
            {
                public sealed class Model : INotifyPropertyChanged
                {
                    private int _count = 3;
                    public bool Rated => true;
                    public string Title => "Rating";
                    public string Mode => "stars";
                    public event PropertyChangedEventHandler? PropertyChanged;
                    public int Count
                    {
                        get => _count;
                        set
                        {
                            if (_count == value) return;
                            _count = value;
                            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
                        }
                    }
                }
                public sealed class ObservableRatingLike : CustomControl
                {
                    private int _value;
                    private Action? _changed;
                    public int Value
                    {
                        get => _value;
                        set
                        {
                            if (_value == value) return;
                            _value = value;
                            _changed?.Invoke();
                        }
                    }
                    public int Maximum => 20;
                    public string Display { get; set; } = "";
                    public string DisplayMode { get; set; } = "";
                    public int ListenerCount => _changed?.GetInvocationList().Length ?? 0;
                    public static UiBindingProperty<ObservableRatingLike, int> ValueProperty { get; } = new(
                        nameof(Value), target => target.Value, (target, value) => target.Value = value,
                        (target, changed) => target.Subscribe(changed));
                    private Action Subscribe(Action changed)
                    {
                        _changed += changed;
                        return () => _changed -= changed;
                    }

                    protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) =>
                        new(0, 0, 0);

                    protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing) { }

                    protected override void DescribeInspection(ControlInspection inspection)
                    {
                        base.DescribeInspection(inspection);
                        inspection.Add(ValueProperty);
                        inspection.Add(nameof(Maximum), Maximum);
                    }
                }
            }
            """;

        var invalid = CreateCompilation(generated, componentModelSource.Replace("bool Rated => true", "int Rated => 1"));
        Assert.That(invalid.GetDiagnostics().Any(error =>
            error.Severity == DiagnosticSeverity.Error &&
            Path.GetFileName(error.Location.GetMappedLineSpan().Path) == file &&
            error.Location.GetMappedLineSpan().StartLinePosition.Line == 2), Is.True);

        CSharpCompilation compilation = CreateCompilation(generated, componentModelSource);
        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(image);
        Assert.That(emitted.Success, Is.True, string.Join(Environment.NewLine,
            emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;
        Assembly generatedAssembly = Assembly.Load(image.ToArray());
        Type modelType = generatedAssembly.GetType("Samples.Model", throwOnError: true)!;
        Type controlType = generatedAssembly.GetType("Samples.ObservableRatingLike", throwOnError: true)!;
        Type bindingType = generatedAssembly.GetType("Samples.ComponentBindings", throwOnError: true)!;
        MethodInfo attachMethod = bindingType.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == "Bind" && method.GetParameters().Length == 2);
        object model = Activator.CreateInstance(modelType)!;
        var registration = new CompiledComponentRegistration("sample.observable-rating",
            () => (UiElement)Activator.CreateInstance(controlType)!);
        using PreparedUi prepared = CompiledUiLoader.Prepare(description,
            registry: CompiledUiRegistry.CreateDefault().RegisterComponent(registration));
        UiElement target = prepared.Instance.Find<UiElement>("rating")!;
        Assert.That(target.GetType(), Is.EqualTo(controlType));
        var rating = (Control)target;
        Assert.That(rating.CaptureInspection().Values.Select(value =>
            (value.Name, value.Kind, value.Status, value.IntegerValue)),
            Is.EqualTo(new[] { ("Value", "integer", "ok", (int?)0), ("Maximum", "integer", "ok", (int?)20) }));

        using (var attachment = (IDisposable)attachMethod.Invoke(null, [prepared.Instance, model])!)
        {
            Assert.That(controlType.GetProperty("Value")!.GetValue(target), Is.EqualTo(3));
            Assert.That(target.Classes, Does.Contain("isRated"));
            Assert.That(controlType.GetProperty("Display")!.GetValue(target), Is.EqualTo("Rating"));
            Assert.That(controlType.GetProperty("DisplayMode")!.GetValue(target), Is.EqualTo("stars"));
            Assert.That(controlType.GetProperty("ListenerCount")!.GetValue(target), Is.EqualTo(1));
            Assert.That(rating.CaptureInspection().Values.Single(value => value.Name == "Value").IntegerValue,
                Is.EqualTo(3));
            controlType.GetProperty("Value")!.SetValue(target, 12);
            Assert.That(modelType.GetProperty("Count")!.GetValue(model), Is.EqualTo(12));
            modelType.GetProperty("Count")!.SetValue(model, 17);
            Assert.That(rating.CaptureInspection().Values.Single(value => value.Name == "Value").IntegerValue,
                Is.EqualTo(17));
        }

        Assert.That(controlType.GetProperty("ListenerCount")!.GetValue(target), Is.Zero);
        controlType.GetProperty("Value")!.SetValue(target, 20);
        modelType.GetProperty("Count")!.SetValue(model, 30);
        Assert.That(controlType.GetProperty("Value")!.GetValue(target), Is.EqualTo(20));
        Assert.That(modelType.GetProperty("Count")!.GetValue(model), Is.EqualTo(30));
        Assert.That(rating.CaptureInspection().Values.Single(value => value.Name == "Value").IntegerValue,
            Is.EqualTo(20));
    }

    [Test]
    public void Generated_named_indicator_binding_uses_the_library_descriptor_in_both_directions()
    {
        using var directory = new TemporaryDirectory();
        GubbComponentDeclarations declarations = GubbComponentDeclarations.ReadAssemblies(
            [typeof(IndicatorButton).Assembly.Location]);
        const string modelSource = """
            using System.ComponentModel;
            namespace Samples;
            public sealed class Model : INotifyPropertyChanged
            {
                private bool _isOn = true;
                public event PropertyChangedEventHandler? PropertyChanged;
                public bool IsOn
                {
                    get => _isOn;
                    set
                    {
                        if (_isOn == value) return;
                        _isOn = value;
                        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOn)));
                    }
                }
            }
            """;

        foreach ((string filename, string reference) in new[]
        {
            ("NamedIndicator.html", "<example-indicator-button id=\"indicator\""),
            ("FullKeyIndicator.html", "<div id=\"indicator\" gubb-component=\"example.indicator-button\"")
        })
        {
            bool usesAdvertisedTag = filename.StartsWith("Named", StringComparison.Ordinal);
            string closingTag = usesAdvertisedTag ? "example-indicator-button" : "div";
            string htmlPath = Path.Combine(directory.Path, filename);
            string source = $"<div id=\"form\" gubb-model=\"Samples.Model\">{reference} " +
                $"bind-is-on.two-way=\"IsOn\"></{closingTag}></div>";
            File.WriteAllText(htmlPath, source);
            HtmlBindingPlan? plan = null;
            CompiledUiDescription description = HtmlUiCompiler.CompileRelativeHtmlFile(htmlPath, filename,
                includeSourceMap: false, projectRoot: directory.Path,
                bindings: observed => plan = observed, componentDeclarations: declarations).Description;
            string generated = plan!.GenerateCSharp("Samples.ComponentBindings");
            CSharpCompilation compilation = CreateCompilation(generated, modelSource, typeof(IndicatorButton).Assembly.Location);
            using var image = new MemoryStream();
            Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(image);
            Assert.That(emitted.Success, Is.True, string.Join(Environment.NewLine,
                emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));

            image.Position = 0;
            Assembly generatedAssembly = Assembly.Load(image.ToArray());
            Type modelType = generatedAssembly.GetType("Samples.Model", throwOnError: true)!;
            Type bindingsType = generatedAssembly.GetType("Samples.ComponentBindings", throwOnError: true)!;
            MethodInfo attachMethod = bindingsType.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
                .Single(method => method.Name == "Bind" && method.GetParameters().Length == 2);
            object model = Activator.CreateInstance(modelType)!;
            using PreparedUi prepared = CompiledUiLoader.Prepare(description,
                registry: CompiledUiRegistry.CreateDefault().RegisterComponent(IndicatorButton.ComponentRegistration));
            IndicatorButton indicator = prepared.Instance.Find<IndicatorButton>("indicator")!;

            using (var attachment = (IDisposable)attachMethod.Invoke(null, [prepared.Instance, model])!)
            {
                Assert.That(indicator.IsOn, Is.True, "The generated helper copies the model value into the component.");
                Assert.That(indicator.CaptureInspection().Values.Single(value => value.Name == "IsOn").BooleanValue,
                    Is.True, "Inspection reads the current value through the component descriptor.");
                indicator.IsOn = false;
                Assert.That(modelType.GetProperty("IsOn")!.GetValue(model), Is.False,
                    "The component descriptor reports an edited value back to the model.");
                Assert.That(indicator.CaptureInspection().Values.Single(value => value.Name == "IsOn").BooleanValue,
                    Is.False);
                modelType.GetProperty("IsOn")!.SetValue(model, true);
                Assert.That(indicator.IsOn, Is.True, "A model edit updates the component through its descriptor.");
            }

            modelType.GetProperty("IsOn")!.SetValue(model, false);
            Assert.That(indicator.IsOn, Is.True, "Disposing the generated attachment removes its model listener.");
            Assert.That(indicator.CaptureInspection().Values.Single(value => value.Name == "IsOn").BooleanValue,
                Is.True, "Inspection still reads the current component value after binding is disposed.");
        }
    }

    [Test]
    public void Generated_fault_callback_reports_partial_draft_failure_with_metadata()
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated);
        GeneratedWitness witness = CompileGenerated(generated);
        Type optionsType = witness.Bindings.GetNestedType("DraftOptions", BindingFlags.NonPublic)!;
        object options = Activator.CreateInstance(optionsType, nonPublic: true)!;
        optionsType.GetProperty("Draft_root_postcode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(options, new UiTextDraftPolicy());
        optionsType.GetProperty("Draft_shipping_postcode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(options, new UiTextDraftPolicy());
        var faults = new List<UiBindingFault>();
        MethodInfo attach = witness.Bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == "BindWithDiagnostics" && method.GetParameters().Length == 4);
        IDisposable lifetime = (IDisposable)Invoke(attach,
            [prepared.Instance, witness.Model, options, new Action<UiBindingFault>(faults.Add)])!;
        object shipping = GetPropertyObject(witness.Model, "ShippingAddress");
        var expected = new InvalidOperationException("partial model getter failed");
        SetCallback(shipping, "OnPostcodeGet", () => throw expected);

        TargetInvocationException thrown = Assert.Throws<TargetInvocationException>(() => SetProperty(shipping, "Postcode", "S1"))!;

        Assert.That(thrown.InnerException, Is.SameAs(expected));
        Assert.That(faults, Has.Count.EqualTo(1));
        Assert.That(faults[0].Error, Is.SameAs(expected));
        Assert.That(faults[0].TargetId, Is.EqualTo("postcode"));
        Assert.That(faults[0].TargetType, Is.EqualTo(typeof(TextBox)));
        Assert.That(faults[0].MemberName, Is.EqualTo("Postcode"));
        Assert.That(faults[0].Direction, Is.EqualTo(UiBindingFaultDirection.ModelToTarget));
        Assert.That(faults[0].ScopeId, Is.EqualTo("shipping"));

        object billing = GetPropertyObject(witness.Model, "BillingAddress");
        var billingError = new InvalidOperationException("billing model getter failed");
        SetCallback(billing, "OnPostcodeGet", () => throw billingError);
        TargetInvocationException billingThrown = Assert.Throws<TargetInvocationException>(() => SetProperty(billing, "Postcode", "B1"))!;
        Assert.That(billingThrown.InnerException, Is.SameAs(billingError));
        Assert.That(faults, Has.Count.EqualTo(2));
        Assert.That(faults[1].Error, Is.SameAs(billingError));
        Assert.That(faults[1].TargetId, Is.EqualTo("postcode"));
        Assert.That(faults[1].MemberName, Is.EqualTo("Postcode"));
        Assert.That(faults[1].ScopeId, Is.EqualTo("billing"));
        lifetime.Dispose();
    }

    [Test]
    public void Generated_partial_target_setup_failure_names_scope_member_and_expected_type()
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated);
        GeneratedWitness witness = CompileGenerated(generated);
        UiInstance shipping = prepared.Instance.FindAll<UiInstance>("shipping").Single();
        Assert.That(shipping.RemoveChild(shipping.Find<TextBox>("postcode")!), Is.True);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Attach(witness, prepared.Instance))!;

        Assert.That(error.Message, Does.Contain("postcode"));
        Assert.That(error.Message, Does.Contain("TextBox"));
        Assert.That(error.Message, Does.Contain("Postcode"));
        Assert.That(error.Message, Does.Contain("shipping"));
    }

    [Test]
    public void Generated_partial_replacement_fault_callback_reports_scope_and_keeps_billing_active()
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated);
        GeneratedWitness witness = CompileGenerated(generated);
        var faults = new List<UiBindingFault>();
        MethodInfo attach = witness.Bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == "BindReplaceableWithDiagnostics" && method.GetParameters().Length == 3);
        object attachment = Invoke(attach,
            [prepared.Instance, witness.Model, new Action<UiBindingFault>(faults.Add)])!;
        object billing = GetPropertyObject(witness.Model, "BillingAddress");
        object shipping = GetPropertyObject(witness.Model, "ShippingAddress");
        Type addressType = shipping.GetType();
        object replacement = Activator.CreateInstance(addressType, ["replacement", GetPropertyObject(witness.Model, "RemovalLog"), "S1"])!;
        MethodInfo replaceShipping = attachment.GetType().GetMethod("TryReplacePartial_ShippingAddress",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        var expected = new InvalidOperationException("replacement postcode getter failed");
        SetCallback(replacement, "OnPostcodeGet", () => throw expected);

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => Invoke(replaceShipping, attachment, replacement))!;

        Assert.That(thrown, Is.SameAs(expected));
        Assert.That(faults, Has.Count.EqualTo(1));
        Assert.That(faults[0].Error, Is.SameAs(expected));
        Assert.That(faults[0].Direction, Is.EqualTo(UiBindingFaultDirection.Setup));
        Assert.That(faults[0].ScopeId, Is.EqualTo("shipping"));
        Assert.That(((IUiEditBinding)attachment).TryCommitEdits(out _), Is.False);

        Assert.That(InvokeBool(replaceShipping, attachment, replacement), Is.True);
        SetProperty(billing, "Postcode", "B1");
        Assert.That(prepared.Instance.FindAll<UiInstance>("billing").Single().Find<TextBox>("postcode")!.Text, Is.EqualTo("B1"));
        ((IDisposable)attachment).Dispose();
    }

    [TestCase("html")]
    [TestCase("xaml")]
    public void Generated_images_share_decoded_pixels_and_clear_without_reading_a_file(string language)
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "photos." + language);
        File.WriteAllText(path, language == "html" ? """
            <div id="form" gubb-model="Samples.RootModel">
              <img id="photo" bind-source="Photo">
              <img id="copy" bind-source="Photo">
              <img id="file" bind-source-path="Path">
            </div>
            """ : """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="form" Model="Samples.RootModel">
              <Image x:Name="photo" BindSource="Photo"/>
              <Image x:Name="copy" BindSource="Photo"/>
              <Image x:Name="file" BindSourcePath="Path"/>
            </View>
            """);
        HtmlBindingPlan? plan = null;
        CompiledUiDescription description = language == "html"
            ? HtmlUiCompiler.CompileRelativeHtmlFile(path, path, includeSourceMap: false,
                projectRoot: directory.Path, bindings: value => plan = value).Description
            : XamlUiCompiler.CompileRelativeXamlFile(path, path, includeSourceMap: false,
                projectRoot: directory.Path, bindings: value => plan = value).Description;
        GeneratedWitness witness = CompileGenerated(plan!.GenerateCSharp("Samples.Bindings"), """
            using System.ComponentModel;
            using Gubb.Assets;
            namespace Samples;
            public sealed class RootModel : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public string? Path => null;
                private RasterImage? _photo;
                public RasterImage? Photo
                {
                    get => _photo;
                    set
                    {
                        _photo = value;
                        PropertyChanged?.Invoke(this, new(nameof(Photo)));
                    }
                }
            }
            """);

        using var context = new UiSynchronizationContextScope(new UiContextSynchronizationContext(new WindowPostQueue(() => true)));
        using var prepared = CompiledUiLoader.Prepare(description);
        var photo = prepared.Instance.GetControl<Image>("photo");
        var copy = prepared.Instance.GetControl<Image>("copy");
        using var binding = Attach(witness, prepared.Instance);
        Assert.That(prepared.Instance.GetControl<Image>("file").Source, Is.Null);

        var property = witness.Model.GetType().GetProperty("Photo")!;
        const string pixel = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/nWQAAAAASUVORK5CYII=";
        const string wide = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAALSURBVBhXY2CAAgAACQABK9nbxwAAAABJRU5ErkJggg==";
        static Gubb.Assets.RasterImage Decode(string png) =>
            Gubb.Assets.RasterImage.LoadPng(new MemoryStream(Convert.FromBase64String(png)));

        var changes = new List<UiChangeKind>();
        prepared.Instance.AttachTreeWithChangeDetails((node, kind) =>
        {
            if (node == photo)
                changes.Add(kind);
        });
        try
        {
            property.SetValue(witness.Model, Decode(pixel));
            property.SetValue(witness.Model, Decode(pixel));
            property.SetValue(witness.Model, Decode(wide));
            Assert.That(copy.Source, Is.SameAs(photo.Source));
            property.SetValue(witness.Model, null);
            Assert.That(photo.Source, Is.Null);
            Assert.That(changes, Is.EqualTo(new[] { UiChangeKind.Layout, UiChangeKind.Paint, UiChangeKind.Layout, UiChangeKind.Layout }));

            property.SetValue(witness.Model, Decode(pixel));
            binding.Dispose();
            property.SetValue(witness.Model, null);
            Assert.That(copy.Source, Is.Not.Null.And.SameAs(photo.Source));
        }
        finally
        {
            prepared.Instance.DetachTree();
        }
    }

    [TestCase("html")]
    [TestCase("xaml")]
    public void Generated_class_flags_preserve_other_classes_and_rebind_on_model_replacement(string language)
    {
        void SetFlag(object model, string name, bool value) => model.GetType().GetProperty(name)!.SetValue(model, value);
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "form." + language);
        File.WriteAllText(path, language == "html" ? """
            <style>
              .overDue { border-left-width: 4px; border-left-style: solid; }
              .inStock { border-right-width: 2px; border-right-style: solid; }
            </style>
            <div id="form" gubb-model="Samples.RootModel">
              <div id="shipping-card" class="product-card inventory-card" bind-class.overDue="ShowShipping" bind-class.inStock="ShowBilling"></div>
              <div id="billing-card" class="product-card inventory-card" bind-class.inStock="ShowBilling"></div>
            </div>
            """ : """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="form" Model="Samples.RootModel">
              <View.Stylesheet>
                .overDue { border-left-width: 4px; border-left-style: solid; }
                .inStock { border-right-width: 2px; border-right-style: solid; }
              </View.Stylesheet>
              <Panel x:Name="shipping-card" Class="product-card inventory-card" BindClass.overDue="ShowShipping" BindClass.inStock="ShowBilling"/>
              <Panel x:Name="billing-card" Class="product-card inventory-card" BindClass.inStock="ShowBilling"/>
            </View>
            """);

        HtmlBindingPlan? plan = null;
        CompiledUiDescription description = language == "html"
            ? HtmlUiCompiler.CompileRelativeHtmlFile(path, path, includeSourceMap: true,
                projectRoot: directory.Path, bindings: value => plan = value).Description
            : XamlUiCompiler.CompileRelativeXamlFile(path, path, includeSourceMap: true,
                projectRoot: directory.Path, bindings: value => plan = value).Description;
        GeneratedWitness witness = CompileGenerated(plan!.GenerateCSharp("Samples.Bindings"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new Gubb.Styling.StyleResolver();
        resolver.Update(root);
        UiElement shippingCard = prepared.Instance.Find<UiElement>("shipping-card")!;
        UiElement billingCard = prepared.Instance.Find<UiElement>("billing-card")!;
        object originalModel = witness.Model;
        using var attachment = AttachReplaceable(witness, prepared.Instance);
        resolver.Update(root);

        Assert.That(shippingCard.Classes, Is.EqualTo(new[] { "product-card", "inventory-card" }));
        Assert.That(billingCard.Classes, Is.EqualTo(new[] { "product-card", "inventory-card" }));

        int styleChanges = 0;
        root.AttachTreeWithChangeDetails((element, kind) =>
        {
            if (element == shippingCard && kind == UiChangeKind.Style)
                styleChanges++;
        });
        try
        {
            SetFlag(originalModel, "ShowShipping", true);
            SetFlag(originalModel, "ShowShipping", true);
            Assert.That(styleChanges, Is.EqualTo(1));
        }
        finally
        {
            root.DetachTree();
        }

        SetFlag(originalModel, "ShowBilling", true);
        resolver.Update(root);
        Assert.That(shippingCard.Classes, Does.Contain("overDue"));
        Assert.That(shippingCard.Classes, Does.Contain("inStock"));
        Assert.That(billingCard.Classes, Does.Contain("inStock"));
        Assert.That(shippingCard.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.BorderLeftWidth, out var leftWidth), Is.True);
        Assert.That(leftWidth.Value, Is.EqualTo(Gubb.Layout.LayoutLength.Pixels(4)));
        Assert.That(billingCard.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.BorderRightWidth, out var rightWidth), Is.True);
        Assert.That(rightWidth.Value, Is.EqualTo(Gubb.Layout.LayoutLength.Pixels(2)));

        SetFlag(originalModel, "ShowShipping", false);
        resolver.Update(root);
        Assert.That(shippingCard.Classes, Does.Not.Contain("overDue"));
        Assert.That(shippingCard.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.BorderLeftWidth, out leftWidth)
            && leftWidth.Value == Gubb.Layout.LayoutLength.Pixels(4), Is.False);
        Assert.That(shippingCard.Classes, Does.Contain("inStock"));
        Assert.That(shippingCard.Classes, Does.Contain("product-card"));
        Assert.That(shippingCard.Classes, Does.Contain("inventory-card"));
        Assert.That(billingCard.Classes, Does.Contain("inStock"));

        object replacementModel = Activator.CreateInstance(originalModel.GetType())!;
        MethodInfo replaceModel = attachment.GetType().GetMethod("TryReplaceModel",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        Assert.That(InvokeBool(replaceModel, attachment, replacementModel), Is.True);
        resolver.Update(root);
        Assert.That(billingCard.Classes, Does.Not.Contain("inStock"));
        Assert.That(shippingCard.Classes, Does.Not.Contain("inStock"));
        SetFlag(originalModel, "ShowBilling", false);
        SetFlag(originalModel, "ShowBilling", true);
        resolver.Update(root);
        Assert.That(billingCard.Classes, Does.Not.Contain("inStock"));

        SetFlag(replacementModel, "ShowBilling", true);
        resolver.Update(root);
        Assert.That(billingCard.Classes, Does.Contain("inStock"));
        Assert.That(shippingCard.Classes, Does.Contain("inStock"));
        attachment.Dispose();
        SetFlag(replacementModel, "ShowBilling", false);
        resolver.Update(root);
        Assert.That(billingCard.Classes, Does.Contain("inStock"));
        Assert.That(shippingCard.Classes, Does.Contain("inStock"));
    }

    [Test]
    public void Generated_visible_binding_hides_without_replacing_css_and_releases_to_current_css()
    {
        const string html = "<style>.default-panel { display: flex; } .grid-panel { display: grid; } .css-hidden { display: none; }</style><div id=\"form\" gubb-model=\"Samples.RootModel\"><section id=\"panel\" class=\"default-panel\" bind-visible=\"ShowShipping\"><label id=\"retained\" bind-text=\"First\">Retained</label></section></div>";
        using PreparedUi prepared = Prepare(html, out string generated);
        GeneratedWitness witness = CompileGenerated(generated);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new Gubb.Styling.StyleResolver();
        resolver.Update(root);
        UiElement panel = prepared.Instance.Find<UiElement>("panel")!;
        UiElement child = prepared.Instance.Find<UiElement>("retained")!;
        IDisposable lifetime = Attach(witness, prepared.Instance);
        resolver.Update(root);
        Assert.That(panel.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out var display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.None));
        Assert.That(ReferenceEquals(child.Parent, panel), Is.True);
        Assert.That(child is Label label && label.Text == "First", Is.True);

        witness.Model.GetType().GetProperty("First")!.SetValue(witness.Model, "Updated while hidden");
        Assert.That(child is Label updated && updated.Text == "Updated while hidden", Is.True);

        panel.RemoveClass("default-panel");
        panel.AddClass("grid-panel");
        resolver.Update(root);
        Assert.That(panel.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.None));

        witness.Model.GetType().GetProperty("ShowShipping")!.SetValue(witness.Model, true);
        resolver.Update(root);
        Assert.That(panel.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.Grid));

        panel.AddClass("css-hidden");
        resolver.Update(root);
        Assert.That(panel.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.None));
        witness.Model.GetType().GetProperty("ShowShipping")!.SetValue(witness.Model, false);
        witness.Model.GetType().GetProperty("ShowShipping")!.SetValue(witness.Model, true);
        resolver.Update(root);
        Assert.That(panel.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.None));

        panel.RemoveClass("css-hidden");
        witness.Model.GetType().GetProperty("ShowShipping")!.SetValue(witness.Model, false);
        resolver.Update(root);
        lifetime.Dispose();
        resolver.Update(root);
        Assert.That(panel.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.Grid));
        Assert.That(panel.LocalStyle.TryGet(Gubb.Layout.LayoutProperties.Display, out _), Is.False);
        Assert.That(ReferenceEquals(child.Parent, panel), Is.True);
    }

    [Test]
    public void Generated_xaml_visible_binding_reuses_owned_hide_and_releases_it_on_detach()
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "form.xaml");
        File.WriteAllText(path, "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Samples.RootModel'><Label x:Name='status' Text='Status' Style='display:block' BindVisible='ShowShipping'/></View>");
        HtmlBindingPlan? plan = null;
        CompiledUiDescription description = XamlUiCompiler.CompileRelativeXamlFile(path, "form.xaml", includeSourceMap: false,
            projectRoot: directory.Path, bindings: bindingPlan => plan = bindingPlan).Description;
        GeneratedWitness witness = CompileGenerated(plan!.GenerateCSharp("Samples.Bindings"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        var resolver = new Gubb.Styling.StyleResolver();
        resolver.Update(root);
        Label status = prepared.Instance.Find<Label>("status")!;

        IDisposable lifetime = Attach(witness, prepared.Instance);
        resolver.Update(root);
        Assert.That(status.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out var display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.None));

        witness.Model.GetType().GetProperty("ShowShipping")!.SetValue(witness.Model, true);
        resolver.Update(root);
        Assert.That(status.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.Block));

        witness.Model.GetType().GetProperty("ShowShipping")!.SetValue(witness.Model, false);
        resolver.Update(root);
        lifetime.Dispose();
        resolver.Update(root);
        Assert.That(status.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.Block));
    }

    [Test]
    public void Generated_visible_binding_reflows_the_following_sibling_and_detaches_with_the_form()
    {
        const string html = "<div id=\"form\" gubb-model=\"Samples.RootModel\"><div id=\"stack\" style=\"display:flex;flex-direction:column\"><div id=\"shipping\" style=\"display:block;height:40px\"></div><section id=\"conditional\" style=\"display:block;height:40px\" bind-visible=\"ShowShipping\"></section><div id=\"following\" style=\"display:block;height:40px\"></div></div></div>";
        using PreparedUi prepared = Prepare(html, out string generated);
        GeneratedWitness witness = CompileGenerated(generated);
        using var root = new UiRoot();
        root.SetStyleSheets([prepared.StyleSheet]);
        root.AddChild(prepared.Instance);
        using var coordinator = new ControlCoordinator(root, static () => { });
        LogicalBounds viewport = new(0, 0, 160, 120);
        UiElement stack = prepared.Instance.Find<UiElement>("stack")!;
        UiElement conditional = prepared.Instance.Find<UiElement>("conditional")!;
        UiElement following = prepared.Instance.Find<UiElement>("following")!;

        IDisposable? lifetime = Attach(witness, prepared.Instance);
        try
        {
            UpdateLayout();
            AssertFollowingY(40);

            witness.Model.GetType().GetProperty("ShowShipping")!.SetValue(witness.Model, true);
            UpdateLayout();
            AssertFollowingY(80);
            Assert.That(conditional.Parent, Is.SameAs(stack), "Showing the section keeps it in the same attached tree.");

            witness.Model.GetType().GetProperty("ShowShipping")!.SetValue(witness.Model, false);
            UpdateLayout();
            AssertFollowingY(40);

            lifetime.Dispose();
            lifetime = null;
            UpdateLayout();
            AssertFollowingY(80);
            Assert.That(conditional.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out var display), Is.True);
            Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.Block),
                "Disposing the generated binding releases only its hide and restores the authored display.");

            witness.Model.GetType().GetProperty("ShowShipping")!.SetValue(witness.Model, true);
            witness.Model.GetType().GetProperty("ShowShipping")!.SetValue(witness.Model, false);
            UpdateLayout();
            AssertFollowingY(80);
            Assert.That(conditional.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out display), Is.True);
            Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.Block));
        }
        finally
        {
            lifetime?.Dispose();
        }

        void UpdateLayout()
        {
            coordinator.Update(viewport);
        }

        void AssertFollowingY(double expectedY)
        {
            Assert.That(root.TryGetLayoutBounds(following, out Gubb.Layout.LayoutBox layout), Is.True);
            Assert.That(layout.BorderBox.Y, Is.EqualTo(expectedY).Within(0.01));
        }
    }

    [Test]
    public void Replaced_visibility_binding_cannot_clear_the_new_binding_hide()
    {
        var target = new UiElement();
        var first = new VisibilityModel { Visible = false };
        var second = new VisibilityModel { Visible = false };
        IDisposable oldBinding = UiBinding.BindVisibleOwned(target, first, nameof(VisibilityModel.Visible),
            model => model.Visible, static () => true, null);
        Assert.That(target.HasBindingVisibilityHide, Is.True);

        IDisposable newBinding = UiBinding.BindVisibleOwned(target, second, nameof(VisibilityModel.Visible),
            model => model.Visible, static () => true, null);
        oldBinding.Dispose();
        Assert.That(target.HasBindingVisibilityHide, Is.True);

        newBinding.Dispose();
        Assert.That(target.HasBindingVisibilityHide, Is.False);
        target.Dispose();
    }

    [Test]
    public void Failed_visible_binding_setup_keeps_css_and_a_retry_can_hide_the_target()
    {
        const string html = "<style>.default-panel { display: flex; }</style><div id=\"form\" gubb-model=\"Samples.RootModel\"><section id=\"panel\" class=\"default-panel\" bind-visible=\"ShowShipping\"></section></div>";
        using PreparedUi prepared = Prepare(html, out string generated);
        GeneratedWitness witness = CompileGenerated(generated);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new Gubb.Styling.StyleResolver();
        resolver.Update(root);
        UiElement panel = prepared.Instance.Find<UiElement>("panel")!;
        var expected = new InvalidOperationException("visible getter failed");
        witness.Model.GetType().GetField("OnShowShippingGet")!.SetValue(witness.Model, (Action)(() => throw expected));

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => Attach(witness, prepared.Instance))!;

        Assert.That(thrown, Is.SameAs(expected));
        resolver.Update(root);
        Assert.That(panel.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out var display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.Flex));
        Assert.That(panel.LocalStyle.TryGet(Gubb.Layout.LayoutProperties.Display, out _), Is.False);

        IDisposable lifetime = Attach(witness, prepared.Instance);
        resolver.Update(root);
        Assert.That(panel.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.None));
        lifetime.Dispose();
    }

    [Test]
    public void Replacing_partial_visibility_source_rebinds_the_new_scope_and_retires_its_hide()
    {
        using var directory = new TemporaryDirectory();
        string parts = Path.Combine(directory.Path, "parts");
        Directory.CreateDirectory(parts);
        string mainPath = Path.Combine(directory.Path, "order.html");
        File.WriteAllText(Path.Combine(parts, "address.html"), "<div gubb-model=\"Samples.Address\"><section id=\"panel\" class=\"default-panel\" bind-visible=\"Visible\"></section></div>");
        const string html = "<style>.default-panel { display: flex; }</style><div id=\"form\" gubb-model=\"Samples.RootModel\"><div id=\"shipping\" gubb-include=\"parts/address.html\" gubb-bind-model=\"ShippingAddress\"></div><div id=\"billing\" gubb-include=\"parts/address.html\" gubb-bind-model=\"BillingAddress\"></div></div>";
        File.WriteAllText(mainPath, html);
        HtmlBindingPlan? plan = null;
        CompiledUiDescription description = HtmlUiCompiler.CompileWithRelativeCss(html, mainPath, includeSourceMap: true,
            projectRoot: directory.Path, bindings: observed => plan = observed).Description;
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        GeneratedWitness witness = CompileGenerated(plan!.GenerateCSharp("Samples.Bindings"));
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new Gubb.Styling.StyleResolver();
        resolver.Update(root);
        object attachment = AttachReplaceable(witness, prepared.Instance);
        resolver.Update(root);
        UiElement initialShippingPanel = prepared.Instance.FindAll<UiInstance>("shipping").Single().Find<UiElement>("panel")!;
        Assert.That(initialShippingPanel.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out var display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.None));

        object shipping = GetPropertyObject(witness.Model, "ShippingAddress");
        Type addressType = shipping.GetType();
        object replacement = Activator.CreateInstance(addressType, ["replacement", GetPropertyObject(witness.Model, "RemovalLog"), "S1"])!;
        replacement.GetType().GetProperty("Visible")!.SetValue(replacement, true);
        MethodInfo replaceShipping = attachment.GetType().GetMethod("TryReplacePartial_ShippingAddress",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        Assert.That(InvokeBool(replaceShipping, attachment, replacement), Is.True);
        resolver.Update(root);

        UiElement replacementPanel = prepared.Instance.FindAll<UiInstance>("shipping").Single().Find<UiElement>("panel")!;
        UiElement billingPanel = prepared.Instance.FindAll<UiInstance>("billing").Single().Find<UiElement>("panel")!;
        Assert.That(replacementPanel.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.Flex));
        Assert.That(billingPanel.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.None));

        replacement.GetType().GetProperty("Visible")!.SetValue(replacement, false);
        resolver.Update(root);
        Assert.That(replacementPanel.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.None));
        ((IDisposable)attachment).Dispose();
        resolver.Update(root);
        Assert.That(replacementPanel.TryGetEffectiveStyle(Gubb.Layout.LayoutProperties.Display, out display), Is.True);
        Assert.That(display.Value, Is.EqualTo(Gubb.Layout.LayoutDisplay.Flex));
    }

    private sealed class VisibilityModel : INotifyPropertyChanged
    {
        private bool _visible;
        public event PropertyChangedEventHandler? PropertyChanged;
        public bool Visible
        {
            get => _visible;
            set
            {
                if (_visible == value) return;
                _visible = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Visible)));
            }
        }
    }

    [Test]
    public void Generated_replaceable_diagnostics_callback_survives_failed_and_successful_replacement()
    {
        using PreparedUi prepared = PrepareRoot(out string generated);
        GeneratedWitness witness = CompileGenerated(generated);
        var faults = new List<UiBindingFault>();
        MethodInfo attach = witness.Bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == "BindReplaceableWithDiagnostics" && method.GetParameters().Length == 3);
        object attachment = Invoke(attach,
            [prepared.Instance, witness.Model, new Action<UiBindingFault>(faults.Add)])!;
        object replacement = witness.Model.GetType().GetConstructor(Type.EmptyTypes)!.Invoke(null);
        var expected = new InvalidOperationException("replacement getter failed");
        SetCallback(replacement, "OnFirstGet", () => throw expected);
        MethodInfo replace = attachment.GetType().GetMethod("TryReplaceModel")!;

        Assert.Throws<InvalidOperationException>(() => Invoke(replace, attachment, replacement));
        var edits = (IUiEditBinding)attachment;
        Assert.That(edits.TryCommitEdits(out var error), Is.False);
        Assert.That(error!.Control, Is.SameAs(prepared.Instance));
        Assert.That(faults, Has.Count.EqualTo(1));
        Assert.That(faults[0].Direction, Is.EqualTo(UiBindingFaultDirection.Setup));
        Assert.That(faults[0].ScopeId, Is.Null);
        Assert.That(Invoke(replace, attachment, replacement), Is.EqualTo(true));
        Assert.That(edits.TryCommitEdits(out _), Is.True);
        SetCallback(replacement, "OnFirstGet", () => throw expected);
        MethodInfo raise = replacement.GetType().GetMethod("Raise")!;
        Assert.Throws<InvalidOperationException>(() => Invoke(raise, replacement));
        Assert.That(faults, Has.Count.EqualTo(2));
        Assert.That(faults[1].Direction, Is.EqualTo(UiBindingFaultDirection.ModelToTarget));
        ((IDisposable)attachment).Dispose();
    }

    [Test]
    public void Generated_command_bindings_clear_the_old_command_and_parameter_when_detached()
    {
        const string html = "<div id=\"form\" gubb-model=\"Samples.CommandModel\"><button id=\"action\" bind-command=\"SaveCommand\" bind-command-parameter=\"Parameter\">Save</button></div>";
        HtmlBindingPlan? plan = null;
        CompiledUiDescription description = HtmlUiCompiler.CompileWithBindings(html, "command.html", includeSourceMap: false,
            bindings: observed => plan = observed);
        string generated = plan!.GenerateCSharp("Samples.CommandBindings");
        const string modelSource = """
            using System;
            using System.ComponentModel;
            using System.Windows.Input;
            namespace Samples;
            public sealed class SaveCommand : ICommand
            {
                public event EventHandler? CanExecuteChanged;
                public bool CanExecute(object? parameter) => true;
                public void Execute(object? parameter) { }
            }
            public sealed class CommandModel : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public ICommand SaveCommand { get; } = new SaveCommand();
                public object Parameter { get; } = new object();
            }
            """;
        CSharpCompilation compilation = CreateCompilation(generated, modelSource);
        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult result = compilation.Emit(image);
        Assert.That(result.Success, Is.True, string.Join(Environment.NewLine, result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;
        Assembly assembly = Assembly.Load(image.ToArray());
        Type modelType = assembly.GetType("Samples.CommandModel", throwOnError: true)!;
        Type bindings = assembly.GetType("Samples.CommandBindings", throwOnError: true)!;
        object model = Activator.CreateInstance(modelType)!;
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        Button button = prepared.Instance.Find<Button>("action")!;
        MethodInfo attach = bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == "Bind" && method.GetParameters().Length == 2);

        IDisposable lifetime = (IDisposable)Invoke(attach, null, prepared.Instance, model)!;
        Assert.That(button.Command, Is.SameAs(modelType.GetProperty("SaveCommand")!.GetValue(model)));
        Assert.That(button.CommandParameter, Is.SameAs(modelType.GetProperty("Parameter")!.GetValue(model)));

        lifetime.Dispose();

        Assert.That(button.Command, Is.Null);
        Assert.That(button.CommandParameter, Is.Null);

        IDisposable replacementLifetime = (IDisposable)Invoke(attach, null, prepared.Instance, model)!;
        var imperativeCommand = new TestCommand();
        object imperativeParameter = new();
        button.Command = imperativeCommand;
        button.CommandParameter = imperativeParameter;
        replacementLifetime.Dispose();

        Assert.That(button.Command, Is.SameAs(imperativeCommand));
        Assert.That(button.CommandParameter, Is.SameAs(imperativeParameter));
    }

    [Test]
    public void Generated_template_bindings_replace_nonempty_models_and_clear_rows_on_detach()
    {
        CompiledUiDescription templateDescription = new(
        [
            new CompiledNodeDefinition("element", id: "card", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("label", id: "name", tag: "label", properties: [new CompiledPropertyValue("text-field", CompiledValue.From("Name"))])
        ]);
        CompiledUiTemplate template = CompiledUiLoader.LoadTemplate(templateDescription);
        var registry = CompiledUiRegistry.CreateDefault();
        registry.RegisterTemplateResource("Samples.ContactCard", template);
        // SelectedContact is declared first. The list needs its rows before it can show that selection.
        const string html = """
            <div id="form" gubb-model="Samples.ContactsModel">
              <gubb-list-box id="contacts" item-template="ContactCard.gubb" item-text="Name"
                  bind-selected-item="SelectedContact" bind-items="Contacts"></gubb-list-box>
              <div id="details" gubb-src="ContactCard.gubb" bind-item="SelectedContact"></div>
            </div>
            """;
        HtmlBindingPlan? plan = null;
        CompiledUiDescription description = HtmlUiCompiler.CompileWithBindings(html, "contacts.html", includeSourceMap: false,
            bindings: value => plan = value,
            resolveAsset: (_, _) => ("Samples.ContactCard", templateDescription));
        string generated = plan!.GenerateCSharp("Samples.ContactsBindings");
        const string modelSource = """
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            namespace Samples;
            public sealed class Contact(string name)
            {
                public string Name => name == "fail" ? throw new System.InvalidOperationException("projection failed") : name;
            }
            public sealed class ContactsModel : INotifyPropertyChanged
            {
                private Contact? _selected;
                public ObservableCollection<Contact> Contacts { get; } = new();
                public Contact? SelectedContact { get => _selected; set { _selected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedContact))); } }
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            """;
        CSharpCompilation compilation = CreateCompilation(generated, modelSource);
        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult result = compilation.Emit(image);
        Assert.That(result.Success, Is.True, string.Join(Environment.NewLine, result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;
        Assembly assembly = Assembly.Load(image.ToArray());
        Type modelType = assembly.GetType("Samples.ContactsModel", throwOnError: true)!;
        Type bindings = assembly.GetType("Samples.ContactsBindings", throwOnError: true)!;
        object model = Activator.CreateInstance(modelType)!;
        AddContact(model, "Contacts", "Old one");
        object initiallySelectedContact = AddContact(model, "Contacts", "Old two");
        modelType.GetProperty("SelectedContact")!.SetValue(model, initiallySelectedContact);
        using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);
        ListBox list = prepared.Instance.Find<ListBox>("contacts")!;
        UiElement details = prepared.Instance.Find<UiElement>("details")!;
        MethodInfo attach = bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == "BindReplaceable" && method.GetParameters().Length == 2);
        object lifetime = Invoke(attach, null, prepared.Instance, model)!;
        Assert.That(list.Items.Count, Is.EqualTo(2));
        Assert.That(list.SelectedItem?.Text, Is.EqualTo("Old two"));
        UiInstance card = details.Children.OfType<UiInstance>().Single();
        Assert.That(card.Find<Label>("name")!.Text, Is.EqualTo("Old two"));

        object replacement = Activator.CreateInstance(modelType)!;
        AddContact(replacement, "Contacts", "New one");
        Assert.That(Invoke(lifetime.GetType().GetMethod("TryReplaceModel")!, lifetime, replacement), Is.EqualTo(true));
        Assert.That(list.Items.Count, Is.EqualTo(1));
        AddContact(model, "Contacts", "Old three");
        Assert.That(list.Items.Count, Is.EqualTo(1), "retired collection must not write through to the ListBox");
        AddContact(replacement, "Contacts", "New two");
        Assert.That(list.Items.Count, Is.EqualTo(2));

        ((IDisposable)lifetime).Dispose();
        Assert.That(list.Items, Is.Empty, "generated attachment owns and clears its displayed rows after detaching selection and collection subscriptions");
        object failedModel = Activator.CreateInstance(modelType)!;
        IDisposable failedLifetime = (IDisposable)Invoke(attach, null, prepared.Instance, failedModel)!;
        TargetInvocationException failure = Assert.Throws<TargetInvocationException>(
            () => AddContact(failedModel, "Contacts", "fail"))!;
        Assert.That(failure.InnerException, Is.TypeOf<InvalidOperationException>());
        list.ClearItems();
        var replacementRow = new ListItem("Replacement");
        list.AddItem(replacementRow);
        failedLifetime.Dispose();

        Assert.That(list.Items, Is.EqualTo(new[] { replacementRow }));
    }

    [Test]
    public void Rejected_generated_template_binding_preserves_existing_rows_and_selection()
    {
        CompiledUiDescription templateDescription = new(
        [
            new CompiledNodeDefinition("element", id: "card", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("label", id: "name", tag: "label", properties: [new CompiledPropertyValue("text-field", CompiledValue.From("Name"))])
        ]);
        var registry = CompiledUiRegistry.CreateDefault();
        registry.RegisterTemplateResource("Samples.ContactCard", CompiledUiLoader.LoadTemplate(templateDescription));
        const string html = "<div id=\"form\" gubb-model=\"Samples.Model\"><gubb-list-box id=\"contacts\" item-template=\"ContactCard.gubb\" item-text=\"Name\" bind-items=\"Contacts\"></gubb-list-box></div>";
        HtmlBindingPlan? plan = null;
        CompiledUiDescription description = HtmlUiCompiler.CompileWithBindings(html, "contacts.html", includeSourceMap: false,
            bindings: value => plan = value,
            resolveAsset: (_, _) => ("Samples.ContactCard", templateDescription));
        string generated = plan!.GenerateCSharp("Samples.Bindings");
        const string modelSource = "namespace Samples; public sealed class Contact { public string Name { get; set; } = string.Empty; } public sealed class Model { public System.Collections.ObjectModel.ObservableCollection<Contact> Contacts { get; } = new(); }";
        CSharpCompilation compilation = CreateCompilation(generated, modelSource);
        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult result = compilation.Emit(image);
        Assert.That(result.Success, Is.True, string.Join(Environment.NewLine, result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;
        Type bindings = Assembly.Load(image.ToArray()).GetType("Samples.Bindings", throwOnError: true)!;
        using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);
        ListBox list = prepared.Instance.Find<ListBox>("contacts")!;
        var retained = new ListItem("Keep me");
        list.AddItem(retained);
        list.SelectedItem = retained;

        MethodInfo attach = bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == "Bind" && method.GetParameters().Length == 2);
        var error = Assert.Throws<TargetInvocationException>(() => attach.Invoke(null, [prepared.Instance, Activator.CreateInstance(
            Assembly.GetAssembly(bindings)!.GetType("Samples.Model", throwOnError: true)!)!]));
        Assert.That(error!.InnerException, Is.TypeOf<InvalidOperationException>());
        Assert.That(list.Items, Is.EqualTo(new[] { retained }));
        Assert.That(list.SelectedItem, Is.SameAs(retained));
    }

    [Test]
    public void Generated_template_draft_options_distinguish_exports_on_one_host()
    {
        const string componentHtml = "<div id=\"card\" gubb-template=\"true\"><input id=\"street\" type=\"text\" gubb-property-value=\"Street\" /><input id=\"postcode\" type=\"text\" gubb-property-value=\"Postcode\" /></div>";
        CompiledUiDescription component = HtmlUiCompiler.Compile(componentHtml, "Address.gubb", includeSourceMap: false);
        const string consumer = "<div id=\"form\" gubb-model=\"Samples.AddressModel\"><div id=\"address\" gubb-src=\"Address.gubb\" bind-street=\"Street\" bind-postcode=\"Postcode\"></div></div>";
        HtmlBindingPlan? plan = null;
        _ = HtmlUiCompiler.CompileWithBindings(consumer, "Form.html", includeSourceMap: false,
            bindings: value => plan = value,
            resolveAsset: (_, _) => ("Forms.Address", component));

        string generated = plan!.GenerateCSharp("Samples.AddressBindings");
        const string modelSource = "using System.ComponentModel; namespace Samples; public sealed class AddressModel : INotifyPropertyChanged { public string Street { get; set; } = string.Empty; public string Postcode { get; set; } = string.Empty; public event PropertyChangedEventHandler? PropertyChanged; }";
        CSharpCompilation compilation = CreateCompilation(generated, modelSource);
        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult result = compilation.Emit(image);

        Assert.That(result.Success, Is.True, string.Join(Environment.NewLine,
            result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
    }

    [Test]
    public void Generated_standalone_component_exports_bind_properties_and_command()
    {
        const string componentHtml = "<div id=\"search-root\" gubb-template=\"true\"><input id=\"internal-query-v2\" type=\"text\" gubb-property-value=\"Text\" gubb-property-placeholder=\"Hint\" /><button id=\"internal-search\" gubb-action-click=\"Search\">Search</button></div>";
        CompiledUiDescription componentDescription = HtmlUiCompiler.CompileWithBindings(componentHtml, "SearchBox.html", includeSourceMap: false,
            bindings: null);
        var duplicateValueExport = new CompiledUiDescription(componentDescription.Nodes.Append(
            new CompiledNodeDefinition("textbox", id: "another-private-input",
                properties: [new("component-property-value", CompiledValue.From("Text"))])).ToArray());
        Assert.That(HtmlBindingPlan.TryResolveTemplateExport(duplicateValueExport, "text", out _, out _), Is.False);
        Assert.That(HtmlBindingPlan.TryResolveTemplateExport(componentDescription, "search--now", out _, out _), Is.False);
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings(
            "<div id=\"form\" gubb-model=\"Samples.SearchModel\"><div id=\"search\" gubb-src=\"SearchBox.gubb\" bind-text=\"Query\"></div></div>",
            "missing-action.html", includeSourceMap: false, bindings: null, resolveAsset: (_, _) => ("Samples.SearchBox", componentDescription)));
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings(
            "<div id=\"form\" gubb-model=\"Samples.SearchModel\"><div id=\"search\" gubb-src=\"SearchBox.gubb\" bind-delete=\"DeleteCommand\" bind-search=\"SearchCommand\"></div></div>",
            "unknown-export.html", includeSourceMap: false, bindings: null, resolveAsset: (_, _) => ("Samples.SearchBox", componentDescription)));
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings(
            "<div id=\"search\" gubb-src=\"SearchBox.gubb\"></div>",
            "unbound-action.html", includeSourceMap: false, bindings: null, resolveAsset: (_, _) => ("Samples.SearchBox", componentDescription)));
        const string html = "<div id=\"form\" gubb-model=\"Samples.SearchModel\"><div id=\"search\" gubb-src=\"SearchBox.gubb\" bind-text=\"Query\" bind-hint=\"Hint\" bind-search=\"SearchCommand\"></div><div id=\"other-search\" gubb-src=\"SearchBox.gubb\" bind-text=\"OtherQuery\" bind-hint=\"OtherHint\" bind-search=\"OtherCommand\"></div></div>";
        HtmlBindingPlan? plan = null;
        CompiledUiDescription description = HtmlUiCompiler.CompileWithBindings(html, "consumer.html", includeSourceMap: false,
            bindings: value => plan = value,
            resolveAsset: (_, _) => ("Samples.SearchBox", componentDescription));
        var formBindings = new FormBindings("Samples.SearchModel", new("consumer.html", 1, 1),
        [
            new("search", "text", "Query", "default", new("consumer.html", 1, 1)),
            new("search", "hint", "Hint", "default", new("consumer.html", 1, 1)),
            new("search", "search", "SearchCommand", "default", new("consumer.html", 1, 1)),
            new("other-search", "text", "OtherQuery", "default", new("consumer.html", 1, 1)),
            new("other-search", "hint", "OtherHint", "default", new("consumer.html", 1, 1)),
            new("other-search", "search", "OtherCommand", "default", new("consumer.html", 1, 1))
        ]);
        HtmlBindingPlan externalPlan = FormBuildResult.CreateBindingPlan(description, formBindings,
            resolveComponentResource: resource => resource == "Samples.SearchBox" ? componentDescription : null);
        using var resultReport = new MemoryStream();
        new FormBuildResult([], formBindings).Write(resultReport, description);
        Assert.That(resultReport.Length, Is.GreaterThan(0));
        var missingActionBindings = formBindings with
        {
            Declarations = formBindings.Declarations.Where(binding => binding.Slot != "search").ToArray()
        };
        Assert.Throws<HtmlCompilationException>(() => FormBuildResult.CreateBindingPlan(description, missingActionBindings,
            resolveComponentResource: resource => resource == "Samples.SearchBox" ? componentDescription : null));
        var explicitOneWayBindings = formBindings with
        {
            Declarations = formBindings.Declarations.Where(binding => binding.Slot != "text")
                .Append(new FormBinding("search", "text", "Query", "one-way", new("consumer.html", 1, 1)))
                .Where(binding => binding.TargetId != "other-search" || binding.Slot != "text").ToArray()
        };
        Assert.DoesNotThrow(() => FormBuildResult.CreateBindingPlan(description, explicitOneWayBindings,
            resolveComponentResource: resource => resource == "Samples.SearchBox" ? componentDescription : null));
        Assert.That(plan, Is.Not.Null);
        string generated = externalPlan.GenerateCSharp("Samples.SearchBindings");
        const string modelSource = """
            using System;
            using System.ComponentModel;
            using System.Windows.Input;
            namespace Samples;
            public sealed class SearchCommand : ICommand
            {
                public int Calls { get; private set; }
                public event EventHandler? CanExecuteChanged;
                public bool CanExecute(object? parameter) => true;
                public void Execute(object? parameter) => Calls++;
            }
            public sealed class SearchModel : INotifyPropertyChanged
            {
                private string _query = "initial", _hint = "Find";
                private string _otherQuery = "another", _otherHint = "Other";
                public event PropertyChangedEventHandler? PropertyChanged;
                public string Query { get => _query; set { _query = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Query))); } }
                public string Hint { get => _hint; set { _hint = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Hint))); } }
                public string OtherQuery { get => _otherQuery; set { _otherQuery = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OtherQuery))); } }
                public string OtherHint { get => _otherHint; set { _otherHint = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OtherHint))); } }
                public SearchCommand SearchCommand { get; } = new();
                public SearchCommand OtherCommand { get; } = new();
            }
            """;
        CSharpCompilation compilation = CreateCompilation(generated, modelSource);
        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult result = compilation.Emit(image);
        Assert.That(result.Success, Is.True, string.Join(Environment.NewLine, result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;
        Assembly assembly = Assembly.Load(image.ToArray());
        Type modelType = assembly.GetType("Samples.SearchModel", throwOnError: true)!;
        Type bindings = assembly.GetType("Samples.SearchBindings", throwOnError: true)!;
        object model = Activator.CreateInstance(modelType)!;
        var registry = CompiledUiRegistry.CreateDefault();
        registry.RegisterTemplateResource("Samples.SearchBox", CompiledUiLoader.LoadTemplate(componentDescription));
        using PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);
        UiElement host = prepared.Instance.Find<UiElement>("search")!;
        UiInstance component = host.Children.OfType<UiInstance>().Single();
        TextBox query = component.Find<TextBox>("internal-query-v2")!;
        Button search = component.Find<Button>("internal-search")!;
        UiElement otherHost = prepared.Instance.Find<UiElement>("other-search")!;
        UiInstance otherComponent = otherHost.Children.OfType<UiInstance>().Single();
        TextBox otherQuery = otherComponent.Find<TextBox>("internal-query-v2")!;
        Button otherSearch = otherComponent.Find<Button>("internal-search")!;
        MethodInfo attach = bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == "Bind" && method.GetParameters().Length == 2);
        using ((IDisposable)attach.Invoke(null, [prepared.Instance, model])!)
        {
            Assert.That(query.Text, Is.EqualTo("initial"));
            Assert.That(query.Placeholder, Is.EqualTo("Find"));
            Assert.That(otherQuery.Text, Is.EqualTo("another"));
            Assert.That(otherQuery.Placeholder, Is.EqualTo("Other"));
            query.Text = "typed";
            Assert.That(modelType.GetProperty("Query")!.GetValue(model), Is.EqualTo("typed"));
            Assert.That(modelType.GetProperty("OtherQuery")!.GetValue(model), Is.EqualTo("another"));
            otherQuery.Text = "second";
            Assert.That(modelType.GetProperty("OtherQuery")!.GetValue(model), Is.EqualTo("second"));
            modelType.GetProperty("Hint")!.SetValue(model, "Search now");
            Assert.That(query.Placeholder, Is.EqualTo("Search now"));
            search.Command!.Execute(null);
            Assert.That(modelType.GetProperty("SearchCommand")!.GetValue(model)!.GetType().GetProperty("Calls")!.GetValue(modelType.GetProperty("SearchCommand")!.GetValue(model)), Is.EqualTo(1));
            Assert.That(otherSearch.Command, Is.SameAs(modelType.GetProperty("OtherCommand")!.GetValue(model)));
        }
        modelType.GetProperty("Query")!.SetValue(model, "after detach");
        modelType.GetProperty("OtherQuery")!.SetValue(model, "after detach");
        Assert.That(query.Text, Is.EqualTo("typed"));
        Assert.That(otherQuery.Text, Is.EqualTo("second"));
        Assert.That(search.Command, Is.Null);
        Assert.That(otherSearch.Command, Is.Null);
    }

    [Test]
    public void Generated_partial_component_export_replacement_compiles_with_nested_scope_capture()
    {
        var declaration = new HtmlBindingPlan.Declaration("search", "textbox", "Query", "two-way", "partial.html", 1, 1,
            Export: new HtmlBindingPlan.TemplateExport("Text", "private-query", "textbox", "component-property-value", "textbox"));
        var partial = new HtmlBindingPlan.Partial("details", "Details", "Samples.SearchModel", "partial.html", 1, 1,
            "form.html", 1, 1, [declaration]);
        var plan = new HtmlBindingPlan("form", "Samples.SearchModel", "form.html", 1, 1, [], [partial]);
        string generated = plan.GenerateCSharp("Samples.PartialBindings");
        const string modelSource = "using System.ComponentModel; namespace Samples; public sealed class SearchModel : INotifyPropertyChanged { public string Query { get; set; } = \"initial\"; public SearchModel? Details { get; set; } public event PropertyChangedEventHandler? PropertyChanged; }";
        CSharpCompilation compilation = CreateCompilation(generated, modelSource);
        Diagnostic[] errors = compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.That(errors, Is.Empty, string.Join(Environment.NewLine, errors));
        Assert.That(generated, Does.Contain("partialTemplateScope_0_0"));
        Assert.That(generated, Does.Contain("templateScope_0"));
    }

    [Test]
    public void Generated_empty_partial_scope_reports_its_model_member_without_indexing_a_declaration()
    {
        var partial = new HtmlBindingPlan.Partial("details", "Details", "Samples.SearchModel", "partial.html", 1, 1,
            "form.html", 1, 1, []);
        var plan = new HtmlBindingPlan("form", "Samples.SearchModel", "form.html", 1, 1, [], [partial]);
        string generated = plan.GenerateCSharp("Samples.PartialBindings");
        const string modelSource = "namespace Samples; public sealed class SearchModel { public SearchModel? Details { get; set; } }";
        CSharpCompilation compilation = CreateCompilation(generated, modelSource);
        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult emit = compilation.Emit(image);
        Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine,
            emit.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;
        Assembly assembly = Assembly.Load(image.ToArray());
        Type modelType = assembly.GetType("Samples.SearchModel", throwOnError: true)!;
        Type bindings = assembly.GetType("Samples.PartialBindings", throwOnError: true)!;
        MethodInfo attach = bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == "Bind" && method.GetParameters().Length == 2);
        var form = new UiInstance { Id = "form" };

        TargetInvocationException failure = Assert.Throws<TargetInvocationException>(
            () => attach.Invoke(null, [form, Activator.CreateInstance(modelType)]))!;

        Assert.That(failure.InnerException, Is.TypeOf<InvalidOperationException>());
        Assert.That(failure.InnerException!.Message, Does.Contain("partial binding scope 'details'")
            .And.Contain("model member 'Details'").And.Contain("Samples.SearchModel"));
    }

    [Test]
    public void Initial_getter_replacing_later_target_rolls_back_and_retry_binds_replacement()
    {
        using PreparedUi prepared = PrepareRoot(out string generated);
        var form = prepared.Instance;
        Label oldSecond = form.Find<Label>("second")!;
        GeneratedWitness witness = CompileGenerated(generated);
        SetCallback(witness.Model, "OnFirstGet", () => Replace(form, oldSecond, new Label { Id = "second" }));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Attach(witness, form))!;
        Assert.That(error.Message, Does.Contain("second"));
        Assert.That(GetInt(witness.Model, "Adds"), Is.EqualTo(GetInt(witness.Model, "Removes")));

        IDisposable lifetime = Attach(witness, form);
        Label first = form.Find<Label>("first")!;
        Label replacement = form.Find<Label>("second")!;
        Assert.That(first.Text, Is.EqualTo("First"));
        Assert.That(replacement.Text, Is.EqualTo("Second"));

        SetProperty(witness.Model, "Second", "Changed after retry");
        Assert.That(replacement.Text, Is.EqualTo("Changed after retry"));
        Assert.That(oldSecond.Text, Is.EqualTo("b"), "The displaced target no longer receives model updates.");
        Assert.That(first.Text, Is.EqualTo("First"), "The notification updates only the matching live target.");

        lifetime.Dispose();

        SetProperty(witness.Model, "Second", "Changed after disposal");
        Assert.That(replacement.Text, Is.EqualTo("Changed after retry"));
        Assert.That(oldSecond.Text, Is.EqualTo("b"));
        Assert.That(GetInt(witness.Model, "Adds"), Is.EqualTo(GetInt(witness.Model, "Removes")));
    }

    [Test]
    public void Final_subscription_replacing_its_own_target_rolls_back_and_retry_binds_live_target()
    {
        using PreparedUi prepared = PrepareSingleRoot(out string generated);
        var form = prepared.Instance;
        Label oldTarget = form.Find<Label>("first")!;
        GeneratedWitness witness = CompileGenerated(generated);
        SetCallback(witness.Model, "OnSubscribe", () => Replace(form, oldTarget, new Label { Id = "first" }));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Attach(witness, form))!;
        Assert.That(error.Message, Does.Contain("first"));
        Assert.That(GetInt(witness.Model, "Adds"), Is.EqualTo(GetInt(witness.Model, "Removes")));

        IDisposable lifetime = Attach(witness, form);
        Label replacement = form.Find<Label>("first")!;
        Assert.That(replacement.Text, Is.EqualTo("First"));
        lifetime.Dispose();
    }

    [Test]
    public void Partial_model_getter_replacement_fails_then_restored_same_scope_binds()
    {
        using var directory = new TemporaryDirectory();
        string partialDir = Path.Combine(directory.Path, "parts");
        Directory.CreateDirectory(partialDir);
        string mainPath = Path.Combine(directory.Path, "order.html");
        File.WriteAllText(Path.Combine(partialDir, "shipping.html"), "<div gubb-model=\"Samples.Address\"><label id=\"city\" bind-text=\"City\">default</label></div>");
        const string html = "<div id=\"form\" gubb-model=\"Samples.RootModel\"><div id=\"shipping\" gubb-include=\"parts/shipping.html\" gubb-bind-model=\"ShippingAddress\"></div></div>";
        File.WriteAllText(mainPath, html);
        HtmlBindingPlan? plan = null;
        var compiled = HtmlUiCompiler.CompileWithRelativeCss(html, mainPath, includeSourceMap: true,
            projectRoot: directory.Path, bindings: observed => plan = observed);
        string generated = plan!.GenerateCSharp("Samples.Bindings");
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled.Description);
        var form = prepared.Instance;
        UiInstance oldScope = form.FindAll<UiInstance>("shipping").Single();
        Label cityLabel = oldScope.Find<Label>("city")!;
        GeneratedWitness witness = CompileGenerated(generated);
        object shippingAddress = GetPropertyObject(witness.Model, "ShippingAddress");
        SetCallback(witness.Model, "OnShippingGet", () =>
        {
            form.RemoveChild(oldScope);
            form.AddChild(new UiInstance { Id = "shipping" });
        });

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Attach(witness, form))!;
        Assert.That(error.Message, Does.Contain("shipping"));
        Assert.That(GetInt(witness.Model, "Adds"), Is.Zero);
        Assert.That(GetInt(shippingAddress, "Adds"), Is.Zero);

        UiInstance replacedScope = form.FindAll<UiInstance>("shipping").Single();
        Assert.That(form.RemoveChild(replacedScope), Is.True);
        form.AddChild(oldScope);
        SetCallback(witness.Model, "OnShippingGet", () => ReinsertSame(form, oldScope));

        IDisposable lifetime = Attach(witness, form);
        UiInstance shippingScope = form.FindAll<UiInstance>("shipping").Single();
        Assert.That(shippingScope, Is.SameAs(oldScope));
        Assert.That(shippingScope.Find<Label>("city"), Is.SameAs(cityLabel));
        Assert.That(cityLabel.Text, Is.EqualTo("London"));
        Assert.That(GetInt(shippingAddress, "Adds"), Is.EqualTo(1));
        Assert.That(GetInt(shippingAddress, "Removes"), Is.Zero);
        Assert.That(GetInt(witness.Model, "Adds"), Is.Zero);

        lifetime.Dispose();
        Assert.That(GetInt(shippingAddress, "Removes"), Is.EqualTo(1));
    }

    [Test]
    public void Separate_shipping_and_billing_partial_instances_bind_normally()
    {
        using var directory = new TemporaryDirectory();
        string partialDir = Path.Combine(directory.Path, "parts");
        Directory.CreateDirectory(partialDir);
        string mainPath = Path.Combine(directory.Path, "order.html");
        File.WriteAllText(Path.Combine(partialDir, "address.html"), "<div gubb-model=\"Samples.Address\"><label id=\"city\" bind-text=\"City\">default</label></div>");
        const string html = "<div id=\"form\" gubb-model=\"Samples.RootModel\"><div id=\"shipping\" gubb-include=\"parts/address.html\" gubb-bind-model=\"ShippingAddress\"></div><div id=\"billing\" gubb-include=\"parts/address.html\" gubb-bind-model=\"BillingAddress\"></div></div>";
        File.WriteAllText(mainPath, html);
        HtmlBindingPlan? plan = null;
        var compiled = HtmlUiCompiler.CompileWithRelativeCss(html, mainPath, includeSourceMap: true,
            projectRoot: directory.Path, bindings: observed => plan = observed);
        string generated = plan!.GenerateCSharp("Samples.Bindings");
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled.Description);
        UiInstance form = prepared.Instance;
        GeneratedWitness witness = CompileGenerated(generated);

        using IDisposable lifetime = Attach(witness, form);
        UiInstance shipping = form.FindAll<UiInstance>("shipping").Single();
        UiInstance billing = form.FindAll<UiInstance>("billing").Single();
        Assert.That(shipping, Is.Not.SameAs(billing));
        Assert.That(shipping.Find<Label>("city")!.Text, Is.EqualTo("London"));
        Assert.That(billing.Find<Label>("city")!.Text, Is.EqualTo("London"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Replaceable_generated_attachment_replaces_partial_and_root_models_independently(bool xaml)
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated, xaml);
        UiInstance form = prepared.Instance;
        GeneratedWitness witness = CompileGenerated(generated);
        UiInstance shippingScope = form.FindAll<UiInstance>("shipping").Single();
        UiInstance billingScope = form.FindAll<UiInstance>("billing").Single();

        using var duplicate = new UiInstance { Id = "shipping" };
        form.AddChild(duplicate);
        Assert.That(Assert.Throws<InvalidOperationException>(() => Attach(witness, form))!.Message,
            Does.Contain("exactly one partial binding scope 'shipping'"));
        form.RemoveChild(duplicate);

        using PreparedUi nested = PrepareShippingBilling(out _, xaml);
        form.AddChild(nested.Instance);
        Assert.That(form.FindAll<UiInstance>("shipping"), Has.Count.EqualTo(2));
        GeneratedWitness nestedModel = witness with { Model = Activator.CreateInstance(witness.Model.GetType())! };
        using IDisposable nestedBinding = Attach(nestedModel, nested.Instance);
        using IDisposable attachment = AttachReplaceable(witness, form);
        TextBox nestedBox = nested.Instance.FindAll<UiInstance>("shipping").Single().Find<TextBox>("postcode")!;
        TextBox rootBox = form.Find<TextBox>("root-postcode")!;
        TextBox shippingBox = shippingScope.Find<TextBox>("postcode")!;
        TextBox billingBox = billingScope.Find<TextBox>("postcode")!;
        object originalShipping = GetPropertyObject(witness.Model, "ShippingAddress");
        object billingModel = GetPropertyObject(witness.Model, "BillingAddress");
        Type addressType = originalShipping.GetType();
        object removalLog = GetPropertyObject(witness.Model, "RemovalLog");
        object replacementShipping = Activator.CreateInstance(addressType,
            ["replacement shipping", removalLog, "S1"])!;
        MethodInfo replaceShipping = attachment.GetType().GetMethod("TryReplacePartial_ShippingAddress",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

        Assert.That(InvokeBool(replaceShipping, attachment, replacementShipping), Is.True);
        Assert.That(shippingBox.Text, Is.EqualTo("S1"));
        Assert.That(nestedBox.Text, Is.EqualTo("S0"));
        Assert.That(billingBox.Text, Is.EqualTo("B0"));
        Assert.That(rootBox.Text, Is.EqualTo("R0"));
        Assert.That(GetInt(originalShipping, "Adds"), Is.EqualTo(GetInt(originalShipping, "Removes")));
        Assert.That(GetInt(billingModel, "Removes"), Is.Zero);

        SetProperty(originalShipping, "Postcode", "retired shipping");
        Assert.That(shippingBox.Text, Is.EqualTo("S1"));
        SetProperty(replacementShipping, "Postcode", "S2");
        SetProperty(billingModel, "Postcode", "B1");
        Assert.That(shippingBox.Text, Is.EqualTo("S2"));
        Assert.That(billingBox.Text, Is.EqualTo("B1"));

        // The authored root ID matches the generated group key for the shipping placement.
        SetProperty(witness.Model, "RootPostcode", "after shipping changed");
        Assert.That(rootBox.Text, Is.EqualTo("after shipping changed"));

        object replacementRoot = Activator.CreateInstance(witness.Model.GetType())!;
        MethodInfo replaceModel = attachment.GetType().GetMethod("TryReplaceModel",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        Assert.That(InvokeBool(replaceModel, attachment, replacementRoot), Is.True);
        Assert.That(rootBox.Text, Is.EqualTo("R0"));
        Assert.That(shippingBox.Text, Is.EqualTo("S0"));
        Assert.That(billingBox.Text, Is.EqualTo("B0"));
        Assert.That(GetInt(witness.Model, "Adds"), Is.EqualTo(GetInt(witness.Model, "Removes")));
        Assert.That(GetInt(replacementShipping, "Adds"), Is.EqualTo(GetInt(replacementShipping, "Removes")));
        Assert.That(GetInt(billingModel, "Adds"), Is.EqualTo(GetInt(billingModel, "Removes")));

        SetProperty(replacementRoot, "RootPostcode", "R1");
        object currentShipping = GetPropertyObject(replacementRoot, "ShippingAddress");
        object currentBilling = GetPropertyObject(replacementRoot, "BillingAddress");
        SetProperty(currentShipping, "Postcode", "S3");
        SetProperty(currentBilling, "Postcode", "B2");
        Assert.That(rootBox.Text, Is.EqualTo("R1"));
        Assert.That(shippingBox.Text, Is.EqualTo("S3"));
        Assert.That(billingBox.Text, Is.EqualTo("B2"));
        attachment.Dispose();
        Assert.That(GetInt(replacementRoot, "Adds"), Is.EqualTo(GetInt(replacementRoot, "Removes")));
        Assert.That(GetInt(currentShipping, "Adds"), Is.EqualTo(GetInt(currentShipping, "Removes")));
        Assert.That(GetInt(currentBilling, "Adds"), Is.EqualTo(GetInt(currentBilling, "Removes")));
    }

    [Test]
    public void Draft_attachment_stages_selected_root_and_partial_fields_while_unset_fields_remain_immediate()
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated);
        UiInstance form = prepared.Instance;
        GeneratedWitness witness = CompileGenerated(generated);
        UiTextDraftPolicy rejectBad = new(parseAndValidate: static value => value == "bad"
            ? UiTextDraftResult.Reject("Invalid postcode.") : UiTextDraftResult.Accept(value));
        using DraftWitness attached = AttachDraft(witness, form, ("Draft_root_postcode", rejectBad),
            ("Draft_shipping_postcode", UiTextDraftPolicy.Identity));
        UiTextDraftBinding rootDraft = GetDraft(attached.Attachment, "Draft_root_postcode")!;
        UiTextDraftBinding shippingDraft = GetDraft(attached.Attachment, "Draft_shipping_postcode")!;
        Assert.That(GetDraft(attached.Attachment, "Draft_billing_postcode"), Is.Null);

        TextBox root = form.Find<TextBox>("root-postcode")!;
        root.Text = "bad";
        Assert.That(rootDraft.Draft, Is.EqualTo("bad"));
        Assert.That(rootDraft.IsDirty, Is.True);
        Assert.That(rootDraft.Validate(), Is.False);
        Assert.That(rootDraft.ValidationError, Is.EqualTo("Invalid postcode."));
        Assert.That(GetProperty(witness.Model, "RootPostcode"), Is.EqualTo("R0"));

        TextBox shipping = form.FindAll<UiInstance>("shipping").Single().Find<TextBox>("postcode")!;
        shipping.Text = "S1";
        Assert.That(GetProperty(GetPropertyObject(witness.Model, "ShippingAddress"), "Postcode"), Is.EqualTo("S0"));
        Assert.That(shippingDraft.TryCommit(), Is.True);
        object shippingModel = GetPropertyObject(witness.Model, "ShippingAddress");
        Assert.That(GetProperty(shippingModel, "Postcode"), Is.EqualTo("S1"));
        Assert.That(GetInt(shippingModel, "PostcodeSets"), Is.EqualTo(1));

        TextBox billing = form.FindAll<UiInstance>("billing").Single().Find<TextBox>("postcode")!;
        billing.Text = "B1";
        Assert.That(GetProperty(GetPropertyObject(witness.Model, "BillingAddress"), "Postcode"), Is.EqualTo("B1"));
        var edits = (IUiEditBinding)attached.Attachment;
        Assert.That(edits.TryCommitEdits(out var error), Is.False);
        Assert.That(error!.Control, Is.SameAs(root));
        Assert.That(error.Message, Is.EqualTo("Invalid postcode."));

        attached.Dispose();
        Assert.That(GetProperty(witness.Model, "RootPostcode"), Is.EqualTo("R0"), "Retiring the attachment never commits drafts.");
        Assert.That(GetProperty(shippingModel, "Postcode"), Is.EqualTo("S1"));
        Assert.That((IEnumerable<string>)GetPropertyObject(witness.Model, "RemovalLog"), Is.EqualTo(new[] { "billing", "shipping", "root" }));
    }

    [Test]
    public void Two_argument_attach_keeps_eligible_textboxes_immediate()
    {
        const string html = "<div id=\"form\" gubb-model=\"Samples.RootModel\"><input id=\"first-field\" type=\"text\" bind-value.two-way=\"First\" /><input id=\"first_field\" type=\"text\" bind-value.two-way=\"Second\" /></div>";
        using PreparedUi prepared = Prepare(html, out string generated);
        GeneratedWitness witness = CompileGenerated(generated);
        Type optionsType = witness.Bindings.GetNestedType("DraftOptions", BindingFlags.NonPublic)!;
        Assert.That(optionsType.GetProperty("Draft_first_field", BindingFlags.Instance | BindingFlags.NonPublic), Is.Not.Null);
        Assert.That(optionsType.GetProperty("Draft_first_field2", BindingFlags.Instance | BindingFlags.NonPublic), Is.Not.Null);
        Assert.That(witness.Attach.ReturnType, Is.EqualTo(typeof(IUiEditBinding)));
        using IDisposable lifetime = Attach(witness, prepared.Instance);
        prepared.Instance.Find<TextBox>("first-field")!.Text = "Changed first";
        prepared.Instance.Find<TextBox>("first_field")!.Text = "Changed second";
        Assert.That(GetProperty(witness.Model, "First"), Is.EqualTo("Changed first"));
        Assert.That(GetProperty(witness.Model, "Second"), Is.EqualTo("Changed second"));
    }

    [Test]
    public void Draft_attach_revalidates_captured_partial_target_and_rolls_back_before_retry()
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated);
        UiInstance form = prepared.Instance;
        UiInstance shippingScope = form.FindAll<UiInstance>("shipping").Single();
        TextBox captured = shippingScope.Find<TextBox>("postcode")!;
        GeneratedWitness witness = CompileGenerated(generated);
        SetCallback(witness.Model, "OnSubscribe", () => Replace(shippingScope, captured, new TextBox { Id = "postcode" }));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => AttachDraft(witness, form,
            ("Draft_shipping_postcode", UiTextDraftPolicy.Identity)))!;
        Assert.That(error.Message, Does.Contain("postcode"));
        Assert.That(GetInt(witness.Model, "Adds"), Is.EqualTo(GetInt(witness.Model, "Removes")));
        Assert.That(GetInt(GetPropertyObject(witness.Model, "ShippingAddress"), "Adds"), Is.Zero);

        TextBox replacement = shippingScope.Find<TextBox>("postcode")!;
        Replace(shippingScope, replacement, captured);
        using DraftWitness attached = AttachDraft(witness, form, ("Draft_shipping_postcode", UiTextDraftPolicy.Identity));
        Assert.That(GetDraft(attached.Attachment, "Draft_shipping_postcode"), Is.Not.Null);
        captured.Text = "S2";
        Assert.That(GetProperty(GetPropertyObject(witness.Model, "ShippingAddress"), "Postcode"), Is.EqualTo("S0"));
        Assert.That(GetDraft(attached.Attachment, "Draft_shipping_postcode")!.TryCommit(), Is.True);
        Assert.That(GetProperty(GetPropertyObject(witness.Model, "ShippingAddress"), "Postcode"), Is.EqualTo("S2"));
    }

    [Test]
    public void Draft_attachment_preserves_independent_cleanup_errors_and_disposes_all_fields()
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated);
        GeneratedWitness witness = CompileGenerated(generated);
        using DraftWitness attached = AttachDraft(witness, prepared.Instance,
            ("Draft_root_postcode", UiTextDraftPolicy.Identity), ("Draft_shipping_postcode", UiTextDraftPolicy.Identity));
        prepared.Instance.Find<TextBox>("root-postcode")!.Text = "R1";
        prepared.Instance.FindAll<UiInstance>("shipping").Single().Find<TextBox>("postcode")!.Text = "S1";
        var rootError = new InvalidOperationException("root remove");
        var shippingError = new InvalidOperationException("shipping remove");
        SetField(witness.Model, "RemoveError", rootError);
        SetField(witness.Model, "ThrowOnRemove", true);
        object shippingModel = GetPropertyObject(witness.Model, "ShippingAddress");
        SetField(shippingModel, "RemoveError", shippingError);
        SetField(shippingModel, "ThrowOnRemove", true);

        AggregateException error = Assert.Throws<AggregateException>(() => attached.Dispose())!;
        Assert.That(error.InnerExceptions, Is.EqualTo(new Exception[] { shippingError, rootError }));
        Assert.That((IEnumerable<string>)GetPropertyObject(witness.Model, "RemovalLog"), Is.EqualTo(new[] { "billing", "shipping", "root" }));
        Assert.That(GetProperty(witness.Model, "RootPostcode"), Is.EqualTo("R0"));
        Assert.That(GetProperty(shippingModel, "Postcode"), Is.EqualTo("S0"));
    }

    private static PreparedUi PrepareRoot(out string generated)
    {
        const string html = "<div id=\"form\" gubb-model=\"Samples.RootModel\"><label id=\"first\" bind-text=\"First\">a</label><label id=\"second\" bind-text=\"Second\">b</label></div>";
        return Prepare(html, out generated);
    }

    private static PreparedUi PrepareSingleRoot(out string generated)
    {
        const string html = "<div id=\"form\" gubb-model=\"Samples.RootModel\"><label id=\"first\" bind-text=\"First\">a</label></div>";
        return Prepare(html, out generated);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Missing_properties_report_the_authored_binding_line_for_every_generated_access(bool xaml)
    {
        using PreparedUi prepared = PrepareShippingBilling(out string generated, xaml);
        string model = ModelSource.Replace("Postcode", "Renamed", StringComparison.Ordinal);
        var compilation = CreateCompilation(generated, model);
        Diagnostic[] errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.That(errors, Is.Not.Empty);
        Assert.That(errors.Select(error => error.Id), Is.All.EqualTo("CS1061"));

        string root = xaml ? "order.xaml" : "order.html";
        string fragment = xaml ? "address.xaml" : "address.html";
        int expectedLine = xaml ? 2 : 1;
        var files = new HashSet<string>();
        foreach (Diagnostic error in errors)
        {
            FileLinePositionSpan location = error.Location.GetMappedLineSpan();
            string file = Path.GetFileName(location.Path);
            files.Add(file);
            string property = error.Location.SourceTree!.GetText().ToString(error.Location.SourceSpan);
            Assert.That(file, Is.EqualTo(property == "RootPostcode" ? root : fragment), error.ToString());
            Assert.That(location.StartLinePosition.Line + 1, Is.EqualTo(expectedLine), error.ToString());
        }
        Assert.That(files, Is.EquivalentTo(new[] { root, fragment }));
    }

    private static PreparedUi PrepareShippingBilling(out string generated, bool xaml = false)
    {
        using var directory = new TemporaryDirectory();
        string partialDir = Path.Combine(directory.Path, "parts");
        Directory.CreateDirectory(partialDir);
        HtmlBindingPlan? plan = null;
        CompiledUiDescription description;
        if (xaml)
        {
            string mainPath = Path.Combine(directory.Path, "order.xaml");
            File.WriteAllText(mainPath, """
                <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="partial:shipping" Model="Samples.RootModel">
                  <TextBox x:Name="root-postcode" BindValue.TwoWay="RootPostcode" />
                  <Include x:Name="shipping" Source="parts/address.xaml" BindModel="ShippingAddress" />
                  <Include x:Name="billing" Source="parts/address.xaml" BindModel="BillingAddress" />
                </View>
                """);
            File.WriteAllText(Path.Combine(partialDir, "address.xaml"), """
                <Panel xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Model="Samples.Address">
                  <TextBox x:Name="postcode" BindValue.TwoWay="Postcode" />
                </Panel>
                """);
            description = Gubb.Xaml.XamlUiCompiler.CompileRelativeXamlFile(mainPath, "order.xaml", includeSourceMap: false,
                projectRoot: directory.Path, bindings: observed => plan = observed).Description;
            Assert.That(plan!.Partials[0].SelectorLine, Is.EqualTo(3));
            Assert.That(plan.Partials[0].Declarations.Single().File, Does.EndWith("address.xaml"));
            Assert.That(plan.Partials[0].Declarations.Single().Line, Is.EqualTo(2));
        }
        else
        {
            string mainPath = Path.Combine(directory.Path, "order.html");
            File.WriteAllText(Path.Combine(partialDir, "address.html"), "<div gubb-model=\"Samples.Address\"><input id=\"postcode\" type=\"text\" bind-value.two-way=\"Postcode\" /></div>");
            const string html = "<div id=\"partial:shipping\" gubb-model=\"Samples.RootModel\"><input id=\"root-postcode\" type=\"text\" bind-value.two-way=\"RootPostcode\" /><div id=\"shipping\" gubb-include=\"parts/address.html\" gubb-bind-model=\"ShippingAddress\"></div><div id=\"billing\" gubb-include=\"parts/address.html\" gubb-bind-model=\"BillingAddress\"></div></div>";
            File.WriteAllText(mainPath, html);
            description = HtmlUiCompiler.CompileWithRelativeCss(html, mainPath, includeSourceMap: true,
                projectRoot: directory.Path, bindings: observed => plan = observed).Description;
        }
        generated = plan!.GenerateCSharp("Samples.Bindings");
        return CompiledUiLoader.Prepare(description);
    }

    private static PreparedUi PrepareGeneratedCatalog(bool xaml, out string generated)
    {
        using var directory = new TemporaryDirectory();
        string partialDir = Path.Combine(directory.Path, "parts");
        Directory.CreateDirectory(partialDir);
        HtmlBindingPlan? plan = null;
        CompiledUiDescription description;

        if (xaml)
        {
            string mainPath = Path.Combine(directory.Path, "order.xaml");
            File.WriteAllText(mainPath, """
                <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="form" Model="Samples.RootModel">
                  <Include x:Name="catalog" Source="parts/catalog.xaml" BindModel="Catalog" />
                  <Include x:Name="other" Source="parts/catalog.xaml" BindModel="OtherCatalog" />
                </View>
                """);
            File.WriteAllText(Path.Combine(partialDir, "catalog.xaml"), $"""
                <Panel xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Model="Samples.Catalog">
                  <DropDownList x:Name="choice" BindItems="Choices" OptionText="Name" OptionValue="Id" BindSelectedValue="SelectedChoiceId" />
                  <DataGrid x:Name="grid" BindItems="Rows" BindColumns="Columns" RowKey="Id" BindSelectedRowKey="SelectedRowKey"><Column Header="Name" Width="100" /></DataGrid>
                </Panel>
                """);
            description = Gubb.Xaml.XamlUiCompiler.CompileRelativeXamlFile(mainPath, "order.xaml", includeSourceMap: true,
                projectRoot: directory.Path, bindings: observed => plan = observed).Description;
        }
        else
        {
            string mainPath = Path.Combine(directory.Path, "order.html");
            string partial = """
                <div gubb-model="Samples.Catalog">
                  <select id="choice" bind-items="Choices" gubb-option-text="Name" gubb-option-value="Id" bind-selected-value="SelectedChoiceId"></select>
                  <gubb-data-grid id="grid" bind-items="Rows" bind-columns="Columns" row-key="Id" bind-selected-row-key="SelectedRowKey">
                    <gubb-column header="Name" width="100"></gubb-column>
                  </gubb-data-grid>
                </div>
                """;
            string html = "<div id=\"form\" gubb-model=\"Samples.RootModel\"><div id=\"catalog\" gubb-include=\"parts/catalog.html\" gubb-bind-model=\"Catalog\"></div><div id=\"other\" gubb-include=\"parts/catalog.html\" gubb-bind-model=\"OtherCatalog\"></div></div>";
            File.WriteAllText(Path.Combine(partialDir, "catalog.html"), partial);
            File.WriteAllText(mainPath, html);
            description = HtmlUiCompiler.CompileWithRelativeCss(html, mainPath, includeSourceMap: true,
                projectRoot: directory.Path, bindings: observed => plan = observed).Description;
        }

        generated = plan!.GenerateCSharp("Samples.Bindings");
        return CompiledUiLoader.Prepare(description);
    }

    private static PreparedUi Prepare(string html, out string generated)
    {
        HtmlBindingPlan? plan = null;
        var description = HtmlUiCompiler.CompileWithBindings(html, "binding.html", includeSourceMap: true, bindings: observed => plan = observed);
        generated = plan!.GenerateCSharp("Samples.Bindings");
        return CompiledUiLoader.Prepare(description);
    }

    private static CSharpCompilation CreateCompilation(string generated, string modelSource,
        params string[] additionalAssemblies)
    {
        string trusted = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        IEnumerable<MetadataReference> references = trusted.Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path))
            .Concat(new[] { typeof(UiInstance).Assembly.Location, typeof(HtmlUiCompiler).Assembly.Location }
                .Concat(additionalAssemblies).Select(path => MetadataReference.CreateFromFile(path)));
        return CSharpCompilation.Create("GeneratedBindingWitness_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(modelSource), CSharpSyntaxTree.ParseText(generated)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }

    private sealed class TestCommand(Action? execute = null) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute?.Invoke();
    }

    private static GeneratedWitness CompileGenerated(string generated)
    {
        return CompileGenerated(generated, ModelSource);
    }

    private static GeneratedWitness CompileGenerated(string generated, string modelSource,
        params ResourceDescription[] resources)
    {
        Assembly assembly = EmitAssembly(CreateCompilation(generated, modelSource), resources);
        Type modelType = assembly.GetType("Samples.RootModel", throwOnError: true)!;
        Type bindings = assembly.GetType("Samples.Bindings", throwOnError: true)!;
        MethodInfo attach = bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic).Single(method => method.Name == "Bind" && method.GetParameters().Length == 2);
        return new GeneratedWitness(bindings, attach, modelType.GetConstructor(Type.EmptyTypes)!.Invoke(null)!);
    }

    private static Assembly EmitAssembly(CSharpCompilation compilation, params ResourceDescription[] resources)
    {
        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult result = compilation.Emit(image, manifestResources: resources);
        Assert.That(result.Success, Is.True,
            string.Join(Environment.NewLine, result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        return Assembly.Load(image.ToArray());
    }

    private static void AddChoice(object catalog, string id)
    {
        object choices = GetPropertyObject(catalog, "Choices");
        Type choiceType = catalog.GetType().Assembly.GetType("Samples.Choice", throwOnError: true)!;
        choices.GetType().GetMethod("Add")!.Invoke(choices, [Activator.CreateInstance(choiceType, id + " choice", id)]);
    }

    private static void AddRow(object catalog, string id, string name)
    {
        object rows = GetPropertyObject(catalog, "Rows");
        Type rowType = catalog.GetType().Assembly.GetType("Samples.Row", throwOnError: true)!;
        rows.GetType().GetMethod("Add")!.Invoke(rows, [Activator.CreateInstance(rowType, id, name)]);
    }

    private static object AddContact(object model, string collectionName, string name)
    {
        Type modelType = model.GetType();
        object collection = modelType.GetProperty(collectionName)!.GetValue(model)!;
        Type contactType = modelType.Assembly.GetType("Samples.Contact", throwOnError: true)!;
        object contact = Activator.CreateInstance(contactType, name)!;
        collection.GetType().GetMethod("Add")!.Invoke(collection, [contact]);
        return contact;
    }

    private static IDisposable Attach(GeneratedWitness witness, UiInstance form)
    {
        try { return (IDisposable)witness.Attach.Invoke(null, [form, witness.Model])!; }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }

    private static IDisposable AttachReplaceable(GeneratedWitness witness, UiInstance form)
    {
        MethodInfo attach = witness.Bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == "BindReplaceable" && method.GetParameters().Length == 2);
        try { return (IDisposable)attach.Invoke(null, [form, witness.Model])!; }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }

    private static bool InvokeBool(MethodInfo method, object target, object argument)
    {
        try { return (bool)method.Invoke(target, [argument])!; }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }

    private static object? Invoke(MethodInfo method, object?[] arguments)
        => Invoke(method, null, arguments);

    private static object? Invoke(MethodInfo method, object? target, params object?[] arguments)
    {
        try { return method.Invoke(target, arguments); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }

    private static DraftWitness AttachDraft(GeneratedWitness witness, UiInstance form,
        params (string Member, UiTextDraftPolicy Policy)[] policies) =>
        AttachWithPolicies(witness, form, "Bind", policies);

    private static DraftWitness AttachWithPolicies(GeneratedWitness witness, UiInstance form, string methodName,
        params (string Member, UiTextDraftPolicy Policy)[] policies)
    {
        Type optionsType = witness.Bindings.GetNestedType("DraftOptions", BindingFlags.NonPublic)!;
        object options = Activator.CreateInstance(optionsType, nonPublic: true)!;
        foreach ((string member, UiTextDraftPolicy policy) in policies)
            optionsType.GetProperty(member, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(options, policy);
        MethodInfo attach = witness.Bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name == methodName && method.GetParameters().Length == 3);
        try
        {
            object attachment = attach.Invoke(null, [form, witness.Model, options])!;
            return new DraftWitness((IDisposable)attachment, attachment);
        }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }

    private static void SetCallback(object model, string field, Action callback) => model.GetType().GetField(field)!.SetValue(model, callback);
    private static int GetInt(object model, string property) => (int)model.GetType().GetField(property)!.GetValue(model)!;
    private static void SetField(object model, string field, object value) => model.GetType().GetField(field)!.SetValue(model, value);
    private static object GetPropertyObject(object model, string property) => model.GetType().GetProperty(property)!.GetValue(model)!;
    private static string GetProperty(object model, string property) => (string)model.GetType().GetProperty(property)!.GetValue(model)!;
    private static void SetProperty(object model, string property, string value) => model.GetType().GetProperty(property)!.SetValue(model, value);
    private static UiTextDraftBinding? GetDraft(object attachment, string property) =>
        (UiTextDraftBinding?)attachment.GetType().GetProperty(property, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(attachment);
    private static void Replace(UiInstance form, UiElement oldTarget, UiElement replacement)
    {
        Assert.That(form.RemoveChild(oldTarget), Is.True);
        form.AddChild(replacement);
    }

    private static void ReinsertSame(UiInstance form, UiElement target)
    {
        Assert.That(form.RemoveChild(target), Is.True);
        form.AddChild(target);
    }

    private sealed class RepeatedSaveItem
    {
        internal bool FailOnBind { get; set; }
    }

    private sealed class TestEdits(Action? commit = null) : IUiEditBinding
    {
        public bool HasPendingEdits => false;

        public bool TryCommitEdits([System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out UiEditError? error)
        {
            commit?.Invoke();
            error = null;
            return true;
        }
        public void Dispose() { }
    }

    private sealed record GeneratedWitness(Type Bindings, MethodInfo Attach, object Model);

    private sealed class HostedBindingFixtureForm(Func<UiInstance> createContent, IDisposable binding) : UiForm(
        new UiWindowOptions("Generated binding test", 520, 360), createContent)
    {
        protected override void OnLoad(UiWindow window) => Own(binding);
    }

    private sealed class DraftWitness(IDisposable lifetime, object attachment) : IDisposable
    {
        internal object Attachment { get; } = attachment;
        public void Dispose() => lifetime.Dispose();
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("gubb-bindings-");
        internal string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
