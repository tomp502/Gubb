using System.Reflection;
using System.Text;
using System.Threading;
using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Settings;
using Gubb.Styling;
using Gubb.Ui;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
[NonParallelizable]
public sealed class PackageSampleFormAcceptanceTests
{
    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Test]
    public void Starter_sample_loads_increments_and_closes_its_actual_form()
    {
        Assembly assembly = CompileSample("GubbStarterSample", "Gubb.Starter",
            ["StarterForm.cs"], [("Form.html", "GubbStarter.Form.gubb", "Gubb.Starter.StarterControls")]);
        UiForm form = CreateForm(assembly, "Gubb.Starter.StarterForm");

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
            Label count = root.Find<Label>("count")!;
            Button increment = root.Find<Button>("increment")!;
            Assert.That(count.Text, Is.EqualTo("Count: 7"));
            increment.DispatchClick();
            Assert.That(count.Text, Is.EqualTo("Count: 8"));
            window.RequestClose();
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));
        });
    }

    [Test]
    public void TwoForm_sample_opens_independent_and_owned_forms_and_retires_the_owned_group()
    {
        Assembly assembly = CompileSample("GubbStarterTwoFormSample", "Gubb.Starter.TwoForm",
            ["CounterForm.cs", "StatusForm.cs"],
            [("Forms/Counter/Form.html", "GubbStarter.TwoForm.Counter.gubb", "Gubb.Starter.TwoForm.CounterControls"),
             ("Forms/Status/Form.html", "GubbStarter.TwoForm.Status.gubb", "Gubb.Starter.TwoForm.StatusControls")]);
        UiForm form = CreateForm(assembly, "Gubb.Starter.TwoForm.CounterForm");

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, (window, _) =>
        {
            UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
            Label count = root.Find<Label>("count")!;
            Label message = root.Find<Label>("message")!;
            Button increment = root.Find<Button>("increment")!;
            increment.DispatchClick();
            Assert.That(count.Text, Is.EqualTo("Count: 1"));

            Button independent = root.Find<Button>("open-independent")!;
            independent.DispatchClick();
            UiWindow independentWindow = ContextWindows(window).Single(candidate => !ReferenceEquals(candidate, window));
            Assert.That(GetOwnedWindows(window), Is.Empty);
            Assert.That(StatusContent(independentWindow).Find<Label>("status")!.Text,
                Is.EqualTo("OnLoad ran before the first frame."));
            independentWindow.RequestClose();
            Assert.That(independentWindow.State, Is.EqualTo(UiWindowState.Closed));

            int windowsBeforeFailure = ContextWindows(window).Count;
            root.Find<Button>("open-failing")!.DispatchClick();
            Assert.That(message.Text, Is.EqualTo("Caught deliberate OnLoad failure. Other actions remain available."));
            Assert.That(ContextWindows(window), Has.Count.EqualTo(windowsBeforeFailure));

            root.Find<Button>("open-owned")!.DispatchClick();
            UiWindow ownedWindow = GetOwnedWindows(window).Single();
            UiInstance statusRoot = StatusContent(ownedWindow);
            Label status = statusRoot.Find<Label>("status")!;
            Assert.That(status.Text, Is.EqualTo("OnLoad ran before the first frame."));
            statusRoot.Find<Button>("action")!.DispatchClick();
            Assert.That(status.Text, Is.EqualTo("Status action ran."));

            window.RequestClose();
            Assert.That(window.State, Is.EqualTo(UiWindowState.Open), "The first owner close is vetoed by its owned Status form.");
            Assert.That(message.Text, Is.EqualTo("Status vetoed the first close. Close Counter again to retry."));
            Assert.That(status.Text, Is.EqualTo("First owner-close was vetoed. Close the owner again to retry."));

            window.RequestClose();
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(ownedWindow.State, Is.EqualTo(UiWindowState.Closed));
        });
    }

    [Test]
    public void Preferences_sample_validates_applies_persists_and_discards_the_unapplied_draft()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), "Gubb.Project.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        string settingsPath = Path.Combine(rootPath, "settings.json");
        var store = new SettingsStore("gubb.samples.preferences", SettingsLocation.Custom(settingsPath),
            new Dictionary<string, SettingsValue>(StringComparer.Ordinal)
            {
                ["greeting"] = SettingsValue.From("Hello"),
                ["hintsEnabled"] = SettingsValue.From(true),
                ["pageSize"] = SettingsValue.From(20L)
            });

        try
        {
            Assert.That(store.Save(new Dictionary<string, SettingsValue>(StringComparer.Ordinal)
            {
                ["futureOption"] = SettingsValue.From("keep me")
            }).Succeeded, Is.True);

            Assembly assembly = CompileSample("GubbPreferencesSample", "Preferences",
                ["MainForm.cs", "PreferencesDialog.cs"],
                [("Forms/Main/Form.html", "Gubb.Preferences.Main.gubb", "Gubb.Preferences.MainControls"),
                 ("Forms/Preferences/Form.html", "Gubb.Preferences.Dialog.gubb", "Gubb.Preferences.PreferencesControls")]);
            const string incompatibleGreeting = "not a single line\n";
            UiForm form = (UiForm)Activator.CreateInstance(assembly.GetType("Gubb.Preferences.MainForm", throwOnError: true)!,
                InstanceMembers, binder: null, args: [store], culture: null)!;

            ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
            {
                UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
                Label greetingSummary = root.Find<Label>("greeting")!;
                Assert.That(root.Find<Label>("welcome")!.Text, Is.EqualTo("and welcome to Preferences."));
                Label listSummary = root.Find<Label>("list-summary")!;
                Button openPreferences = root.Find<Button>("open-preferences")!;
                window.HandleInput(coordinator =>
                {
                    coordinator.SetKeyboardFocus(true);
                    Assert.That(coordinator.SetKeyboardTarget(openPreferences), Is.True);
                });
                openPreferences.DispatchClick();

                UiWindow dialogWindow = GetOwnedWindows(window).Single();
                UiInstance dialogRoot = StatusContent(dialogWindow);
                TextBox greeting = dialogRoot.Find<TextBox>("greeting")!;
                CheckBox hints = dialogRoot.Find<CheckBox>("hints-enabled")!;
                TextBox pageSize = dialogRoot.Find<TextBox>("page-size")!;
                Label status = dialogRoot.Find<Label>("status")!;
                Button apply = dialogRoot.Find<Button>("apply")!;

                greeting.Text = "   ";
                apply.DispatchClick();
                Assert.That(greeting.Text, Is.EqualTo("   "));
                Assert.That(status.Text, Does.Contain("nonblank, single-line greeting"));
                Assert.That(greetingSummary.Text, Is.EqualTo("Hello"));

                greeting.Text = "Hello";
                pageSize.Text = "not a number";
                apply.DispatchClick();
                Assert.That(pageSize.Text, Is.EqualTo("not a number"));
                Assert.That(status.Text, Is.EqualTo("Enter a whole page size from 1 to 500."));
                Assert.That(greetingSummary.Text, Is.EqualTo("Hello"));

                greeting.Text = "Kia ora";
                hints.IsChecked = false;
                pageSize.Text = "501";
                apply.DispatchClick();
                Assert.That(pageSize.Text, Is.EqualTo("501"));
                Assert.That(status.Text, Is.EqualTo("Enter a whole page size from 1 to 500."));
                Assert.That(greetingSummary.Text, Is.EqualTo("Hello"));

                greeting.Text = "  Kia ora  ";
                pageSize.Text = "3";
                apply.DispatchClick();
                Assert.That(status.Text, Does.StartWith("Settings saved."));
                Assert.That(greetingSummary.Text, Is.EqualTo("Kia ora"));
                Assert.That(listSummary.Text, Does.Contain("showing 3 of 8 examples (page size 3)"));
                Assert.That(GetOwnedWindows(window), Has.Count.EqualTo(1), "Apply must leave the modal form open.");

                SettingsLoadResult saved = store.Load();
                Assert.That(saved.EffectiveValues["greeting"].AsString(), Is.EqualTo("Kia ora"));
                Assert.That(saved.EffectiveValues["hintsEnabled"].AsBoolean(), Is.False);
                Assert.That(saved.EffectiveValues["pageSize"].AsInt64(), Is.EqualTo(3));
                Assert.That(saved.SavedOverrides["futureOption"].AsString(), Is.EqualTo("keep me"));

                greeting.Text = "Hello";
                hints.IsChecked = true;
                pageSize.Text = "20";
                apply.DispatchClick();
                SettingsLoadResult reset = store.Load();
                Assert.That(reset.EffectiveValues["greeting"].AsString(), Is.EqualTo("Hello"));
                Assert.That(reset.EffectiveValues["hintsEnabled"].AsBoolean(), Is.True);
                Assert.That(reset.EffectiveValues["pageSize"].AsInt64(), Is.EqualTo(20));
                Assert.That(reset.SavedOverrides.ContainsKey("greeting"), Is.False);
                Assert.That(reset.SavedOverrides.ContainsKey("hintsEnabled"), Is.False);
                Assert.That(reset.SavedOverrides.ContainsKey("pageSize"), Is.False);
                Assert.That(reset.SavedOverrides["futureOption"].AsString(), Is.EqualTo("keep me"));

                greeting.Text = new string('g', SettingsStore.MaximumStringLength + 1);
                apply.DispatchClick();
                Assert.That(greeting.Text.Length, Is.EqualTo(SettingsStore.MaximumStringLength + 1));
                Assert.That(status.Text, Does.Contain($"at most {SettingsStore.MaximumStringLength} characters"));
                Assert.That(greetingSummary.Text, Is.EqualTo("Hello"));

                string maximumGreeting = new('g', SettingsStore.MaximumStringLength);
                greeting.Text = maximumGreeting;
                apply.DispatchClick();
                Assert.That(greetingSummary.Text, Is.EqualTo(maximumGreeting));
                Assert.That(store.Load().EffectiveValues["greeting"].AsString(), Is.EqualTo(maximumGreeting));

                byte[] savedBytes = File.ReadAllBytes(settingsPath);
                greeting.Text = "Draft retained after failure";
                byte[] invalidBytes = System.Text.Encoding.UTF8.GetBytes("not a settings document");
                File.WriteAllBytes(settingsPath, invalidBytes);
                apply.DispatchClick();
                Assert.That(status.Text, Does.StartWith("Could not save settings (InvalidData)."));
                Assert.That(greeting.Text, Is.EqualTo("Draft retained after failure"));
                Assert.That(greetingSummary.Text, Is.EqualTo(maximumGreeting));
                Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(invalidBytes));
                File.WriteAllBytes(settingsPath, savedBytes);

                greeting.Text = "Unapplied draft";
                dialogWindow.HandleInput(coordinator =>
                {
                    coordinator.SetKeyboardFocus(true);
                    Assert.That(coordinator.SetKeyboardTarget(greeting), Is.True);
                });
                Assert.That(dialogWindow.TryHandleCancelButtonEscape(repeat: false), Is.True,
                    "Escape should dismiss the owned Preferences form while its greeting is dirty.");
                Assert.That(dialogWindow.ConsumeFormActionKeyRelease(MenuKeyInput.Escape), Is.True);
                Assert.That(dialogWindow.State, Is.EqualTo(UiWindowState.Closed));
                Assert.That(GetOwnedWindows(window), Is.Empty);
                Assert.That(store.Load().EffectiveValues["greeting"].AsString(), Is.EqualTo(maximumGreeting));
                Assert.That(greetingSummary.Text, Is.EqualTo(maximumGreeting));
                UiElement? restoredFocus = null;
                window.HandleInput(coordinator => restoredFocus = coordinator.CaptureKeyboardFocus().Control);
                Assert.That(restoredFocus, Is.SameAs(openPreferences),
                    "Closing Preferences with Escape should restore focus to its owner button.");

                openPreferences.DispatchClick();
                UiWindow cancelWindow = GetOwnedWindows(window).Single();
                UiInstance cancelRoot = StatusContent(cancelWindow);
                TextBox cancelGreeting = cancelRoot.Find<TextBox>("greeting")!;
                cancelGreeting.Text = "Cancel button draft";
                cancelRoot.Find<Button>("cancel")!.DispatchClick();
                Assert.That(cancelWindow.State, Is.EqualTo(UiWindowState.Closed));
                Assert.That(store.Load().EffectiveValues["greeting"].AsString(), Is.EqualTo(maximumGreeting));
                window.RequestClose();
                Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));
            });

            UiForm reopened = (UiForm)Activator.CreateInstance(assembly.GetType("Gubb.Preferences.MainForm", throwOnError: true)!,
                InstanceMembers, binder: null, args: [store], culture: null)!;
            ShippingBillingBindingAcceptanceTests.RunActualForm(reopened, window =>
            {
                UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
                Label greeting = root.Find<Label>("greeting")!;
                Assert.That(greeting.Text, Is.EqualTo(new string('g', SettingsStore.MaximumStringLength)));

                Assert.That(store.Save(new Dictionary<string, SettingsValue>(StringComparer.Ordinal)
                {
                    ["greeting"] = SettingsValue.From(incompatibleGreeting),
                    ["futureOption"] = SettingsValue.From("keep me")
                }).Succeeded, Is.True);
                window.RequestClose();
            });

            UiForm invalidGreeting = (UiForm)Activator.CreateInstance(assembly.GetType("Gubb.Preferences.MainForm", throwOnError: true)!,
                InstanceMembers, binder: null, args: [store], culture: null)!;
            ShippingBillingBindingAcceptanceTests.RunActualForm(invalidGreeting, window =>
            {
                UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
                Label greetingSummary = root.Find<Label>("greeting")!;
                Label status = root.Find<Label>("status")!;
                Assert.That(greetingSummary.Text, Is.EqualTo("Hello"));
                Assert.That(status.Text, Does.Contain("saved greeting cannot be displayed"));
                Assert.That(store.Load().EffectiveValues["greeting"].AsString(), Is.EqualTo(incompatibleGreeting));

                root.Find<Button>("open-preferences")!.DispatchClick();
                UiWindow dialogWindow = GetOwnedWindows(window).Single();
                UiInstance dialogRoot = StatusContent(dialogWindow);
                TextBox greeting = dialogRoot.Find<TextBox>("greeting")!;
                Assert.That(greeting.Text, Is.EqualTo("Hello"));
                greeting.Text = "Corrected";
                dialogRoot.Find<Button>("apply")!.DispatchClick();
                Assert.That(store.Load().EffectiveValues["greeting"].AsString(), Is.EqualTo("Corrected"));
                dialogRoot.Find<Button>("cancel")!.DispatchClick();
                window.RequestClose();
            });

            var fullStore = Enumerable.Range(0, SettingsStore.MaximumEntries)
                .ToDictionary(index => $"retained-{index}", index => SettingsValue.From(index.ToString(System.Globalization.CultureInfo.InvariantCulture)), StringComparer.Ordinal);
            Assert.That(store.Save(fullStore).Succeeded, Is.True);
            byte[] fullStoreBytes = File.ReadAllBytes(settingsPath);
            UiForm fullStoreForm = (UiForm)Activator.CreateInstance(assembly.GetType("Gubb.Preferences.MainForm", throwOnError: true)!,
                InstanceMembers, binder: null, args: [store], culture: null)!;
            ShippingBillingBindingAcceptanceTests.RunActualForm(fullStoreForm, window =>
            {
                UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
                Label greetingSummary = root.Find<Label>("greeting")!;
                root.Find<Button>("open-preferences")!.DispatchClick();
                UiWindow dialogWindow = GetOwnedWindows(window).Single();
                UiInstance dialogRoot = StatusContent(dialogWindow);
                TextBox greeting = dialogRoot.Find<TextBox>("greeting")!;
                Label status = dialogRoot.Find<Label>("status")!;
                greeting.Text = "Cannot fit without dropping saved keys";
                dialogRoot.Find<Button>("apply")!.DispatchClick();
                Assert.That(status.Text, Does.Contain($"store limit is {SettingsStore.MaximumEntries} saved values"));
                Assert.That(status.Text, Does.Contain("existing keys were kept"));
                Assert.That(greeting.Text, Is.EqualTo("Cannot fit without dropping saved keys"));
                Assert.That(greetingSummary.Text, Is.EqualTo("Hello"));
                Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(fullStoreBytes));
                dialogRoot.Find<Button>("cancel")!.DispatchClick();
                window.RequestClose();
            });
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Test]
    public void Background_work_sample_posts_current_success_and_failure_and_retires_cancelled_work()
    {
        Assembly assembly = CompileSample("GubbBackgroundWorkConsumerSample", "BackgroundWork.Consumer",
            ["BackgroundWorkForm.cs"],
            [("BackgroundWork.html", "Gubb.BackgroundWork.Consumer.BackgroundWork.gubb",
                "Gubb.BackgroundWork.Consumer.BackgroundWorkControls")]);
        UiForm form = CreateForm(assembly, "Gubb.BackgroundWork.Consumer.BackgroundWorkForm");

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, (window, pumpPosted) =>
        {
            UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
            TextBox limit = root.Find<TextBox>("limit")!;
            CheckBox failNext = root.Find<CheckBox>("fail-next")!;
            Button start = root.Find<Button>("start")!;
            Button cancel = root.Find<Button>("cancel")!;
            Label status = root.Find<Label>("status")!;
            Label result = root.Find<Label>("result")!;
            UiPostHandle posts = window.Posts;

            Assert.That(status.Text, Is.EqualTo("Ready."));
            Assert.That(result.Text, Is.EqualTo("Last successful result: none"));

            cancel.DispatchClick();
            Assert.That(status.Text, Is.EqualTo("No work is running."));
            limit.Text = "0";
            start.DispatchClick();
            Assert.That(status.Text, Is.EqualTo("Enter a whole number from 1 to 500,000."));
            Assert.That(result.Text, Is.EqualTo("Last successful result: none"));

            limit.Text = "1";
            start.DispatchClick();
            Assert.That(status.Text, Is.EqualTo("Working on request 1…"));
            pumpPosted();
            Assert.That(status.Text, Is.EqualTo("Request 1 completed."));
            Assert.That(result.Text, Is.EqualTo("Last successful result: 1"));

            limit.Text = "bad";
            start.DispatchClick();
            Assert.That(status.Text, Is.EqualTo("Enter a whole number from 1 to 500,000."));
            Assert.That(result.Text, Is.EqualTo("Last successful result: 1"),
                "Invalid input must preserve the previous successful result.");

            limit.Text = "1";
            failNext.IsChecked = true;
            start.DispatchClick();
            pumpPosted();
            Assert.That(status.Text, Is.EqualTo("The deliberate failure was requested."));
            Assert.That(result.Text, Is.EqualTo("Last successful result: 1"));

            failNext.IsChecked = false;
            limit.Text = "1";
            start.DispatchClick();
            object queuedSuccess = ReadField(form, "_currentRequest")!;
            WaitForWorkerCompletion(queuedSuccess);

            limit.Text = "2";
            start.DispatchClick();
            Assert.That(status.Text, Is.EqualTo("Working on request 4…"));
            Assert.That(pumpPosted(), Is.EqualTo(1), "The completed request was queued before its replacement.");
            Assert.That(status.Text, Is.EqualTo("Working on request 4…"),
                "A queued result for the retired request must not change its successor's status.");
            Assert.That(pumpPosted(), Is.EqualTo(1), "The replacement request posts its own successful result.");
            Assert.That(status.Text, Is.EqualTo("Request 4 completed."));
            Assert.That(result.Text, Is.EqualTo("Last successful result: 3"),
                "The replaced request must not overwrite the replacement result.");

            limit.Text = "20";
            start.DispatchClick();
            object cancelledRequest = ReadField(form, "_currentRequest")!;
            cancel.DispatchClick();
            Assert.That(status.Text, Is.EqualTo("Cancelled. The last successful result is unchanged."));
            Assert.That(result.Text, Is.EqualTo("Last successful result: 3"));
            WaitForWorkerCompletion(cancelledRequest);
            AssertCancellationSourceDisposed(cancelledRequest);

            limit.Text = "1";
            start.DispatchClick();
            Assert.That(pumpPosted(), Is.EqualTo(1), "Only the current success is posted after cancellation.");
            Assert.That(status.Text, Is.EqualTo("Request 6 completed."));
            Assert.That(result.Text, Is.EqualTo("Last successful result: 1"));

            limit.Text = "20";
            start.DispatchClick();
            object closingRequest = ReadField(form, "_currentRequest")!;
            window.RequestClose();
            Assert.That(ReadField(form, "_currentRequest"), Is.Null,
                "Closing the form must release its current request reference.");
            Assert.That(posts.TryPost(static () => { }), Is.False,
                "A closed window must reject later worker posts.");
            WaitForWorkerCompletion(closingRequest);
            AssertCancellationSourceDisposed(closingRequest);
        });
    }

    [Test]
    public void Log_Explorer_sample_starts_with_ten_thousand_retained_rows_and_closes()
    {
        Assembly assembly = CompileSample("GubbLogExplorerSample", "LogExplorer",
            ["LogExplorerView.cs"],
            [("LogExplorer.html", "Gubb.LogExplorer.LogExplorer.gubb", "Gubb.LogExplorer.LogExplorerControls")]);
        UiForm form = CreateForm(assembly, "Gubb.LogExplorer.LogExplorerView");

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
            DataGrid grid = root.Find<DataGrid>("grid")!;
            Label status = root.Find<Label>("status")!;

            Assert.That(grid.RowCount, Is.EqualTo(10_000));
            Assert.That(status.Text, Does.Contain($"{10_000:N0} matching of {10_000:N0} retained"));
            Assert.That(status.Text, Does.Contain($"{2_000:N0} older records dropped"));

            window.RequestClose();
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));
        }, prepareTextGeometry: true);
    }

    [Test]
    public void Log_Explorer_keeps_selection_on_resize_and_visible_filter_and_stops_cleanly_after_open_failure_and_truncation()
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "fixture.log");
        string lockedPath = Path.Combine(directory.Path, "locked.log");
        const string infoLine = "2026-12-21T10:15:30.0000000+00:00\tInfo\tworker-03\tSelected information.";
        const string warningLine = "2026-12-21T10:15:31.0000000+00:00\tWarning\tworker-04\tOther warning.";
        const string errorLine = "2026-12-21T10:15:32.0000000+00:00\tError\tworker-05\tOther error.";
        File.WriteAllLines(path, [infoLine, warningLine, errorLine], new UTF8Encoding(false));
        File.WriteAllText(lockedPath, "locked test file", new UTF8Encoding(false));

        Assembly assembly = CompileSample("GubbLogExplorerFocusedFileSample", "LogExplorer",
            ["LogExplorerView.cs"],
            [("LogExplorer.html", "Gubb.LogExplorer.LogExplorer.gubb", "Gubb.LogExplorer.LogExplorerControls")]);
        UiForm form = CreateForm(assembly, "Gubb.LogExplorer.LogExplorerView");

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            UiRoot root = window.Content.Root;
            UiInstance instance = root.Children.OfType<UiInstance>().Single();
            DataGrid grid = instance.Find<DataGrid>("grid")!;
            DropDownList severity = instance.Find<DropDownList>("severity")!;
            TextEditor details = instance.Find<TextEditor>("record-text")!;
            Label status = instance.Find<Label>("status")!;

            void SelectSeverity(string value)
            {
                int index = Array.FindIndex(severity.Options.ToArray(), option => option.Value == value);
                Assert.That(index, Is.GreaterThanOrEqualTo(0), $"The sample has no severity option '{value}'.");
                severity.SelectedIndex = index;
            }

            ShippingBillingBindingAcceptanceTests.OpenLogExplorerFile(window, path);
            ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window, () => grid.RowCount == 3);
            string[] initialKeys = GridKeys(grid);
            int infoRow = Enumerable.Range(0, grid.RowCount)
                .Single(row => grid.GetCellText(row, 1) == "Info");
            string infoKey = initialKeys[infoRow];
            Assert.That(grid.TrySelectCell(infoKey, 3), Is.True);
            Assert.That(details.Text, Is.EqualTo(infoLine));

            Assert.That(root.TryGetLayoutBounds(grid, out LayoutBox wideGridLayout), Is.True);
            ShippingBillingBindingAcceptanceTests.ResizeHostedTestWindow(window, 760, 760);
            Assert.That(root.TryGetLayoutBounds(grid, out LayoutBox narrowGridLayout), Is.True);
            Assert.That(narrowGridLayout.BorderBox.Width, Is.LessThan(wideGridLayout.BorderBox.Width));
            Assert.That(grid.SelectedRowKey, Is.EqualTo(infoKey));
            Assert.That(details.Text, Is.EqualTo(infoLine));

            ShippingBillingBindingAcceptanceTests.ResizeHostedTestWindow(window, 1100, 760);
            Assert.That(root.TryGetLayoutBounds(grid, out LayoutBox restoredGridLayout), Is.True);
            Assert.That(restoredGridLayout.BorderBox.Width, Is.GreaterThan(narrowGridLayout.BorderBox.Width));
            Assert.That(grid.SelectedRowKey, Is.EqualTo(infoKey));
            Assert.That(details.Text, Is.EqualTo(infoLine));

            SelectSeverity("Info");
            ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window, () => grid.RowCount == 1);
            Assert.That(grid.SelectedRowKey, Is.EqualTo(infoKey));
            Assert.That(details.Text, Is.EqualTo(infoLine));

            SelectSeverity("Warning");
            ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window,
                () => grid.RowCount == 1 && grid.SelectedRowKey is null && details.Text.Length == 0);
            Assert.That(grid.GetCellText(0, 1), Is.EqualTo("Warning"));

            SelectSeverity("All");
            ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window, () => grid.RowCount == 3);
            Assert.That(grid.TrySelectCell(infoKey, 3), Is.True);
            Assert.That(details.Text, Is.EqualTo(infoLine));

            string[] retainedKeys = GridKeys(grid);
            using (new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                ShippingBillingBindingAcceptanceTests.ChooseLogExplorerFile(window, lockedPath);
                ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window,
                    () => status.Text.StartsWith("Open failed:", StringComparison.Ordinal));
                Assert.That(grid.RowCount, Is.EqualTo(3));
                Assert.That(GridKeys(grid), Is.EqualTo(retainedKeys));
                Assert.That(grid.SelectedRowKey, Is.EqualTo(infoKey));
                Assert.That(details.Text, Is.EqualTo(infoLine));
            }

            using (new FileStream(path, FileMode.Truncate, FileAccess.Write,
                       FileShare.ReadWrite | FileShare.Delete))
            {
            }
            ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window,
                () => status.Text.StartsWith("The file was removed or truncated before the read position.",
                    StringComparison.Ordinal));
            Assert.That(grid.RowCount, Is.EqualTo(3));
            Assert.That(GridKeys(grid), Is.EqualTo(retainedKeys));
            Assert.That(grid.SelectedRowKey, Is.EqualTo(infoKey));
            Assert.That(details.Text, Is.EqualTo(infoLine));
            Assert.That(WaitForExclusiveReadWrite(path), Is.True,
                "A stopped truncated reader must release its file stream.");

            window.RequestClose();
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));
        }, prepareTextGeometry: true);
    }

    [Test]
    public void Log_Explorer_reads_bounded_utf8_lines_and_resumes_a_partial_record()
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "fixture.log");
        string replacementPath = Path.Combine(directory.Path, "replacement.log");
        string boundaryLine = new string('b', 4095);
        string maximumLine = new string('m', 16_384);
        string tooLongLine = new string('x', 16_385);
        string controlLine = "2026-12-21T10:15:30.0000000+00:00\tWarning\tworker-02\tbefore\u0085\u007f\u2028\u2029after";
        File.WriteAllText(path,
            boundaryLine + "\r\n" + controlLine + "\r\n" + maximumLine + "\r\n" + tooLongLine + "\r\n",
            new UTF8Encoding(false));
        string duplicateLine = "2026-12-21T10:15:30.0000000+00:00\tError\tworker-02\tRepeated duplicate record.";
        using (var replacement = new StreamWriter(replacementPath, append: false, new UTF8Encoding(false)))
        {
            for (int index = 0; index < 10_000; index++)
                replacement.WriteLine(index is 100 or 9_000 ? duplicateLine :
                    $"2026-12-21T10:15:{index % 60:D2}.0000000+00:00\tWarning\tworker-{index % 8:D2}\tRecord {index:D5}.");
        }

        Assembly assembly = CompileSample("GubbLogExplorerFileSample", "LogExplorer",
            ["LogExplorerView.cs"],
            [("LogExplorer.html", "Gubb.LogExplorer.LogExplorer.gubb", "Gubb.LogExplorer.LogExplorerControls")]);
        UiForm form = CreateForm(assembly, "Gubb.LogExplorer.LogExplorerView");
        string markerRecord = "2026-12-21T10:15:31.0000000+00:00\tInfo\tworker-04\treader marker";
        string partialRecord = "2026-12-21T10:15:31.0000000+00:00\tInfo\tworker-03\tprice ";
        byte[] firstAppendBytes = new UTF8Encoding(false).GetBytes(markerRecord + "\r\n" + partialRecord + "€");
        int firstAppendByteCount = firstAppendBytes.Length - 2;
        byte[] completionBytes = Encoding.UTF8.GetBytes("€\r\n");

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, (window, _) =>
        {
            UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
            DataGrid grid = root.Find<DataGrid>("grid")!;
            TextBox search = root.Find<TextBox>("search")!;
            Button pause = root.Find<Button>("pause")!;
            Button latest = root.Find<Button>("latest")!;
            TextEditor details = root.Find<TextEditor>("record-text")!;
            Label status = root.Find<Label>("status")!;

            ShippingBillingBindingAcceptanceTests.OpenLogExplorerFile(window, path);
            ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window,
                () => (grid.RowCount == 3 && status.Text.Contains("overlong lines skipped", StringComparison.Ordinal)) ||
                    status.Text.StartsWith("Reader stopped:", StringComparison.Ordinal));
            Assert.That(grid.RowCount, Is.EqualTo(3), status.Text);
            Assert.That(grid.GetCellText(0, 3), Is.EqualTo(boundaryLine));
            Assert.That(grid.GetCellText(1, 3), Is.EqualTo("before    after"));
            Assert.That(grid.GetCellText(2, 3), Is.EqualTo(maximumLine));
            Assert.That(status.Text, Does.Contain($"{1:N0} overlong lines skipped"));

            search.Text = "worker-02";
            ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window, () => grid.RowCount == 1);
            Assert.That(grid.GetCellText(0, 2), Is.EqualTo("worker-02"));
            string controlKey = GridKeys(grid).Single();
            Assert.That(grid.TrySelectCell(controlKey, 3), Is.True);
            Assert.That(details.Text, Is.EqualTo(controlLine), "Grid sanitisation must not change the selected record details.");
            search.Text = string.Empty;
            ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window, () => grid.RowCount == 3);

            Assert.That(window.TryInvoke(pause), Is.True);
            Assert.That(pause.Caption, Is.EqualTo("Resume"));
            // The complete marker makes this read batch visible while the euro remains incomplete.
            using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                stream.Write(firstAppendBytes, 0, firstAppendByteCount);
            Assert.That(window.TryInvoke(pause), Is.True);
            Assert.That(pause.Caption, Is.EqualTo("Pause"));

            ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window, () => grid.RowCount == 4);
            Assert.That(grid.GetCellText(3, 3), Is.EqualTo("reader marker"));
            Assert.That(status.Text, Does.Contain("4 matching of 4 retained"));

            using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                stream.Write(completionBytes, 1, completionBytes.Length - 1);

            ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window, () => grid.RowCount == 5);
            Assert.That(grid.GetCellText(4, 3), Is.EqualTo("price €"));
            Assert.That(status.Text, Does.Contain("5 matching of 5 retained"));
            string partialRecordKey = GridKeys(grid).Single(key => key.EndsWith(":5", StringComparison.Ordinal));
            Assert.That(grid.TrySelectCell(partialRecordKey, 3), Is.True);
            Assert.That(details.Text, Is.EqualTo(partialRecord + "€"));

            search.Text = "Repeated duplicate record.";
            ShippingBillingBindingAcceptanceTests.OpenLogExplorerFile(window, replacementPath);
            ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window,
                () => status.Text.Contains($"{2:N0} matching of {10_000:N0} retained", StringComparison.Ordinal) ||
                    status.Text.StartsWith("Reader stopped:", StringComparison.Ordinal));
            Assert.That(status.Text, Does.Contain($"{2:N0} matching of {10_000:N0} retained"));
            Assert.That(grid.RowCount, Is.EqualTo(2));
            Assert.That(WaitForExclusiveReadWrite(path), Is.True, "Replacing the source must release the old stream.");

            string[] duplicateKeys = GridKeys(grid);
            Assert.That(duplicateKeys, Has.Length.EqualTo(2));
            string selectedDuplicateKey = duplicateKeys.Single(key => key.EndsWith(":9001", StringComparison.Ordinal));
            Assert.That(grid.TrySelectCell(selectedDuplicateKey, 3), Is.True);
            Assert.That(details.Text, Is.EqualTo(duplicateLine));

            using (var stream = new FileStream(replacementPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                stream.Write(Encoding.UTF8.GetBytes("2026-12-21T10:15:59.0000000+00:00\tWarning\tworker-04\tNon-matching eviction.\r\n"));
            ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window,
                () => status.Text.Contains($"{1:N0} older records dropped", StringComparison.Ordinal));
            Assert.That(grid.RowCount, Is.EqualTo(2));
            Assert.That(grid.SelectedRowKey, Is.EqualTo(selectedDuplicateKey));
            Assert.That(grid.SelectedCell?.Column, Is.EqualTo(3));
            Assert.That(details.Text, Is.EqualTo(duplicateLine));

            using (var stream = new FileStream(replacementPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                stream.Write(Encoding.UTF8.GetBytes(duplicateLine + "\r\n"));
            ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window, () => grid.RowCount == 3);

            using (var writer = new StreamWriter(replacementPath, append: true, new UTF8Encoding(false)))
            {
                for (int index = 0; index < 99; index++)
                    writer.WriteLine($"2026-12-21T10:16:{index % 60:D2}.0000000+00:00\tWarning\tworker-04\tNon-matching filler {index:D2}.");
            }
            ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window,
                () => status.Text.Contains($"{101:N0} older records dropped", StringComparison.Ordinal));
            Assert.That(grid.RowCount, Is.EqualTo(2));
            Assert.That(grid.SelectedRowKey, Is.EqualTo(selectedDuplicateKey));
            Assert.That(grid.SelectedCell?.Row, Is.EqualTo(0));
            Assert.That(grid.SelectedCell?.Column, Is.EqualTo(3));
            Assert.That(details.Text, Is.EqualTo(duplicateLine));

            search.Text = string.Empty;
            ShippingBillingBindingAcceptanceTests.DrainWindowUntil(window,
                () => status.Text.Contains($"{10_000:N0} matching of {10_000:N0} retained", StringComparison.Ordinal));
            Assert.That(grid.RowCount, Is.EqualTo(10_000));

            string earlyKey = GridKeys(grid).Single(key => key.EndsWith(":102", StringComparison.Ordinal));
            Assert.That(grid.TrySelectCell(earlyKey, 3), Is.True);
            Assert.That(window.TryFocus(grid), Is.True);
            AssertSelectedCellVisible(window, grid);

            string latestKey = GridKeys(grid).Single(key => key.EndsWith(":10101", StringComparison.Ordinal));
            Assert.That(window.TryInvoke(latest), Is.True);
            Assert.That(grid.SelectedRowKey, Is.EqualTo(latestKey));
            AssertSelectedCellVisible(window, grid);

            window.RequestClose();
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));
        }, prepareTextGeometry: true);

        Assert.That(WaitForExclusiveReadWrite(replacementPath), Is.True,
            "Closing the hosted form must release its active reader stream.");
    }

    private static Assembly CompileSample(string assemblyName, string sampleFolder, string[] sources,
        (string Html, string Resource, string ControlsClass)[] forms)
    {
        string directory = Path.Combine(RepositoryRoot(), "samples", sampleFolder);
        const string globals = "global using System; global using System.Collections.Generic; global using System.IO; global using System.Linq; global using System.Threading; global using System.Threading.Tasks;";
        var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(globals) };
        trees.AddRange(sources.Select(source => CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(directory, source)),
            path: Path.Combine(directory, source))));

        var resources = new List<ResourceDescription>();
        foreach ((string html, string resourceName, string controlsClass) in forms)
        {
            string path = Path.Combine(directory, html);
            var (compiled, _, _, _) = HtmlUiCompiler.CompileWithRelativeCss(File.ReadAllText(path), path,
                includeSourceMap: true, projectRoot: directory);
            string controlsSource = ControlsClassEmitter.Generate(compiled, controlsClass, path);
            trees.Add(CSharpSyntaxTree.ParseText(controlsSource, path: path + ".controls.g.cs"));
            using var encoded = new MemoryStream();
            CompiledUiCodec.Write(encoded, compiled);
            byte[] bytes = encoded.ToArray();
            resources.Add(new ResourceDescription(resourceName, () => new MemoryStream(bytes, writable: false), isPublic: false));
        }

        string[] references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Concat([typeof(UiForm).Assembly.Location, typeof(UiInstance).Assembly.Location,
                typeof(HtmlUiCompiler).Assembly.Location, typeof(RgbColor).Assembly.Location])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        MetadataReference[] metadata = references.Select(path => MetadataReference.CreateFromFile(path)).ToArray();
        CSharpCompilation compilation = CSharpCompilation.Create(assemblyName + "_" + Guid.NewGuid().ToString("N"),
            trees, metadata, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        EmitResult emitted = compilation.Emit(image, manifestResources: resources);
        Assert.That(emitted.Success, Is.True, string.Join(Environment.NewLine,
            emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        return Assembly.Load(image.ToArray());
    }

    private static string RepositoryRoot() => Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
        "..", "..", "..", "..", ".."));

    private static UiForm CreateForm(Assembly assembly, string typeName) =>
        (UiForm)Activator.CreateInstance(assembly.GetType(typeName, throwOnError: true)!,
            InstanceMembers, binder: null, args: [], culture: null)!;

    private static object? ReadField(object instance, string name) =>
        instance.GetType().GetField(name, InstanceMembers)!.GetValue(instance);

    private static string[] GridKeys(DataGrid grid)
    {
        object rowsByKey = ReadField(grid, "_rowsByKey")!;
        PropertyInfo keys = rowsByKey.GetType().GetProperty("Keys")!;
        return ((IEnumerable<string>)keys.GetValue(rowsByKey)!).ToArray();
    }

    private static bool WaitForExclusiveReadWrite(string path) => SpinWait.SpinUntil(() =>
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }, TimeSpan.FromSeconds(5));

    private static void AssertSelectedCellVisible(UiWindow window, DataGrid grid)
    {
        Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(window.Coordinator!.TryGetDisplayPlacement(grid.SelectedEditor!,
            out LogicalBounds selectedBounds, out LogicalBounds selectedClip, completedLayoutOnly: true), Is.True);
        Assert.That(selectedBounds.Intersect(selectedClip).Width, Is.GreaterThan(0));
        Assert.That(selectedBounds.Intersect(selectedClip).Height, Is.GreaterThan(0));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        internal TemporaryDirectory() => Path = Directory.CreateTempSubdirectory("gubb-log-explorer-").FullName;

        internal string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }

    private static void WaitForWorkerCompletion(object request)
    {
        bool finished = SpinWait.SpinUntil(() => ReadRequestFlag(request, "_workerFinished"), TimeSpan.FromSeconds(5));
        Assert.That(finished, Is.True, "The background worker should release its request resources promptly.");
    }

    private static bool ReadRequestFlag(object request, string name)
    {
        object gate = ReadField(request, "_gate")!;
        lock (gate) return (bool)ReadField(request, name)!;
    }

    private static void AssertCancellationSourceDisposed(object request)
    {
        var cancellation = (CancellationTokenSource)ReadField(request, "_cancellation")!;
        Assert.Throws<ObjectDisposedException>(() => _ = cancellation.Token);
    }

    private static UiInstance StatusContent(UiWindow window) =>
        window.Content.Root.Children.OfType<UiInstance>().Single();

    private static IReadOnlyList<UiWindow> ContextWindows(UiWindow window)
    {
        FieldInfo field = typeof(UiContext).GetField("_windows", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (IReadOnlyList<UiWindow>)field.GetValue(window.Context)!;
    }

    private static IReadOnlyList<UiWindow> GetOwnedWindows(UiWindow window)
    {
        PropertyInfo property = typeof(UiWindow).GetProperty("OwnedWindows", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (IReadOnlyList<UiWindow>)property.GetValue(window)!;
    }
}
