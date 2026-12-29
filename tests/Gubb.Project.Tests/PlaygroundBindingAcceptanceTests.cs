extern alias PlaygroundWin32;
extern alias PlaygroundWayland;

using System.Reflection;
using Gubb.Compilation;
using Gubb.Controls;
using NUnit.Framework;
using Gubb.Ui;

namespace Gubb.Project.Tests;

[TestFixture]
[NonParallelizable]
public sealed class PlaygroundBindingAcceptanceTests
{
    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void ActualSliderSamplePublishesClampsAndRetainsValueAcrossRangeAndEnabledChanges(string backend)
    {
        Assembly assembly = GetAssembly(backend);
        Type sampleType = assembly.GetType("Gubb.Playground.SliderFormSample", throwOnError: true)!;
        var sample = (IDisposable)Activator.CreateInstance(sampleType, nonPublic: true)!;
        Slider slider = (Slider)Field(sample, "_slider");
        Label label = (Label)Field(sample, "_value");
        Button defaults = (Button)Field(sample, "_defaultRange");
        Button narrow = (Button)Field(sample, "_narrowRange");
        Button equal = (Button)Field(sample, "_equalBounds");
        Button enabled = (Button)Field(sample, "_toggleEnabled");
        object model = Field(sample, "_model");

        Assert.That(slider.Value, Is.EqualTo(50));
        Assert.That(label.Text, Is.EqualTo("Value: 50"));
        narrow.DispatchClick();
        Assert.That((slider.Minimum, slider.Maximum), Is.EqualTo((-10, 30)));
        Assert.That(slider.Value, Is.EqualTo(30));
        Assert.That(Get(model, "Value"), Is.EqualTo(30));
        Assert.That(label.Text, Is.EqualTo("Value: 30"));
        slider.Value = -5;
        Assert.That(Get(model, "Value"), Is.EqualTo(-5));
        Assert.That(label.Text, Is.EqualTo("Value: -5"));
        equal.DispatchClick();
        Assert.That(slider.Value, Is.EqualTo(7));
        Assert.That(Get(model, "Value"), Is.EqualTo(7));
        enabled.DispatchClick();
        Assert.That(slider.IsEnabled, Is.False);
        defaults.DispatchClick();
        Assert.That(slider.IsEnabled, Is.False);
        Assert.That(slider.Value, Is.EqualTo(50));
        Assert.That(Get(model, "Value"), Is.EqualTo(50));
        enabled.DispatchClick();
        Assert.That(slider.IsEnabled, Is.True);
        slider.Value = 63;
        Assert.That(Get(model, "Value"), Is.EqualTo(63));
        Assert.That(label.Text, Is.EqualTo("Value: 63"));
    }

    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void SliderSampleDisposeRemovesModelSubscriptions(string backend)
    {
        Assembly assembly = GetAssembly(backend);
        Type sampleType = assembly.GetType("Gubb.Playground.SliderFormSample", throwOnError: true)!;
        var sample = (IDisposable)Activator.CreateInstance(sampleType, nonPublic: true)!;
        object model = Field(sample, "_model");
        FieldInfo subscription = model.GetType().GetField("PropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;

        sample.Dispose();
        Assert.That(subscription.GetValue(model), Is.Null);
        Set(model, "Value", 21);
    }

    [TestCase("Win32")]
    public void BoundDataGridRetainsInvalidPriceAndPublishesCorrectedRowAndPlan(string backend)
    {
        Assembly assembly = GetAssembly(backend);
        Type sampleType = assembly.GetType("Gubb.Playground.DataGridFormSample", throwOnError: true)!;
        object sample = Activator.CreateInstance(sampleType, new object?[] { false, true })!;
        DataGrid grid = (DataGrid)Field(sample, "_grid");
        object model = Field(sample, "_boundModel");
        var rows = (System.Collections.IList)Get(model, "Rows")!;
        object firstRow = rows[0]!;
        UiRoot root = (UiRoot)sampleType.GetProperty("Root", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .GetValue(sample)!;

        try
        {
            Assert.That((Get(firstRow, "Price"), Get(firstRow, "Total")), Is.EqualTo((5m, 10m)));
            Assert.That(grid.GetCellText(0, 2), Is.EqualTo("5.00"));
            Assert.That(grid.GetCellText(0, 3), Is.EqualTo("10.00"));

            Assert.That(grid.SelectCell(0, 2, beginEdit: true), Is.True);
            TextBox priceEditor = grid.GetFocusCellEditor(0, 2)!;
            priceEditor.Text = "not a price";
            Assert.That(grid.TryCommitEdit(), Is.False);
            Assert.That(grid.HasPendingEdit, Is.True);
            Assert.That(priceEditor.Text, Is.EqualTo("not a price"));
            Assert.That(rows[0], Is.SameAs(firstRow));
            Assert.That((Get(firstRow, "Price"), Get(firstRow, "Total")), Is.EqualTo((5m, 10m)));

            priceEditor.Text = "7.25";
            Assert.That(grid.TryCommitEdit(), Is.True);
            Assert.That(grid.HasPendingEdit, Is.False);
            Assert.That(grid.SelectedCell, Is.EqualTo((0, 2)));
            Assert.That(rows[0], Is.SameAs(firstRow));
            Assert.That((Get(firstRow, "Price"), Get(firstRow, "Total")), Is.EqualTo((7.25m, 14.50m)));
            Assert.That(grid.GetCellText(0, 2), Is.EqualTo("7.25"));
            Assert.That(grid.GetCellText(0, 3), Is.EqualTo("14.50"));

            DropDownList plan = UiNode.EnumerateAllElements(root).OfType<DropDownList>()
                .Single(control => control.Id == "data-grid-bound-plan");
            plan.SelectedIndex = 1;
            Assert.That(Get(model, "SelectedPlan"), Is.EqualTo("priority"));
            Assert.That(((Label)Field(sample, "_status")).Text, Does.Contain("Plan=priority"));
        }
        finally
        {
            try
            {
                sampleType.GetMethod("DisposeBindings", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(sample, null);
            }
            finally
            {
                try { ((PreparedUi)Field(sample, "_prepared")).Dispose(); }
                finally { root.Dispose(); }
            }
        }
    }

    [TestCase("Win32")]
    [TestCase("Wayland")]
    public void CombinedGalleryInstancesRemainIndependentAfterOneIsDisposed(string backend)
    {
        Assembly assembly = GetAssembly(backend);
        Type type = assembly.GetType("Gubb.Playground.CombinedThemesFormSample", throwOnError: true)!;
        var first = (IDisposable)Activator.CreateInstance(type, nonPublic: true)!;
        using IDisposable second = (IDisposable)Activator.CreateInstance(type, nonPublic: true)!;
        UiRoot firstRoot = (UiRoot)type.GetProperty("Root", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(first)!;
        UiRoot secondRoot = (UiRoot)type.GetProperty("Root", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(second)!;
        UiElement[] firstElements = UiNode.EnumerateAllElements(firstRoot).ToArray();
        UiElement[] secondElements = UiNode.EnumerateAllElements(secondRoot).ToArray();
        TextBox otherText = secondElements.OfType<TextBox>().Single(element => element.Id == "gallery-binding-text");
        CheckBox otherCheck = secondElements.OfType<CheckBox>().Single(element => element.Id == "gallery-binding-check");
        Label otherReadout = secondElements.OfType<Label>().Single(element => element.Id == "gallery-binding-readout");
        Button otherUpdate = secondElements.OfType<Button>().Single(element => element.Id == "gallery-binding-update");
        Assert.That(firstElements.OfType<TextBox>().Single(element => element.Id == "gallery-binding-text").Text, Is.EqualTo("Original"));

        Assert.That(otherReadout.Text, Is.EqualTo("Original | Off"));
        first.Dispose();
        otherUpdate.DispatchClick();
        Assert.That((otherText.Text, otherCheck.IsChecked, otherReadout.Text), Is.EqualTo(("From model", true, "From model | On")));
        otherText.Text = "From control";
        otherCheck.IsChecked = false;
        Assert.That(otherReadout.Text, Is.EqualTo("From control | Off"));
        string longText = new string('x', 4089) + "😀" + "abcde";
        Assert.That(longText.Length, Is.EqualTo(4096));

        otherText.Text = longText;

        Assert.That(otherText.Text, Is.EqualTo(longText));
        Assert.That(otherReadout.Text.Length, Is.LessThanOrEqualTo(4096));
        Assert.That(otherReadout.Text, Does.EndWith("… | Off"));

        otherCheck.IsChecked = true;
        Assert.That(otherText.Text, Is.EqualTo(longText));
        Assert.That(otherReadout.Text, Does.EndWith("… | On"));

        otherText.Text = "Short follow-up";
        Assert.That(otherReadout.Text, Is.EqualTo("Short follow-up | On"));
    }

    private static Assembly GetAssembly(string backend) => backend == "Win32"
        ? typeof(PlaygroundWin32::Gubb.Playground.QuoteModel).Assembly
        : typeof(PlaygroundWayland::Gubb.Playground.QuoteModel).Assembly;
    private static object Field(object instance, string name) => instance.GetType().GetField(name,
        BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;
    private static object? Get(object instance, string name) => instance.GetType()
        .GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(instance);
    private static void Set(object instance, string name, object? value) => instance.GetType().GetProperty(name)!.SetValue(instance, value);
}
