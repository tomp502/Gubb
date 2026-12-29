using System.ComponentModel;
using System.Reflection;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
[NonParallelizable]
public sealed class QuoteMvvmBindingAcceptanceTests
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
    private Button _reset = null!;

    [SetUp]
    public void SetUp()
    {
        _assembly = Assembly.Load("Gubb.QuoteForm.Mvvm");
        using Stream stream = _assembly.GetManifestResourceStream("Gubb.QuoteForm.Mvvm.QuoteForm.gubb")
            ?? throw new AssertionException("The QuoteForm sample did not embed its compiled form.");
        _prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(stream));
        UiInstance fields = _prepared.Instance.FindAll<UiInstance>("quote-fields").Single();
        _quantity = fields.Find<TextBox>("quantity")!;
        _giftWrap = fields.Find<CheckBox>("gift-wrap")!;
        _total = fields.Find<Label>("total")!;
        _validation = fields.Find<Label>("validation")!;
        _reset = fields.Find<Button>("reset")!;
        Type modelType = _assembly.GetType("Gubb.QuoteForm.Mvvm.QuoteViewModel", throwOnError: true)!;
        _model = Activator.CreateInstance(modelType, nonPublic: true)!;
        Type bindingsType = _assembly.GetType("Gubb.QuoteForm.Mvvm.QuoteFormView", throwOnError: true)!;
        MethodInfo attach = bindingsType.GetMethod("Bind", BindingFlags.Static | BindingFlags.NonPublic,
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
    public void ActualGeneratedBindingsStartAtTheSampleDefault()
    {
        Assert.That(_quantity.Text, Is.EqualTo("1"));
        Assert.That(_giftWrap.IsChecked, Is.False);
        Assert.That(_total.Text, Is.EqualTo("Total: £10.00"));
        Assert.That(_validation.Text, Is.Empty);
    }

    [Test]
    public void CompiledControlsUpdateTheActualModelAndQuote()
    {
        _quantity.Text = "3";
        _giftWrap.IsChecked = true;
        Assert.That(Get("QuantityDraft"), Is.EqualTo("3"));
        Assert.That(Get("AddGiftWrap"), Is.True);
        Assert.That(_total.Text, Is.EqualTo("Total: £33.00"));
    }

    [Test]
    public void ActualModelUpdatesTheCompiledControlsAndQuote()
    {
        Set("QuantityDraft", "2");
        Set("AddGiftWrap", true);
        Assert.That(_quantity.Text, Is.EqualTo("2"));
        Assert.That(_giftWrap.IsChecked, Is.True);
        Assert.That(_total.Text, Is.EqualTo("Total: £23.00"));
    }

    [TestCase("")]
    [TestCase("0")]
    [TestCase("100")]
    [TestCase("-2")]
    [TestCase("abc")]
    public void InvalidQuantityDraftIsRetainedAndCanRecover(string draft)
    {
        _quantity.Text = draft;
        Assert.That(Get("QuantityDraft"), Is.EqualTo(draft));
        Assert.That(_quantity.Text, Is.EqualTo(draft));
        Assert.That(_total.Text, Is.Empty);
        Assert.That(_validation.Text, Is.EqualTo("Enter a whole quantity from 1 to 99."));
        _quantity.Text = "4";
        Assert.That(_total.Text, Is.EqualTo("Total: £40.00"));
        Assert.That(_validation.Text, Is.Empty);
    }

    [Test]
    public void ResetRestoresDefaultsFromInvalidDraftAndGiftWrap()
    {
        Type formType = _assembly.GetType("Gubb.QuoteForm.Mvvm.QuoteForm", throwOnError: true)!;
        var form = (UiForm)Activator.CreateInstance(formType, InstanceMembers, binder: null, args: [], culture: null)!;
        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
            UiInstance fields = root.FindAll<UiInstance>("quote-fields").Single();
            TextBox quantity = fields.Find<TextBox>("quantity")!;
            CheckBox giftWrap = fields.Find<CheckBox>("gift-wrap")!;
            Label total = fields.Find<Label>("total")!;
            Label validation = fields.Find<Label>("validation")!;
            Button reset = fields.Find<Button>("reset")!;

            quantity.Text = "abc";
            giftWrap.IsChecked = true;
            Assert.That(total.Text, Is.Empty);
            Assert.That(validation.Text, Is.EqualTo("Enter a whole quantity from 1 to 99."));

            reset.DispatchClick();

            Assert.That(quantity.Text, Is.EqualTo("1"));
            Assert.That(giftWrap.IsChecked, Is.False);
            Assert.That(total.Text, Is.EqualTo("Total: £10.00"));
            Assert.That(validation.Text, Is.Empty);
        });
    }

    [Test]
    public void CompiledHtmlResetCommandResetsTheBoundModel()
    {
        _quantity.Text = "abc";
        _giftWrap.IsChecked = true;

        _reset.DispatchClick();

        Assert.That(_quantity.Text, Is.EqualTo("1"));
        Assert.That(_giftWrap.IsChecked, Is.False);
        Assert.That(_total.Text, Is.EqualTo("Total: £10.00"));
        Assert.That(_validation.Text, Is.Empty);
    }

    [Test]
    public void ActualModelSuppressesEqualAssignments()
    {
        var notifications = new List<string?>();
        PropertyChangedEventHandler handler = (_, args) => notifications.Add(args.PropertyName);
        EventInfo propertyChanged = _model.GetType().GetEvent("PropertyChanged")!;
        propertyChanged.AddEventHandler(_model, handler);
        try
        {
            Set("QuantityDraft", "1");
            Set("AddGiftWrap", false);
            Assert.That(notifications, Is.Empty);
        }
        finally
        {
            propertyChanged.RemoveEventHandler(_model, handler);
        }
    }

    [Test]
    public void GeneratedBindingsDisposeDetachesControlModelAndResultUpdatesAndIsIdempotent()
    {
        _bindings.Dispose();
        _bindings.Dispose();
        Set("QuantityDraft", "5");
        Set("AddGiftWrap", true);
        Assert.That(_quantity.Text, Is.EqualTo("1"));
        Assert.That(_giftWrap.IsChecked, Is.False);
        Assert.That(_total.Text, Is.EqualTo("Total: £10.00"));

        _quantity.Text = "6";
        _giftWrap.IsChecked = true;
        Assert.That(Get("QuantityDraft"), Is.EqualTo("5"));
        Assert.That(Get("AddGiftWrap"), Is.True);
        Assert.That(_total.Text, Is.EqualTo("Total: £10.00"));
    }

    [Test]
    public void ActualQuoteFormClosesNormallyAfterItsCompiledViewHasLoaded()
    {
        Type formType = _assembly.GetType("Gubb.QuoteForm.Mvvm.QuoteForm", throwOnError: true)!;
        var form = (UiForm)Activator.CreateInstance(formType, InstanceMembers, binder: null, args: [], culture: null)!;
        Assert.DoesNotThrow(() => ShippingBillingBindingAcceptanceTests.RunActualForm(form, _ => { }));
    }

    private object? Get(string property) => _model.GetType().GetProperty(property)!.GetValue(_model);
    private void Set(string property, object? value) => _model.GetType().GetProperty(property)!.SetValue(_model, value);
}
