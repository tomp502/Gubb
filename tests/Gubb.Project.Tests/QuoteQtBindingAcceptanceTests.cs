using System.Reflection;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
[NonParallelizable]
public sealed class QuoteQtBindingAcceptanceTests
{
    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private Assembly _assembly = null!;
    private PreparedUi _prepared = null!;
    private object _model = null!;
    private IDisposable _bindings = null!;
    private TextBox _quantity = null!;
    private CheckBox _giftWrap = null!;
    private Label _total = null!;
    private Label _validation = null!;

    [SetUp]
    public void SetUp()
    {
        _assembly = Assembly.Load("Gubb.QuoteForm.Qt");
        using Stream stream = _assembly.GetManifestResourceStream("Gubb.QuoteForm.Qt.QuoteForm.gubb")
            ?? throw new AssertionException("The Qt Quote form did not embed its compiled form.");
        _prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(stream),
            new Dictionary<string, EventHandler> { ["reset"] = static (_, _) => { } });
        _quantity = _prepared.Instance.Find<TextBox>("quantity")!;
        _giftWrap = _prepared.Instance.Find<CheckBox>("giftWrap")!;
        _total = _prepared.Instance.Find<Label>("total")!;
        _validation = _prepared.Instance.Find<Label>("validation")!;
        Type modelType = _assembly.GetType("Gubb.QuoteForm.Mvvm.QuoteViewModel", throwOnError: true)!;
        _model = Activator.CreateInstance(modelType, nonPublic: true)!;
        Type bindingsType = _assembly.GetType("Gubb.QuoteForm.Qt.QuoteFormBindings", throwOnError: true)!;
        MethodInfo attach = bindingsType.GetMethod("Attach", BindingFlags.Static | BindingFlags.NonPublic,
            binder: null, types: [typeof(UiInstance), modelType], modifiers: null)!;
        _bindings = (IDisposable)attach.Invoke(null, [_prepared.Instance, _model])!;
    }

    [TearDown]
    public void TearDown()
    {
        _bindings?.Dispose();
        _prepared?.Dispose();
    }

    [Test]
    public void QtFormGeneratedBindingsUseTheSharedQuoteModelInBothDirections()
    {
        Assert.That(_quantity.Text, Is.EqualTo("1"));
        Assert.That(_giftWrap.IsChecked, Is.False);
        Assert.That(_total.Text, Is.EqualTo("Total: £10.00"));
        Assert.That(_validation.Text, Is.Empty);

        _quantity.Text = "3";
        _giftWrap.IsChecked = true;
        Assert.That(Get("QuantityDraft"), Is.EqualTo("3"));
        Assert.That(Get("AddGiftWrap"), Is.True);
        Assert.That(_total.Text, Is.EqualTo("Total: £33.00"));

        Set("QuantityDraft", "2");
        Set("AddGiftWrap", false);
        Assert.That(_quantity.Text, Is.EqualTo("2"));
        Assert.That(_giftWrap.IsChecked, Is.False);
        Assert.That(_total.Text, Is.EqualTo("Total: £20.00"));

        _quantity.Text = "abc";
        Assert.That(_total.Text, Is.Empty);
        Assert.That(_validation.Text, Is.EqualTo("Enter a whole quantity from 1 to 99."));
    }

    [Test]
    public void QtResetHandlerRestoresTheSharedModelDefaults()
    {
        Type formType = _assembly.GetType("Gubb.QuoteForm.Qt.QuoteForm", throwOnError: true)!;
        var form = (UiForm)Activator.CreateInstance(formType, InstanceMembers, binder: null, args: [], culture: null)!;
        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
            TextBox quantity = root.Find<TextBox>("quantity")!;
            CheckBox giftWrap = root.Find<CheckBox>("giftWrap")!;
            Label total = root.Find<Label>("total")!;
            Label validation = root.Find<Label>("validation")!;
            Button reset = root.Find<Button>("reset")!;
            Label giftWrapLabel = root.Find<Label>("giftWrapLabel")!;

            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.Content.Root.TryGetLayoutBounds(giftWrap, out var giftWrapBounds), Is.True);
            Assert.That(window.Content.Root.TryGetLayoutBounds(giftWrapLabel, out var giftWrapLabelBounds), Is.True);
            Assert.That(giftWrapLabelBounds.BorderBox.X - giftWrapBounds.BorderBox.X, Is.InRange(0, 44),
                "The checkbox caption should follow its painted marker without a large grid-column gap.");

            quantity.Text = "abc";
            giftWrap.IsChecked = true;
            reset.DispatchClick();

            Assert.That(quantity.Text, Is.EqualTo("1"));
            Assert.That(giftWrap.IsChecked, Is.False);
            Assert.That(total.Text, Is.EqualTo("Total: £10.00"));
            Assert.That(validation.Text, Is.Empty);
        });
    }

    private object? Get(string property) => _model.GetType().GetProperty(property)!.GetValue(_model);
    private void Set(string property, object? value) => _model.GetType().GetProperty(property)!.SetValue(_model, value);
}
