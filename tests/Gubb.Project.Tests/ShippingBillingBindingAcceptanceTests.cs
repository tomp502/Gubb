extern alias JobsDeskQt;
extern alias JobsDeskXaml;

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Hosting.Wayland;
using Gubb.Html;
using Gubb.JobsDesk;
using Gubb.Layout;
using Gubb.Notifications.Generator;
using Gubb.ProjectWorkbench;
using Gubb.Shortcuts;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.UiPilot.Protocol;
using Gubb.TextLayout;
using Gubb.Ui;
using Gubb.Xaml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed partial class ShippingBillingBindingAcceptanceTests
{
    private const string ResourceName = "Form.gubb";
    private const string SampleNamespace = "ShippingBilling.Binding";
    private const string InteractionResourceName = "HostedInteraction.Form.gubb";
    private static readonly Lazy<Assembly> SampleAssembly = new(CompileSample);
    private static readonly Lazy<Type> HostedFormFixture = new(() => CompileHostedFormFixture());
    private static readonly Lazy<Type> AuthoredRoleFormFixture = new(() => CompileHostedFormFixture(authoredRoles: true));
    private static readonly Lazy<Type> InteractionFormFixture = new(() => CompileInteractionFormFixture());
    private static readonly Lazy<Type> ResolvedInteractionFormFixture = new(() => CompileInteractionFormFixture(extendedResolverMenu: true));

    [Test]
    public void Authored_form_button_roles_round_trip_and_reject_invalid_declarations()
    {
        const string html = "<div><button id=\"default\" type=\"button\" on-click=\"default-action\" gubb-default=\"true\">Default</button><input id=\"cancel\" type=\"button\" value=\"Cancel\" on-click=\"cancel-action\" gubb-cancel=\"true\"></div>";
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(html, "roles.html");
        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        encoded.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(encoded);
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded,
            new Dictionary<string, EventHandler>
            {
                ["default-action"] = static (_, _) => { },
                ["cancel-action"] = static (_, _) => { }
            });

        Assert.That(prepared.DefaultButton, Is.SameAs(prepared.Instance.Find<Button>("default")));
        Assert.That(prepared.CancelButton, Is.SameAs(prepared.Instance.Find<Button>("cancel")));
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            "<div><button gubb-default=\"TRUE\"></button></div>", "bad-role-value.html"));
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            "<div><div gubb-default=\"true\"></div></div>", "unsupported-role-target.html"));
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            "<div><button gubb-default=\"true\"></button><button gubb-default=\"true\"></button></div>", "duplicate-role.html"));

        CompiledUiDescription duplicateRole = new(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new CompiledNodeDefinition("button", id: "first", tag: "button", properties: [new("default-button", CompiledValue.From(true))]),
            new CompiledNodeDefinition("button", id: "second", tag: "input", properties: [new("default-button", CompiledValue.From(true))])
        ]);
        Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, duplicateRole));
        CompiledUiDescription invalidMarker = new(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("button", id: "invalid", tag: "button", properties: [new("cancel-button", CompiledValue.From(false))])
        ]);
        Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, invalidMarker));
        CompiledUiDescription unsupportedMarkerTarget = new(
        [
            new CompiledNodeDefinition("element", tag: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("label", id: "invalid", tag: "label", properties: [new("default-button", CompiledValue.From(true))])
        ]);
        Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, unsupportedMarkerTarget));
        Assert.Throws<InvalidDataException>(() => CompiledUiLoader.LoadTemplate(compiled));
    }

    [Test]
    public void Hosted_component_factory_exception_keeps_its_original_message_and_identity()
    {
        Type formType = CompileHostedFormFixture(componentFailure: true);
        var form = (UiForm)Activator.CreateInstance(formType, "valid", null, null, null, null, true)!;
        Exception primary = (Exception)formType.GetProperty("ComponentFactoryError")!.GetValue(form)!;

        InvalidDataException failure = Assert.Throws<InvalidDataException>(() =>
            RunActualForm(form, _ => Assert.Fail("A rejected component factory must not open a window.")))!;

        Assert.That(failure, Is.SameAs(primary));
        Assert.That(failure.Message, Is.EqualTo("Application component key was rejected by its own policy."));
        Assert.That(ReadFixtureInt(form, "LoadCalls"), Is.Zero);
    }

    [Test]
    public void Hosted_component_error_names_its_form_resource_reference_and_source()
    {
        Type formType = CompileHostedFormFixture(missingComponentRegistration: true);
        var form = (UiForm)Activator.CreateInstance(formType, "valid", null, null, null, null, false)!;

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            RunActualForm(form, _ => Assert.Fail("A missing component must fail before the window opens.")))!;
        Assert.That(error.Message, Does.Contain("Form 'FixtureForm' resource 'FormLifetime.Form.gubb'"));
        Assert.That(error.Message, Does.Contain("sample.failure"));
        Assert.That(error.Message, Does.Contain("failed-reference"));
        Assert.That(error.Message, Does.Contain("node 1"));
        Assert.That(error.Message, Does.Contain("FormLifetimeFixture.html("));
    }

    [Test]
    public void Authored_form_button_roles_register_enter_and_escape_before_on_load()
    {
        object form = Activator.CreateInstance(AuthoredRoleFormFixture.Value, "compiled-roles", null, null, null, null)!;
        RunActualForm((UiForm)form, window =>
        {
            Assert.That(window.TryHandleDefaultButtonEnter(repeat: false, characterFollows: false), Is.True);
            Assert.That(ReadFixtureInt(form, "DefaultCalls"), Is.EqualTo(1));
            Assert.That(window.ConsumeFormActionKeyRelease(MenuKeyInput.Enter), Is.True);
            Assert.That(window.TryHandleCancelButtonEscape(repeat: false), Is.True);
            Assert.That(ReadFixtureInt(form, "CancelCalls"), Is.EqualTo(1));
            Assert.That(window.ConsumeFormActionKeyRelease(MenuKeyInput.Escape), Is.True);
            Assert.That(window.State, Is.EqualTo(UiWindowState.Open),
                "The Cancel role invokes its Button action and does not close the form by itself.");
        });
    }

    [Test]
    public void Actual_form_snapshots_compiled_button_and_link_handlers_once_per_instance()
    {
        Type formType = HostedFormFixture.Value;
        foreach (int instanceIndex in new[] { 0, 1 })
        {
            object form = Activator.CreateInstance(formType, "valid", null, null, null, null)!;
            int buttonAction = 0;
            int linkAction = 0;
            SetFixtureAction(form, "ButtonAction", () => buttonAction++);
            SetFixtureAction(form, "LinkAction", () => linkAction++);

            RunActualForm((UiForm)form, window =>
            {
                UiInstance content = window.Content.Root.Children.OfType<UiInstance>().Single();
                Dispatch(content.Find<Button>("button")!);
                Dispatch(content.Find<LinkLabel>("link")!);
                Assert.That(buttonAction, Is.EqualTo(1));
                Assert.That(linkAction, Is.EqualTo(1));
                Assert.That(ReadFixtureInt(form, "DirectButtonCalls"), Is.EqualTo(1),
                    "Ordinary C# event subscriptions remain available beside compiled handler-map entries.");
            });

            Assert.That(ReadFixtureInt(form, "HandlerMapCalls"), Is.EqualTo(1));
            Assert.That(ReadFixtureInt(form, "LoadCalls"), Is.EqualTo(1));
            Assert.That(buttonAction, Is.EqualTo(1), $"Fresh form instance {instanceIndex} uses its own captured Button action.");
            Assert.That(linkAction, Is.EqualTo(1), $"Fresh form instance {instanceIndex} uses its own captured LinkLabel action.");
        }
    }

    [Test]
    public void Hosted_shortcut_invokes_once_and_form_close_retires_its_registration()
    {
        int invoked = 0;
        UiWindow? closedWindow = null;
        IDisposable? registration = null;
        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            closedWindow = window;
            registration = Hotkeys.Register(window, new KeyChord(Hotkey.O, KeyModifiers.Control), () => invoked++);
            Assert.That(window.HasFunctionKey((int)Hotkey.O, UiKeyModifiers.Control), Is.True);
            Assert.That(window.DispatchFunctionKey((int)Hotkey.O, UiKeyModifiers.Control, repeat: false), Is.True);
            Assert.That(invoked, Is.EqualTo(1));
            Assert.That(window.DispatchFunctionKey((int)Hotkey.O, UiKeyModifiers.Control, repeat: false), Is.True);
            Assert.That(invoked, Is.EqualTo(2), "Each ordinary non-repeat dispatch delivers the registered action once.");
        });

        Assert.That(closedWindow, Is.Not.Null);
        Assert.That(closedWindow!.State, Is.EqualTo(UiWindowState.Closed));
        Assert.That(closedWindow.HasFunctionKey((int)Hotkey.O, UiKeyModifiers.Control), Is.False);
        Assert.That(closedWindow.DispatchFunctionKey((int)Hotkey.O, UiKeyModifiers.Control, repeat: false), Is.False);
        Assert.That(invoked, Is.EqualTo(2));
        registration?.Dispose();
    }

    [Test]
    public void Hosted_shortcuts_reject_wrong_chords_and_retires_only_the_replaced_registration()
    {
        int oldNewAction = 0;
        int replacementNewAction = 0;
        int saveAction = 0;
        IDisposable? oldNewRegistration = null;
        IDisposable? newRegistration = null;
        IDisposable? saveRegistration = null;

        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            var newChord = new KeyChord(Hotkey.N, KeyModifiers.Control);
            oldNewRegistration = Hotkeys.Register(window, newChord, () =>
            {
                oldNewAction++;
                oldNewRegistration!.Dispose();
                newRegistration = Hotkeys.Register(window, newChord, () => replacementNewAction++);
            });
            saveRegistration = Hotkeys.Register(window,
                new KeyChord(Hotkey.S, KeyModifiers.Control | KeyModifiers.Shift), () => saveAction++);

            Assert.That(window.DispatchControlShortcut('N', UiKeyModifiers.Control | UiKeyModifiers.Shift, repeat: false), Is.False);
            Assert.That(window.DispatchControlShortcut('S', UiKeyModifiers.Control, repeat: false), Is.False);
            Assert.That(window.DispatchControlShortcut('N', UiKeyModifiers.Control, repeat: true), Is.True);
            Assert.That(oldNewAction, Is.Zero);
            Assert.That(replacementNewAction, Is.Zero);

            Assert.That(window.DispatchControlShortcut('N', UiKeyModifiers.Control, repeat: false), Is.True);
            Assert.That(oldNewAction, Is.EqualTo(1));
            Assert.That(replacementNewAction, Is.Zero);
            Assert.That(window.HasFunctionKey((int)Hotkey.N, UiKeyModifiers.Control), Is.True,
                "Replacing a registration inside its callback leaves the successor chord registered.");
            oldNewRegistration!.Dispose();
            Assert.That(window.DispatchControlShortcut('N', UiKeyModifiers.Control, repeat: false), Is.True);
            Assert.That(replacementNewAction, Is.EqualTo(1));
            Assert.That(window.DispatchControlShortcut('N', UiKeyModifiers.Control, repeat: true), Is.True);
            Assert.That(replacementNewAction, Is.EqualTo(1), "A repeated chord is consumed without invoking the action again.");

            Assert.That(window.DispatchControlShortcut('S', UiKeyModifiers.Control | UiKeyModifiers.Shift, repeat: true), Is.True);
            Assert.That(saveAction, Is.Zero);
            Assert.That(window.DispatchControlShortcut('S', UiKeyModifiers.Control | UiKeyModifiers.Shift, repeat: false), Is.True);
            Assert.That(saveAction, Is.EqualTo(1));

            newRegistration!.Dispose();
            saveRegistration!.Dispose();
            Assert.That(window.DispatchControlShortcut('N', UiKeyModifiers.Control, repeat: false), Is.False);
            Assert.That(window.DispatchControlShortcut('S', UiKeyModifiers.Control | UiKeyModifiers.Shift, repeat: false), Is.False);
            Assert.That(replacementNewAction, Is.EqualTo(1));
            Assert.That(saveAction, Is.EqualTo(1));
        });
    }

    [Test]
    public void Zoom_symbol_shortcuts_use_control_registrations_and_existing_repeat_lifetime()
    {
        Assert.That((int)Hotkey.Plus, Is.EqualTo((int)'+'));
        Assert.That((int)Hotkey.Minus, Is.EqualTo((int)'-'));
        Assert.That((int)Hotkey.Digit0, Is.EqualTo((int)'0'));
        int plus = 0, minus = 0, zero = 0;
        IDisposable? plusRegistration = null, minusRegistration = null, zeroRegistration = null;

        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            window.Context.ThemeSwapShortcut = new KeyChord(Hotkey.Plus, KeyModifiers.Control);
            Assert.That(window.HasRegisteredControlShortcutSymbol('+'), Is.True,
                "The Win32 translation reservation includes a shortcut owned by the UI context.");
            Assert.Throws<InvalidOperationException>(() => Hotkeys.Register(window,
                new KeyChord(Hotkey.Plus, KeyModifiers.Control), static () => { }));
            window.Context.ThemeSwapShortcut = null;

            plusRegistration = Hotkeys.Register(window, new KeyChord(Hotkey.Plus, KeyModifiers.Control), () => plus++);
            minusRegistration = Hotkeys.Register(window, new KeyChord(Hotkey.Minus, KeyModifiers.Control), () => minus++);
            zeroRegistration = Hotkeys.Register(window, new KeyChord(Hotkey.Digit0, KeyModifiers.Control), () => zero++);

            Assert.Throws<ArgumentException>(() => Hotkeys.Register(window,
                new KeyChord(Hotkey.Plus, KeyModifiers.Control | KeyModifiers.Shift), static () => { }));
            Assert.Throws<InvalidOperationException>(() => Hotkeys.Register(window,
                new KeyChord(Hotkey.Plus, KeyModifiers.Control), static () => { }));
            Assert.That(window.DispatchControlShortcut('+', UiKeyModifiers.Control | UiKeyModifiers.Shift, repeat: false), Is.True,
                "A shifted keyboard layout can produce the logical plus symbol while registration remains Control-only.");
            Assert.That(window.DispatchControlShortcut('+', UiKeyModifiers.Control | UiKeyModifiers.Shift, repeat: true), Is.True);
            Assert.That(window.DispatchControlShortcut('-', UiKeyModifiers.Control, repeat: false), Is.True);
            Assert.That(window.DispatchControlShortcut('0', UiKeyModifiers.Control, repeat: false), Is.True);
            Assert.That(window.DispatchControlShortcut('+', UiKeyModifiers.Control | UiKeyModifiers.Alt, repeat: false), Is.False);
            Assert.That(window.DispatchControlShortcut('-', UiKeyModifiers.Control | UiKeyModifiers.Super, repeat: false), Is.False);
            Assert.That(window.DispatchControlShortcut('=', UiKeyModifiers.Control, repeat: false), Is.False,
                "Equals is not an alias for plus.");
            Assert.That(plus, Is.EqualTo(1));
            Assert.That(minus, Is.EqualTo(1));
            Assert.That(zero, Is.EqualTo(1));

            plusRegistration.Dispose();
            minusRegistration.Dispose();
            zeroRegistration.Dispose();
            Assert.That(window.DispatchControlShortcut('+', UiKeyModifiers.Control, repeat: false), Is.False);
            Assert.That(window.DispatchControlShortcut('-', UiKeyModifiers.Control, repeat: false), Is.False);
            Assert.That(window.DispatchControlShortcut('0', UiKeyModifiers.Control, repeat: false), Is.False);
        });
    }

    [Test]
    public void Hosted_form_default_and_cancel_roles_use_eligible_buttons_and_disposable_registrations()
    {
        object form = Activator.CreateInstance(HostedFormFixture.Value, "roles", null, null, null, null)!;
        RunActualForm((UiForm)form, window =>
        {
            var instance = FormInstance(window);
            Button defaultButton = instance.Find<Button>("default-action")!;
            TextBox draft = instance.Find<TextBox>("draft")!;
            window.PaintWithOutcome();

            Assert.That(window.TryHandleDefaultButtonEnter(repeat: false, characterFollows: false), Is.True,
                "An unhandled Enter falls back to the registered default button.");
            Assert.That(ReadFixtureInt(form, "DefaultCalls"), Is.EqualTo(1));
            Assert.That(window.ConsumeFormActionKeyRelease(MenuKeyInput.Enter), Is.True);

            window.HandleInput(coordinator =>
            {
                coordinator.SetKeyboardFocus(true);
                Assert.That(coordinator.SetKeyboardTarget(draft), Is.True);
            });
            Assert.That(window.TryHandleDefaultButtonEnter(repeat: false, characterFollows: false), Is.False,
                "A focused text editor keeps its first chance at Enter.");
            Assert.That(ReadFixtureInt(form, "DefaultCalls"), Is.EqualTo(1));

            bool OfferEditorEnter(NativeTextBoxSubmitIntent intent, out bool defaultActionEligible)
            {
                bool handled = false;
                bool eligible = false;
                window.HandleInput(coordinator => handled = coordinator.HandleFocusedKey(EditorKey.Enter,
                    out eligible, repeat: intent.IsRepeat, shift: intent.Shift, control: intent.Control,
                    alt: intent.Alt, super: intent.Super, shortcut: false, nativeSubmitIntent: intent));
                defaultActionEligible = eligible;
                return handled;
            }

            var shiftSubmit = new NativeTextBoxSubmitIntent(IsRepeat: false, Shift: true, Control: false,
                Alt: false, Super: false, LevelThree: false);
            Assert.That(OfferEditorEnter(shiftSubmit, out bool defaultActionEligible), Is.True);
            Assert.That(defaultActionEligible, Is.False, "Shift+Enter never grants the form default action.");
            Assert.That(ReadFixtureInt(form, "DefaultCalls"), Is.EqualTo(1));

            var repeatSubmit = new NativeTextBoxSubmitIntent(IsRepeat: true, Shift: false, Control: false,
                Alt: false, Super: false, LevelThree: false);
            Assert.That(OfferEditorEnter(repeatSubmit, out defaultActionEligible), Is.True);
            Assert.That(defaultActionEligible, Is.False, "A repeated Enter never grants the form default action.");
            Assert.That(ReadFixtureInt(form, "DefaultCalls"), Is.EqualTo(1));

            var plainSubmit = new NativeTextBoxSubmitIntent(IsRepeat: false, Shift: false, Control: false,
                Alt: false, Super: false, LevelThree: false);
            Assert.That(OfferEditorEnter(plainSubmit, out defaultActionEligible), Is.True);
            Assert.That(defaultActionEligible, Is.True,
                "An unconsumed plain Enter from the focused editor grants one attempt at the form default.");
            Assert.That(window.TryHandleDefaultButtonAfterTextEnter(), Is.True);
            Assert.That(ReadFixtureInt(form, "DefaultCalls"), Is.EqualTo(2));
            Assert.That(window.ConsumeFormActionKeyRelease(MenuKeyInput.Enter), Is.True);

            window.HandleInput(coordinator => Assert.That(coordinator.SetKeyboardTarget(defaultButton), Is.True));
            Assert.That(window.TryHandleDefaultButtonEnter(repeat: false, characterFollows: false), Is.True,
                "A focused default button receives Enter through its existing host route.");
            Assert.That(ReadFixtureInt(form, "DefaultCalls"), Is.EqualTo(3));
            Assert.That(window.ConsumeFormActionKeyRelease(MenuKeyInput.Enter), Is.True);

            LinkLabel link = instance.Find<LinkLabel>("link")!;
            window.HandleInput(coordinator => Assert.That(coordinator.SetKeyboardTarget(link), Is.True));
            Assert.That(window.TryHandleDefaultButtonEnter(repeat: false, characterFollows: false), Is.True);
            Assert.That(ReadFixtureInt(form, "DefaultCalls"), Is.EqualTo(4));
            Assert.That(window.ConsumeFormActionKeyRelease(MenuKeyInput.Enter), Is.True);

            defaultButton.IsEnabled = false;
            Assert.That(window.TryHandleDefaultButtonEnter(repeat: false, characterFollows: false), Is.False,
                "A registered but disabled default button is ineligible.");
            defaultButton.IsEnabled = true;

            var oldDefault = (IDisposable)ReadFixtureProperty(form, "DefaultToken")!;
            oldDefault.Dispose();
            Assert.That(window.TryHandleDefaultButtonEnter(repeat: false, characterFollows: false), Is.False,
                "Disposing the registration retires its fallback immediately.");
            IDisposable replacement = window.RegisterDefaultButton(defaultButton);
            oldDefault.Dispose();
            Assert.That(window.TryHandleDefaultButtonEnter(repeat: false, characterFollows: false), Is.True,
                "Retiring an old token again must not remove its successor registration.");
            Assert.That(ReadFixtureInt(form, "DefaultCalls"), Is.EqualTo(5));
            Assert.That(window.ConsumeFormActionKeyRelease(MenuKeyInput.Enter), Is.True);
            replacement.Dispose();
        });

        object ownerForm = CreateOwnerFixture();
        object childForm = Activator.CreateInstance(HostedFormFixture.Value, "roles-modal", null, null, null, null)!;
        UiWindow? childWindow = null;
        SetFixtureAction(childForm, "LoadAction", (Action<UiWindow>)(window => childWindow = window));
        UiFormDialog? dialog = null;
        RunActualForm((UiForm)ownerForm, owner =>
        {
            dialog = owner.OpenModalForm((UiForm)childForm, _ => { });
            Assert.That(childWindow, Is.Not.Null);
            Assert.That(owner.TryGetOwnerModalTestingChild(out UiWindow testingChild,
                out OwnerModalTestingRole testingRole, out _), Is.True);
            Assert.That(testingChild, Is.SameAs(childWindow));
            Assert.That(testingRole, Is.EqualTo(OwnerModalTestingRole.UiForm),
                "An opened UiForm must retain its own test role through the owner-modal reservation.");
            var instance = FormInstance(childWindow!);
            Button cancelButton = instance.Find<Button>("cancel-action")!;
            childWindow!.PaintWithOutcome();

            Assert.That(childWindow!.TryHandleCancelButtonEscape(repeat: false), Is.True);
            Assert.That(childWindow.ConsumeFormActionKeyRelease(MenuKeyInput.Escape), Is.True);
            Assert.That(ReadFixtureInt(childForm, "CancelCalls"), Is.EqualTo(1));
            Assert.That(childWindow.State, Is.EqualTo(UiWindowState.Open),
                "A Cancel-role handler decides whether to close the modal form.");
            Assert.That(dialog!.Outcome, Is.Null);
            Assert.That(owner.IsOwnerModalInputBlocked, Is.True);

            var oldCancel = (IDisposable)ReadFixtureProperty(childForm, "CancelToken")!;
            oldCancel.Dispose();
            Assert.That(childWindow.TryHandleCancelButtonEscape(repeat: false), Is.False);
            IDisposable replacement = childWindow.RegisterCancelButton(cancelButton);
            oldCancel.Dispose();
            Assert.That(childWindow.TryHandleCancelButtonEscape(repeat: false), Is.True);
            Assert.That(childWindow.ConsumeFormActionKeyRelease(MenuKeyInput.Escape), Is.True);
            Assert.That(ReadFixtureInt(childForm, "CancelCalls"), Is.EqualTo(2));
            replacement.Dispose();

            Assert.That(childWindow.TryHandleCancelButtonEscape(repeat: false), Is.False);
            Assert.That(childWindow.CloseOwnerModalChildOnEscape(repeat: false, UiKeyModifiers.None), Is.True,
                "With no registered Cancel role, the normal modal Escape fallback closes the child.");
            Assert.That(childWindow.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(dialog.Outcome, Is.EqualTo(UiFormDialogOutcome.Cancelled));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
            Assert.That(owner.TryGetOwnerModalTestingChild(out _, out _, out _), Is.False,
                "Retiring the UiForm child also retires its test role.");
        });
    }

    [Test]
    public void Hosted_form_enter_does_not_retain_release_debt_when_focused_button_opens_owner_modal()
    {
        object ownerForm = Activator.CreateInstance(HostedFormFixture.Value, "roles", null, null, null, null)!;

        RunActualForm((UiForm)ownerForm, owner =>
        {
            Button openChildButton = FormInstance(owner).Find<Button>("default-action")!;
            owner.PaintWithOutcome();
            int openedChildren = 0;
            UiWindow? childWindow = null;

            openChildButton.Click += (_, _) =>
            {
                object childForm = Activator.CreateInstance(HostedFormFixture.Value,
                    "roles-modal", null, null, null, null)!;
                SetFixtureAction(childForm, "LoadAction", (Action<UiWindow>)(window => childWindow = window));
                owner.OpenModalForm((UiForm)childForm, _ => { });
                openedChildren++;
            };

            owner.HandleInput(coordinator =>
            {
                coordinator.SetKeyboardFocus(true);
                Assert.That(coordinator.SetKeyboardTarget(openChildButton), Is.True);
            });
            Assert.That(owner.TryHandleDefaultButtonEnter(repeat: false, characterFollows: false), Is.True);
            Assert.That(owner.IsOwnerModalInputBlocked, Is.True);
            Assert.That(openedChildren, Is.EqualTo(1));
            Assert.That(childWindow, Is.Not.Null);
            Assert.That(childWindow!.CloseOwnerModalChildOnEscape(repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);

            owner.HandleInput(coordinator =>
            {
                coordinator.SetKeyboardFocus(true);
                Assert.That(coordinator.SetKeyboardTarget(openChildButton), Is.True);
            });
            Assert.That(owner.TryHandleDefaultButtonEnter(repeat: false, characterFollows: false), Is.True,
                "Enter must reach the focused button again after the owner-modal child closes.");
            Assert.That(owner.IsOwnerModalInputBlocked, Is.True);
            Assert.That(openedChildren, Is.EqualTo(2));
            Assert.That(childWindow, Is.Not.Null);
            Assert.That(childWindow!.CloseOwnerModalChildOnEscape(repeat: false, UiKeyModifiers.None), Is.True);
        });
    }

    [Test]
    public void Hosted_authored_menu_requires_every_command_before_load_or_show()
    {
        var form = (UiForm)Activator.CreateInstance(InteractionFormFixture.Value, new object?[] { true })!;
        int nativeShows = 0;

        InvalidOperationException error = Assert.Catch<InvalidOperationException>(() =>
            RunActualForm(form, _ => Assert.Fail("An incomplete authored menu must fail before the window is shown."),
                nativeShowObserved: _ => nativeShows++))!;

        Assert.That(error.Message, Does.Contain("missing menu command handler 'edit.copy'"));
        Assert.That(ReadFixtureInt(form, "MenuCommandMapCalls"), Is.EqualTo(1));
        Assert.That(ReadFixtureInt(form, "OnLoadCalls"), Is.Zero);
        Assert.That(nativeShows, Is.Zero);
    }

    [Test]
    public void Held_content_press_retires_for_blocking_prompt_and_background_release_is_consumed()
    {
        object form = CreateOwnerFixture();
        int buttonActions = 0;
        int firstCompletions = 0;
        int nextCompletions = 0;
        string? firstAction = null;
        string? nextAction = null;
        SetFixtureAction(form, "ButtonAction", () => buttonActions++);
        var firstPrompt = new UiPromptOptions("First", [new UiPromptAction("ok", "OK")], "ok");
        var nextPrompt = new UiPromptOptions("Next", [new UiPromptAction("ok", "OK")], "ok");

        RunActualForm((UiForm)form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Button underlying = FormInstance(window).Find<Button>("button")!;
            Assert.That(window.Content.Root.TryGetLayoutBounds(underlying, out LayoutBox buttonBounds), Is.True);
            double x = buttonBounds.BorderBox.X + buttonBounds.BorderBox.Width / 2;
            double y = buttonBounds.BorderBox.Y + buttonBounds.BorderBox.Height / 2;
            var left = new MenuPointerButton(MenuPointerButtonKind.Left);
            Assert.That(window.Coordinator, Is.Not.Null);
            ControlCoordinator coordinator = window.Coordinator!;

            Assert.That(window.RouteOrdinaryPointerDown(x, y, left), Is.False);
            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            Assert.That(underlying.IsPressed, Is.True, "A real content press is held before the prompt starts.");
            Assert.That(window.TryShowPrompt(firstPrompt, action => { firstCompletions++; firstAction = action; }),
                Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(underlying.IsPressed, Is.False, "Starting the prompt retires the held content press.");
            Assert.That(window.RouteOrdinaryPointerUp(x, y, left), Is.True,
                "The old content release is consumed by the newly active blocking prompt.");
            Assert.That(buttonActions, Is.Zero);
            Assert.That(window.IsPromptInputBlocked, Is.True);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            TestingDialogPartLookup firstPart = GubbTestHost.ResolvePromptActionForTesting(window, "ok", "OK", null);
            Assert.That(firstPart.Status, Is.EqualTo("ok"));
            Assert.That(window.TryInvoke((Button)firstPart.Control!), Is.True);
            Assert.That((firstCompletions, firstAction, buttonActions), Is.EqualTo((1, "ok", 0)));

            Assert.That(window.TryShowPrompt(nextPrompt, action => { nextCompletions++; nextAction = action; }),
                Is.EqualTo(UiPromptStartResult.Started), "A fresh blocking prompt can open after the old content press retires.");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            TestingDialogPartLookup nextPart = GubbTestHost.ResolvePromptActionForTesting(window, "ok", "OK", null);
            Assert.That(nextPart.Status, Is.EqualTo("ok"));
            Assert.That(window.Content.Root.TryGetLayoutBounds((UiElement)nextPart.Control!, out LayoutBox nextActionBounds), Is.True);
            double outsideX = buttonBounds.BorderBox.X + 2;
            double outsideY = buttonBounds.BorderBox.Y + buttonBounds.BorderBox.Height / 2;
            Assert.That(buttonBounds.BorderBox.Contains(outsideX, outsideY), Is.True);
            Assert.That(nextActionBounds.BorderBox.Contains(outsideX, outsideY), Is.False,
                "The selected point is over the content button and outside the prompt action.");
            Assert.That(window.RouteOrdinaryPointerDown(outsideX, outsideY, left), Is.True);
            Assert.That(window.RouteOrdinaryPointerUp(outsideX, outsideY, left), Is.True);
            Assert.That(buttonActions, Is.Zero, "A click on the blocked content target does not invoke its action.");
            Assert.That(window.IsPromptInputBlocked, Is.True);
            Assert.That(window.TryInvoke((Button)nextPart.Control!), Is.True);
            Assert.That((nextCompletions, nextAction, buttonActions), Is.EqualTo((1, "ok", 0)));
            Assert.That(window.State, Is.EqualTo(UiWindowState.Open));
        });
    }

    [Test]
    public void Blocking_prompt_cancels_an_active_drag_as_competing_input_once()
    {
        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Button source = FormInstance(window).Find<Button>("button")!;
            Assert.That(window.Content.Root.TryGetLayoutBounds(source, out LayoutBox bounds), Is.True);
            double x = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
            double y = bounds.BorderBox.Y + bounds.BorderBox.Height / 2;
            var completions = new List<DragCompletion>();
            using IDisposable registration = window.DragDrop.RegisterSource(source, static () => new object(), completions.Add);
            Assert.That(window.Coordinator, Is.Not.Null);
            ControlCoordinator coordinator = window.Coordinator!;

            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerMoved(x + UiDragDrop.PointerThreshold + 1, y);
            Assert.That(completions, Is.Empty, "Crossing the threshold starts a live drag without completing it.");

            Assert.That(window.TryShowPrompt(
                new UiPromptOptions("Block owner", [new UiPromptAction("ok", "OK")], "ok"), _ => { }),
                Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(completions, Has.Count.EqualTo(1));
            Assert.That(completions[0], Is.EqualTo(new DragCompletion(DragCompletionKind.Cancelled,
                DragCompletionReason.CompetingInput)));
            Assert.That(window.DragDrop.HasInputOperation, Is.False, "The retired drag cannot remain active under the prompt.");

            coordinator.PointerReleased(x + 20, y);
            Assert.That(completions, Has.Count.EqualTo(1), "A later release cannot complete the cancelled drag again.");
            Assert.That(window.IsPromptInputBlocked, Is.True, "Cancelling the drag leaves the requested prompt active.");
        });
    }

    [Test]
    public void Replacing_a_menu_registration_during_a_header_press_retires_old_work_only()
    {
        int oldAction = 0;
        int successorAction = 0;
        IDisposable? successorRegistration = null;
        UiForm form = CreateInteractionFormFixture();
        SetFixtureAction(form, "FileAction", () => oldAction++);

        RunActualForm(form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiInstance form = FormInstance(window);
            Button fileHeader = form.Find<Button>("file-menu")!;
            Button editHeader = form.Find<Button>("edit-menu")!;
            Assert.That(window.Content.Root.TryGetLayoutBounds(fileHeader, out LayoutBox bounds), Is.True);
            Assert.That(bounds.BorderBox.Width, Is.GreaterThan(0));
            Assert.That(bounds.BorderBox.Height, Is.GreaterThan(0));

            IDisposable oldRegistration = (IDisposable)Field(window, "_menuBarRegistrationToken");
            long oldId = (long)Field(window, "_menuBarRegistrationId");
            Assert.That(window.Coordinator, Is.Not.Null);
            ControlCoordinator coordinator = window.Coordinator!;
            double x = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
            double y = bounds.BorderBox.Y + bounds.BorderBox.Height / 2;
            Assert.That(coordinator.PointerPressed(x, y), Is.True, "The fixture began a real accepted pointer operation before registration replacement.");
            Assert.That(fileHeader.IsPressed, Is.True, "The old registration owns a real pressed header before replacement.");

            oldRegistration.Dispose();
            successorRegistration = window.RegisterMenuBar(
            [
                new UiMenuBarEntry(fileHeader, () => [new UiMenuAction("Replacement", true, () => successorAction++)]),
                new UiMenuBarEntry(editHeader, () => [new UiMenuAction("Edit replacement", true, () => successorAction++)])
            ]);
            Assert.That((long)Field(window, "_menuBarRegistrationId"), Is.GreaterThan(oldId));
            oldRegistration.Dispose();
            Assert.That(Field(window, "_menuBarRegistrationToken"), Is.SameAs(successorRegistration),
                "Disposing the exact retired token again cannot clear its newer registration.");

            coordinator.PointerReleased(x, y);
            Assert.That(fileHeader.IsPressed, Is.False);
            Assert.That(oldAction, Is.Zero);
            Assert.That(successorAction, Is.Zero, "A release begun under the old registration cannot invoke its successor.");
            Assert.That(Field(window, "_menuBarOpenSession"), Is.Null,
                "The retired header press cannot open a stale popup after registration replacement.");

            Assert.That(window.HandleMenuBarAccess(repeat: false), Is.True);
            Assert.That(window.HandleMenuBarModeKey(MenuKeyInput.Down, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(window.RouteMenuKey(MenuKeyInput.Down, repeat: false), Is.True);
            Assert.That(window.RouteMenuKey(MenuKeyInput.Enter, repeat: false), Is.True);
            Assert.That(successorAction, Is.EqualTo(1), "A fresh menu gesture reaches the current registration's action once.");
            Assert.That(oldAction, Is.Zero);
        });

        successorRegistration?.Dispose();
    }

    [Test]
    public void Hovering_an_open_menu_header_switches_the_popup_without_invoking_actions()
    {
        int fileActions = 0;
        int editActions = 0;
        UiForm form = CreateInteractionFormFixture();
        SetFixtureAction(form, "FileAction", () => fileActions++);
        SetFixtureAction(form, "EditAction", () => editActions++);

        RunActualForm(form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiInstance instance = FormInstance(window);
            Button fileHeader = instance.Find<Button>("file-menu")!;
            Button editHeader = instance.Find<Button>("edit-menu")!;
            TextBox editor = instance.Find<TextBox>("menu-focus-editor")!;
            OpenAuthoredHeader(window);
            Assert.That(((ContextMenuSession)Field(window, "_menuBarSession")!).Target, Is.SameAs(fileHeader));
            Assert.That((fileActions, editActions), Is.EqualTo((0, 0)));

            Assert.That(window.Content.Root.TryGetLayoutBounds(editHeader, out LayoutBox editBounds), Is.True);
            double editX = editBounds.BorderBox.X + editBounds.BorderBox.Width / 2;
            double editY = editBounds.BorderBox.Y + editBounds.BorderBox.Height / 2;
            Assert.That(window.RouteOrdinaryPointerMove(editX, editY, out bool promptHandled, out bool menuHandled), Is.True);
            Assert.That(promptHandled, Is.False);
            Assert.That(menuHandled, Is.True);
            ContextMenuSession session = (ContextMenuSession)Field(window, "_menuBarSession")!;
            Assert.That(session.Target, Is.SameAs(editHeader));
            Assert.That((fileActions, editActions), Is.EqualTo((0, 0)), "Hover opens Edit without invoking its action.");

            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            TestingMenuRowPlacement placement = GetMenuActionPlacement(session, "Copy");
            double menuX = placement.HitX!.Value;
            double menuY = placement.HitY!.Value;
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Move, default, menuX, menuY), Is.True);
            ControlCoordinator popupControls = session.Controls!;
            Assert.That(popupControls.TryGetActualHitPlacement(menuX, menuY, out Control? hovered, out _, out _, out _), Is.True);
            Assert.That(hovered!.IsHovered, Is.True);

            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Leave, default, menuX, menuY), Is.True);
            Assert.That(hovered.IsHovered, Is.False);

            Assert.That(window.RouteMenuKey(MenuKeyInput.Down, repeat: false), Is.True);
            Assert.That(window.RouteMenuKey(MenuKeyInput.Enter, repeat: false), Is.True);
            Assert.That((fileActions, editActions), Is.EqualTo((0, 1)));
            Assert.That(editor.IsFocused, Is.True, "Completing Edit restores the editor that had focus before File opened.");
        });
    }

    [Test]
    public void Hosted_menu_bar_focus_navigation_preserves_editor_and_routes_actions()
    {
        int fileActions = 0;
        int editActions = 0;
        UiForm form = CreateInteractionFormFixture();
        SetFixtureAction(form, "FileAction", () => fileActions++);
        SetFixtureAction(form, "EditAction", () => editActions++);

        RunActualForm(form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiInstance instance = FormInstance(window);
            TextBox editor = instance.Find<TextBox>("menu-focus-editor")!;
            Button fileHeader = instance.Find<Button>("file-menu")!;
            Button editHeader = instance.Find<Button>("edit-menu")!;
            window.HandleInput(coordinator =>
            {
                coordinator.SetKeyboardFocus(true);
                Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
                coordinator.SetShowFocusCues(show: false);
            });
            Assert.That(editor.IsFocused, Is.True);

            Assert.That(window.HandleMenuBarAccess(repeat: true), Is.False,
                "A repeated F10-equivalent access does not enter menu mode.");
            Assert.That(window.HandleMenuBarAccess(repeat: false), Is.True);
            Assert.That(fileHeader.IsFocused, Is.True);
            Assert.That(fileHeader.IsFocusVisible, Is.True,
                "Entering menu access mode restores the keyboard navigation cue after pointer input.");
            Assert.That(window.HandleMenuBarAccess(repeat: false), Is.True,
                "F10 exits menu mode and restores the exact editor that had focus before entry.");
            Assert.That(editor.IsFocused, Is.True);

            Assert.That(window.HandleMenuBarAccess(repeat: false), Is.True);
            Assert.That(fileHeader.IsFocused, Is.True);
            Assert.That(window.HandleMenuBarModeKey(MenuKeyInput.Right, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(editHeader.IsFocused, Is.True);
            Assert.That(window.HandleMenuBarModeKey(MenuKeyInput.Right, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(fileHeader.IsFocused, Is.True, "Right wraps from the final header to the first.");
            Assert.That(window.HandleMenuBarModeKey(MenuKeyInput.Left, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(editHeader.IsFocused, Is.True, "Left wraps from the first header to the final.");
            Assert.That(window.HandleMenuBarModeKey(MenuKeyInput.Right, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(fileHeader.IsFocused, Is.True);

            editHeader.IsEnabled = false;
            Assert.That(window.HandleMenuBarModeKey(MenuKeyInput.Right, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(fileHeader.IsFocused, Is.True, "Navigation skips a disabled header when no other header is eligible.");
            editHeader.IsEnabled = true;
            Assert.That(window.HandleMenuBarModeKey(MenuKeyInput.Right, repeat: true, UiKeyModifiers.None), Is.True);
            Assert.That(fileHeader.IsFocused, Is.True, "Repeated navigation is consumed without moving focus.");
            Assert.That(window.HandleMenuBarModeKey(MenuKeyInput.Right, repeat: false, UiKeyModifiers.Control), Is.True);
            Assert.That(fileHeader.IsFocused, Is.True, "Modified navigation is consumed without moving focus.");

            Assert.That(window.HandleMenuBarModeKey(MenuKeyInput.Down, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(window.RouteMenuKey(MenuKeyInput.Space, repeat: false), Is.True,
                "Space is consumed by the open menu without invoking its selected command.");
            Assert.That((fileActions, editActions), Is.EqualTo((0, 0)));
            Assert.That(window.RouteMenuKey(MenuKeyInput.Tab, repeat: false), Is.True);
            Assert.That(window.RouteMenuKey(MenuKeyInput.Enter, repeat: false), Is.False,
                "Tab retires the open menu before native focus traversal continues.");
            Assert.That(fileHeader.IsFocused, Is.False);
            Assert.That(editHeader.IsFocused, Is.True);

            Assert.That(window.HandleMenuBarAccess(repeat: false), Is.True);
            Assert.That(fileHeader.IsFocused, Is.True);
            Assert.That(window.HandleMenuBarModeKey(MenuKeyInput.Down, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(window.RouteMenuKey(MenuKeyInput.Down, repeat: false), Is.True);
            Assert.That(window.RouteMenuKey(MenuKeyInput.Enter, repeat: false), Is.True);
            Assert.That((fileActions, editActions), Is.EqualTo((1, 0)));
            Assert.That(window.RouteMenuKey(MenuKeyInput.Enter, repeat: false), Is.False,
                "The completed action retires its menu session.");
        });
    }

    [Test]
    public void Hosted_menu_bar_popup_stays_below_the_tallest_visible_registered_header()
    {
        UiForm form = CreateInteractionFormFixture();

        RunActualForm(form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiInstance instance = FormInstance(window);
            Button fileHeader = instance.Find<Button>("file-menu")!;
            Button editHeader = instance.Find<Button>("edit-menu")!;
            editHeader.IsEnabled = false;
            editHeader.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(68));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            Assert.That(window.Coordinator, Is.Not.Null);
            ControlCoordinator coordinator = window.Coordinator!;
            Assert.That(coordinator.TryGetDisplayPlacement(fileHeader, out LogicalBounds fileBounds,
                out LogicalBounds fileClip, completedLayoutOnly: true, requireEnabled: false), Is.True);
            Assert.That(coordinator.TryGetDisplayPlacement(editHeader, out LogicalBounds editBounds,
                out LogicalBounds editClip, completedLayoutOnly: true, requireEnabled: false), Is.True);
            LogicalBounds visibleFileHeader = fileBounds.Intersect(fileClip);
            LogicalBounds visibleEditHeader = editBounds.Intersect(editClip);
            Assert.That(visibleFileHeader.Height, Is.GreaterThan(0), "File has a visible completed header placement.");
            Assert.That(visibleEditHeader.Height, Is.GreaterThan(visibleFileHeader.Height),
                "The disabled neighbouring Edit header is visibly taller than File after the same placement and clipping calculation.");

            OpenAuthoredHeader(window);
            ContextMenuSession session = (ContextMenuSession)Field(window, "_menuBarSession");
            Assert.That(session.IsOpen, Is.True);
            Assert.That(session.Target, Is.SameAs(fileHeader));
            Assert.That(session.Bounds.Y, Is.GreaterThanOrEqualTo(visibleEditHeader.Bottom),
                "A popup opened from File clears the full visible height of disabled Edit as well.");

            UiGeometrySnapshot geometry = (UiGeometrySnapshot)Field(window, "_geometry");
            Assert.That(session.Bounds.Bottom, Is.LessThanOrEqualTo(geometry.Public.ContentBounds.Bottom));
            Assert.That(session.Observe((MenuOperationContext)typeof(UiWindow)
                .GetMethod("CreateMenuOperationContext", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [MenuInvocation.Keyboard, 0d, 0d, session])!), Is.True);
            Assert.That(session.Bounds.Y, Is.GreaterThanOrEqualTo(visibleEditHeader.Bottom),
                "Completed observations preserve the opening placement until the geometry revision retires the popup.");
        });
    }

    [Test]
    public void Authored_menu_resolves_one_pruned_snapshot_and_captures_its_actions_per_opening()
    {
        object fixture = CreateResolvedInteractionFormFixture();
        int oldTarget = 0;
        int currentTarget = 0;
        int capturedTarget = currentTarget;
        int capturedInvocations = 0;
        SetProperty(fixture, "ResolverSnapshot", new Dictionary<string, UiResolvedMenuCommand>(StringComparer.Ordinal)
        {
            ["file.open"] = new(_ => { capturedInvocations++; if (currentTarget == capturedTarget) oldTarget++; }, "Save", IsChecked: true),
            ["file.hidden"] = new(null, IsPresent: false),
        });

        RunActualForm((UiForm)fixture, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That((int)ReadFixtureProperty(fixture, "ResolverCalls")!, Is.Zero,
                "Registering the menu captures the resolver but does not resolve a popup early.");
            OpenAuthoredHeader(window);
            Assert.That((int)ReadFixtureProperty(fixture, "ResolverCalls")!, Is.EqualTo(1));
            Assert.That(ReadFixtureProperty(fixture, "ResolvedRoots"), Is.EqualTo(new[] { "file-menu" }));

            var session = (ContextMenuSession)Field(window, "_menuBarSession");
            MenuAction[] actions = (MenuAction[])Field(session, "_actions");
            Assert.That(actions.Select(action => action.IsSeparator ? "<separator>" : action.Label),
                Is.EqualTo(new[] { "Save", "<separator>", "Recent" }),
                "Absent commands, their empty submenu and surplus separators are omitted from the copied projection.");
            Assert.That(actions[0].IsChecked, Is.True);
            Assert.That(actions[2].Children!.Select(action => action.Label), Is.EqualTo(new[] { "Save" }),
                "Repeated authored keys share one resolved command in the root snapshot.");

            currentTarget = 1;
            Assert.That(window.RouteMenuKey(MenuKeyInput.Enter, repeat: false), Is.True);
            window.ConsumeMenuBarEnterRelease(characterFollows: false);
            Assert.That(capturedInvocations, Is.EqualTo(1), "The action captured for this opening was invoked.");
            Assert.That(oldTarget, Is.Zero, "The captured action does not look up a replacement target when invoked.");

            SetProperty(fixture, "ResolverSnapshot", new Dictionary<string, UiResolvedMenuCommand>(StringComparer.Ordinal)
            {
                ["file.open"] = new(_ => oldTarget += 10, "Open again"),
                ["file.hidden"] = new(null, IsPresent: false),
            });
            OpenAuthoredHeader(window);
            Assert.That((int)ReadFixtureProperty(fixture, "ResolverCalls")!, Is.EqualTo(2));
            Assert.That(((MenuAction[])Field(Field(window, "_menuBarSession"), "_actions"))[0].Label,
                Is.EqualTo("Open again"), "Reopening resolves a fresh presentation snapshot.");
            Assert.That(window.RouteMenuKey(MenuKeyInput.Enter, repeat: false), Is.True);
            window.ConsumeMenuBarEnterRelease(characterFollows: false);
            Assert.That(oldTarget, Is.EqualTo(10));
        });
    }

    [Test]
    public void Authored_menu_resolver_null_uses_the_legacy_map_and_invalid_root_keys_are_rejected()
    {
        object fixture = CreateResolvedInteractionFormFixture();
        SetProperty(fixture, "ReturnNullResolverSnapshot", true);
        int legacyActions = 0;
        SetFixtureAction((UiForm)fixture, "FileAction", () => legacyActions++);

        RunActualForm((UiForm)fixture, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            OpenAuthoredHeader(window);
            Assert.That((int)ReadFixtureProperty(fixture, "ResolverCalls")!, Is.EqualTo(1));
            Assert.That(window.RouteMenuKey(MenuKeyInput.Enter, repeat: false), Is.True);
            Assert.That(legacyActions, Is.EqualTo(1), "A null opening result uses the copied legacy command map.");
        });

        object invalidFixture = CreateResolvedInteractionFormFixture();
        SetProperty(invalidFixture, "ResolverSnapshot", new Dictionary<string, UiResolvedMenuCommand>(StringComparer.Ordinal)
        {
            ["file.open"] = new(_ => { }),
            ["file.hidden"] = new(null, IsPresent: false),
            ["edit.copy"] = new(_ => { }),
        });
        Exception? failure = Assert.Catch<Exception>(() => RunActualForm((UiForm)invalidFixture, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            OpenAuthoredHeader(window);
        }));
        Assert.That(failure, Is.Not.Null);
        Assert.That(failure!.ToString(), Does.Contain("outside root 'file-menu'"));

        failure = OpenResolverSnapshot(new Dictionary<string, UiResolvedMenuCommand>(StringComparer.Ordinal)
        {
            ["file.open"] = new(_ => { }),
        });
        Assert.That(failure!.ToString(), Does.Contain("did not resolve authored menu command 'file.hidden'"));

        failure = OpenResolverSnapshot(new Dictionary<string, UiResolvedMenuCommand>(StringComparer.Ordinal)
        {
            ["file.open"] = new(null, IsEnabled: false),
            ["file.hidden"] = new(null, IsPresent: false),
        });
        Assert.That(failure!.ToString(), Does.Contain("without an action"),
            "A disabled but present command still needs an invocation target.");

        failure = OpenResolverSnapshot(new Dictionary<string, UiResolvedMenuCommand>(StringComparer.Ordinal)
        {
            ["file.open"] = new(_ => { }),
            ["file.hidden"] = new(null, Caption: "bad\ncaption", IsPresent: false),
        });
        Assert.That(failure!.ToString(), Does.Contain("invalid caption"),
            "Caption validation runs before an absent item is pruned.");
    }

    [Test]
    public void Authored_menu_resolver_focus_change_cancels_the_opening()
    {
        object fixture = CreateResolvedInteractionFormFixture();
        SetProperty(fixture, "ResolverSnapshot", new Dictionary<string, UiResolvedMenuCommand>(StringComparer.Ordinal)
        {
            ["file.open"] = new(_ => { }),
            ["file.hidden"] = new(null, IsPresent: false),
        });

        RunActualForm((UiForm)fixture, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            SetProperty(fixture, "ResolverAction", (Action<UiWindow>)(currentWindow => currentWindow.HandleInput(coordinator =>
            {
                coordinator.SetKeyboardFocus(true);
                Assert.That(coordinator.SetKeyboardTarget(FormInstance(currentWindow).Find<Button>("outside-target")!), Is.True);
            })));

            OpenAuthoredHeader(window);
            Assert.That((int)ReadFixtureProperty(fixture, "ResolverCalls")!, Is.EqualTo(1));
            Assert.That(((ContextMenuSession)Field(window, "_menuBarSession")).IsOpen, Is.False,
                "The resolver's focus change invalidates that opening before its popup is shown.");
            Assert.That(FormInstance(window).Find<Button>("outside-target")!.IsFocused, Is.True);
        });
    }

    [Test]
    public void Authored_menu_resolver_cannot_retire_a_callback_created_registration_successor()
    {
        object fixture = CreateResolvedInteractionFormFixture();
        SetProperty(fixture, "ResolverSnapshot", new Dictionary<string, UiResolvedMenuCommand>(StringComparer.Ordinal)
        {
            ["file.open"] = new(_ => { }),
            ["file.hidden"] = new(null, IsPresent: false),
        });
        IDisposable? successor = null;

        try
        {
            RunActualForm((UiForm)fixture, window =>
            {
                Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                SetProperty(fixture, "ResolverAction", (Action<UiWindow>)(currentWindow =>
                {
                    ((IDisposable)Field(currentWindow, "_menuBarRegistrationToken")).Dispose();
                    UiInstance form = FormInstance(currentWindow);
                    successor = currentWindow.RegisterMenuBar(
                    [
                        new UiMenuBarEntry(form.Find<Button>("file-menu")!, () => [new UiMenuAction("Successor", true, static () => { })]),
                        new UiMenuBarEntry(form.Find<Button>("edit-menu")!, () => [new UiMenuAction("Edit successor", true, static () => { })])
                    ]);
                    SetProperty(fixture, "ResolverAction", null!);
                }));

                OpenAuthoredHeader(window);
                Assert.That(Field(window, "_menuBarRegistrationToken"), Is.SameAs(successor));
                Assert.That((Field(window, "_menuBarSession") as ContextMenuSession)?.IsOpen != true, Is.True,
                    "The opening that replaced its registration cannot open or retire the successor's menu.");

                OpenAuthoredHeader(window);
                Assert.That(((ContextMenuSession)Field(window, "_menuBarSession")).IsOpen, Is.True,
                    "A fresh gesture opens the current registration after the old opening unwinds.");
                Assert.That(window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
            });
        }
        finally { successor?.Dispose(); }
    }

    private static Exception? OpenResolverSnapshot(IReadOnlyDictionary<string, UiResolvedMenuCommand> snapshot)
    {
        object fixture = CreateResolvedInteractionFormFixture();
        SetProperty(fixture, "ResolverSnapshot", snapshot);
        return Assert.Catch<Exception>(() => RunActualForm((UiForm)fixture, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            OpenAuthoredHeader(window);
        }));
    }

    [Test]
    public void Hosted_menu_reopens_below_headers_after_height_changes_and_switches_compact_header()
    {
        int fileActions = 0;
        UiForm form = CreateInteractionFormFixture();
        SetFixtureAction(form, "FileAction", () => fileActions++);

        RunActualForm(form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiInstance instance = FormInstance(window);
            Button fileHeader = instance.Find<Button>("file-menu")!;
            Button editHeader = instance.Find<Button>("edit-menu")!;
            TextBox editor = instance.Find<TextBox>("menu-focus-editor")!;

            OpenAuthoredHeader(window);
            AssertMenuPlacement(window, fileHeader, editHeader, fileHeader, "initial compact size");
            Assert.That(window.RouteMenuKey(MenuKeyInput.Right, repeat: false), Is.True);
            AssertMenuPlacement(window, fileHeader, editHeader, editHeader, "initial compact size after switching to Edit");
            Assert.That(window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
            Assert.That(editor.IsFocused, Is.True);

            ResizeHostedTestWindow(window, 520, 340);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            OpenAuthoredHeader(window);
            AssertMenuPlacement(window, fileHeader, editHeader, fileHeader, "enlarged size");
            Assert.That(window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
            Assert.That(editor.IsFocused, Is.True);

            ResizeHostedTestWindow(window, 320, 200);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            OpenAuthoredHeader(window);
            AssertMenuPlacement(window, fileHeader, editHeader, fileHeader, "restored compact size");
            Assert.That(window.RouteMenuKey(MenuKeyInput.Down, repeat: false), Is.True);
            Assert.That(window.RouteMenuKey(MenuKeyInput.Enter, repeat: false), Is.True);
            Assert.That(fileActions, Is.EqualTo(1));
            Assert.That(editor.IsFocused, Is.True);
        });
    }

    private static void AssertMenuPlacement(UiWindow window, Button fileHeader, Button editHeader,
        Button expectedHeader, string stage)
    {
        Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(window.Coordinator, Is.Not.Null);
        ControlCoordinator coordinator = window.Coordinator!;
        Assert.That(coordinator.TryGetDisplayPlacement(fileHeader, out LogicalBounds fileBounds,
            out LogicalBounds fileClip, completedLayoutOnly: true), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(editHeader, out LogicalBounds editBounds,
            out LogicalBounds editClip, completedLayoutOnly: true), Is.True);
        LogicalBounds visibleFile = fileBounds.Intersect(fileClip);
        LogicalBounds visibleEdit = editBounds.Intersect(editClip);
        Assert.That(visibleFile.Height, Is.GreaterThan(0), $"File remains visible at {stage}.");
        Assert.That(visibleEdit.Height, Is.GreaterThan(0), $"Edit remains visible at {stage}.");

        ContextMenuSession session = (ContextMenuSession)Field(window, "_menuBarSession");
        Assert.That(session.IsOpen, Is.True, $"A menu stays open at {stage}.");
        Assert.That(session.Target, Is.SameAs(expectedHeader));
        Assert.That(session.Bounds.Y, Is.GreaterThanOrEqualTo(Math.Max(visibleFile.Bottom, visibleEdit.Bottom)),
            $"The popup clears both visible headers at {stage}.");
        UiGeometrySnapshot geometry = (UiGeometrySnapshot)Field(window, "_geometry");
        Assert.That(session.Bounds.Bottom, Is.LessThanOrEqualTo(geometry.Public.ContentBounds.Bottom),
            $"The popup remains inside the content viewport at {stage}.");
    }

    private static void OpenAuthoredHeader(UiWindow window)
    {
        TextBox editor = FormInstance(window).Find<TextBox>("menu-focus-editor")!;
        window.HandleInput(coordinator =>
        {
            coordinator.SetKeyboardFocus(true);
            Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        });
        Assert.That(window.HandleMenuBarAccess(repeat: false), Is.True);
        Assert.That(window.HandleMenuBarModeKey(MenuKeyInput.Down, repeat: false, UiKeyModifiers.None), Is.True);
    }

    [Test]
    public void Middle_click_on_owned_combo_button_reports_the_public_owner_identity()
    {
        UiElement? reported = null;
        int eventCount = 0;
        RunActualForm((UiForm)Activator.CreateInstance(HostedFormFixture.Value, "middle", null, null, null, null)!, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            ComboBox owner = FormInstance(window).Find<ComboBox>("owner-combo")!;
            Button arrow = owner.Arrow;
            Assert.That(window.Content.Root.TryGetLayoutBounds(arrow, out LayoutBox bounds), Is.True);
            Assert.That(bounds.BorderBox.Width, Is.GreaterThan(0));
            Assert.That(bounds.BorderBox.Height, Is.GreaterThan(0));
            window.MiddleClick += (_, args) => { eventCount++; reported = args.Element; };

            double x = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
            double y = bounds.BorderBox.Y + bounds.BorderBox.Height / 2;
            window.MiddleClickPointerPressed(x, y);
            window.MiddleClickPointerReleased(x, y);

            Assert.That(eventCount, Is.EqualTo(1));
            Assert.That(reported, Is.SameAs(owner), "The generated arrow button resolves to its live public ComboBox owner.");
        });
        Assert.That(eventCount, Is.EqualTo(1));
    }

    [Test]
    public void Middle_click_on_an_internal_editor_reports_its_composite_and_respects_autoscroll_exclusion()
    {
        UiElement? reported = null;
        int eventCount = 0;
        RunActualForm((UiForm)Activator.CreateInstance(HostedFormFixture.Value, "middle", null, null, null, null)!, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            ComboBox owner = FormInstance(window).Find<ComboBox>("owner-combo")!;
            TextBox editor = owner.Editor;
            editor.Text = new string('w', 200);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.Content.Root.TryGetLayoutBounds(editor, out LayoutBox bounds), Is.True);
            Assert.That(editor.AutoScrollMaximumHorizontalOffset(bounds.ContentBox), Is.GreaterThan(0),
                "The ComboBox editor has real horizontal overflow for the middle-click exclusion check.");
            window.MiddleClick += (_, args) => { eventCount++; reported = args.Element; };

            double x = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
            double y = bounds.BorderBox.Y + bounds.BorderBox.Height / 2;
            window.MiddleClickPointerPressed(x, y);
            window.MiddleClickPointerReleased(x, y);

            Assert.That(eventCount, Is.EqualTo(1));
            Assert.That(reported, Is.SameAs(owner), "The Composite control remains the public owner of its editor.");
            Assert.That(Field(window, "_middleClickTextAutoScroll"), Is.Null,
                "ComboBox excludes its embedded editor from built-in middle-click autoscroll.");
        }, prepareTextGeometry: true);
    }

    [TestCase(0, 0)]
    [TestCase(1400, -1300)]
    public void Middle_click_on_a_private_derived_text_editor_keeps_application_first_refusal(
        double marginTop, double translateY)
    {
        UiElement? reported = null;
        bool handled = true;
        RunActualForm((UiForm)Activator.CreateInstance(HostedFormFixture.Value, "middle-private-editor", null, null, null, null)!, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            var editor = new PrivateDerivedTextEditor { Text = string.Join('\n', Enumerable.Repeat("scrollable line", 40)) };
            SetMenuFixtureSize(editor, 260, 56);
            editor.LocalStyle.Set(LayoutProperties.MarginTop, marginTop);
            editor.LocalStyle.Set(StyleProperties.Transform, new TransformList(
                TransformOperation.Translate(TransformLength.Pixels(0), TransformLength.Pixels(translateY))));
            FormInstance(window).InsertChild(0, editor);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.Content.Root.TryGetLayoutBounds(editor, out LayoutBox bounds), Is.True);
            window.MiddleClick += (_, args) => { reported = args.Element; args.Handled = handled; };

            double x = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
            double y = bounds.BorderBox.Y + bounds.BorderBox.Height / 2 + translateY;
            window.MiddleClickPointerPressed(x, y);
            window.MiddleClickPointerReleased(x, y);
            Assert.That(reported, Is.SameAs(editor), "The internal derived editor itself owns its middle-click event.");
            Assert.That(Field(window, "_middleClickTextAutoScroll"), Is.Null,
                "The app's handled event prevents the built-in scroll gesture.");

            handled = false;
            window.MiddleClickPointerPressed(x, y);
            window.MiddleClickPointerReleased(x, y);
            Assert.That(Field(window, "_middleClickTextAutoScroll"), Is.Not.Null,
                "The unhandled event falls through to the derived editor's built-in scroll gesture.");
            window.MiddleClickPointerMoved(1000, 1000);
            Assert.That(Field(window, "_middleClickTextAutoScroll"), Is.Null,
                "Leaving the content ends the derived editor gesture.");
        }, prepareTextGeometry: true);
    }

    [Test]
    public void Clipboard_read_request_cancels_its_predecessor_and_ignores_its_late_result()
    {
        Task<ClipboardReadResult>? first = null;
        Task<ClipboardReadResult>? second = null;
        Task<ClipboardReadResult>? retired = null;
        ClipboardTestNativeWindow? native = null;
        RunActualForm((UiForm)CreateOwnerFixture(), (window, _) =>
        {
            native = window.GetOpenNativeWindow<ClipboardTestNativeWindow>();
            first = window.ReadClipboardTextAsync(default).AsTask();
            second = window.ReadClipboardTextAsync(default).AsTask();
            Assert.That(first.IsCompleted, Is.True);
            Assert.That(first.Result.Status, Is.EqualTo(ClipboardStatus.Cancelled));
            Assert.That(native.ClipboardReadCount, Is.EqualTo(2));
            Assert.That(native.ClipboardCancelCount, Is.EqualTo(1));

            native.CompleteClipboardRead(0, new(ClipboardStatus.Success, "stale"));
            Assert.That(first.Result.Status, Is.EqualTo(ClipboardStatus.Cancelled));
            native.CompleteClipboardRead(1, new(ClipboardStatus.Success, "current"));
            Assert.That(second.IsCompleted, Is.True);
            Assert.That(second.Result, Is.EqualTo(new ClipboardReadResult(ClipboardStatus.Success, "current")));

            using var cancellation = new CancellationTokenSource();
            Task<ClipboardReadResult> cancelled = window.ReadClipboardTextAsync(cancellation.Token).AsTask();
            cancellation.Cancel();
            Assert.That(cancelled.Result.Status, Is.EqualTo(ClipboardStatus.Cancelled));
            Assert.That(native.ClipboardCancelCount, Is.EqualTo(2));
            native.CompleteClipboardRead(2, new(ClipboardStatus.Success, "late"));
            Assert.That(cancelled.Result.Status, Is.EqualTo(ClipboardStatus.Cancelled));

            retired = window.ReadClipboardTextAsync(default).AsTask();
        }, clipboardNative: true);
        Assert.That(native, Is.Not.Null);
        Assert.That(first!.Result.Status, Is.EqualTo(ClipboardStatus.Cancelled));
        Assert.That(second!.Result.Text, Is.EqualTo("current"));
        Assert.That(retired!.Result.Status, Is.EqualTo(ClipboardStatus.Cancelled),
            "Closing the owning window completes its active clipboard request.");
    }

    [Test]
    public void File_drop_registration_rechecks_its_current_owner_before_delivering()
    {
        int calls = 0;
        IReadOnlyList<string>? received = null;
        FileDropTestNativeWindow? native = null;
        IDisposable? registration = null;
        RunActualForm((UiForm)CreateOwnerFixture(), (window, _) =>
        {
            native = window.GetOpenNativeWindow<FileDropTestNativeWindow>();
            registration = window.RegisterFileDrop(paths => { calls++; received = paths; });
            Action<IReadOnlyList<string>, double, double> capturedDelivery = native.CaptureDelivery();
            IReadOnlyList<string> paths = Array.AsReadOnly(new[] { "C:\\files\\one.txt", "C:\\files\\two.txt" });

            Assert.That(native.Offer(paths, 40, 40), Is.True);
            Assert.That((calls, received), Is.EqualTo((1, paths)));
            registration.Dispose();
            Assert.That(native.Offer(paths, 40, 40), Is.False,
                "A retired registration no longer accepts new drops.");
            capturedDelivery(paths, 40, 40);
            Assert.That(calls, Is.EqualTo(1),
                "A callback captured before disposal cannot deliver after its registration stops owning the window.");
        }, fileDropNative: true);
        registration?.Dispose();
        Assert.That(calls, Is.EqualTo(1));
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    public void File_drop_native_subscription_remains_until_the_last_target_or_fallback_is_removed(
        bool registerElementFirst, bool removeTargetFirst)
    {
        int targetCalls = 0;
        int fallbackCalls = 0;
        FileDropTestNativeWindow? native = null;
        RunActualForm((UiForm)CreateOwnerFixture(), (window, _) =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Button target = FormInstance(window).Find<Button>("button")!;
            native = window.GetOpenNativeWindow<FileDropTestNativeWindow>();
            Assert.That(window.Content.Root.TryGetLayoutBounds(target, out LayoutBox bounds), Is.True);
            double x = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
            double y = bounds.BorderBox.Y + bounds.BorderBox.Height / 2;

            IDisposable? targetRegistration = null;
            IDisposable? fallbackRegistration = null;
            if (registerElementFirst)
                targetRegistration = window.RegisterFileDrop(target, _ => targetCalls++);
            fallbackRegistration = window.RegisterFileDrop(_ => fallbackCalls++);
            if (!registerElementFirst)
                targetRegistration = window.RegisterFileDrop(target, _ => targetCalls++);
            Assert.That(native.FileDropInstallAttempts, Is.EqualTo(1),
                "The first registration installs the native handler; the second reuses it.");
            Assert.That(native.FileDropDisconnectCount, Is.Zero);

            Assert.That(native.Offer(Array.Empty<string>(), x, y), Is.True);
            Assert.That((targetCalls, fallbackCalls), Is.EqualTo((1, 0)),
                "The element remains the most specific recipient in either registration order.");

            if (removeTargetFirst)
            {
                targetRegistration!.Dispose();
                Assert.That(native.Offer(Array.Empty<string>(), x, y), Is.True);
                Assert.That((targetCalls, fallbackCalls), Is.EqualTo((1, 1)),
                    "Removing the element leaves the window fallback connected.");
                Assert.That(native.FileDropDisconnectCount, Is.Zero);
                fallbackRegistration!.Dispose();
            }
            else
            {
                fallbackRegistration!.Dispose();
                Assert.That(native.Offer(Array.Empty<string>(), x, y), Is.True);
                Assert.That((targetCalls, fallbackCalls), Is.EqualTo((2, 0)),
                    "Removing the window fallback leaves the element registration connected.");
                Assert.That(native.FileDropDisconnectCount, Is.Zero);
                targetRegistration!.Dispose();
            }

            Assert.That(native.FileDropDisconnectCount, Is.EqualTo(1),
                "The last token disconnects the one native handler.");
            Assert.That(native.Offer(Array.Empty<string>(), x, y), Is.False,
                "Removing the last token disconnects native delivery.");
        }, fileDropNative: true);
        Assert.That(native, Is.Not.Null);
    }

    [Test]
    public void File_drop_installation_failure_leaves_no_target_and_a_later_registration_installs_once()
    {
        int calls = 0;
        FileDropTestNativeWindow? native = null;
        RunActualForm((UiForm)CreateOwnerFixture(), (window, _) =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Button target = FormInstance(window).Find<Button>("button")!;
            native = window.GetOpenNativeWindow<FileDropTestNativeWindow>();
            Assert.That(window.Content.Root.TryGetLayoutBounds(target, out LayoutBox bounds), Is.True);
            double x = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
            double y = bounds.BorderBox.Y + bounds.BorderBox.Height / 2;

            native.FailNextFileDropInstall = true;
            Assert.Throws<InvalidOperationException>(() => window.RegisterFileDrop(target, _ => calls++));
            Assert.That(native.FileDropInstallAttempts, Is.EqualTo(1));
            Assert.That(native.FileDropDisconnectCount, Is.EqualTo(1),
                "The failed native installation is asked to clear any partial handler.");
            Assert.That(native.Offer(Array.Empty<string>(), x, y), Is.False,
                "A failed installation leaves no registration able to receive a drop.");

            using IDisposable retry = window.RegisterFileDrop(target, _ => calls++);
            Assert.That(native.FileDropInstallAttempts, Is.EqualTo(2));
            Assert.That(native.Offer(Array.Empty<string>(), x, y), Is.True);
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(native.Offer(Array.Empty<string>(), x, y), Is.True);
            Assert.That(calls, Is.EqualTo(2), "One native offer invokes the registered callback once.");
        }, fileDropNative: true);
        Assert.That(native, Is.Not.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void File_drop_prefers_registered_content_and_uses_window_fallback_only_on_a_miss(bool translateTarget)
    {
        int targetCalls = 0;
        int rootCalls = 0;
        int fallbackCalls = 0;
        FileDropTestNativeWindow? native = null;
        RunActualForm((UiForm)CreateOwnerFixture(), (window, runCount) =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            native = window.GetOpenNativeWindow<FileDropTestNativeWindow>();
            Button target = FormInstance(window).Find<Button>("button")!;
            if (translateTarget)
                target.LocalStyle.Set(StyleProperties.Transform, new TransformList(
                    TransformOperation.Translate(TransformLength.Pixels(0), TransformLength.Pixels(12))));
            target.IsEnabled = false;
            using IDisposable fallback = window.RegisterFileDrop(_ => fallbackCalls++);
            IDisposable targetRegistration = window.RegisterFileDrop(target, _ => targetCalls++);
            target.IsEnabled = true;
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.Content.Root.TryGetLayoutBounds(target, out LayoutBox targetBounds), Is.True);
            IReadOnlyList<string> paths = Array.AsReadOnly(new[] { "C:\\files\\one.txt", "C:\\files\\two.txt" });

            double targetX = targetBounds.BorderBox.X + targetBounds.BorderBox.Width / 2;
            double targetY = targetBounds.BorderBox.Bottom - 2 + (translateTarget ? 12 : 0);
            Assert.That(native.Offer(paths, targetX, targetY), Is.True);
            Assert.That((targetCalls, fallbackCalls), Is.EqualTo((1, 0)),
                "A matching element owns the drop and cannot fall through to the window callback.");

            LogicalBounds content = window.Geometry!.ContentBounds;
            double missX = double.NaN;
            double missY = double.NaN;
            for (double y = content.Y + 1; y < content.Bottom && !double.IsFinite(missX); y += 8)
            for (double x = content.X + 1; x < content.Right; x += 8)
                if (window.Coordinator!.TryResolveDragElement(x, y, out UiElement? hit, out _, out _) &&
                    hit is not null && !ReferenceEquals(hit, target))
                {
                    missX = x;
                    missY = y;
                    break;
                }
            Assert.That(double.IsFinite(missX), Is.True, "The fixture has a content hit outside the registered Button.");
            Assert.That(native.Offer(paths, missX, missY), Is.True);
            Assert.That((targetCalls, fallbackCalls), Is.EqualTo((1, 1)),
                "Only a point with no registered element on its hit path uses the window callback.");

            targetRegistration.Dispose();
            using IDisposable rootRegistration = window.RegisterFileDrop(window.Content.Root, _ => rootCalls++);
            Assert.That(native.Offer(paths, missX, missY), Is.True);
            Assert.That((targetCalls, rootCalls, fallbackCalls), Is.EqualTo((1, 1, 1)),
                "The root registration receives a content hit outside the more-specific target instead of falling through to the window callback.");
        }, fileDropNative: true);
        Assert.That(native, Is.Not.Null);
    }

    [Test]
    public void File_drop_uses_the_deepest_target_and_does_not_fall_back_when_it_retires_and_throws()
    {
        int deepestCalls = 0;
        int parentCalls = 0;
        int fallbackCalls = 0;
        IReadOnlyList<string>? parentPaths = null;
        RunActualForm((UiForm)CreateOwnerFixture(), (window, _) =>
        {
            var parent = new ScrollPanel(80);
            parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            parent.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
            parent.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(140));
            parent.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(20));
            parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
            parent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));

            var deepest = new Button("Drop here");
            deepest.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            deepest.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
            deepest.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            parent.Content.AddChild(deepest);
            window.Content.Root.AddChild(parent);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            FileDropTestNativeWindow native = window.GetOpenNativeWindow<FileDropTestNativeWindow>();
            using IDisposable fallback = window.RegisterFileDrop(_ => fallbackCalls++);
            using IDisposable parentRegistration = window.RegisterFileDrop(parent, paths =>
            {
                parentCalls++;
                parentPaths = paths;
            });
            IDisposable? deepestRegistration = null;
            deepestRegistration = window.RegisterFileDrop(deepest, _ =>
            {
                deepestCalls++;
                deepestRegistration!.Dispose();
                throw new InvalidOperationException("The chosen target stopped during delivery.");
            });

            Assert.That(window.Content.Root.TryGetLayoutBounds(deepest, out LayoutBox bounds), Is.True);
            IReadOnlyList<string> paths = Array.AsReadOnly(new[]
                { "C:\\files\\second.txt", "C:\\files\\first.txt", "C:\\files\\second.txt" });
            double x = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
            double y = bounds.BorderBox.Y + bounds.BorderBox.Height / 2;

            Assert.Throws<InvalidOperationException>(() => native.Offer(paths, x, y));
            Assert.That((deepestCalls, parentCalls, fallbackCalls), Is.EqualTo((1, 0, 0)),
                "The deepest target owns one delivery; removing it and throwing cannot invoke its parent or the window fallback.");

            Assert.That(native.Offer(paths, x, y), Is.True);
            Assert.That((deepestCalls, parentCalls, fallbackCalls), Is.EqualTo((1, 1, 0)),
                "A later drop selects the still-registered parent after the deeper token is retired.");
            Assert.That(parentPaths, Is.Not.Null);
            Assert.That(parentPaths!.ToArray(), Is.EqualTo(paths),
                "The path order and duplicate entries reach the selected parent unchanged.");
        }, fileDropNative: true);
    }

    [Test]
    public void Context_menu_unrelated_right_release_preserves_left_press_until_matching_release()
    {
        object form = CreateOwnerFixture();
        int menuActions = 0;
        int buttonActions = 0;
        SetFixtureAction(form, "ButtonAction", () => buttonActions++);
        RunActualForm((UiForm)form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Button anchor = FormInstance(window).Find<Button>("button")!;
            Assert.That(window.Content.Root.TryGetLayoutBounds(anchor, out LayoutBox bounds), Is.True);
            using IDisposable registration = window.RegisterContextMenu(anchor,
                () => [new UiMenuAction("Run", true, () => menuActions++)]);
            TestNativeWindow native = window.GetOpenNativeWindow<TestNativeWindow>();
            Assert.That(window.TryOpenContextMenu(false, bounds.BorderBox.X + 4, bounds.BorderBox.Y + 4), Is.True);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted),
                "The normal paint publishes the opened menu's row placements before pointer routing.");

            ContextMenuSession session = OpenMenuSession(window);
            Assert.That(session.Target, Is.SameAs(anchor));
            TestingMenuRowPlacement placement = GetMenuActionPlacement(session, "Run");
            double hitX = placement.HitX!.Value;
            double hitY = placement.HitY!.Value;
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Press,
                new MenuPointerButton(MenuPointerButtonKind.Left), hitX, hitY), Is.True);
            var left = new MenuPointerButton(MenuPointerButtonKind.Left);
            var right = new MenuPointerButton(MenuPointerButtonKind.Right);
            Assert.That(window.HasOwnedMenuPointerRelease(left), Is.True);

            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release,
                right, hitX, hitY), Is.True);
            Assert.That(menuActions, Is.Zero);
            Assert.That(native.EndMenuNativeOwnershipCount, Is.Zero);
            Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, true }));
            Assert.That(window.HasOwnedMenuPointerRelease(left), Is.True,
                "The unrelated right release must leave the left popup press and its capture owned.");

            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release,
                left, hitX, hitY), Is.True);
            Assert.That(menuActions, Is.EqualTo(1));
            Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, true }));
            Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1));
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, left, hitX, hitY), Is.False);
            Assert.That(menuActions, Is.EqualTo(1));
            Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1));
            Assert.That(window.TryInvoke(anchor), Is.True);
            Assert.That(buttonActions, Is.EqualTo(1));
            Close(window);
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));
        });
    }

    [TestCase("button")]
    [TestCase("editor")]
    public void Context_menu_sibling_targets_invoke_only_their_exact_provider(string selectedTarget)
    {
        int buttonProviderCalls = 0;
        int editorProviderCalls = 0;
        int buttonActions = 0;
        int editorActions = 0;
        RunActualForm(CreateInteractionFormFixture(), window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiInstance instance = FormInstance(window);
            Button button = instance.Find<Button>("underlying-action")!;
            TextBox editor = instance.Find<TextBox>("menu-focus-editor")!;
            using IDisposable buttonRegistration = window.RegisterContextMenu(button, () =>
            {
                buttonProviderCalls++;
                return [new UiMenuAction("Button action", true, () => buttonActions++)];
            });
            using IDisposable editorRegistration = window.RegisterContextMenu(editor, () =>
            {
                editorProviderCalls++;
                return [new UiMenuAction("Editor action", true, () => editorActions++)];
            });

            Control selected = selectedTarget switch
            {
                "button" => button,
                "editor" => editor,
                _ => throw new ArgumentOutOfRangeException(nameof(selectedTarget))
            };
            Assert.Throws<InvalidOperationException>(() => window.RegisterContextMenu(selected,
                static () => [new UiMenuAction("Duplicate", true, static () => { })]));

            ContextMenuSession session = OpenSiblingContextMenu(window, selected);
            Assert.That(session.Target, Is.SameAs(selected));
            Assert.That((buttonProviderCalls, editorProviderCalls), Is.EqualTo(selectedTarget == "button"
                ? (1, 0) : (0, 1)));
            string actionLabel = selectedTarget == "button" ? "Button action" : "Editor action";
            TestingMenuRowPlacement placement = GetMenuActionPlacement(session, actionLabel);
            var left = new MenuPointerButton(MenuPointerButtonKind.Left);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Press, left,
                placement.HitX!.Value, placement.HitY!.Value), Is.True);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, left,
                placement.HitX.Value, placement.HitY.Value), Is.True);
            Assert.That((buttonActions, editorActions), Is.EqualTo(selectedTarget == "button"
                ? (1, 0) : (0, 1)));
            Assert.That(session.IsOpen, Is.False);
        });
    }

    [TestCase("button")]
    [TestCase("editor")]
    public void Keyboard_context_menu_uses_the_exact_focused_sibling_registration(string selectedTarget)
    {
        int buttonProviderCalls = 0;
        int editorProviderCalls = 0;
        int buttonActions = 0;
        int editorActions = 0;
        RunActualForm(CreateInteractionFormFixture(), window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiInstance instance = FormInstance(window);
            Button button = instance.Find<Button>("underlying-action")!;
            TextBox editor = instance.Find<TextBox>("menu-focus-editor")!;
            using IDisposable buttonRegistration = window.RegisterContextMenu(button, () =>
            {
                buttonProviderCalls++;
                return [new UiMenuAction("Button action", true, () => buttonActions++)];
            });
            using IDisposable editorRegistration = window.RegisterContextMenu(editor, () =>
            {
                editorProviderCalls++;
                return [new UiMenuAction("Editor action", true, () => editorActions++)];
            });
            Control focused = selectedTarget switch
            {
                "button" => button,
                "editor" => editor,
                _ => throw new ArgumentOutOfRangeException(nameof(selectedTarget))
            };

            window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
            Assert.That(window.TryFocus(focused), Is.True);
            Assert.That(focused.IsFocused, Is.True);
            Assert.That(window.TryOpenContextMenu(keyboard: true, x: 0, y: 0), Is.True);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            ContextMenuSession session = OpenMenuSession(window);
            Assert.That(session.Target, Is.SameAs(focused));
            Assert.That(session.HasConsumedReleases, Is.False,
                "Keyboard opening does not create the pointer-opened right-release debt.");
            TestNativeWindow native = window.GetOpenNativeWindow<TestNativeWindow>();
            Assert.That(native.MenuPointerCaptureChanges, Is.Empty,
                "Keyboard opening does not acquire pointer capture.");
            Assert.That((buttonProviderCalls, editorProviderCalls), Is.EqualTo(selectedTarget == "button"
                ? (1, 0) : (0, 1)));

            string actionLabel = selectedTarget == "button" ? "Button action" : "Editor action";
            TestingMenuRowPlacement placement = GetMenuActionPlacement(session, actionLabel);
            var left = new MenuPointerButton(MenuPointerButtonKind.Left);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Press, left,
                placement.HitX!.Value, placement.HitY!.Value), Is.True);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, left,
                placement.HitX.Value, placement.HitY.Value), Is.True);
            Assert.That((buttonActions, editorActions), Is.EqualTo(selectedTarget == "button"
                ? (1, 0) : (0, 1)));
        });
    }

    [Test]
    public void Context_menu_registration_disposal_is_scoped_to_its_exact_target()
    {
        int buttonActions = 0;
        int editorActions = 0;
        RunActualForm(CreateInteractionFormFixture(), window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiInstance instance = FormInstance(window);
            Button button = instance.Find<Button>("underlying-action")!;
            TextBox editor = instance.Find<TextBox>("menu-focus-editor")!;
            IDisposable buttonRegistration = window.RegisterContextMenu(button,
                () => [new UiMenuAction("Button action", true, () => buttonActions++)]);
            IDisposable editorRegistration = window.RegisterContextMenu(editor,
                () => [new UiMenuAction("Editor action", true, () => editorActions++)]);

            ContextMenuSession buttonSession = OpenSiblingContextMenu(window, button);
            editorRegistration.Dispose();
            Assert.That(buttonSession.IsOpen, Is.True,
                "Removing the sibling registration leaves the active button menu open.");
            TestingMenuRowPlacement buttonPlacement = GetMenuActionPlacement(buttonSession, "Button action");
            var left = new MenuPointerButton(MenuPointerButtonKind.Left);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Press, left,
                buttonPlacement.HitX!.Value, buttonPlacement.HitY!.Value), Is.True);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, left,
                buttonPlacement.HitX.Value, buttonPlacement.HitY.Value), Is.True);
            Assert.That(buttonActions, Is.EqualTo(1));
            Assert.That(editorActions, Is.Zero);

            IDisposable replacementEditorRegistration = window.RegisterContextMenu(editor,
                () => [new UiMenuAction("Editor action", true, () => editorActions++)]);
            ContextMenuSession editorSession = OpenSiblingContextMenu(window, editor);
            replacementEditorRegistration.Dispose();
            Assert.That(editorSession.IsOpen, Is.False,
                "Disposing the exact active registration retires its popup.");

            ContextMenuSession survivingButtonSession = OpenSiblingContextMenu(window, button);
            Assert.That(survivingButtonSession.Target, Is.SameAs(button));
            TestingMenuRowPlacement survivingPlacement = GetMenuActionPlacement(survivingButtonSession, "Button action");
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Press, left,
                survivingPlacement.HitX!.Value, survivingPlacement.HitY!.Value), Is.True);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, left,
                survivingPlacement.HitX.Value, survivingPlacement.HitY.Value), Is.True);
            Assert.That((buttonActions, editorActions), Is.EqualTo((2, 0)));
            buttonRegistration.Dispose();
        });
    }

    [Test]
    public void Throwing_context_action_leaves_its_successor_menu_active()
    {
        var failure = new InvalidOperationException("Original context action failed.");
        int successorActions = 0;
        RunActualForm(CreateInteractionFormFixture(), window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiInstance instance = FormInstance(window);
            Button button = instance.Find<Button>("underlying-action")!;
            TextBox editor = instance.Find<TextBox>("menu-focus-editor")!;
            ContextMenuSession? successorSession = null;
            using IDisposable editorRegistration = window.RegisterContextMenu(editor,
                () => [new UiMenuAction("Editor action", true, () => successorActions++)]);
            using IDisposable registration = window.RegisterContextMenu(button, () =>
            [
                new UiMenuAction("Open next menu", true, () =>
                {
                    successorSession = OpenSiblingContextMenu(window, editor);
                    throw failure;
                })
            ]);

            ContextMenuSession originalSession = OpenSiblingContextMenu(window, button);
            TestingMenuRowPlacement placement = GetMenuActionPlacement(originalSession, "Open next menu");
            var left = new MenuPointerButton(MenuPointerButtonKind.Left);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Press, left,
                placement.HitX!.Value, placement.HitY!.Value), Is.True);
            Exception? thrown = Assert.Catch(() => window.RouteMenuPointer(UiMenuPointerEvent.Release, left,
                placement.HitX.Value, placement.HitY.Value));

            Assert.That(thrown, Is.SameAs(failure));
            Assert.That(originalSession.IsOpen, Is.False);
            Assert.That(successorSession, Is.Not.Null);
            Assert.That(successorSession!.IsOpen, Is.True);
            Assert.That(OpenMenuSession(window), Is.SameAs(successorSession));
            Assert.That(successorSession.Target, Is.SameAs(editor));

            TestingMenuRowPlacement successorPlacement = GetMenuActionPlacement(successorSession, "Editor action");
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Press, left,
                successorPlacement.HitX!.Value, successorPlacement.HitY!.Value), Is.True);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, left,
                successorPlacement.HitX.Value, successorPlacement.HitY.Value), Is.True);
            Assert.That(successorActions, Is.EqualTo(1));
            Assert.That(successorSession.IsOpen, Is.False);
            Assert.That(Field(window, "_activeContentMenuOpening"), Is.Null);
        });
    }

    [Test]
    public void Context_menu_disposal_preserves_successor_opened_during_focus_return()
    {
        int successorActions = 0;
        RunActualForm(CreateInteractionFormFixture(), window =>
        {
            UiInstance instance = FormInstance(window);
            Button originalTarget = instance.Find<Button>("underlying-action")!;
            var focusTarget = new FocusReturnButton("Focus return");
            TextBox successorTarget = instance.Find<TextBox>("menu-focus-editor")!;
            SetMenuFixtureSize(focusTarget, 150, 28);
            ((UiElement)originalTarget.Parent!).AddChild(focusTarget);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
            Assert.That(window.TryFocus(focusTarget), Is.True);
            Assert.That(focusTarget.IsFocused, Is.True);

            using IDisposable successorRegistration = window.RegisterContextMenu(successorTarget,
                () => [new UiMenuAction("Run successor", true, () => successorActions++)]);
            IDisposable originalRegistration = window.RegisterContextMenu(originalTarget,
                () => [new UiMenuAction("Retired action", true, static () => { })]);
            Assert.That(window.Content.Root.TryGetLayoutBounds(originalTarget, out LayoutBox originalBounds), Is.True);
            double originalX = originalBounds.BorderBox.X + originalBounds.BorderBox.Width / 2;
            double originalY = originalBounds.BorderBox.Y + originalBounds.BorderBox.Height / 2;
            Assert.That(window.TryOpenContextMenu(false, originalX, originalY), Is.True);
            ContextMenuSession originalSession = OpenMenuSession(window);
            var right = new MenuPointerButton(MenuPointerButtonKind.Right);
            TestNativeWindow native = window.GetOpenNativeWindow<TestNativeWindow>();
            Assert.That(window.HasOwnedMenuPointerRelease(right), Is.True);
            Assert.That(native.IsMenuPointerCaptureHeld, Is.True);

            int focusReturnCount = 0;
            bool successorOpenResult = false;
            ContextMenuSession? successorSession = null;
            Assert.That(window.Content.Root.TryGetLayoutBounds(successorTarget, out LayoutBox successorBounds), Is.True);
            double successorX = successorBounds.BorderBox.X + successorBounds.BorderBox.Width / 2;
            double successorY = successorBounds.BorderBox.Y + successorBounds.BorderBox.Height / 2;
            focusTarget.OnFocused = () =>
            {
                focusReturnCount++;
                successorOpenResult = window.TryOpenContextMenu(false, successorX, successorY);
                if (successorOpenResult) successorSession = OpenMenuSession(window);
            };

            originalRegistration.Dispose();

            Assert.That(originalSession.IsOpen, Is.False);
            Assert.That(focusReturnCount, Is.EqualTo(1), "Retiring the original registration returns focus once.");
            Assert.That(successorOpenResult, Is.True);
            Assert.That(successorSession, Is.Not.Null);
            Assert.That(OpenMenuSession(window), Is.SameAs(successorSession));
            Assert.That(successorSession!.Target, Is.SameAs(successorTarget));
            Assert.That(successorSession.SavedFocus.Control, Is.SameAs(focusTarget));
            Assert.That(window.HasOwnedMenuPointerRelease(right), Is.True,
                "The successor keeps the right release opened during the old registration's focus return.");
            Assert.That(native.IsMenuPointerCaptureHeld, Is.True,
                "Finishing old-session disposal cannot release the successor's capture.");
            Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1),
                "The retired session ends native ownership exactly once before the successor is used.");

            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.HasOwnedMenuPointerRelease(right), Is.True);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, right, successorX, successorY), Is.True);
            Assert.That(window.HasOwnedMenuPointerRelease(right), Is.False);
            Assert.That(OpenMenuSession(window), Is.SameAs(successorSession));
            TestingMenuRowPlacement placement = GetMenuActionPlacement(successorSession, "Run successor");
            var left = new MenuPointerButton(MenuPointerButtonKind.Left);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Press, left,
                placement.HitX!.Value, placement.HitY!.Value), Is.True);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, left,
                placement.HitX.Value, placement.HitY.Value), Is.True);
            Assert.That(successorActions, Is.EqualTo(1));
            Assert.That(focusTarget.IsFocused, Is.True);
            Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(2),
                "The successor ends its own native ownership when its action is selected.");
        });
    }

    [Test]
    public void Empty_sibling_context_menu_provider_does_not_open_another_targets_menu()
    {
        int buttonProviderCalls = 0;
        int editorProviderCalls = 0;
        int editorActions = 0;
        RunActualForm(CreateInteractionFormFixture(), window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiInstance instance = FormInstance(window);
            Button button = instance.Find<Button>("underlying-action")!;
            TextBox editor = instance.Find<TextBox>("menu-focus-editor")!;
            using IDisposable buttonRegistration = window.RegisterContextMenu(button, () =>
            {
                buttonProviderCalls++;
                return Array.Empty<UiMenuItem>();
            });
            using IDisposable editorRegistration = window.RegisterContextMenu(editor, () =>
            {
                editorProviderCalls++;
                return [new UiMenuAction("Editor action", true, () => editorActions++)];
            });

            Assert.That(window.Content.Root.TryGetLayoutBounds(button, out LayoutBox buttonBounds), Is.True);
            double buttonX = buttonBounds.BorderBox.X + buttonBounds.BorderBox.Width / 2;
            double buttonY = buttonBounds.BorderBox.Y + buttonBounds.BorderBox.Height / 2;
            Assert.That(window.TryOpenContextMenu(false, buttonX, buttonY), Is.False);
            Assert.That((buttonProviderCalls, editorProviderCalls), Is.EqualTo((1, 0)),
                "The exact hit target's empty provider does not invoke a sibling provider.");

            ContextMenuSession editorSession = OpenSiblingContextMenu(window, editor);
            Assert.That(editorSession.Target, Is.SameAs(editor));
            Assert.That((buttonProviderCalls, editorProviderCalls), Is.EqualTo((1, 1)));
            TestingMenuRowPlacement placement = GetMenuActionPlacement(editorSession, "Editor action");
            var left = new MenuPointerButton(MenuPointerButtonKind.Left);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Press, left,
                placement.HitX!.Value, placement.HitY!.Value), Is.True);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, left,
                placement.HitX.Value, placement.HitY.Value), Is.True);
            Assert.That(editorActions, Is.EqualTo(1));
        });
    }

    [Test]
    public void Context_menu_provider_replacement_cannot_open_its_retired_items()
    {
        int staleActions = 0;
        int successorCalls = 0;
        int successorActions = 0;
        RunActualForm(CreateInteractionFormFixture(), window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Button button = FormInstance(window).Find<Button>("underlying-action")!;
            IDisposable? original = null;
            IDisposable? successor = null;
            try
            {
                original = window.RegisterContextMenu(button, () =>
                {
                    original!.Dispose();
                    successor = window.RegisterContextMenu(button, () =>
                    {
                        successorCalls++;
                        return [new UiMenuAction("Current", true, () => successorActions++)];
                    });
                    return [new UiMenuAction("Retired", true, () => staleActions++)];
                });
                Assert.That(window.Content.Root.TryGetLayoutBounds(button, out LayoutBox bounds), Is.True);
                double x = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
                double y = bounds.BorderBox.Y + bounds.BorderBox.Height / 2;

                Assert.That(window.TryOpenContextMenu(keyboard: false, x, y), Is.False,
                    "The provider's returned items belong to a registration it retired during the callback.");
                Assert.That(Field(window, "_menuSession"), Is.Null);
                Assert.That(staleActions, Is.Zero);
                Assert.That(successorCalls, Is.Zero);

                ContextMenuSession session = OpenSiblingContextMenu(window, button);
                Assert.That(session.Target, Is.SameAs(button));
                Assert.That(successorCalls, Is.EqualTo(1));
                TestingMenuRowPlacement placement = GetMenuActionPlacement(session, "Current");
                var left = new MenuPointerButton(MenuPointerButtonKind.Left);
                Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Press, left,
                    placement.HitX!.Value, placement.HitY!.Value), Is.True);
                Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, left,
                    placement.HitX.Value, placement.HitY.Value), Is.True);
                Assert.That(successorActions, Is.EqualTo(1));
                Assert.That(staleActions, Is.Zero);
            }
            finally
            {
                successor?.Dispose();
                original?.Dispose();
            }
        });
        Assert.That((staleActions, successorActions), Is.EqualTo((0, 1)));
    }

    [Test]
    public void Hosted_dropdown_geometry_change_retires_old_capture_and_reopened_popup_rejects_old_release()
    {
        var root = new UiRoot();
        var choices = new DropDownList(
            [new DropDownOption("Alpha", "alpha"), new DropDownOption("Beta", "beta")], selectedIndex: 0);
        var editor = new TextEditor { Text = "copy witness" };
        SetPopupWitnessSize(choices);
        SetPopupWitnessSize(editor);
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.AddChild(choices);
        root.AddChild(editor);
        int selectionChanges = 0;
        choices.SelectionChanged += (_, _) => selectionChanges++;

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiWindow popupWindow = owner.Context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions("Popup geometry retirement witness", 640, 500, owner));
            TestNativeWindow native = popupWindow.GetOpenNativeWindow<TestNativeWindow>();
            try
            {
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                OpenPopupBySpace(popupWindow, choices);
                DropDownListSession original = CurrentDropDownSession(popupWindow);
                (double oldX, double oldY) = PopupRowCentre(original, "Beta");
                var left = new MenuPointerButton(MenuPointerButtonKind.Left);
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Press, left, oldX, oldY), Is.True);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.Zero);

                native.Resize(620, 480);
                popupWindow.OnGeometryChanged();
                _ = popupWindow.PaintWithOutcome();
                Assert.That(original.IsOpen, Is.False);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }),
                    "Retirement ends owned native capture without issuing a separate capture=false call.");
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1),
                    "The geometry-retired popup relinquishes native ownership exactly once.");
                Assert.That(selectionChanges, Is.Zero);
                Assert.That(popupWindow.TryFocus(editor), Is.True);
                Assert.That(editor.IsFocused, Is.True);
                editor.Select(0, 4);
                Assert.That((editor.Text, editor.SelectionStart, editor.SelectionLength), Is.EqualTo(("copy witness", 0, 4)));
                Assert.That(editor.Text.Substring(editor.SelectionStart, editor.SelectionLength), Is.EqualTo("copy"));
                Assert.That(popupWindow.CanExecuteTextClipboardCommand(editor, TextClipboardCommand.Copy), Is.True,
                    "A selected, focused editor can use clipboard commands after the retired popup ends native ownership.");

                OpenPopupBySpace(popupWindow, choices);
                DropDownListSession replacement = CurrentDropDownSession(popupWindow);
                Assert.That(replacement, Is.Not.SameAs(original));
                Assert.That(replacement.IsOpen, Is.True);
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Release, left, oldX, oldY), Is.True);
                Assert.That(choices.SelectedIndex, Is.Zero);
                Assert.That(selectionChanges, Is.Zero);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1));

                (double newX, double newY) = PopupRowCentre(replacement, "Beta");
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Press, left, newX, newY), Is.True);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, true }));
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Release, left, newX, newY), Is.True);
                Assert.That(choices.SelectedIndex, Is.EqualTo(1));
                Assert.That(selectionChanges, Is.EqualTo(1));
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(2));
                Close(popupWindow);
            }
            finally
            {
                if (popupWindow.State == UiWindowState.Open) Close(popupWindow);
            }
            Close(owner);
        });
    }

    [Test]
    public void Hosted_dropdown_anchor_hide_retires_capture_and_old_release_cannot_select_reopened_popup()
    {
        var root = new UiRoot();
        var choices = new DropDownList(
            [new DropDownOption("Alpha", "alpha"), new DropDownOption("Beta", "beta")], selectedIndex: 0);
        var editor = new TextEditor { Text = "copy witness" };
        SetPopupWitnessSize(choices);
        SetPopupWitnessSize(editor);
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.AddChild(choices);
        root.AddChild(editor);
        int selectionChanges = 0;
        choices.SelectionChanged += (_, _) => selectionChanges++;

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiWindow popupWindow = owner.Context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions("Popup retirement witness", 640, 500, owner));
            TestNativeWindow native = popupWindow.GetOpenNativeWindow<TestNativeWindow>();
            try
            {
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                OpenPopupBySpace(popupWindow, choices);
                DropDownListSession originalSession = CurrentDropDownSession(popupWindow);
                (double oldX, double oldY) = PopupRowCentre(originalSession, "Beta");
                var left = new MenuPointerButton(MenuPointerButtonKind.Left);
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Press, left, oldX, oldY), Is.True);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.Zero);

                choices.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Skipped),
                    "The ordinary paint retires the popup after its anchor is hidden by resolved layout.");
                Assert.That(originalSession.IsOpen, Is.False);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1),
                    "Anchor retirement ends native ownership once without a separate capture=false call.");
                Assert.That(popupWindow.TryFocus(editor), Is.True);
                Assert.That(editor.IsFocused, Is.True);
                editor.Select(0, 4);
                Assert.That((editor.Text, editor.SelectionStart, editor.SelectionLength), Is.EqualTo(("copy witness", 0, 4)));
                Assert.That(editor.Text.Substring(editor.SelectionStart, editor.SelectionLength), Is.EqualTo("copy"));
                Assert.That(popupWindow.CanExecuteTextClipboardCommand(editor, TextClipboardCommand.Copy), Is.True,
                    "A selected, focused editor can use clipboard commands after the hidden anchor retires its popup.");
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1),
                    "Repeated paint does not end the retired popup's native ownership twice.");

                choices.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                OpenPopupBySpace(popupWindow, choices);
                DropDownListSession replacementSession = CurrentDropDownSession(popupWindow);
                Assert.That(replacementSession, Is.Not.SameAs(originalSession));
                Assert.That(replacementSession.IsOpen, Is.True);

                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Release, left, oldX, oldY), Is.True);
                Assert.That(choices.SelectedIndex, Is.Zero,
                    "A release from the retired popup cannot select its matching row in the replacement popup.");
                Assert.That(selectionChanges, Is.Zero);
                Assert.That(replacementSession.IsOpen, Is.True);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1));

                (double newX, double newY) = PopupRowCentre(replacementSession, "Beta");
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Press, left, newX, newY), Is.True);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, true }));
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Release, left, newX, newY), Is.True);
                Assert.That(choices.SelectedIndex, Is.EqualTo(1));
                Assert.That(selectionChanges, Is.EqualTo(1));
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(2));
                Close(popupWindow);
            }
            finally
            {
                if (popupWindow.State == UiWindowState.Open) Close(popupWindow);
            }
            Close(owner);
        });
    }

    [Test]
    public void Hosted_dropdown_and_date_picker_keep_pointer_capture_until_matching_release()
    {
        var root = new UiRoot();
        var choices = new DropDownList(
            [new DropDownOption("Alpha", "alpha"), new DropDownOption("Beta", "beta")], selectedIndex: 0);
        var picker = new DatePicker(new DateOnly(2026, 12, 10));
        SetPopupWitnessSize(choices);
        SetPopupWitnessSize(picker);
        root.AddChild(choices);
        root.AddChild(picker);
        var choiceChanges = new List<DropDownListSelectionChangedEventArgs>();
        var dateChanges = new List<CalendarSelectionChangedEventArgs>();
        choices.SelectionChanged += (_, args) => choiceChanges.Add(args);
        picker.SelectionChanged += (_, args) => dateChanges.Add(args);

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiWindow popupWindow = owner.Context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions("Popup capture witness", 640, 500, owner));
            TestNativeWindow native = popupWindow.GetOpenNativeWindow<TestNativeWindow>();
            try
            {
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                Assert.That(native.MenuPointerCaptureChanges, Is.Empty);
                Assert.That(native.IsMenuPointerCaptureHeld, Is.False);
                Assert.That(native.EndMenuNativeOwnershipCount, Is.Zero);
                OpenPopupBySpace(popupWindow, choices);
                DropDownListSession choiceSession = CurrentDropDownSession(popupWindow);
                Assert.That(choiceSession.IsOpen, Is.True);
                (double choiceX, double choiceY) = PopupRowCentre(choiceSession, "Beta");
                var left = new MenuPointerButton(MenuPointerButtonKind.Left);
                var right = new MenuPointerButton(MenuPointerButtonKind.Right);

                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Press, left, choiceX, choiceY), Is.True);
                Assert.That(choiceSession.HasTrackedPointerPress, Is.True);
                Assert.That(native.IsMenuPointerCaptureHeld, Is.True);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
                Assert.That(choices.SelectedIndex, Is.Zero);
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Press, right, choiceX, choiceY), Is.True);
                Assert.That(choiceSession.HasTrackedPointerPress, Is.True);
                Assert.That(native.IsMenuPointerCaptureHeld, Is.True);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Release, right, choiceX, choiceY), Is.True);
                Assert.That(choiceSession.HasTrackedPointerPress, Is.True,
                    "An unrelated button release leaves the original popup row press tracked.");
                Assert.That(choices.SelectedIndex, Is.Zero);
                Assert.That(choiceChanges, Is.Empty);
                Assert.That(native.IsMenuPointerCaptureHeld, Is.True);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.Zero);

                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Release, left, choiceX, choiceY), Is.True);
                Assert.That(choices.SelectedIndex, Is.EqualTo(1));
                Assert.That(choices.SelectedValue, Is.EqualTo("beta"));
                Assert.That(choiceChanges.Select(args => (args.OldIndex, args.OldValue, args.NewIndex, args.NewValue)),
                    Is.EqualTo(new[] { (0, "alpha", 1, "beta") }));
                Assert.That(choiceSession.IsOpen, Is.False);
                Assert.That(native.IsMenuPointerCaptureHeld, Is.False);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1),
                    "The matching selection release ends the popup's native ownership exactly once.");

                DateOnly initialDate = new(2026, 12, 10);
                DateOnly selectedDate = initialDate.AddDays(1);
                OpenPopupBySpace(popupWindow, picker);
                DatePickerSession dateSession = CurrentDatePickerSession(popupWindow);
                Calendar calendar = dateSession.TestingCalendar ?? throw new InvalidOperationException(
                    "The normal child frame did not publish the current DatePicker calendar.");
                long popupGeneration = dateSession.TestingPopupGeneration;
                Assert.That(dateSession.ValidateTestingDateLocator(picker.TestingIdentity, picker.AttachmentVersion,
                    popupGeneration, calendar.MappingRevision, calendar.DisplayMonth, selectedDate, null, null,
                    out LogicalBounds dayBounds, out LogicalBounds visibleDay, out _), Is.True);
                double dateX = visibleDay.X + visibleDay.Width / 2;
                double dateY = visibleDay.Y + visibleDay.Height / 2;
                Assert.That(dateSession.ValidateTestingDateLocator(picker.TestingIdentity, picker.AttachmentVersion,
                    popupGeneration, calendar.MappingRevision, calendar.DisplayMonth, selectedDate, dateX, dateY,
                    out _, out _, out bool hitDay), Is.True);
                Assert.That(hitDay, Is.True, "The selected point belongs to the current visible date button.");

                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Press, left, dateX, dateY), Is.True);
                Assert.That(dateSession.HasTrackedPointerPress, Is.True);
                Assert.That(picker.SelectedDate, Is.EqualTo(initialDate));
                Assert.That(native.IsMenuPointerCaptureHeld, Is.True);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1));
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Press, right, dateX, dateY), Is.True);
                Assert.That(dateSession.HasTrackedPointerPress, Is.True);
                Assert.That(native.IsMenuPointerCaptureHeld, Is.True);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, true }));
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Release, right, dateX, dateY), Is.True);
                Assert.That(dateSession.HasTrackedPointerPress, Is.True);
                Assert.That(picker.SelectedDate, Is.EqualTo(initialDate));
                Assert.That(dateChanges, Is.Empty);
                Assert.That(native.IsMenuPointerCaptureHeld, Is.True);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1));

                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Release, left, dateX, dateY), Is.True);
                Assert.That(picker.SelectedDate, Is.EqualTo(selectedDate));
                Assert.That(dateChanges.Select(args => (args.OldDate, args.NewDate)),
                    Is.EqualTo(new[] { ((DateOnly?)initialDate, (DateOnly?)selectedDate) }));
                Assert.That(dateSession.IsOpen, Is.False);
                Assert.That(native.IsMenuPointerCaptureHeld, Is.False);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, true }),
                    "The shared popup path ends ownership without issuing a second capture=false request.");
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(2),
                    "The matching release ends native ownership once for each captured popup.");
                Close(popupWindow);
            }
            finally
            {
                if (popupWindow.State == UiWindowState.Open) Close(popupWindow);
            }
            Close(owner);
        });
    }

    [Test]
    public void Hosted_dropdown_thumb_press_keeps_capture_until_matching_release()
    {
        DropDownOption[] options = Enumerable.Range(0, 40)
            .Select(index => new DropDownOption($"Choice {index:D2}", $"choice-{index:D2}")).ToArray();
        var root = new UiRoot();
        var choices = new DropDownList(options);
        SetPopupWitnessSize(choices);
        root.AddChild(choices);
        var choiceChanges = new List<DropDownListSelectionChangedEventArgs>();
        choices.SelectionChanged += (_, args) => choiceChanges.Add(args);

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiWindow popupWindow = owner.Context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions("Popup thumb capture witness", 640, 500, owner));
            TestNativeWindow native = popupWindow.GetOpenNativeWindow<TestNativeWindow>();
            try
            {
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                OpenPopupBySpace(popupWindow, choices);
                DropDownListSession session = CurrentDropDownSession(popupWindow);
                ControlCoordinator controls = session.Controls ?? throw new InvalidOperationException("The popup has no controls.");
                ScrollBar bar = UiNode.EnumerateAllElements(controls.Root).OfType<ScrollBar>().Single();
                Assert.That(bar.HasScrollableRange, Is.True);
                Assert.That(controls.TryGetDisplayPlacement(bar, out LogicalBounds track, out _, completedLayoutOnly: true), Is.True);
                LogicalBounds thumb = ScrollBar.ThumbBounds(track, bar.Extent, bar.ViewportLength, bar.Offset, bar.Orientation);
                double pressX = thumb.X + thumb.Width / 2;
                double pressY = thumb.Y + thumb.Height / 2;
                var left = new MenuPointerButton(MenuPointerButtonKind.Left);
                var right = new MenuPointerButton(MenuPointerButtonKind.Right);

                Assert.That(choices.SelectedIndex, Is.EqualTo(-1));
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Press, left, pressX, pressY), Is.True);
                Assert.That(session.HasTrackedPointerPress, Is.True);
                Assert.That(native.IsMenuPointerCaptureHeld, Is.True);
                Assert.That(choices.SelectedIndex, Is.EqualTo(-1));
                Assert.That(choiceChanges, Is.Empty);

                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Press, right, pressX, pressY), Is.True);
                Assert.That(session.HasTrackedPointerPress, Is.True);
                Assert.That(native.IsMenuPointerCaptureHeld, Is.True);
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Release, right, pressX, pressY), Is.True);
                Assert.That(session.HasTrackedPointerPress, Is.True,
                    "The unrelated right release leaves the actual thumb press tracked.");
                Assert.That(native.IsMenuPointerCaptureHeld, Is.True);
                Assert.That(choices.SelectedIndex, Is.EqualTo(-1));
                Assert.That(choiceChanges, Is.Empty);

                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Release, left, pressX, pressY), Is.True);
                Assert.That(session.HasTrackedPointerPress, Is.False);
                Assert.That(native.IsMenuPointerCaptureHeld, Is.False);
                Assert.That(session.IsOpen, Is.True);
                Assert.That(choices.SelectedIndex, Is.EqualTo(-1));
                Assert.That(choiceChanges, Is.Empty);
                Close(popupWindow);
            }
            finally
            {
                if (popupWindow.State == UiWindowState.Open) Close(popupWindow);
            }
            Close(owner);
        });
    }

    [TestCase("valid", UiFrameMode.GubbDrawn)]
    [TestCase("native-theme", UiFrameMode.Native)]
    public void Context_menu_uses_content_theme_frame_theme_and_author_override_when_captured(
        string fixtureMode, UiFrameMode frameMode)
    {
        UiForm form = (UiForm)Activator.CreateInstance(HostedFormFixture.Value,
            fixtureMode, null, null, null, null)!;
        RunActualForm(form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Button anchor = FormInstance(window).Find<Button>("button")!;
            Assert.That(window.Content.Root.TryGetLayoutBounds(anchor, out LayoutBox bounds), Is.True);
            using IDisposable registration = window.RegisterContextMenu(anchor,
                () => [new UiSubmenu("More", true, [new UiMenuAction("Run", true, static () => { })])]);

            // The content and frame can use separate theme collections. The menu follows the content root.
            window.Content.Root.SetThemeStyleSheets([SuppliedThemes.Windows7]);
            window.SetFrameThemeStyleSheets([SuppliedThemes.WindowsXpBlue]);
            Assert.That(window.CreationOptions.Frame, Is.EqualTo(frameMode));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.ThemeAppearance, Is.EqualTo(ThemeAppearance.Light));
            RgbaColor windows7Selected = new(230, 239, 248, 255);
            CssGradient windows7SelectedGradient = new([
                new(0, new RgbaColor(243, 248, 253, 255)),
                new(1, new RgbaColor(230, 239, 248, 255))
            ]);
            AssertContextMenuDrawing(window, bounds, new RgbaColor(30, 30, 30, 255), windows7Selected,
                windows7SelectedGradient, selectedRadius: 3, author: false);

            var authorInk = new RgbaColor(38, 71, 94, 255);
            var authorSheet = new StyleSheet([
                new StyleRule(".menu-item", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                    StyleValue<RgbaColor>.From(authorInk))),
                new StyleRule(".menu-item.menu-submenu", new StyleDeclaration<CssArtworkImage?>(StyleProperties.ButtonArtworkImage,
                    StyleValue<CssArtworkImage?>.From(null)))
            ]);
            window.Content.Root.SetStyleSheets([authorSheet]);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.ThemeAppearance, Is.EqualTo(ThemeAppearance.Light));
            AssertContextMenuDrawing(window, bounds, authorInk, windows7Selected,
                windows7SelectedGradient, selectedRadius: 3, author: true);

            window.Content.Root.SetStyleSheets([]);
            window.Content.Root.SetThemeStyleSheets([SuppliedThemes.WindowsXpBlue]);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.ThemeAppearance, Is.EqualTo(ThemeAppearance.Light));
            AssertContextMenuDrawing(window, bounds, new RgbaColor(255, 255, 255, 255), new RgbaColor(49, 106, 197, 255),
                selectedGradient: null, selectedRadius: 0, author: false);
        });
    }

    private static void AssertContextMenuDrawing(UiWindow window, LayoutBox anchorBounds, RgbaColor foreground,
        RgbaColor selectedBackground, CssGradient? selectedGradient, double selectedRadius, bool author)
    {
        double openingX = anchorBounds.BorderBox.X + 4;
        double openingY = anchorBounds.BorderBox.Y + 4;
        Assert.That(window.TryOpenContextMenu(false, openingX, openingY), Is.True);
        Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted),
            "A normal frame publishes the opened menu's immutable row drawing.");
        var rightButton = new MenuPointerButton(MenuPointerButtonKind.Right);
        Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, rightButton, openingX, openingY), Is.True,
            "The pointer-opened menu consumes its matching right-button release.");
        ContextMenuSession session = OpenMenuSession(window);
        Assert.That(session.HasConsumedReleases, Is.False,
            "The matching right-button release clears the menu's opening release obligation.");
        Control[] buttons = (Control[])Field(session, "_buttons");
        Assert.That(buttons, Has.Length.EqualTo(1));
        Assert.That(buttons.Single(), Is.InstanceOf<Button>());
        AssertSelectedMenuRow((Button)buttons.Single(), foreground, selectedBackground, selectedGradient,
            selectedRadius, isSubmenu: true, author: author);

        Assert.That(window.RouteMenuKey(MenuKeyInput.Right, repeat: false), Is.True,
            "The selected submenu row opens through the ordinary menu-key route.");
        Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted),
            "A normal frame publishes the child menu's immutable row drawing.");
        Assert.That(session.ChildControls, Is.Not.Null);
        Control[] childButtons = (Control[])Field(session, "_childButtons");
        Assert.That(childButtons, Has.Length.EqualTo(1));
        Assert.That(childButtons.Single(), Is.InstanceOf<Button>());
        AssertSelectedMenuRow((Button)childButtons.Single(), foreground, selectedBackground, selectedGradient,
            selectedRadius, isSubmenu: false, author: author);

        Assert.That(window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True,
            "Escape first closes the open child menu.");
        Assert.That(session.ChildControls, Is.Null);
        Assert.That(window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True,
            "Escape then dismisses the root menu normally.");
    }

    private static void AssertSelectedMenuRow(Button row, RgbaColor foreground, RgbaColor selectedBackground,
        CssGradient? selectedGradient, double selectedRadius, bool isSubmenu, bool author)
    {
        Assert.That(row.HasClass("menu-item"), Is.True);
        Assert.That(row.HasClass("menu-selected"), Is.True,
            "The first eligible row is selected when each menu pane opens.");
        Assert.That((row.IsHovered, row.IsActive, row.IsPressed), Is.EqualTo((false, false, false)),
            "These assertions observe selected styling without a hover or active pointer state.");
        Assert.That(row.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> effectiveForeground), Is.True);
        Assert.That(effectiveForeground.Value, Is.EqualTo(foreground));
        Assert.That(effectiveForeground.Source.Origin, Is.EqualTo(author ? StyleOrigin.Author : StyleOrigin.Theme));
        Assert.That(row.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> effectiveBackground), Is.True);
        Assert.That(effectiveBackground.Value, Is.EqualTo(selectedBackground));
        Assert.That(effectiveBackground.Source.Origin, Is.EqualTo(StyleOrigin.Theme));

        ContextMenuSession.MenuItemDrawing drawing = (ContextMenuSession.MenuItemDrawing)row.CaptureDrawing();
        Assert.That(drawing.Button.Foreground, Is.EqualTo(foreground));
        Assert.That(drawing.Button.BackgroundColor, Is.EqualTo(selectedBackground));
        Assert.That(drawing.IsSubmenu, Is.EqualTo(isSubmenu));
        Assert.That(drawing.Button.Caption, Is.EqualTo(isSubmenu ? "More" : "Run"));

        if (isSubmenu)
        {
            if (author)
            {
                Assert.That(drawing.SubmenuArtwork, Is.Null,
                    "An authored removal leaves the caption intact and selects the separate arrow fallback.");
                var fallback = new TestDrawingRecorder();
                drawing.Draw(fallback, 180, 22);
                Assert.That(fallback.Texts.Select(text => text.Text), Is.EqualTo(new[] { "More", "›" }));
            }
            else
            {
                Assert.That(drawing.SubmenuArtwork, Is.Not.Null);
                Assert.That(drawing.SubmenuArtwork!.Value.Foreground, Is.EqualTo(foreground));
                Assert.That(drawing.SubmenuArtwork.Value.TintWithCurrentColor, Is.True);
                Assert.That(drawing.Button.ButtonArtworkExtent, Is.Null,
                    "The submenu marker uses the menu row's trailing slot rather than the button's leading icon slot.");
            }
        }
        else
        {
            Assert.That(drawing.SubmenuArtwork, Is.Null);
        }
        CapturedBoxDecoration decoration = DrawingStyleCapture.CaptureBoxDecoration(row)!;
        Assert.That(decoration.BackgroundImage, Is.EqualTo(selectedGradient));
        Assert.That(decoration.Radius, Is.EqualTo(selectedRadius));
        Assert.That(decoration.Background, Is.EqualTo(selectedBackground));
    }

    [Test]
    public void Hosted_date_picker_outside_cancel_consumes_only_its_release_and_reopens_without_stale_selection()
    {
        var root = new UiRoot();
        var picker = new DatePicker(new DateOnly(2026, 12, 10));
        SetPopupWitnessSize(picker);
        root.AddChild(picker);
        int selectionChanges = 0;
        picker.SelectionChanged += (_, _) => selectionChanges++;

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiWindow popupWindow = owner.Context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions("Date picker cancellation witness", 640, 500, owner));
            TestNativeWindow native = popupWindow.GetOpenNativeWindow<TestNativeWindow>();
            try
            {
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                OpenPopupBySpace(popupWindow, picker);
                DatePickerSession original = CurrentDatePickerSession(popupWindow);
                PopupOpenRequest originalRequest = CurrentDatePickerRequest(original)
                    ?? throw new InvalidOperationException("The open DatePicker session has no request.");
                DateOnly? initial = picker.SelectedDate;
                (double outsideX, double outsideY) = PopupOutsidePoint(original.Bounds, 640, 500);
                var left = new MenuPointerButton(MenuPointerButtonKind.Left);
                var right = new MenuPointerButton(MenuPointerButtonKind.Right);

                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Press, left, outsideX, outsideY), Is.True);
                Assert.That(original.IsOpen, Is.False);
                Assert.That(picker.SelectedDate, Is.EqualTo(initial));
                Assert.That(selectionChanges, Is.Zero);
                Assert.That(original.HasConsumedReleases, Is.True);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Release, right, outsideX, outsideY), Is.False,
                    "An unrelated release is not consumed as the cancelled left press's release debt.");
                Assert.That(original.HasConsumedReleases, Is.True);
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Release, left, outsideX, outsideY), Is.True);
                Assert.That(original.HasConsumedReleases, Is.False);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, false }));
                Assert.That((bool)Field(originalRequest, "_disposed"), Is.True,
                    "Retiring the released popup disposes its exact open request.");
                Assert.That(Field(original, "_request"), Is.Null,
                    "The retired session no longer retains the request it disposed.");

                OpenPopupBySpace(popupWindow, picker);
                DatePickerSession replacement = CurrentDatePickerSession(popupWindow);
                Assert.That(replacement, Is.Not.SameAs(original));
                Assert.That(replacement.IsOpen, Is.True);
                Assert.That(picker.SelectedDate, Is.EqualTo(initial));
                Assert.That(selectionChanges, Is.Zero);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, false }),
                    "The retired release debt relinquishes capture before the replacement opens.");
                Close(popupWindow);
            }
            finally
            {
                if (popupWindow.State == UiWindowState.Open) Close(popupWindow);
            }
            Close(owner);
        });
    }

    [Test]
    public void Hosted_date_picker_resize_retires_calendar_before_paint_and_allows_reopening()
    {
        var root = new UiRoot();
        var picker = new DatePicker(new DateOnly(2026, 12, 10));
        SetPopupWitnessSize(picker);
        root.AddChild(picker);

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiWindow popupWindow = owner.Context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions("Date picker resize retirement witness", 640, 500, owner));
            TestNativeWindow native = popupWindow.GetOpenNativeWindow<TestNativeWindow>();
            try
            {
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                OpenPopupBySpace(popupWindow, picker);
                DatePickerSession original = CurrentDatePickerSession(popupWindow);
                PopupOpenRequest originalRequest = CurrentDatePickerRequest(original)
                    ?? throw new InvalidOperationException("The open DatePicker session has no request.");
                DateOnly initialDate = picker.SelectedDate!.Value;

                native.Resize(240, 180);
                popupWindow.OnGeometryChanged();

                Assert.That(original.IsOpen, Is.False, "The resized owner no longer admits the old calendar placement.");
                Assert.That(popupWindow.TestingDatePickerSession, Is.Null,
                    "Geometry change must retire the old session before another paint.");
                Assert.That((bool)Field(originalRequest, "_disposed"), Is.True,
                    "Retiring the inactive calendar releases its original open request immediately.");
                Assert.That(picker.SelectedDate, Is.EqualTo(initialDate));

                native.Resize(640, 500);
                popupWindow.OnGeometryChanged();
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                OpenPopupBySpace(popupWindow, picker);
                DatePickerSession reopened = CurrentDatePickerSession(popupWindow);
                Assert.That(reopened, Is.Not.SameAs(original));
                Assert.That(reopened.IsOpen, Is.True);
                Assert.That(picker.SelectedDate, Is.EqualTo(initialDate));
                Close(popupWindow);
            }
            finally
            {
                if (popupWindow.State == UiWindowState.Open) Close(popupWindow);
            }
            Close(owner);
        });
    }

    [Test]
    public void Save_as_rechecks_a_changed_file_after_overwrite_confirmation()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-save-as-overwrite-recheck-");
        string path = Path.Combine(directory.FullName, "report.txt");
        byte[] originalBytes = "original contents"u8.ToArray();
        byte[] changedBytes = "changed contents that must remain intact"u8.ToArray();
        File.WriteAllBytes(path, originalBytes);

        try
        {
            RunActualForm((UiForm)CreateOwnerFixture(), owner =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                ValueTask<UiFilePickerResult> operation = owner.PickFileAsync(new UiFilePickerOptions(
                    UiFilePickerMode.SaveAs, startingDirectory: directory.FullName, suggestedFileName: "report.txt"));
                (UiWindow child, long revision) = GetCurrentPickerChild(owner);
                try
                {
                    UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                    DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending);
                    TextBox fileName = PickerPart<TextBox>(owner, child, revision, "FileName", null);
                    Assert.That(fileName.Text, Is.EqualTo("report.txt"));
                    Button save = PickerPart<Button>(owner, child, revision, "ButtonLabel", "Save");
                    Assert.That(child.TryInvoke(save), Is.True);
                    DrainPickerUntil(child, () => Field(child, "_prompt") is not null);
                    object firstPrompt = Field(child, "_prompt");
                    Assert.That(operation.IsCompleted, Is.False);
                    Assert.That(File.ReadAllBytes(path), Is.EqualTo(originalBytes));

                    File.WriteAllBytes(path, changedBytes);
                    Button replace = PickerPart<Button>(owner, child, revision, "PickerOverwriteAction", "Replace");
                    Assert.That(child.TryInvoke(replace), Is.True);
                    DrainPickerUntil(child, () => Field(child, "_prompt") is { } prompt && !ReferenceEquals(prompt, firstPrompt));

                    Assert.That(operation.IsCompleted, Is.False,
                        "A changed target requires a new confirmation before Save As can complete.");
                    Assert.That(File.ReadAllBytes(path), Is.EqualTo(changedBytes),
                        "The stale confirmation cannot overwrite the file's newer contents.");
                    object secondPrompt = Field(child, "_prompt");
                    Assert.That(secondPrompt, Is.Not.SameAs(firstPrompt));
                    Button cancelOverwrite = PickerPart<Button>(owner, child, revision,
                        "PickerOverwriteAction", "Cancel");
                    Assert.That(child.TryInvoke(cancelOverwrite), Is.True);
                    Assert.That(Field(child, "_prompt"), Is.Null);
                    Assert.That(operation.IsCompleted, Is.False,
                        "Cancelling the fresh confirmation leaves the file picker open for an explicit choice.");
                    Assert.That(owner.IsOwnerModalInputBlocked, Is.True);

                    Button cancelPicker = PickerPart<Button>(owner, child, revision, "ButtonLabel", "Cancel");
                    Assert.That(child.TryInvoke(cancelPicker), Is.True);
                    Assert.That(operation.IsCompleted, Is.True);
                    Assert.That(operation.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
                    Assert.That(child.State, Is.EqualTo(UiWindowState.Closed));
                    Assert.That(owner.IsOwnerModalInputBlocked, Is.False,
                        "Cancelling the picker releases owner modality after the confirmation is dismissed.");
                    Assert.That(File.ReadAllBytes(path), Is.EqualTo(changedBytes));
                }
                finally
                {
                    if (child.State == UiWindowState.Open) Close(child);
                    if (owner.State == UiWindowState.Open) Close(owner);
                }
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void Save_as_replace_reports_failed_child_cleanup_without_returning_the_path()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-save-as-retirement-failure-");
        string path = Path.Combine(directory.FullName, "report.txt");
        byte[] originalBytes = "original contents"u8.ToArray();
        File.WriteAllBytes(path, originalBytes);
        var cleanupFailure = new InvalidOperationException("Save As child cleanup sentinel");

        try
        {
            Exception failure = Assert.Catch<Exception>(() => RunActualForm((UiForm)CreateOwnerFixture(), (owner, _) =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                ValueTask<UiFilePickerResult> operation = owner.PickFileAsync(new UiFilePickerOptions(
                    UiFilePickerMode.SaveAs, startingDirectory: directory.FullName, suggestedFileName: "report.txt"));
                (UiWindow child, long revision) = GetCurrentPickerChild(owner);
                try
                {
                    UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                    DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending);
                    Button save = PickerPart<Button>(owner, child, revision, "ButtonLabel", "Save");
                    Assert.That(child.TryInvoke(save), Is.True);
                    DrainPickerUntil(child, () => Field(child, "_prompt") is not null);

                    Button replace = PickerPart<Button>(owner, child, revision, "PickerOverwriteAction", "Replace");
                    TestRenderSession renderer = (TestRenderSession)Field(child, "_renderSession");
                    renderer.NextRetireFailure = cleanupFailure;
                    Assert.That(child.TryInvoke(replace), Is.True);
                    DrainPickerUntil(child, () => operation.IsCompleted);

                    Assert.That(operation.IsCompleted, Is.True);
                    Assert.That(operation.Result.Status, Is.EqualTo(UiFilePickerStatus.Failed));
                    Assert.That(operation.Result.Path, Is.Null);
                    Assert.That(File.ReadAllBytes(path), Is.EqualTo(originalBytes));
                    Assert.That(child.State, Is.EqualTo(UiWindowState.Closed));
                    Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
                }
                finally
                {
                    if (child.State == UiWindowState.Open) Close(child);
                    if (owner.State == UiWindowState.Open) Close(owner);
                }
            }, captureNativeFailures: true))!;

            AssertOnlyLeafError(failure, cleanupFailure);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    [Platform("Win")]
    public void Hosted_file_picker_places_navigate_from_drives_and_preserve_history()
    {
        IReadOnlyList<FilePickerPlace> resolvedPlaces = UiFilePickerPlaces.Resolve(CancellationToken.None);
        FilePickerPlace[] destinations = resolvedPlaces
            .Where(place => place.Name is "Home" or "Documents")
            .ToArray();
        Assert.That(destinations.Any(place => place.Name == "Home"), Is.True,
            "The Windows Home place must resolve to an existing user directory.");

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            ValueTask<UiFilePickerResult> operation = owner.PickFileAsync(new UiFilePickerOptions(UiFilePickerMode.SaveAs));
            (UiWindow child, long revision) = GetCurrentPickerChild(owner);
            try
            {
                ListBox list = UiNode.EnumerateAllElements(child.Content.Root).OfType<ListBox>().Single();
                UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                object request = Field(owner, "_filePickerRequest");
                UiFilePickerBrowser picker = (UiFilePickerBrowser)(request.GetType()
                    .GetProperty("Browser", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(request)
                    ?? throw new InvalidOperationException("The current file picker request has no browser."));
                UiElement places = ((UiFilePickerPlaces)Field(picker, "_places")).Element;
                Assert.That(child.Coordinator, Is.Not.Null);
                var coordinator = child.Coordinator!;

                void Click(Button button)
                {
                    Assert.That(child.Content.Root.TryGetLayoutBounds(button, out LayoutBox bounds), Is.True,
                        $"The '{button.Caption}' control must have current layout before its real pointer route.");
                    double x = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
                    double y = bounds.BorderBox.Y + bounds.BorderBox.Height / 2;
                    Assert.That(coordinator.PointerPressed(x, y, shift: false, control: false), Is.True,
                        $"The pointer press must reach the current '{button.Caption}' control.");
                    coordinator.PointerReleased(x, y, shift: false, control: false);
                }

                DrainPickerUntil(child, () => !browser.NavigationPending && browser.CurrentDirectory is not null &&
                    list.Items.Count > 0 && UiNode.EnumerateAllElements(places).OfType<Button>()
                        .Any(button => button.Caption == "Home"));
                Button drives = PickerPart<Button>(owner, child, revision, "ButtonLabel", "Drives");
                Button back = PickerPart<Button>(owner, child, revision, "ButtonLabel", "Back");
                Button forward = PickerPart<Button>(owner, child, revision, "ButtonLabel", "Forward");
                Button newFolder = PickerPart<Button>(owner, child, revision, "ButtonLabel", "New folder");
                Button save = PickerPart<Button>(owner, child, revision, "ButtonLabel", "Save");
                TestingDialogPartLookup pickerCancel = GubbTestHost.ResolveDialogPartForTesting(
                    owner, child, revision, "ButtonLabel", "Cancel");
                Assert.That(pickerCancel.Status, Is.EqualTo("ok"), pickerCancel.Detail);
                Assert.That(save.IsEnabled, Is.True, "Save is available; an empty name is checked when it is invoked.");
                var placeButtons = UiNode.EnumerateAllElements(places).OfType<Button>()
                    .ToDictionary(button => button.Caption, StringComparer.Ordinal);

                foreach (FilePickerPlace destination in destinations)
                {
                    string expectedDirectory = Path.GetFullPath(destination.Path);
                    Assert.That(placeButtons.TryGetValue(destination.Name, out Button? placeButton), Is.True,
                        $"The actual {destination.Name} Places control must be present.");

                    Click(drives);
                    DrainPickerUntil(child, () => !browser.NavigationPending && browser.CurrentDirectory is null && list.Items.Count > 0);
                    Assert.That(newFolder.IsEnabled, Is.False, "New folder remains disabled while Drives has no current directory.");
                    Assert.That(back.IsEnabled, Is.True, "The user-initiated Drives location is in history.");
                    Assert.That(forward.IsEnabled, Is.False);

                    Click(placeButton!);
                    DrainPickerUntil(child, () => !browser.NavigationPending &&
                        string.Equals(browser.CurrentDirectory, expectedDirectory, StringComparison.OrdinalIgnoreCase));
                    Assert.That(browser.CurrentDirectory, Is.EqualTo(expectedDirectory));
                    Assert.That(newFolder.IsEnabled, Is.True);
                    Assert.That(back.IsEnabled, Is.True);
                    Assert.That(forward.IsEnabled, Is.False);

                    Click(back);
                    DrainPickerUntil(child, () => !browser.NavigationPending && browser.CurrentDirectory is null && list.Items.Count > 0);
                    Assert.That(newFolder.IsEnabled, Is.False);
                    Assert.That(forward.IsEnabled, Is.True);
                    Click(forward);
                    DrainPickerUntil(child, () => !browser.NavigationPending &&
                        string.Equals(browser.CurrentDirectory, expectedDirectory, StringComparison.OrdinalIgnoreCase));
                    Assert.That(browser.CurrentDirectory, Is.EqualTo(expectedDirectory));
                }

                Click(newFolder);
                Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted),
                    "The expanded folder row must have completed layout before its actions are looked up.");
                Button create = PickerPart<Button>(owner, child, revision, "ButtonLabel", "Create");
                Assert.That(create.IsEnabled, Is.True, "Create is available and validates the entered folder name when invoked.");
                TestingDialogPartLookup duplicateCancel = GubbTestHost.ResolveDialogPartForTesting(
                    owner, child, revision, "ButtonLabel", "Cancel", pickerCancel.Identity);
                Assert.That(duplicateCancel.Status, Is.EqualTo("ambiguous"),
                    "The folder row and picker each have a visible Cancel, so input must be refused.");
                Click((Button)Field(picker, "_cancelFolderButton"));
                Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted),
                    "The collapsed folder row must have completed layout before the picker Cancel is looked up again.");
                TestingDialogPartLookup currentCancel = GubbTestHost.ResolveDialogPartForTesting(
                    owner, child, revision, "ButtonLabel", "Cancel", pickerCancel.Identity);
                Assert.That(currentCancel.Status, Is.EqualTo("ok"), currentCancel.Detail);
                Assert.That(currentCancel.Control, Is.SameAs(pickerCancel.Control));
                Assert.That(child.TryInvoke((Button)currentCancel.Control!), Is.True);
                Assert.That(operation.IsCompleted, Is.True);
                Assert.That(operation.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
                Assert.That(child.State, Is.EqualTo(UiWindowState.Closed));
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
            }
            finally
            {
                if (child.State == UiWindowState.Open) Close(child);
            }
        });
    }

    [Test]
    public void Hosted_combo_box_popup_uses_owner_viewport_styles_and_resets_to_stock_rows()
    {
        var root = new UiRoot();
        var combo = new ComboBox(["Short", "A deliberately wider option"], text: "", suggestionsEnabled: false);
        SetPopupWitnessSize(combo);
        root.AddChild(combo);
        var authorSheet = new StyleSheet([
            StyleRule.ForViewport(".gubb-dropdown-popup .menu-item", [new ViewportRange(minWidth: 400)],
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(31))))
        ]);
        root.SetStyleSheets([authorSheet]);
        int valueChanges = 0;
        combo.ValueChanged += (_, _) => valueChanges++;

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiWindow popupWindow = owner.Context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions("ComboBox author popup styles", 640, 500, owner));
            TestNativeWindow native = popupWindow.GetOpenNativeWindow<TestNativeWindow>();
            try
            {
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                popupWindow.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
                TextBox editor = combo.Children.OfType<TextBox>().Single();
                Assert.That(popupWindow.TryFocus(editor), Is.True);
                Assert.That(popupWindow.RoutePopupKey(PopupKey.Down, repeat: false, UiKeyModifiers.None), Is.True);
                Assert.That(popupWindow.ConsumePopupKeyRelease(PopupKey.Down), Is.False,
                    "Down opens the ComboBox without creating Space or Enter release debt.");
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                DropDownListSession session = CurrentDropDownSession(popupWindow);
                Assert.That(session.IsOpen, Is.True);
                Assert.That(session.Bounds.Width, Is.GreaterThan(0));
                Assert.That(session.Bounds.Width, Is.LessThan(400),
                    "The fitted popup remains narrower than the 400-pixel owner viewport media threshold.");
                Assert.That(session.TryGetTestingSnapshot(out PopupComboTestingSnapshot? snapshot), Is.True);
                PopupComboTestingRow authoredRow = snapshot!.Rows.Single(row => row.Label == "A deliberately wider option");
                Assert.That(authoredRow.HasPlacement, Is.True);
                Assert.That(authoredRow.Visible.Width, Is.GreaterThan(0));
                Assert.That(authoredRow.Visible.Height, Is.GreaterThan(0));
                Assert.That(authoredRow.Bounds.Height, Is.EqualTo(31),
                    "The 400-pixel media threshold applies to the owner viewport rather than the fitted popup.");
                double x = authoredRow.Visible.X + authoredRow.Visible.Width / 2;
                double y = authoredRow.Visible.Y + authoredRow.Visible.Height / 2;
                Assert.That(authoredRow.Visible.Contains(x, y), Is.True);
                var left = new MenuPointerButton(MenuPointerButtonKind.Left);
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Press, left, x, y), Is.True);
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Release, left, x, y), Is.True);
                Assert.That(combo.SelectedIndex, Is.EqualTo(1));
                Assert.That(combo.Text, Is.EqualTo("A deliberately wider option"));
                Assert.That(valueChanges, Is.EqualTo(1));
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1));

                root.SetStyleSheets([]);
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                popupWindow.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
                Assert.That(popupWindow.TryFocus(editor), Is.True);
                Assert.That(popupWindow.RoutePopupKey(PopupKey.Down, repeat: false, UiKeyModifiers.None), Is.True);
                Assert.That(popupWindow.ConsumePopupKeyRelease(PopupKey.Down), Is.False,
                    "Down opens the ComboBox without creating Space or Enter release debt.");
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                DropDownListSession reset = CurrentDropDownSession(popupWindow);
                Assert.That(reset.TryGetTestingSnapshot(out PopupComboTestingSnapshot? resetSnapshot), Is.True);
                Assert.That(resetSnapshot!.Rows.Select(row => row.Bounds.Height), Is.All.EqualTo(28),
                    "Clearing the author sheet restores the stock 28-pixel minimum row height for both rows.");
                Assert.That(combo.SelectedIndex, Is.EqualTo(1));
                Assert.That(valueChanges, Is.EqualTo(1));
                Assert.That(popupWindow.RoutePopupKey(PopupKey.Escape, repeat: false, UiKeyModifiers.None), Is.True);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1));
                Close(popupWindow);
            }
            finally
            {
                if (popupWindow.State == UiWindowState.Open) Close(popupWindow);
            }
            Close(owner);
        });
    }

    [Test]
    public void Hosted_bound_dropdown_routes_pointer_and_keyboard_selection_and_retires_replaced_source()
    {
        var alpha = new BoundDropDownChoice("alpha", "Alpha");
        var beta = new BoundDropDownChoice("beta", "Beta");
        var model = new BoundDropDownModel([alpha, beta], "alpha");
        var root = new UiRoot();
        var choices = new DropDownList(Array.Empty<DropDownOption>());
        SetPopupWitnessSize(choices);
        root.AddChild(choices);
        using DropDownListBinding<BoundDropDownChoice> items = UiBinding.BindItemsOwned(choices, model,
            nameof(model.Items), source => source.Items,
            item => new DropDownOption(item.Name, item.Id), static () => true, null);
        using IDisposable selection = UiBinding.BindSelectedValue(items, model, nameof(model.SelectedId),
            source => source.SelectedId, (source, value) => source.SelectedId = value);

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiWindow popupWindow = owner.Context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions("Bound dropdown input", 640, 500, owner));
            TestNativeWindow native = popupWindow.GetOpenNativeWindow<TestNativeWindow>();
            try
            {
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                OpenPopupBySpace(popupWindow, choices);
                DropDownListSession pointerSession = CurrentDropDownSession(popupWindow);
                (double pointerX, double pointerY) = PopupRowCentre(pointerSession, "Beta");
                var left = new MenuPointerButton(MenuPointerButtonKind.Left);
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Press, left, pointerX, pointerY), Is.True);
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Release, left, pointerX, pointerY), Is.True);
                Assert.That((choices.SelectedValue, model.SelectedId), Is.EqualTo(("beta", "beta")));

                OpenPopupBySpace(popupWindow, choices);
                DropDownListSession replacedDuringPress = CurrentDropDownSession(popupWindow);
                (double pressedX, double pressedY) = PopupRowCentre(replacedDuringPress, "Alpha");
                int ownershipEndsBeforePress = native.EndMenuNativeOwnershipCount;
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Press, left, pressedX, pressedY), Is.True);
                Assert.That(native.IsMenuPointerCaptureHeld, Is.True);
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(ownershipEndsBeforePress));

                model.Items =
                [
                    new BoundDropDownChoice("gamma", "Gamma"),
                    new BoundDropDownChoice("beta", "Beta")
                ];

                Assert.That(replacedDuringPress.IsOpen, Is.False,
                    "Replacing bound options during a press retires the popup that owns the pointer-down target.");
                Assert.That(native.IsMenuPointerCaptureHeld, Is.False,
                    "Replacing bound options releases native pointer capture owned by the retired popup.");
                int ownershipEndsAfterReplacement = native.EndMenuNativeOwnershipCount;
                Assert.That(ownershipEndsAfterReplacement, Is.EqualTo(ownershipEndsBeforePress + 1),
                    "Replacing bound options ends the old popup's native ownership exactly once.");
                Assert.That((choices.SelectedValue, model.SelectedId), Is.EqualTo(("beta", "beta")));
                int writesBeforeRelease = model.SelectedIdWriteCount;
                _ = popupWindow.RoutePopupPointer(PopupPointerEvent.Release, left, pressedX, pressedY);
                Assert.That(native.IsMenuPointerCaptureHeld, Is.False);
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(ownershipEndsAfterReplacement),
                    "Releasing the retired popup's press must not end native ownership again.");
                Assert.That(model.SelectedIdWriteCount, Is.EqualTo(writesBeforeRelease),
                    "The release must not select Gamma at the old Alpha row or write the model again.");
                Assert.That((choices.SelectedValue, model.SelectedId), Is.EqualTo(("beta", "beta")));

                OpenPopupBySpace(popupWindow, choices);
                DropDownListSession retiredSession = CurrentDropDownSession(popupWindow);
                ObservableCollection<BoundDropDownChoice> retiredItems = model.Items;
                model.Items =
                [
                    new BoundDropDownChoice("beta", "Beta reloaded"),
                    new BoundDropDownChoice("gamma", "Gamma")
                ];

                Assert.That(retiredSession.IsOpen, Is.False,
                    "Replacing bound options while open retires the popup that was built from the old source.");
                Assert.That(choices.Options.Select(option => (option.Value, option.Text)),
                    Is.EqualTo(new[] { ("beta", "Beta reloaded"), ("gamma", "Gamma") }));
                retiredItems.Add(new BoundDropDownChoice("stale", "Stale source item"));
                Assert.That(choices.Options.Select(option => option.Value), Is.EqualTo(new[] { "beta", "gamma" }),
                    "The previous collection no longer changes the bound options.");

                OpenPopupBySpace(popupWindow, choices);
                Assert.That(popupWindow.RoutePopupKey(PopupKey.Down, repeat: false, UiKeyModifiers.None), Is.True);
                Assert.That(popupWindow.RoutePopupKey(PopupKey.Enter, repeat: false, UiKeyModifiers.None), Is.True);
                Assert.That((choices.SelectedValue, model.SelectedId), Is.EqualTo(("gamma", "gamma")));
                Close(popupWindow);
            }
            finally
            {
                if (popupWindow.State == UiWindowState.Open) Close(popupWindow);
            }
            Close(owner);
        });
    }

    [Test]
    public void Hosted_date_picker_popup_uses_owner_viewport_styles_and_resets_to_stock_bounds()
    {
        var root = new UiRoot();
        var picker = new DatePicker(new DateOnly(2026, 12, 10));
        SetPopupWitnessSize(picker);
        root.AddChild(picker);
        var authorSheet = new StyleSheet([
            StyleRule.ForViewport(".gubb-date-picker-popup", [new ViewportRange(minWidth: 400)],
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(360))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(300))))
        ]);
        root.SetStyleSheets([authorSheet]);
        var changes = new List<CalendarSelectionChangedEventArgs>();
        picker.SelectionChanged += (_, args) => changes.Add(args);

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiWindow popupWindow = owner.Context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions("DatePicker author popup styles", 640, 500, owner));
            TestNativeWindow native = popupWindow.GetOpenNativeWindow<TestNativeWindow>();
            try
            {
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                OpenPopupBySpace(popupWindow, picker);
                DatePickerSession session = CurrentDatePickerSession(popupWindow);
                Assert.That(session.IsOpen, Is.True);
                Assert.That((session.Bounds.Width, session.Bounds.Height), Is.EqualTo((360d, 300d)),
                    "The 400-pixel media rule applies at the 640-pixel owner viewport and supplies both calendar dimensions.");

                DateOnly selectedDate = new(2026, 12, 11);
                Calendar calendar = session.TestingCalendar ?? throw new InvalidOperationException(
                    "The normal child frame did not publish the current DatePicker calendar.");
                Assert.That(session.ValidateTestingDateLocator(picker.TestingIdentity, picker.AttachmentVersion,
                    session.TestingPopupGeneration, calendar.MappingRevision, calendar.DisplayMonth, selectedDate,
                    null, null, out _, out LogicalBounds visible, out _), Is.True);
                Assert.That(visible.Width, Is.GreaterThan(0));
                Assert.That(visible.Height, Is.GreaterThan(0));
                double x = visible.X + visible.Width / 2;
                double y = visible.Y + visible.Height / 2;
                Assert.That(session.ValidateTestingDateLocator(picker.TestingIdentity, picker.AttachmentVersion,
                    session.TestingPopupGeneration, calendar.MappingRevision, calendar.DisplayMonth, selectedDate,
                    x, y, out _, out _, out bool hit), Is.True);
                Assert.That(hit, Is.True, "The chosen point is inside the current visible date button.");
                var left = new MenuPointerButton(MenuPointerButtonKind.Left);
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Press, left, x, y), Is.True);
                Assert.That(popupWindow.RoutePopupPointer(PopupPointerEvent.Release, left, x, y), Is.True);
                Assert.That(picker.SelectedDate, Is.EqualTo(selectedDate));
                Assert.That(changes.Select(args => (args.OldDate, args.NewDate)),
                    Is.EqualTo(new[] { ((DateOnly?)new DateOnly(2026, 12, 10), (DateOnly?)selectedDate) }));
                Assert.That(native.IsMenuPointerCaptureHeld, Is.False);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1));

                root.SetStyleSheets([]);
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                OpenPopupBySpace(popupWindow, picker);
                DatePickerSession reset = CurrentDatePickerSession(popupWindow);
                Assert.That((reset.Bounds.Width, reset.Bounds.Height), Is.EqualTo((300d, 270d)),
                    "Clearing the author sheet restores the stock calendar dimensions.");
                Assert.That(picker.SelectedDate, Is.EqualTo(selectedDate));
                Assert.That(changes.Count, Is.EqualTo(1));
                Assert.That(popupWindow.RoutePopupKey(PopupKey.Escape, repeat: false, UiKeyModifiers.None), Is.True);
                Assert.That(native.IsMenuPointerCaptureHeld, Is.False);
                Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
                Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1));
                Close(popupWindow);
            }
            finally
            {
                if (popupWindow.State == UiWindowState.Open) Close(popupWindow);
            }
            Close(owner);
        });
    }

    [Test]
    public void Hosted_date_picker_selection_callback_can_open_a_successor_after_the_old_request_retires()
    {
        var root = new UiRoot();
        var picker = new DatePicker(new DateOnly(2026, 12, 10));
        SetPopupWitnessSize(picker);
        root.AddChild(picker);
        DatePickerSession? successor = null;
        DatePickerSession? original = null;
        PopupOpenRequest? originalRequest = null;
        PopupOpenRequest? successorRequest = null;
        int selectionChanges = 0;

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiWindow popupWindow = owner.Context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions("Date picker successor request witness", 640, 500, owner));
            TestNativeWindow native = popupWindow.GetOpenNativeWindow<TestNativeWindow>();
            try
            {
                Assert.That(popupWindow.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                picker.SelectionChanged += (_, args) =>
                {
                    selectionChanges++;
                    Assert.That(args.NewDate, Is.EqualTo(new DateOnly(2026, 12, 11)));
                    DatePickerSession retired = original ?? throw new InvalidOperationException(
                        "The original DatePicker session was not recorded before selection changed.");
                    Assert.That(retired.IsOpen, Is.False,
                        "The old calendar closes before the selection callback opens a successor.");
                    Assert.That(retired.Controls, Is.Null,
                        "The retired session releases its calendar coordinator before callbacks run.");
                    Assert.That(CurrentDatePickerRequest(retired), Is.Null,
                        "The retired session releases its opening request before callbacks run.");
                    Assert.That(originalRequest, Is.Not.Null);
                    Assert.That((bool)Field(originalRequest!, "_disposed"), Is.True,
                        "The old opening request is disposed before the successor opens.");
                    OpenPopupBySpace(popupWindow, picker);
                    successor = CurrentDatePickerSession(popupWindow);
                    successorRequest = CurrentDatePickerRequest(successor);
                };

                OpenPopupBySpace(popupWindow, picker);
                original = CurrentDatePickerSession(popupWindow);
                originalRequest = CurrentDatePickerRequest(original)
                    ?? throw new InvalidOperationException("The open DatePicker session has no request.");
                picker.SelectedDate = new DateOnly(2026, 12, 11);

                Assert.That(selectionChanges, Is.EqualTo(1));
                Assert.That((bool)Field(originalRequest!, "_disposed"), Is.True);
                Assert.That(successor, Is.Not.Null);
                Assert.That(successor, Is.Not.SameAs(original));
                Assert.That(successor!.IsOpen, Is.True,
                    "Completion of the old session does not retire the callback-opened successor.");
                Assert.That(CurrentDatePickerSession(popupWindow), Is.SameAs(successor));
                Assert.That(successorRequest, Is.SameAs(CurrentDatePickerRequest(successor)));
                Assert.That(successorRequest, Is.Not.Null);
                Assert.That((bool)Field(successorRequest!, "_disposed"), Is.False);
                Assert.That(native.MenuPointerCaptureChanges, Is.Empty,
                    "The callback-opened keyboard popup does not acquire native pointer capture.");
                Assert.That(picker.SelectedDate, Is.EqualTo(new DateOnly(2026, 12, 11)));
                Close(popupWindow);
            }
            finally
            {
                if (popupWindow.State == UiWindowState.Open) Close(popupWindow);
            }
            Close(owner);
        });
    }

    [Test]
    public void File_picker_row_double_click_cancels_movement_without_changing_keyboard_focus()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-picker-double-click-movement-");
        string path = Path.Combine(directory.FullName, "a.txt");
        File.WriteAllText(path, "alpha");

        try
        {
            RunActualForm((UiForm)CreateOwnerFixture(), owner =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                ValueTask<UiFilePickerResult> operation = owner.PickFileAsync(
                    new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: directory.FullName));
                (UiWindow child, _) = GetCurrentPickerChild(owner);

                try
                {
                    UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root)
                        .OfType<UiFileBrowser>().Single();
                    ListBox list = UiNode.EnumerateAllElements(child.Content.Root).OfType<ListBox>().Single();
                    DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName &&
                        !browser.NavigationPending && list.Items.Any(item => item.Text == "a.txt"));

                    ListItem item = list.Items.Single(candidate => candidate.Text == "a.txt");
                    Button row = list.Row(item)!;
                    Assert.That(child.Content.Root.TryGetLayoutBounds(row, out LayoutBox rowBounds), Is.True);
                    Assert.That(rowBounds.BorderBox.Width, Is.GreaterThan(18),
                        "The nine-unit excursion stays inside the same wide file row.");
                    double x = rowBounds.BorderBox.X + rowBounds.BorderBox.Width / 2;
                    double y = rowBounds.BorderBox.Y + rowBounds.BorderBox.Height / 2;
                    double outsideX = rowBounds.BorderBox.Right + 1;
                    Assert.That(rowBounds.BorderBox.Contains(outsideX, y), Is.False);

                    ControlCoordinator coordinator = child.Coordinator!;
                    ClickPickerRow(child, list, item);
                    var focus = child.CapturePickerInputFocus();
                    Assert.That(ReferenceEquals(focus.Control, row), Is.True,
                        "The first row click leaves keyboard focus on that row.");

                    coordinator.PointerMoved(x + 9, y);
                    coordinator.PointerMoved(x, y);
                    Assert.That(child.CapturePickerInputFocus(), Is.EqualTo(focus),
                        "A same-row excursion does not change keyboard focus.");
                    ClickPickerRow(child, list, item);
                    Assert.That(operation.IsCompleted, Is.False,
                        "The click after a nine-unit same-row excursion starts a new pair.");

                    coordinator.PointerMoved(outsideX, y);
                    coordinator.PointerMoved(x, y);
                    Assert.That(child.CapturePickerInputFocus(), Is.EqualTo(focus),
                        "Leaving and returning to the row does not change keyboard focus.");
                    ClickPickerRow(child, list, item);
                    Assert.That(operation.IsCompleted, Is.False,
                        "Returning to the row does not revive the cancelled pair.");

                    Assert.That(coordinator.PointerPressed(x, y), Is.True,
                        "The valid second pair is pressed on the row.");
                    coordinator.PointerMoved(x + 7, y);
                    coordinator.PointerReleased(x + 7, y);
                    DrainPickerUntil(child, () => operation.IsCompleted);

                    UiFilePickerResult result = operation.Result;
                    Assert.That(result.Status, Is.EqualTo(UiFilePickerStatus.Selected));
                    Assert.That(result.Path, Is.EqualTo(path));
                    Assert.That(child.State, Is.EqualTo(UiWindowState.Closed),
                        "The fresh within-tolerance pair completes the picker once and retires its child.");
                    Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
                }
                finally
                {
                    if (child.State == UiWindowState.Open) Close(child);
                    if (owner.State == UiWindowState.Open) Close(owner);
                }
            });
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public void PickFilesAsync_filters_and_navigates_live_selection_then_validates_and_returns_display_order()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-multiple-picker-");
        string nested = Directory.CreateDirectory(Path.Combine(directory.FullName, "nested")).FullName;
        File.WriteAllText(Path.Combine(directory.FullName, "a.txt"), "alpha");
        File.WriteAllText(Path.Combine(directory.FullName, "b.md"), "bravo");
        File.WriteAllText(Path.Combine(directory.FullName, "c.txt"), "charlie");
        File.WriteAllText(Path.Combine(nested, "nested.txt"), "nested");
        var filters = new[]
        {
            new UiFilePickerFilter("Text files", [".txt"]),
            new UiFilePickerFilter("Markdown files", [".md"])
        };

        try
        {
            RunActualForm((UiForm)CreateOwnerFixture(), owner =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                ValueTask<UiFilePickerMultipleResult> operation = owner.PickFilesAsync(
                    new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: directory.FullName, filters: filters));
                (UiWindow child, long revision) = GetCurrentPickerChild(owner);
                ListBox list = UiNode.EnumerateAllElements(child.Content.Root).OfType<ListBox>().Single();
                UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending &&
                    list.Items.Any(item => item.Text == "a.txt") && list.Items.Any(item => item.Text == "b.md"));
                ListItem first = list.Items.Single(item => item.Text == "a.txt");
                ListItem markdown = list.Items.Single(item => item.Text == "b.md");
                ClickPickerRow(child, list, first);
                ClickPickerRow(child, list, markdown, shift: true);
                Assert.That(list.SelectedItems.Select(item => item.Text), Is.EqualTo(new[] { "a.txt", "b.md" }),
                    "A real shifted row gesture selects the displayed range.");

                DropDownList filter = UiNode.EnumerateAllElements(child.Content.Root).OfType<DropDownList>().Single();
                filter.SelectedIndex = 0;
                DrainPickerUntil(child, () => list.Items.Any(item => item.Text == "a.txt") &&
                    list.Items.Any(item => item.Text == "c.txt") && !list.Items.Any(item => item.Text == "b.md") &&
                    list.SelectedItems.Select(item => item.Text).SequenceEqual(new[] { "a.txt" }));
                string[] visibleTextFiles = list.Items.Select(item => item.Text)
                    .Where(name => name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)).ToArray();
                Assert.That(visibleTextFiles, Is.EqualTo(new[] { "a.txt", "c.txt" }));
                Assert.That(list.Items.Any(item => item.Text == "nested"), Is.True,
                    "The suffix filter applies to files while retaining navigable directories.");
                Assert.That(list.Items.Any(item => item.Text == "b.md"), Is.False);
                Assert.That(list.SelectedItems.Select(item => item.Text), Is.EqualTo(new[] { "a.txt" }),
                    "Changing the filter drops the ineligible selection while retaining the eligible row.");

                TextBox location = PickerPart<TextBox>(owner, child, revision, "FilePickerLocation", null);
                location.Text = nested;
                Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Go")), Is.True);
                DrainPickerUntil(child, () => browser.CurrentDirectory == nested && !browser.NavigationPending &&
                    list.Items.Any(item => item.Text == "nested.txt"));
                Assert.That(list.Items.Select(item => item.Text), Is.EqualTo(new[] { "nested.txt" }));
                Assert.That(list.SelectedItems, Is.Empty, "Navigating to another directory clears the prior selection.");

                location.Text = directory.FullName;
                Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Go")), Is.True);
                DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending &&
                    filter.SelectedIndex == 0 && list.Items.Any(item => item.Text == "a.txt") &&
                    list.Items.Any(item => item.Text == "c.txt") && !list.Items.Any(item => item.Text == "b.md"));
                filter.SelectedIndex = 2;
                DrainPickerUntil(child, () => list.Items.Any(item => item.Text == "b.md") &&
                    list.Items.Any(item => item.Text == "c.txt"));

                first = list.Items.Single(item => item.Text == "a.txt");
                ListItem last = list.Items.Single(item => item.Text == "c.txt");
                ClickPickerRow(child, list, last);
                ClickPickerRow(child, list, first, control: true);
                Assert.That(list.SelectedItems, Is.EqualTo(new[] { first, last }),
                    "The current selection is stored in displayed order even when rows are added in reverse order.");
                string[] displayedPaths = list.Items.Where(item => list.SelectedItems.Contains(item))
                    .Select(item => Path.Combine(directory.FullName, item.Text)).ToArray();

                File.Delete(Path.Combine(directory.FullName, "c.txt"));
                Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Open")), Is.True);
                DrainPickerUntil(child, () => child.State == UiWindowState.Open && !operation.IsCompleted &&
                    UiNode.EnumerateAllElements(child.Content.Root).OfType<Label>()
                        .Any(label => label.Text == "That file does not exist."));
                Assert.That(operation.IsCompleted, Is.False,
                    "One invalid member leaves the whole batch unaccepted and the chooser available for correction.");
                Assert.That(owner.IsOwnerModalInputBlocked, Is.True);
                Assert.That(owner.TryGetOwnerModalTestingChild(out UiWindow stillOpen, out OwnerModalTestingRole role,
                    out long stillCurrentRevision), Is.True);
                Assert.That((stillOpen, role, stillCurrentRevision), Is.EqualTo((child, OwnerModalTestingRole.FilePicker, revision)));
                Assert.That(UiNode.EnumerateAllElements(child.Content.Root).OfType<Label>()
                    .Any(label => label.Text == "That file does not exist."), Is.True,
                    "The failed member has a visible validation explanation instead of returning a partial result.");

                File.WriteAllText(Path.Combine(directory.FullName, "c.txt"), "charlie restored");
                Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Open")), Is.True);
                DrainPickerUntil(child, () => operation.IsCompleted);
                Assert.That(operation.IsCompleted, Is.True);
                UiFilePickerMultipleResult result = operation.Result;
                Assert.That(result.Status, Is.EqualTo(UiFilePickerStatus.Selected));
                Assert.That(result.Paths, Is.EqualTo(displayedPaths),
                    "Validation returns the full selected batch in current displayed order after the missing member is restored.");
                Assert.Throws<NotSupportedException>(() => ((IList<string>)result.Paths)[0] = "changed",
                    "The returned path order is a read-only snapshot.");
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
                Assert.That(child.State, Is.EqualTo(UiWindowState.Closed));
                Close(owner);
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void PickFilesAsync_reports_failed_child_cleanup_without_returning_selected_paths()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-multiple-picker-retirement-failure-");
        File.WriteAllText(Path.Combine(directory.FullName, "a.txt"), "alpha");
        File.WriteAllText(Path.Combine(directory.FullName, "b.txt"), "bravo");
        var cleanupFailure = new InvalidOperationException("Multiple picker child cleanup sentinel");

        try
        {
            Exception failure = Assert.Catch<Exception>(() => RunActualForm((UiForm)CreateOwnerFixture(), (owner, _) =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                ValueTask<UiFilePickerMultipleResult> operation = owner.PickFilesAsync(
                    new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: directory.FullName));
                (UiWindow child, long revision) = GetCurrentPickerChild(owner);
                try
                {
                    UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                    ListBox list = UiNode.EnumerateAllElements(child.Content.Root).OfType<ListBox>().Single();
                    DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending &&
                        list.Items.Any(item => item.Text == "a.txt") && list.Items.Any(item => item.Text == "b.txt"));
                    ClickPickerRow(child, list, list.Items.Single(item => item.Text == "a.txt"));
                    ClickPickerRow(child, list, list.Items.Single(item => item.Text == "b.txt"), control: true);
                    Assert.That(list.SelectedItems.Select(item => item.Text), Is.EqualTo(new[] { "a.txt", "b.txt" }));

                    Button open = PickerPart<Button>(owner, child, revision, "ButtonLabel", "Open");
                    TestRenderSession renderer = (TestRenderSession)Field(child, "_renderSession");
                    renderer.NextRetireFailure = cleanupFailure;
                    Assert.That(child.TryInvoke(open), Is.True);
                    DrainPickerUntil(child, () => operation.IsCompleted);

                    Assert.That(operation.IsCompleted, Is.True);
                    Assert.That(operation.Result.Status, Is.EqualTo(UiFilePickerStatus.Failed));
                    Assert.That(operation.Result.Paths, Is.Empty);
                    Assert.That(child.State, Is.EqualTo(UiWindowState.Closed));
                    Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
                }
                finally
                {
                    if (child.State == UiWindowState.Open) Close(child);
                    if (owner.State == UiWindowState.Open) Close(owner);
                }
            }, captureNativeFailures: true))!;

            AssertOnlyLeafError(failure, cleanupFailure);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void Cancelled_picker_remembers_the_last_user_navigated_folder()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-picker-remembered-folder-");
        string nested = Directory.CreateDirectory(Path.Combine(directory.FullName, "nested")).FullName;
        try
        {
            RunActualForm((UiForm)CreateOwnerFixture(), owner =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                ValueTask<UiFilePickerResult> operation = owner.PickFileAsync(
                    new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: directory.FullName));
                (UiWindow child, long revision) = GetCurrentPickerChild(owner);
                UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending);

                TextBox location = PickerPart<TextBox>(owner, child, revision, "FilePickerLocation", null);
                location.Text = nested;
                Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Go")), Is.True);
                DrainPickerUntil(child, () => browser.CurrentDirectory == nested && !browser.NavigationPending);
                Assert.That(operation.IsCompleted, Is.False);

                Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Cancel")), Is.True);
                Assert.That(operation.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
                Assert.That(owner.Context.CaptureLastFilePickerFolder().Folder, Is.EqualTo(nested),
                    "A normal Cancel returns the last eligible user destination to the next picker operation.");
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void Open_folder_picker_selects_a_directory_or_empty_current_location_and_cancels_cleanly()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-open-folder-picker-");
        string selectedFolder = Directory.CreateDirectory(Path.Combine(directory.FullName, "selected")).FullName;
        string emptyFolder = Directory.CreateDirectory(Path.Combine(directory.FullName, "empty")).FullName;
        File.WriteAllText(Path.Combine(directory.FullName, "ordinary.txt"), "not a folder row");
        var fileFilter = new UiFilePickerFilter("Text files", [".txt"]);

        try
        {
            RunActualForm((UiForm)CreateOwnerFixture(), owner =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                UiFilePickerResult filtered = owner.PickFileAsync(new UiFilePickerOptions(
                    UiFilePickerMode.OpenFolder, startingDirectory: directory.FullName, filters: [fileFilter])).Result;
                UiFilePickerResult named = owner.PickFileAsync(new UiFilePickerOptions(
                    UiFilePickerMode.OpenFolder, startingDirectory: directory.FullName, suggestedFileName: "note.txt")).Result;
                Assert.That(filtered.Status, Is.EqualTo(UiFilePickerStatus.Unsupported));
                Assert.That(named.Status, Is.EqualTo(UiFilePickerStatus.Unsupported));
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False,
                    "File-only options are refused before reserving the owner.");
                Assert.Throws<ArgumentException>(() => owner.PickFilesAsync(
                    new UiFilePickerOptions(UiFilePickerMode.OpenFolder)));

                ValueTask<UiFilePickerResult> selected = owner.PickFileAsync(new UiFilePickerOptions(
                    UiFilePickerMode.OpenFolder, startingDirectory: directory.FullName));
                (UiWindow child, long revision) = GetCurrentPickerChild(owner);
                UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                ListBox list = UiNode.EnumerateAllElements(child.Content.Root).OfType<ListBox>().Single();
                DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending);
                Assert.That(list.Items.Select(item => item.Text), Is.EqualTo(new[] { "empty", "selected" }));
                TestingDialogPartLookup fileName = GubbTestHost.ResolveDialogPartForTesting(
                    owner, child, revision, "FileName", null);
                Assert.That(fileName.Status, Is.EqualTo("unsupported"));

                ListItem selectedRow = list.Items.Single(item => item.Text == "selected");
                ClickPickerRow(child, list, selectedRow);
                Directory.Delete(selectedFolder);
                Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Select folder")), Is.True);
                DrainPickerUntil(child, () => child.State == UiWindowState.Open &&
                    UiNode.EnumerateAllElements(child.Content.Root).OfType<Label>()
                        .Any(label => label.Text == "The file system could not inspect that location."));
                Assert.That(selected.IsCompleted, Is.False,
                    "A removed selected directory is rejected and leaves the chooser open for correction.");
                Assert.That(owner.IsOwnerModalInputBlocked, Is.True);

                Directory.CreateDirectory(selectedFolder);
                Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Select folder")), Is.True);
                DrainPickerUntil(child, () => selected.IsCompleted);
                Assert.That((selected.Result.Status, selected.Result.Path),
                    Is.EqualTo((UiFilePickerStatus.Selected, selectedFolder)));
                Assert.That(selected.Result.OverwriteConfirmed, Is.False);
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False);

                ValueTask<UiFilePickerResult> current = owner.PickFileAsync(new UiFilePickerOptions(
                    UiFilePickerMode.OpenFolder, startingDirectory: emptyFolder));
                (child, revision) = GetCurrentPickerChild(owner);
                browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                list = UiNode.EnumerateAllElements(child.Content.Root).OfType<ListBox>().Single();
                DrainPickerUntil(child, () => browser.CurrentDirectory == emptyFolder && !browser.NavigationPending);
                Assert.That(list.Items, Is.Empty, "The current folder can be selected even when it contains no entries.");
                Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Select folder")), Is.True);
                DrainPickerUntil(child, () => current.IsCompleted);
                Assert.That((current.Result.Status, current.Result.Path),
                    Is.EqualTo((UiFilePickerStatus.Selected, emptyFolder)));

                ValueTask<UiFilePickerResult> cancelled = owner.PickFileAsync(new UiFilePickerOptions(
                    UiFilePickerMode.OpenFolder, startingDirectory: directory.FullName));
                (child, revision) = GetCurrentPickerChild(owner);
                browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending);
                Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Cancel")), Is.True);
                Assert.That(cancelled.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
                Close(owner);
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void Workbench_folder_scan_cancellation_keeps_the_sample_open_and_allows_a_retry()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-workbench-folder-cancel-");
        Directory.CreateDirectory(Path.Combine(directory.FullName, "listing"));

        try
        {
            RunWorkbench(directory, owner =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                UiInstance instance = FormInstance(owner);
                TextEditor editor = instance.Find<TextEditor>("editor")!;
                Label fixture = instance.Find<Label>("fixture")!;
                Label status = instance.Find<Label>("status")!;
                Button openFolder = instance.Find<Button>("open-folder")!;
                Button cancelScan = instance.Find<Button>("cancel-scan")!;
                string originalText = editor.Text;
                string originalFixture = fixture.Text;
                string sampleFile = Path.Combine(directory.FullName, "SampleProject", "notes.txt");
                string originalSampleFile = File.ReadAllText(sampleFile);

                StartWorkbenchFolderScan(owner, directory.FullName);
                Assert.That(cancelScan.IsEnabled, Is.True,
                    "The real scan request is active before the queued scan result is drained.");
                Assert.That(owner.TryInvoke(cancelScan), Is.True);
                Assert.That(status.Text, Is.EqualTo("Cancelling folder listing…"));

                DrainPickerUntil(owner,
                    () => status.Text == "Folder listing cancelled." && openFolder.IsEnabled);

                Assert.That(editor.Text, Is.EqualTo(originalText));
                Assert.That(editor.IsReadOnly, Is.False);
                Assert.That(fixture.Text, Is.EqualTo(originalFixture));
                Assert.That(File.ReadAllText(sampleFile), Is.EqualTo(originalSampleFile));

                Assert.That(owner.TryInvoke(openFolder), Is.True, "Open Folder can be retried after cancellation.");
                (UiWindow child, long revision) = GetCurrentPickerChild(owner);
                UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending);
                Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Cancel")), Is.True);
                DrainPickerUntil(owner,
                    () => status.Text == "Folder selection cancelled." && openFolder.IsEnabled);

                Assert.That(editor.Text, Is.EqualTo(originalText));
                Assert.That(fixture.Text, Is.EqualTo(originalFixture));
                Assert.That(File.ReadAllText(sampleFile), Is.EqualTo(originalSampleFile));
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void Workbench_queued_file_switch_can_be_superseded_without_clearing_the_new_prompt()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-workbench-switch-supersede-");
        try
        {
            RunWorkbench(directory, (owner, view) =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                ResizeHostedTestWindow(owner, 520, 320);
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                UiInstance instance = FormInstance(owner);
                TreeView tree = instance.Find<TreeView>("tree")!;
                TextEditor editor = instance.Find<TextEditor>("editor")!;
                Label status = instance.Find<Label>("status")!;
                Label fixture = instance.Find<Label>("fixture")!;
                Label active = instance.Find<Label>("active")!;
                Button openSample = instance.Find<Button>("open-sample")!;
                UiElement fixtureRow = instance.Find<UiElement>("fixture-row")!;
                UiElement toolbar = instance.Find<UiElement>("toolbar")!;
                editor.Text = "Keep this draft while choosing another file.";

                TreeNode openDocument = tree.Nodes.Single(node => node.Text == "notes.txt");
                TreeNode folder = tree.Nodes.Single(node => node.Text == "docs");
                TreeNode targetFile = folder.Nodes.Single(node => node.Text == "overview.txt");
                tree.SelectedNode = targetFile;
                Assert.That(tree.SelectedNode, Is.SameAs(openDocument),
                    "A dirty file switch stores its target but keeps the current file selected while its prompt is queued.");

                tree.SelectedNode = folder;
                Assert.That(tree.SelectedNode, Is.SameAs(folder));
                Assert.That(status.Text, Is.EqualTo("Folder: docs. Choose a file to open it."));
                tree.SelectedNode = targetFile;
                Assert.That(tree.SelectedNode, Is.SameAs(openDocument));

                TestNativeWindow native = owner.GetOpenNativeWindow<TestNativeWindow>();
                Assert.That(native.WaitAndDrainPosted(), Is.EqualTo(2),
                    "The stale prompt post and replacement prompt post are both drained in order.");
                object? pendingPrompt = Field(view, "_pendingPrompt");
                Assert.That(pendingPrompt, Is.Not.Null,
                    "The stale prompt callback must not clear the later file selection.");
                Assert.That(Field(pendingPrompt!, "TargetPath"), Is.EqualTo("docs/overview.txt"));
                Assert.That(Field(pendingPrompt!, "IsShown"), Is.True,
                    "The replacement request owns the prompt callback after it is shown.");
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                UiElement promptCard = UiNode.EnumerateAllElements(owner.Content.Root)
                    .Single(element => element.Classes.Contains("gubb-prompt"));
                Assert.That(owner.Content.Root.TryGetLayoutBounds(promptCard, out LayoutBox promptBounds), Is.True);
                Assert.That(owner.Content.Root.TryGetLayoutBounds(fixture, out LayoutBox fixtureBounds), Is.True);
                Assert.That(owner.Content.Root.TryGetLayoutBounds(active, out LayoutBox activeBounds), Is.True);
                Assert.That(owner.Content.Root.TryGetLayoutBounds(editor, out LayoutBox editorBounds), Is.True);
                Assert.That(owner.Content.Root.TryGetLayoutBounds(openSample, out LayoutBox openSampleBounds), Is.True);
                Assert.That(owner.Content.Root.TryGetLayoutBounds(fixtureRow, out LayoutBox fixtureRowBounds), Is.True);
                Assert.That(owner.Content.Root.TryGetLayoutBounds(toolbar, out LayoutBox toolbarBounds), Is.True);
                Assert.Multiple(() =>
                {
                    Assert.That(openSampleBounds.BorderBox.Right, Is.LessThanOrEqualTo(fixtureRowBounds.BorderBox.Right));
                    Assert.That(openSampleBounds.BorderBox.Width, Is.GreaterThan(0));
                    Assert.That(promptBounds.BorderBox.X, Is.GreaterThanOrEqualTo(0));
                    Assert.That(promptBounds.BorderBox.Right, Is.LessThanOrEqualTo(520));
                    Assert.That(promptBounds.BorderBox.Bottom, Is.LessThanOrEqualTo(320));
                    Assert.That(promptBounds.BorderBox.Y, Is.GreaterThanOrEqualTo(activeBounds.BorderBox.Bottom));
                    Assert.That(promptBounds.BorderBox.Y, Is.GreaterThan(editorBounds.BorderBox.Y + 18));
                    Assert.That(promptBounds.BorderBox.Intersects(fixtureBounds.BorderBox), Is.False);
                    Assert.That(promptBounds.BorderBox.Intersects(toolbarBounds.BorderBox), Is.False);
                });
                TestingDialogPartLookup cancel = GubbTestHost.ResolvePromptActionForTesting(owner, "cancel", "Cancel", null);
                Assert.That(cancel.Status, Is.EqualTo("ok"));
                Assert.That(owner.TryInvoke((Button)cancel.Control!), Is.True);
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
                Assert.That(editor.Text, Is.EqualTo("Keep this draft while choosing another file."));
                Assert.That(File.ReadAllText(Path.Combine(directory.FullName, "SampleProject", "notes.txt")),
                    Is.EqualTo("Welcome to your sample project.\n\nEdit this file to get started.\n"));
                Close(owner);
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void Workbench_file_switch_discard_keeps_draft_when_target_disappears_and_allows_retry()
    {
        VerifyWorkbenchFileSwitchAfterTargetRemoval("discard");
    }

    [Test]
    public void Workbench_file_switch_save_keeps_draft_when_target_disappears_and_allows_retry()
    {
        VerifyWorkbenchFileSwitchAfterTargetRemoval("save");
    }

    private static void VerifyWorkbenchFileSwitchAfterTargetRemoval(string action)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory($"gubb-workbench-file-retry-{action}-");
        try
        {
            RunWorkbench(directory, owner =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                UiInstance instance = FormInstance(owner);
                TreeView tree = instance.Find<TreeView>("tree")!;
                TextEditor editor = instance.Find<TextEditor>("editor")!;
                Label status = instance.Find<Label>("status")!;
                TreeNode notesNode = tree.Nodes.Single(node => node.Text == "notes.txt");
                TreeNode overviewNode = tree.Nodes.Single(node => node.Text == "docs").Nodes
                    .Single(node => node.Text == "overview.txt");
                string sampleRoot = Path.Combine(directory.FullName, "SampleProject");
                string notesPath = Path.Combine(sampleRoot, "notes.txt");
                string overviewPath = Path.Combine(sampleRoot, "docs", "overview.txt");
                byte[] originalNotesBytes = File.ReadAllBytes(notesPath);
                const string draft = "Draft retained while the selected file is unavailable.";
                const string recreatedOverview = "# Recreated overview\n\nThe file can be opened on retry.\n";
                byte[] expectedSavedNotesBytes = originalNotesBytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)
                    ? [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(draft)]
                    : Encoding.UTF8.GetBytes(draft);

                editor.Text = draft;
                tree.SelectedNode = overviewNode;
                Assert.That(tree.SelectedNode, Is.SameAs(notesNode),
                    "The unsaved document stays selected while the switch prompt is queued.");

                TestNativeWindow native = owner.GetOpenNativeWindow<TestNativeWindow>();
                Assert.That(native.WaitAndDrainPosted(), Is.EqualTo(1),
                    "Draining the owner post opens the file-switch prompt.");
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

                File.Delete(overviewPath);
                InvokeWorkbenchPromptAction(owner, action);

                Assert.That(status.Text, Does.StartWith("Could not read docs/overview.txt:"));
                Assert.That(editor.Text, Is.EqualTo(draft));
                Assert.That(tree.SelectedNode, Is.SameAs(notesNode));
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
                Assert.That(File.Exists(overviewPath), Is.False);
                if (action == "save")
                {
                    Assert.That(File.ReadAllBytes(notesPath), Is.EqualTo(expectedSavedNotesBytes),
                        "Save writes the draft to notes before the missing target is reported.");
                }
                else
                {
                    Assert.That(File.ReadAllBytes(notesPath), Is.EqualTo(originalNotesBytes),
                        "Discard does not write the draft when the target cannot be opened.");
                }

                File.WriteAllText(overviewPath, recreatedOverview, new UTF8Encoding(false));
                tree.SelectedNode = overviewNode;
                if (action == "discard")
                {
                    Assert.That(tree.SelectedNode, Is.SameAs(notesNode),
                        "The retained draft requires an ordinary second prompt on retry.");
                    Assert.That(native.WaitAndDrainPosted(), Is.EqualTo(1));
                    Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                    InvokeWorkbenchPromptAction(owner, "discard");
                }

                Assert.That(tree.SelectedNode, Is.SameAs(overviewNode));
                Assert.That(editor.Text, Is.EqualTo(recreatedOverview));
                Assert.That(status.Text, Is.EqualTo("Opened docs/overview.txt."));
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False);

                if (action == "discard")
                {
                    const string closeDraft = "Keep this second draft after a later close veto.";
                    editor.Text = closeDraft;
                    owner.RequestClose();
                    Assert.That(native.WaitAndDrainPosted(), Is.EqualTo(1));
                    Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

                    EventHandler<CancelEventArgs> veto = (_, args) => args.Cancel = true;
                    owner.CloseRequested += veto;
                    try
                    {
                        InvokeWorkbenchPromptAction(owner, "discard");
                    }
                    finally
                    {
                        owner.CloseRequested -= veto;
                    }

                    Assert.That(owner.State, Is.EqualTo(UiWindowState.Open));
                    Assert.That(editor.Text, Is.EqualTo(closeDraft));

                    owner.RequestClose();
                    Assert.That(native.WaitAndDrainPosted(), Is.EqualTo(1));
                    Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                    InvokeWorkbenchPromptAction(owner, "save");

                    Assert.That(owner.State, Is.EqualTo(UiWindowState.Closed));
                    Assert.That(File.ReadAllBytes(overviewPath), Is.EqualTo(Encoding.UTF8.GetBytes(closeDraft)));
                    return;
                }

                Close(owner);
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void InvokeWorkbenchPromptAction(UiWindow owner, string action)
    {
        string label = action switch
        {
            "save" => "Save",
            "discard" => "Discard",
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        TestingDialogPartLookup lookup = GubbTestHost.ResolvePromptActionForTesting(owner, action, label, null);
        Assert.That(lookup.Status, Is.EqualTo("ok"));
        Assert.That(lookup.Control, Is.TypeOf<Button>());
        Button button = (Button)lookup.Control!;
        Assert.That(owner.TryInvoke(button), Is.True,
            $"The current {label} action is invoked through the prompt owner.");
    }

    [Test]
    public void Workbench_later_close_veto_keeps_a_folder_scan_active()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-workbench-close-veto-scan-");
        Directory.CreateDirectory(Path.Combine(directory.FullName, "listing"));
        try
        {
            RunWorkbench(directory, owner =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                StartWorkbenchFolderScan(owner, directory.FullName);
                UiInstance instance = FormInstance(owner);
                Button openFolder = instance.Find<Button>("open-folder")!;
                Button cancelScan = instance.Find<Button>("cancel-scan")!;
                Assert.That(cancelScan.IsEnabled, Is.True);
                Assert.That(openFolder.IsEnabled, Is.False);

                EventHandler<CancelEventArgs> veto = (_, args) => args.Cancel = true;
                owner.CloseRequested += veto;
                try
                {
                    owner.RequestClose();
                    Assert.That(owner.State, Is.EqualTo(UiWindowState.Open));
                    Assert.That(cancelScan.IsEnabled, Is.True,
                        "A later close veto leaves the Workbench scan and its Cancel Scan action available.");
                    Assert.That(openFolder.IsEnabled, Is.False);
                }
                finally { owner.CloseRequested -= veto; }

                Assert.That(owner.TryInvoke(cancelScan), Is.True);
                Label status = instance.Find<Label>("status")!;
                DrainPickerUntil(owner, () => status.Text == "Folder listing cancelled." && openFolder.IsEnabled);
                Close(owner);
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void Workbench_long_find_keeps_full_queries_out_of_the_status_label()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-workbench-long-find-");
        try
        {
            RunWorkbench(directory, (owner, view) =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                UiInstance instance = FormInstance(owner);
                TextEditor editor = instance.Find<TextEditor>("editor")!;
                TextBox query = instance.Find<TextBox>("find-query")!;
                Label status = instance.Find<Label>("status")!;
                string matchingQuery = new string('x', 4_096);
                string missingQuery = matchingQuery[..^1] + "?";
                MethodInfo findNext = view.GetType().GetMethod("FindNext", BindingFlags.Instance | BindingFlags.NonPublic)!;
                MethodInfo findPrevious = view.GetType().GetMethod("FindPrevious", BindingFlags.Instance | BindingFlags.NonPublic)!;

                editor.Text = matchingQuery;
                query.Text = matchingQuery;
                Assert.That(query.Text, Is.EqualTo(matchingQuery));
                Assert.That(editor.SelectionStart, Is.Zero);
                Assert.That(editor.SelectionLength, Is.EqualTo(matchingQuery.Length));
                Assert.That(status.Text, Is.EqualTo("Match found."));
                findNext.Invoke(view, null);
                Assert.That(status.Text, Is.EqualTo("Match found."));
                findPrevious.Invoke(view, null);
                Assert.That(status.Text, Is.EqualTo("Match found."));

                query.Text = missingQuery;
                Assert.That(query.Text, Is.EqualTo(missingQuery));
                Assert.That(editor.Text, Is.EqualTo(matchingQuery));
                Assert.That(status.Text, Is.EqualTo("No match."));
                findNext.Invoke(view, null);
                Assert.That(status.Text, Is.EqualTo("No match."));
                findPrevious.Invoke(view, null);
                Assert.That(status.Text, Is.EqualTo("No match."));
                Close(owner);
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void Text_editor_save_as_completion_reports_later_edits_and_keeps_the_saved_snapshot()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-text-editor-saveas-later-edit-");
        Assembly playground = Assembly.Load("Gubb.Playground.Win32");
        Type sampleType = playground.GetType("Gubb.Playground.TextEditorThemesFormSample", throwOnError: true)!;
        object sample = Activator.CreateInstance(sampleType, BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [false, true, directory.FullName, null], culture: null)!;

        UiWindow? owner = null;
        UiWindow? pickerChild = null;
        try
        {
            using IDisposable sampleLifetime = (IDisposable)sample;
            UiRoot root = (UiRoot)Field(sample, "Root");
            UiInstance instance = root.Children.OfType<UiInstance>().Single();
            TextEditor editor = instance.Find<TextEditor>("text-editor-theme-editor")!;
            Button saveAs = instance.Find<Button>("text-editor-save-as")!;
            Label status = instance.Find<Label>("text-editor-theme-status")!;
            MethodInfo attachWindow = sampleType.GetMethod("AttachWindow", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var native = new TestNativeContext((window, _) =>
            {
                owner = window;
                Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                const string savedSnapshotText = "The copy keeps this text.";
                const string laterEditorText = "This edit remains in the editor.";
                string destination = Path.Combine(directory.FullName, "copy.txt");
                byte[] savedSnapshot = new UTF8Encoding(false, true).GetBytes(savedSnapshotText);

                editor.Text = savedSnapshotText;
                Assert.That(window.TryInvoke(saveAs), Is.True);

                (UiWindow child, long revision) = GetCurrentPickerChild(window);
                pickerChild = child;
                UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending);

                editor.Text = laterEditorText;
                TextBox fileName = PickerPart<TextBox>(window, child, revision, "FileName", null);
                fileName.Text = "copy.txt";
                Button save = PickerPart<Button>(window, child, revision, "ButtonLabel", "Save");
                Assert.That(child.TryInvoke(save), Is.True);

                DrainPickerUntil(child, () => child.State == UiWindowState.Closed);
                DrainPickerUntil(window, () => status.Text ==
                    "Saved copy.txt. The text was edited after saving started." && saveAs.IsEnabled);

                Assert.That(editor.Text, Is.EqualTo(laterEditorText));
                Assert.That(File.ReadAllBytes(destination), Is.EqualTo(savedSnapshot));
            }, independentLoopFailure: null, captureNativeFailures: false, nativeShowObserved: null,
                clipboardNative: false, fileDropNative: false);
            using var context = new UiContext(native, new UiRendering(new TestRenderFactory()),
                new UiContextOptions(UiExitMode.Explicit));
            UiWindow window = context.OpenWindow(UiContent.Automatic(root),
                new UiWindowOptions("Text Editor Save As test", 900, 650, Frame: UiFrameMode.GubbDrawn));
            attachWindow.Invoke(sample, [window]);
            context.Run();
        }
        finally
        {
            if (pickerChild is { State: UiWindowState.Open }) pickerChild.RequestClose();
            if (owner is { State: UiWindowState.Open }) owner.RequestClose();
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public void Workbench_folder_scan_close_retires_a_queued_result_without_changing_the_document()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-workbench-folder-close-");
        Directory.CreateDirectory(Path.Combine(directory.FullName, "listing"));

        try
        {
            RunWorkbench(directory, owner =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                UiInstance instance = FormInstance(owner);
                TextEditor editor = instance.Find<TextEditor>("editor")!;
                Label fixture = instance.Find<Label>("fixture")!;
                string originalText = editor.Text;
                string originalFixture = fixture.Text;
                string sampleFile = Path.Combine(directory.FullName, "SampleProject", "notes.txt");
                string originalSampleFile = File.ReadAllText(sampleFile);

                StartWorkbenchFolderScan(owner, directory.FullName);
                TestNativeWindow native = owner.GetOpenNativeWindow<TestNativeWindow>();
                Assert.That(SpinWait.SpinUntil(() => native.Posts.HasPending, TimeSpan.FromSeconds(5)), Is.True,
                    "The completed folder scan did not queue its owner-window result.");

                Close(owner);
                Assert.That(owner.State, Is.EqualTo(UiWindowState.Closed));
                Assert.That(native.Posts.HasPending, Is.False,
                    "Closing the window removes the queued completion before native resources are destroyed.");
                Assert.That(editor.Text, Is.EqualTo(originalText));
                Assert.That(fixture.Text, Is.EqualTo(originalFixture));
                Assert.That(File.ReadAllText(sampleFile), Is.EqualTo(originalSampleFile));
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void PickFilesAsync_rejects_save_mode_before_reservation_and_cancels_without_paths()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-multiple-picker-cancel-");
        try
        {
            RunActualForm((UiForm)CreateOwnerFixture(), owner =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                Assert.Throws<ArgumentException>(() => owner.PickFilesAsync(new UiFilePickerOptions(UiFilePickerMode.SaveAs)));
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False,
                    "A multi-file Save As request is refused before reserving the owner.");

                UiFilePickerMultipleResult unsupported = owner.PickFilesAsync(new UiFilePickerOptions(
                    UiFilePickerMode.Open, UiFilePickerProvider.Native)).Result;
                Assert.That(unsupported.Status, Is.EqualTo(UiFilePickerStatus.Unsupported));
                Assert.That(unsupported.Detail, Is.EqualTo("Native file pickers are not available yet."));
                Assert.That(unsupported.Paths, Is.Empty);
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False,
                    "An unavailable native provider returns explicitly without opening a chooser.");

                ValueTask<UiFilePickerMultipleResult> cancelled = owner.PickFilesAsync(
                    new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: directory.FullName));
                (UiWindow child, long revision) = GetCurrentPickerChild(owner);
                UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending);
                Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Cancel")), Is.True);
                Assert.That(cancelled.IsCompleted, Is.True);
                Assert.That(cancelled.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
                Assert.That(cancelled.Result.Paths, Is.Empty);
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False);

                ValueTask<UiFilePickerMultipleResult> ownerClosed = owner.PickFilesAsync(
                    new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: directory.FullName));
                (child, revision) = GetCurrentPickerChild(owner);
                browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending);
                Close(owner);
                Assert.That(ownerClosed.IsCompleted, Is.True);
                Assert.That(ownerClosed.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
                Assert.That(ownerClosed.Result.Paths, Is.Empty);
                Assert.That(owner.State, Is.EqualTo(UiWindowState.Closed));
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void JobsDesk_picker_awaits_commit_save_failure_cancel_and_declined_replace_on_the_UI_thread()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-jobsdesk-await-");
        string savedPath = Path.Combine(directory.FullName, "saved-quote.json");
        string conflictPath = Path.Combine(directory.FullName, "conflict-quote.json");
        byte[] conflictingBytes = Encoding.UTF8.GetBytes("created after picker selection");
        IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
        QuoteDraft draft = drafts[0];
        QuoteLine line = draft.Lines[0];

        try
        {
            RunActualForm(new JobsDeskView(drafts), owner =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                UiInstance root = FormInstance(owner);
                DataGrid grid = root.Find<DataGrid>("line-grid")!;
                Button saveQuote = root.Find<Button>("save-quote")!;
                Button openQuote = root.Find<Button>("open-quote")!;
                Label status = root.Find<Label>("status")!;

                Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
                grid.GetFocusCellEditor(0, 1)!.Text = "7";
                Assert.That(grid.HasPendingEdit, Is.True);
                Assert.That(owner.TryInvoke(saveQuote), Is.True);

                Assert.Multiple(() =>
                {
                    Assert.That(grid.HasPendingEdit, Is.False,
                        "Starting Save commits the current grid edit before opening the picker.");
                    Assert.That(line.Quantity, Is.EqualTo(7));
                    Assert.That(saveQuote.IsEnabled, Is.False);
                    Assert.That(openQuote.IsEnabled, Is.False,
                        "Open cannot start while Save owns the file action.");
                    Assert.That(owner.TryInvoke(openQuote), Is.False,
                        "A second file command is refused while the Save picker is open.");
                    Assert.That(owner.IsOwnerModalInputBlocked, Is.True);
                });

                ChooseSaveDestination(owner, savedPath);
                DrainPickerUntil(owner, () => status.Text == $"Saved {draft.Customer.Name} to {savedPath}.");
                JobsDeskView.QuoteFile saved = JobsDeskView.ReadQuote(savedPath);
                Assert.Multiple(() =>
                {
                    Assert.That(saved.Lines[0].Quantity, Is.EqualTo(7));
                    Assert.That(draft.IsDirty, Is.False);
                    Assert.That(saveQuote.IsEnabled, Is.True);
                    Assert.That(openQuote.IsEnabled, Is.True);
                });

                Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
                grid.GetFocusCellEditor(0, 1)!.Text = "8";
                Assert.That(owner.TryInvoke(saveQuote), Is.True);
                ChooseSaveDestination(owner, conflictPath);
                File.WriteAllBytes(conflictPath, conflictingBytes);
                DrainPickerUntil(owner, () => status.Text.StartsWith("The quote was not saved:", StringComparison.Ordinal));

                Assert.Multiple(() =>
                {
                    Assert.That(line.Quantity, Is.EqualTo(8));
                    Assert.That(draft.IsDirty, Is.True,
                        "A successful picker followed by a failed atomic write must not mark the draft saved.");
                    Assert.That(File.ReadAllBytes(conflictPath), Is.EqualTo(conflictingBytes),
                        "The file created after picker approval must remain unchanged.");
                    Assert.That(Directory.GetFiles(directory.FullName, ".conflict-quote.json.*.tmp"), Is.Empty,
                        "The failed atomic write must remove its temporary file.");
                    Assert.That(saveQuote.IsEnabled, Is.True);
                });

                Assert.That(owner.TryInvoke(saveQuote), Is.True);
                (UiWindow cancelChild, long cancelRevision) = GetCurrentPickerChild(owner);
                Assert.That(cancelChild.TryInvoke(PickerPart<Button>(owner, cancelChild, cancelRevision,
                    "ButtonLabel", "Cancel")), Is.True);
                DrainPickerUntil(owner, () => status.Text == "The quote was not saved: cancelled.");
                Assert.That(draft.IsDirty, Is.True,
                    "Cancelling Save leaves the current quote draft dirty.");

                Assert.That(owner.TryInvoke(openQuote), Is.True);
                OpenPickerPath(owner, savedPath);

                DrainPickerUntil(owner, () => UiNode.EnumerateAllElements(owner.Content.Root)
                    .OfType<Button>().Any(button => button.IsAttached && button.Caption == "Cancel"));
                Assert.That(draft.IsDirty, Is.True,
                    "Opening a quote over a dirty draft asks for confirmation before replacing it.");
                Button cancel = UiNode.EnumerateAllElements(owner.Content.Root).OfType<Button>()
                    .Single(button => button.IsAttached && button.Caption == "Cancel");
                Assert.That(owner.TryInvoke(cancel), Is.True);
                Assert.Multiple(() =>
                {
                    Assert.That(status.Text, Is.EqualTo("Opening the quote was cancelled; its existing draft remains."));
                    Assert.That(draft.IsDirty, Is.True);
                    Assert.That(line.Quantity, Is.EqualTo(8));
                    Assert.That(openQuote.IsEnabled, Is.True,
                        "The replacement prompt releases the file-action busy state after Cancel.");
                });

                Close(owner);
            });
        }
        finally
        {
            if (Directory.Exists(directory.FullName)) Directory.Delete(directory.FullName, recursive: true);
        }
    }

    [TestCase("HTML")]
    [TestCase("Qt")]
    [TestCase("XAML")]
    public void JobsDesk_routes_save_and_reopen_a_corrected_quantity(string routeName)
    {
        var route = CreateRoute(routeName);
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-jobsdesk-roundtrip-");
        string savedPath = Path.Combine(directory.FullName, "corrected-quote.json");

        try
        {
            RunActualForm(route.Form, owner =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                UiInstance root = FormInstance(owner);
                DataGrid grid = root.Find<DataGrid>(route.GridId)!;
                Button save = root.Find<Button>(route.SaveId)!;
                Button open = root.Find<Button>(route.OpenId)!;
                Label total = root.Find<Label>(route.TotalId)!;
                Label status = root.Find<Label>("status")!;

                Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
                TextBox quantity = grid.GetFocusCellEditor(0, 1)!;
                quantity.Text = "77777";
                Assert.That(grid.TryCommitEdit(), Is.False);
                Assert.That(grid.TestingDraftText, Is.EqualTo("77777"));
                Assert.That(route.Quantity(), Is.EqualTo(2));

                quantity.Text = "7";
                Assert.That(owner.TryInvoke(save), Is.True);
                ChooseSaveDestination(owner, savedPath);
                DrainPickerUntil(owner, () => status.Text.StartsWith("Saved ", StringComparison.Ordinal));
                Assert.That(route.ReadSavedQuantity(savedPath), Is.EqualTo(7));
                Assert.Multiple(() =>
                {
                    Assert.That(grid.GetCellText(0, 1), Is.EqualTo("7"));
                    Assert.That(grid.GetCellText(0, 3), Is.EqualTo("£87.50"));
                    Assert.That(total.Text, Is.EqualTo("£127.45"));
                });

                Assert.That(grid.SelectCell(0, 1, beginEdit: true), Is.True);
                grid.GetFocusCellEditor(0, 1)!.Text = "3";
                Assert.That(grid.TryCommitEdit(), Is.True);
                Assert.That(route.Quantity(), Is.EqualTo(3));

                Assert.That(owner.TryInvoke(open), Is.True);
                OpenPickerPath(owner, savedPath);
                DrainPickerUntil(owner, () => UiNode.EnumerateAllElements(owner.Content.Root)
                    .OfType<Button>().Any(button => button.IsAttached && button.Caption == "Discard"));
                Button discard = UiNode.EnumerateAllElements(owner.Content.Root).OfType<Button>()
                    .Single(button => button.IsAttached && button.Caption == "Discard");
                Assert.That(owner.TryInvoke(discard), Is.True);
                DrainPickerUntil(owner, () => status.Text.StartsWith("Opened ", StringComparison.Ordinal));

                Assert.Multiple(() =>
                {
                    Assert.That(grid.GetCellText(0, 1), Is.EqualTo("7"));
                    Assert.That(grid.GetCellText(0, 3), Is.EqualTo("£87.50"));
                    Assert.That(total.Text, Is.EqualTo("£127.45"));
                    Assert.That(route.Quantity(), Is.EqualTo(7));
                });

                Close(owner);
            });
        }
        finally
        {
            if (Directory.Exists(directory.FullName)) directory.Delete(recursive: true);
        }

        static (UiForm Form, string GridId, string SaveId, string OpenId, string TotalId,
            Func<int> Quantity, Func<string, int> ReadSavedQuantity) CreateRoute(string name)
        {
            switch (name)
            {
                case "HTML":
                {
                    IReadOnlyList<QuoteDraft> drafts = QuoteDraft.CreateSamples();
                    return (new JobsDeskView(drafts), "line-grid", "save-quote", "open-quote", "quote-total",
                        () => drafts[0].Lines[0].Quantity,
                        path => JobsDeskView.ReadQuote(path).Lines[0].Quantity);
                }
                case "Qt":
                {
                    var drafts = JobsDeskQt::Gubb.JobsDesk.QuoteDraft.CreateSamples();
                    return (new JobsDeskQt::Gubb.JobsDesk.JobsDeskView(drafts), "line_grid", "save_quote", "open_quote", "quote_total",
                        () => drafts[0].Lines[0].Quantity,
                        path => JobsDeskQt::Gubb.JobsDesk.JobsDeskView.ReadQuote(path).Lines[0].Quantity);
                }
                case "XAML":
                {
                    var drafts = JobsDeskXaml::Gubb.JobsDesk.QuoteDraft.CreateSamples();
                    return (new JobsDeskXaml::Gubb.JobsDesk.JobsDeskView(drafts), "line-grid", "save-quote", "open-quote", "quote-total",
                        () => drafts[0].Lines[0].Quantity,
                        path => JobsDeskXaml::Gubb.JobsDesk.JobsDeskView.ReadQuote(path).Lines[0].Quantity);
                }
                default:
                    throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown Jobs Desk route.");
            }
        }
    }

    private static void ChooseSaveDestination(UiWindow owner, string path)
    {
        (UiWindow child, long revision) = NavigatePickerToDirectory(owner, path);
        string selectedFileName = Path.GetFileName(path);
        TextBox fileName = PickerPart<TextBox>(owner, child, revision, "FileName", null);
        fileName.Text = selectedFileName;
        Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Save")), Is.True);
        DrainPickerUntil(child, () => child.State == UiWindowState.Closed);
    }

    private static void OpenPickerPath(UiWindow owner, string path)
    {
        (UiWindow child, long revision) = NavigatePickerToDirectory(owner, path);
        string fileName = Path.GetFileName(path);
        ListBox files = UiNode.EnumerateAllElements(child.Content.Root).OfType<ListBox>().Single();
        DrainPickerUntil(child, () => files.Items.Any(item => item.Text == fileName));
        ClickPickerRow(child, files, files.Items.Single(item => item.Text == fileName));
        Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Open")), Is.True);
        DrainPickerUntil(child, () => child.State == UiWindowState.Closed);
    }

    private static (UiWindow Child, long Revision) NavigatePickerToDirectory(UiWindow owner, string path)
    {
        string directoryPath = Path.GetDirectoryName(path)
            ?? throw new ArgumentException("The picker path must have a parent directory.", nameof(path));
        (UiWindow child, long revision) = GetCurrentPickerChild(owner);
        UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
        DrainPickerUntil(child, () => browser.CurrentDirectory is not null && !browser.NavigationPending);
        TextBox location = PickerPart<TextBox>(owner, child, revision, "FilePickerLocation", null);
        location.Text = directoryPath;
        Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Go")), Is.True);
        DrainPickerUntil(child, () => browser.CurrentDirectory == directoryPath && !browser.NavigationPending);
        return (child, revision);
    }

    [Test]
    public void Picker_file_named_cancel_and_reopened_cancel_use_distinct_current_identities()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-picker-cancel-row-identity-");
        File.WriteAllText(Path.Combine(directory.FullName, "Cancel"), "file contents");

        try
        {
            RunActualForm((UiForm)CreateOwnerFixture(), owner =>
            {
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                ValueTask<UiFilePickerResult> firstOperation = owner.PickFileAsync(
                    new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: directory.FullName));
                (UiWindow firstChild, long firstRevision) = GetCurrentPickerChild(owner);
                UiFileBrowser firstBrowser = UiNode.EnumerateAllElements(firstChild.Content.Root)
                    .OfType<UiFileBrowser>().Single();
                DrainPickerUntil(firstChild, () => firstBrowser.CurrentDirectory == directory.FullName &&
                    !firstBrowser.NavigationPending && firstBrowser.CurrentRows.Any(row => row.Entry.Name == "Cancel"));

                TestingDialogPartLookup cancelFile = GubbTestHost.ResolveDialogPartForTesting(
                    owner, firstChild, firstRevision, "FileRow", "Cancel");
                Assert.That(cancelFile.Status, Is.EqualTo("ok"), cancelFile.Detail);
                Assert.That(cancelFile.Control, Is.Not.Null);
                TestingDialogPartLookup firstCancel = GubbTestHost.ResolveDialogPartForTesting(
                    owner, firstChild, firstRevision, "ButtonLabel", "Cancel");
                Assert.That(firstCancel.Status, Is.EqualTo("ok"), firstCancel.Detail);
                Assert.That(firstCancel.Identity, Is.Not.Null.And.Not.Empty);
                Assert.That(firstCancel.Control, Is.Not.SameAs(cancelFile.Control));

                Assert.That(firstChild.TryInvoke((Button)firstCancel.Control!), Is.True);
                Assert.That(firstOperation.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False);

                ValueTask<UiFilePickerResult> secondOperation = owner.PickFileAsync(
                    new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: directory.FullName));
                (UiWindow secondChild, long secondRevision) = GetCurrentPickerChild(owner);
                UiFileBrowser secondBrowser = UiNode.EnumerateAllElements(secondChild.Content.Root)
                    .OfType<UiFileBrowser>().Single();
                DrainPickerUntil(secondChild, () => secondBrowser.CurrentDirectory == directory.FullName &&
                    !secondBrowser.NavigationPending && secondBrowser.CurrentRows.Any(row => row.Entry.Name == "Cancel"));

                TestingDialogPartLookup staleCancel = GubbTestHost.ResolveDialogPartForTesting(
                    owner, secondChild, secondRevision, "ButtonLabel", "Cancel", firstCancel.Identity);
                Assert.That(staleCancel.Status, Is.EqualTo("stale"));
                TestingDialogPartLookup currentCancel = GubbTestHost.ResolveDialogPartForTesting(
                    owner, secondChild, secondRevision, "ButtonLabel", "Cancel");
                Assert.That(currentCancel.Status, Is.EqualTo("ok"), currentCancel.Detail);
                Assert.That(currentCancel.Identity, Is.Not.EqualTo(firstCancel.Identity));
                Assert.That(secondChild.TryInvoke((Button)currentCancel.Control!), Is.True);
                Assert.That(secondOperation.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
                Close(owner);
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void Picker_host_accepts_current_part_id_and_rejects_mismatched_part_envelopes()
    {
        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            ValueTask<UiFilePickerResult> operation = owner.PickFileAsync(
                new UiFilePickerOptions(UiFilePickerMode.Open));
            (UiWindow child, long revision) = GetCurrentPickerChild(owner);
            Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            using var connection = new GubbTestHost.Connection(owner, owner.Posts);
            MethodInfo observeDialog = typeof(GubbTestHost.Connection).GetMethod("ObserveDialog",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            TestingObservation binding = (TestingObservation)observeDialog.Invoke(connection,
                [new TestingRequest
                {
                    DialogProtocol = "gubb-dialog-v1",
                    DialogRole = OwnerModalTestingRole.FilePicker.ToString(),
                    DialogTitle = child.TestingWindowTitle
                }, CancellationToken.None])!;
            Assert.That(binding.Status, Is.EqualTo("ok"));
            Assert.That(binding.DialogToken, Is.Not.Null.And.Not.Empty);

            MethodInfo observeScopedDialog = typeof(GubbTestHost.Connection).GetMethod("ObserveScopedDialog",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            TestingObservation ObserveScoped(TestingRequest request) =>
                (TestingObservation)observeScopedDialog.Invoke(connection, [request, CancellationToken.None])!;

            var locationRequest = new TestingRequest
            {
                DialogToken = binding.DialogToken,
                Id = "gubb-dialog-file-picker-location",
                DialogPart = "FilePickerLocation"
            };
            TestingObservation location = ObserveScoped(locationRequest);
            Assert.That(location.Status, Is.EqualTo("ok"), location.Detail);

            TestingObservation wrongId = ObserveScoped(locationRequest with { Id = "gubb-dialog-file-name" });
            Assert.That(wrongId.Status, Is.EqualTo("invalid"), wrongId.Detail);

            TestingObservation forbiddenLabel = ObserveScoped(locationRequest with { DialogLabel = "unexpected" });
            Assert.That(forbiddenLabel.Status, Is.EqualTo("invalid"), forbiddenLabel.Detail);

            TestingObservation currentAfterRefusals = ObserveScoped(locationRequest);
            Assert.That(currentAfterRefusals.Status, Is.EqualTo("ok"), currentAfterRefusals.Detail);

            Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Cancel")), Is.True);
            Assert.That(operation.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
            Assert.That(child.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
            Close(owner);
        });
    }

    [Test]
    public void Built_in_file_picker_reset_to_empty_owner_theme_tracks_later_owner_changes()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-picker-empty-owner-theme-");
        StyleSheet childPin = new([], ThemeAppearance.Dark);
        StyleSheet nextOwnerTheme = new([], ThemeAppearance.Light);

        try
        {
            RunActualForm((UiForm)CreateOwnerFixture(), owner =>
            {
                owner.Content.Root.SetThemeStyleSheets([]);
                Assert.That(owner.Content.Root.ThemeStyleSheets, Is.Empty,
                    "The owner deliberately supplies an empty theme list.");
                Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                ValueTask<UiFilePickerResult> operation = owner.PickFileAsync(
                    new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: directory.FullName));
                (UiWindow child, long revision) = GetCurrentPickerChild(owner);
                UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending);

                Assert.That(child.Content.Root.ThemeStyleSheets, Is.Empty,
                    "The built-in picker starts from the owner's explicit empty theme list.");
                child.Content.Root.SetThemeStyleSheets([childPin]);
                Assert.That(child.Content.Root.ThemeStyleSheets, Is.EqualTo(new[] { childPin }));

                owner.Context.InheritContextTheme(child);
                Assert.That(child.Content.Root.ThemeStyleSheets, Is.Empty,
                    "Resetting the picker removes its local theme pin, even when the owner's theme is empty.");

                owner.Content.Root.SetThemeStyleSheets([nextOwnerTheme]);
                Assert.That(child.Content.Root.ThemeStyleSheets, Is.EqualTo(new[] { nextOwnerTheme }),
                    "A reset picker resumes following later owner theme changes.");

                Button cancel = PickerPart<Button>(owner, child, revision, "ButtonLabel", "Cancel");
                Assert.That(child.TryInvoke(cancel), Is.True);
                Assert.That(operation.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
                Close(owner);
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void File_picker_cancellation_during_vetoed_owner_close_uses_one_deferred_child_close()
    {
        using var cancellation = new CancellationTokenSource();
        RunActualForm((UiForm)CreateOwnerFixture(), (owner, drainPosted) =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            ValueTask<UiFilePickerResult> operation = owner.PickFileAsync(
                new UiFilePickerOptions(UiFilePickerMode.Open), cancellation.Token);
            (UiWindow child, _) = GetCurrentPickerChild(owner);

            EventHandler<CancelEventArgs> vetoOwnerClose = (_, args) =>
            {
                cancellation.Cancel();
                args.Cancel = true;
            };
            owner.CloseRequested += vetoOwnerClose;
            try { owner.RequestClose(); }
            finally { owner.CloseRequested -= vetoOwnerClose; }

            Assert.That(owner.State, Is.EqualTo(UiWindowState.Open), "The owner close remains vetoed.");
            Assert.That(operation.IsCompleted, Is.False,
                "Cancellation is deferred until the owner has finished checking whether it may close.");
            Assert.That(child.State, Is.EqualTo(UiWindowState.Open),
                "The child remains open until its deferred cancellation close is drained.");

            TestNativeWindow childNative = child.GetOpenNativeWindow<TestNativeWindow>();
            int childCloseCount = 0;
            child.CloseRequested += (_, _) => childCloseCount++;

            Assert.That(childNative.WaitAndDrainPosted(), Is.GreaterThan(0),
                "The posted cancellation and any unrelated owner work are drained after the veto returns.");
            Assert.That(childCloseCount, Is.EqualTo(1), "The deferred cancellation requests one child close.");
            Assert.That(childNative.DestroyCount, Is.EqualTo(1), "The child native window is destroyed once.");
            Assert.That(operation.IsCompleted, Is.True);
            Assert.That(operation.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
            Assert.That(child.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(owner.State, Is.EqualTo(UiWindowState.Open));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
            Close(owner);
        });
    }

    [Test]
    public void File_picker_cancellation_before_during_and_after_open_retires_child_and_allows_reopen()
    {
        using var beforeOpen = new CancellationTokenSource();
        using var duringShow = new CancellationTokenSource();
        using var afterOpen = new CancellationTokenSource();
        beforeOpen.Cancel();

        UiWindow? childCancelledDuringShow = null;
        int showCount = 0;
        CancellationTokenSource? cancelNextShow = null;
        Action<UiWindow> observeShow = window =>
        {
            showCount++;
            if (cancelNextShow is not { } cancellation) return;

            cancelNextShow = null;
            childCancelledDuringShow = window;
            cancellation.Cancel();
        };

        RunActualForm((UiForm)CreateOwnerFixture(), (owner, drainPosted) =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            int ownerShowCount = showCount;

            ValueTask<UiFilePickerResult> cancelledBeforeOpen = owner.PickFileAsync(
                new UiFilePickerOptions(UiFilePickerMode.Open), beforeOpen.Token);
            Assert.That(cancelledBeforeOpen.IsCompleted, Is.True);
            Assert.That(cancelledBeforeOpen.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
            Assert.That(showCount, Is.EqualTo(ownerShowCount),
                "A token cancelled before Open does not show a child window.");

            cancelNextShow = duringShow;
            ValueTask<UiFilePickerResult> cancelledDuringShow = owner.PickFileAsync(
                new UiFilePickerOptions(UiFilePickerMode.Open), duringShow.Token);
            Assert.That(cancelNextShow, Is.Null, "The native Show hook observed and cancelled the child.");
            Assert.That(childCancelledDuringShow, Is.Not.Null);
            Assert.That(cancelledDuringShow.IsCompleted, Is.True);
            Assert.That(cancelledDuringShow.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
            Assert.That(childCancelledDuringShow!.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);

            ValueTask<UiFilePickerResult> cancelledFromWorker = owner.PickFileAsync(
                new UiFilePickerOptions(UiFilePickerMode.Open), afterOpen.Token);
            (UiWindow workerCancelledChild, _) = GetCurrentPickerChild(owner);
            Task.Run(afterOpen.Cancel).GetAwaiter().GetResult();
            Assert.That(cancelledFromWorker.IsCompleted, Is.False,
                "Worker cancellation is delivered through the owner's normal posted work.");
            Assert.That(drainPosted(), Is.GreaterThan(0));
            Assert.That(cancelledFromWorker.IsCompleted, Is.True);
            Assert.That(cancelledFromWorker.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
            Assert.That(workerCancelledChild.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);

            ValueTask<UiFilePickerResult> reopened = owner.PickFileAsync(
                new UiFilePickerOptions(UiFilePickerMode.Open));
            (UiWindow reopenedChild, long revision) = GetCurrentPickerChild(owner);
            Assert.That(reopenedChild.State, Is.EqualTo(UiWindowState.Open));
            Assert.That(reopenedChild.TryInvoke(PickerPart<Button>(owner, reopenedChild, revision,
                "ButtonLabel", "Cancel")), Is.True);
            Assert.That(reopened.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
            Assert.That(reopenedChild.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
            Close(owner);
        }, nativeShowObserved: observeShow);
    }

    [Test]
    public void Hosted_picker_location_shortcuts_select_the_path_and_consume_repeat_without_refocusing()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-picker-location-shortcuts-");
        File.WriteAllText(Path.Combine(directory.FullName, "keep.txt"), "keep");
        try
        {
            RunActualForm((UiForm)CreateOwnerFixture(), owner =>
            {
                UiWindow? child = null;
                try
                {
                    Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                    ValueTask<UiFilePickerResult> operation = owner.PickFileAsync(
                        new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: directory.FullName));
                    (UiWindow currentChild, long revision) = GetCurrentPickerChild(owner);
                    child = currentChild;
                    UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                    DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending &&
                        browser.CurrentRows.Any(row => row.Entry.Name == "keep.txt"));

                    TextBox location = PickerPart<TextBox>(owner, child, revision, "FilePickerLocation", null);
                    TextBox fileName = PickerPart<TextBox>(owner, child, revision, "FileName", null);
                    fileName.Text = "keep.txt";
                    // The fake native host omits the normal WM_SETFOCUS notification; this does not choose a target.
                    child.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
                    Assert.That(child.TryFocus(fileName), Is.True);
                    Assert.That(fileName.IsFocused, Is.True);

                    Assert.That(child.PickerEditShortcutPressed('l', UiKeyModifiers.Control, repeat: false), Is.True);
                    Assert.That(location.IsFocused, Is.True);
                    Assert.That(fileName.IsFocused, Is.False);
                    Assert.That(location.Text, Is.EqualTo(directory.FullName));
                    Assert.That(location.SelectionStart, Is.Zero);
                    Assert.That(location.SelectionLength, Is.EqualTo(directory.FullName.Length));
                    Assert.That(fileName.Text, Is.EqualTo("keep.txt"));

                    Assert.That(child.TryFocus(fileName), Is.True);
                    fileName.Select(1, 2);
                    location.Select(1, 2);
                    Assert.That(child.PickerEditShortcutPressed('L', UiKeyModifiers.Control, repeat: true), Is.True);
                    Assert.That(fileName.IsFocused, Is.True);
                    Assert.That(location.IsFocused, Is.False);
                    Assert.That(fileName.SelectionStart, Is.EqualTo(1));
                    Assert.That(fileName.SelectionLength, Is.EqualTo(2));
                    Assert.That(location.SelectionStart, Is.EqualTo(1));
                    Assert.That(location.SelectionLength, Is.EqualTo(2));
                    Assert.That(fileName.Text, Is.EqualTo("keep.txt"));
                    Assert.That(location.Text, Is.EqualTo(directory.FullName));

                    Assert.That(child.PickerEditShortcutPressed('d', UiKeyModifiers.Alt, repeat: false), Is.True);
                    Assert.That(location.IsFocused, Is.True);
                    Assert.That(fileName.IsFocused, Is.False);
                    Assert.That(location.SelectionStart, Is.Zero);
                    Assert.That(location.SelectionLength, Is.EqualTo(directory.FullName.Length));
                    Assert.That(location.Text, Is.EqualTo(directory.FullName));

                    Assert.That(child.TryFocus(fileName), Is.True);
                    Assert.That(child.PickerEditShortcutPressed('D', UiKeyModifiers.Control, repeat: false), Is.False);
                    Assert.That(child.PickerEditShortcutPressed('L', UiKeyModifiers.Control | UiKeyModifiers.Shift, repeat: false), Is.False);
                    Assert.That(fileName.IsFocused, Is.True);
                    Assert.That(location.IsFocused, Is.False);
                    Assert.That(fileName.Text, Is.EqualTo("keep.txt"));
                    Assert.That(location.Text, Is.EqualTo(directory.FullName));
                    Assert.That(location.SelectionStart, Is.Zero);
                    Assert.That(location.SelectionLength, Is.EqualTo(directory.FullName.Length));
                    Assert.That(browser.CurrentDirectory, Is.EqualTo(directory.FullName));
                    Assert.That(browser.NavigationPending, Is.False);
                    Assert.That(operation.IsCompleted, Is.False);

                    Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Cancel")), Is.True);
                    Assert.That(operation.IsCompleted, Is.True);
                    Assert.That(operation.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
                    Assert.That(child.State, Is.EqualTo(UiWindowState.Closed));
                    Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
                }
                finally
                {
                    if (child is { State: UiWindowState.Open }) Close(child);
                    if (owner.State == UiWindowState.Open) Close(owner);
                }
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void Hosted_picker_history_shortcuts_follow_parent_history_and_stop_detaches_the_picker_route()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-picker-history-shortcuts-");
        string nested = Directory.CreateDirectory(Path.Combine(directory.FullName, "nested")).FullName;
        File.WriteAllText(Path.Combine(directory.FullName, "root.txt"), "root");
        File.WriteAllText(Path.Combine(nested, "nested.txt"), "nested");
        try
        {
            RunActualForm((UiForm)CreateOwnerFixture(), owner =>
            {
                UiWindow? child = null;
                try
                {
                    Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                    ValueTask<UiFilePickerResult> operation = owner.PickFileAsync(
                        new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: nested));
                    (UiWindow currentChild, long revision) = GetCurrentPickerChild(owner);
                    child = currentChild;
                    var list = UiNode.EnumerateAllElements(child.Content.Root).OfType<ListBox>().Single();
                    UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
                    object request = Field(owner, "_filePickerRequest");
                    UiFilePickerBrowser originalBrowser = (UiFilePickerBrowser)(request.GetType()
                        .GetProperty("Browser", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(request)
                        ?? throw new InvalidOperationException("The current file picker request has no browser."));
                    DrainPickerUntil(child, () => browser.CurrentDirectory == nested && !browser.NavigationPending &&
                        list.Items.Select(item => item.Text).SequenceEqual(["nested.txt"]));

                    Assert.That(browser.CurrentDirectory, Is.EqualTo(nested));
                    Assert.That(list.Items.Select(item => item.Text), Is.EqualTo(new[] { "nested.txt" }));
                    Assert.That(operation.IsCompleted, Is.False);
                    Assert.That(owner.IsOwnerModalInputBlocked, Is.True);
                    Assert.That(child.PickerHistoryKeyPressed(repeat: false, modifiers: UiKeyModifiers.Alt, backward: true), Is.False);
                    Assert.That(child.PickerHistoryKeyPressed(repeat: false, modifiers: UiKeyModifiers.Alt, backward: false), Is.False);
                    Assert.That(browser.NavigationPending, Is.False);
                    Assert.That(browser.CurrentDirectory, Is.EqualTo(nested));

                    Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Up")), Is.True);
                    DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending &&
                        list.Items.Select(item => item.Text).SequenceEqual(["nested", "root.txt"]));
                    Assert.That(browser.CurrentDirectory, Is.EqualTo(directory.FullName));
                    Assert.That(list.Items.Select(item => item.Text), Is.EqualTo(new[] { "nested", "root.txt" }));

                    Assert.That(child.PickerHistoryKeyPressed(repeat: true, modifiers: UiKeyModifiers.Alt, backward: true), Is.False);
                    Assert.That(child.PickerHistoryKeyPressed(repeat: false, modifiers: UiKeyModifiers.Control, backward: true), Is.False);
                    Assert.That(browser.CurrentDirectory, Is.EqualTo(directory.FullName));
                    Assert.That(browser.NavigationPending, Is.False);
                    Assert.That(list.Items.Select(item => item.Text), Is.EqualTo(new[] { "nested", "root.txt" }));

                    Assert.That(child.PickerHistoryKeyPressed(repeat: false, modifiers: UiKeyModifiers.Alt, backward: true), Is.True);
                    DrainPickerUntil(child, () => browser.CurrentDirectory == nested && !browser.NavigationPending &&
                        list.Items.Select(item => item.Text).SequenceEqual(["nested.txt"]));
                    Assert.That(browser.CurrentDirectory, Is.EqualTo(nested));
                    Assert.That(list.Items.Select(item => item.Text), Is.EqualTo(new[] { "nested.txt" }));

                    Assert.That(child.PickerHistoryKeyPressed(repeat: false, modifiers: UiKeyModifiers.Alt, backward: false), Is.True);
                    DrainPickerUntil(child, () => browser.CurrentDirectory == directory.FullName && !browser.NavigationPending &&
                        list.Items.Select(item => item.Text).SequenceEqual(["nested", "root.txt"]));
                    Assert.That(browser.CurrentDirectory, Is.EqualTo(directory.FullName));
                    Assert.That(list.Items.Select(item => item.Text), Is.EqualTo(new[] { "nested", "root.txt" }));
                    Assert.That(child.PickerHistoryKeyPressed(repeat: false, modifiers: UiKeyModifiers.Alt, backward: false), Is.False);
                    Assert.That(browser.NavigationPending, Is.False);
                    Assert.That(browser.CurrentDirectory, Is.EqualTo(directory.FullName));

                    // The fake native host omits the ordinary window-focus notification.
                    child.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
                    Assert.That(child.PickerEditShortcutPressed('L', UiKeyModifiers.Control, repeat: false), Is.True,
                        "The live picker handles its location shortcut before the old browser is retired.");
                    var successorBrowser = new UiFilePickerBrowser(UiFilePickerMode.Open, "Open",
                        startDirectory: null, rememberedStartDirectory: null, onRememberedStartFailed: null,
                        suggestedFileName: null, filters: Array.Empty<FilePickerBrowserFilter>(),
                        request: new PassiveFilePickerRequest());
                    child.DetachFilePickerBrowser(originalBrowser);
                    child.AttachFilePickerBrowser(successorBrowser);
                    originalBrowser.StopBrowsing();

                    Assert.That(Field(child, "_attachedFilePickerBrowser"), Is.SameAs(successorBrowser),
                        "Retiring the prior browser cannot clear a newer picker attachment.");
                    child.DetachFilePickerBrowser(successorBrowser);
                    successorBrowser.Dispose();
                    Assert.That(operation.IsCompleted, Is.False);
                    Assert.That(owner.IsOwnerModalInputBlocked, Is.True);

                    Close(child);
                    Assert.That(operation.IsCompleted, Is.True);
                    Assert.That(operation.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
                    Assert.That(child.State, Is.EqualTo(UiWindowState.Closed));
                    Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
                }
                finally
                {
                    if (child is { State: UiWindowState.Open }) Close(child);
                    if (owner.State == UiWindowState.Open) Close(owner);
                }
            });
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void Generated_file_picker_uses_only_supplied_author_sheet_and_resets_generated_parts()
    {
        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            ValueTask<UiFilePickerResult> defaultOperation = owner.PickFileAsync(
                new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: Path.GetTempPath()));
            (UiWindow defaultChild, _) = GetCurrentPickerChild(owner);
            Assert.That(defaultChild.Content.Root.StyleSheets, Is.Empty,
                "The generated picker has no author sheet when none was requested.");
            Assert.That(defaultChild.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            defaultChild.RequestClose();
            Assert.That(defaultOperation.IsCompleted, Is.True);
            Assert.That(defaultOperation.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));

            RgbaColor authorColour = new(27, 83, 121, 255);
            const double authorFontSize = 19;
            const double authorFilterWidth = 211;
            const double authorActionGap = 17;
            var authorSheet = new StyleSheet([
                new StyleRule(".gubb-file-picker-status",
                    new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(authorColour)),
                    new StyleDeclaration<double>(StyleProperties.FontSize, StyleValue<double>.From(authorFontSize))),
                new StyleRule(".gubb-file-picker-filter",
                    new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                        StyleValue<LayoutLength>.From(LayoutLength.Pixels(authorFilterWidth)))),
                new StyleRule(".gubb-file-picker-actions",
                    new StyleDeclaration<double>(LayoutProperties.Gap,
                        StyleValue<double>.From(authorActionGap)))
            ]);
            ValueTask<UiFilePickerResult> styledOperation = owner.PickFileAsync(
                new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: Path.GetTempPath(),
                    authorStyleSheets: [authorSheet]));
            if (styledOperation.IsCompleted)
            {
                UiFilePickerResult earlyResult = styledOperation.Result;
                Assert.Fail($"The styled Gubb picker completed before its child was available: {earlyResult.Status}: {earlyResult.Detail ?? "no detail"}.");
            }
            (UiWindow child, _) = GetCurrentPickerChild(owner);
            Assert.That(child.Content.Root.StyleSheets, Is.EqualTo(new[] { authorSheet }),
                "The child receives the exact immutable sheet supplied to its options.");
            Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted),
                "The ordinary child paint publishes the generated picker parts and style results.");

            Label status = UiNode.EnumerateAllElements(child.Content.Root).OfType<Label>()
                .Single(label => label.HasClass("gubb-file-picker-status"));
            DropDownList filter = UiNode.EnumerateAllElements(child.Content.Root).OfType<DropDownList>()
                .Single(dropDown => dropDown.HasClass("gubb-file-picker-filter"));
            UiElement actions = UiNode.EnumerateAllElements(child.Content.Root)
                .Single(element => element.HasClass("gubb-file-picker-actions"));
            Assert.That(status.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> colour), Is.True);
            Assert.That((colour.Value, colour.Source.Origin, colour.Source.Selector),
                Is.EqualTo((authorColour, StyleOrigin.Author, ".gubb-file-picker-status")));
            Assert.That(status.TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> fontSize), Is.True);
            Assert.That((fontSize.Value, fontSize.Source.Origin), Is.EqualTo((authorFontSize, StyleOrigin.Author)));
            Assert.That(filter.TryGetEffectiveStyle(LayoutProperties.Width, out EffectiveStyle<LayoutLength> filterWidth), Is.True);
            Assert.That((filterWidth.Value, filterWidth.Source.Origin),
                Is.EqualTo((LayoutLength.Pixels(authorFilterWidth), StyleOrigin.Author)));
            Assert.That(actions.TryGetEffectiveStyle(LayoutProperties.Display,
                out EffectiveStyle<LayoutDisplay> display), Is.True);
            Assert.That((display.Value, display.Source.Origin),
                Is.EqualTo((LayoutDisplay.Flex, StyleOrigin.Framework)));
            Assert.That(actions.TryGetEffectiveStyle(LayoutProperties.Gap,
                out EffectiveStyle<double> actionGap), Is.True);
            Assert.That((actionGap.Value, actionGap.Source.Origin, actionGap.Source.Selector),
                Is.EqualTo((authorActionGap, StyleOrigin.Author, ".gubb-file-picker-actions")));

            child.Content.Root.SetStyleSheets([]);
            Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(status.TryGetEffectiveStyle(StyleProperties.Color, out colour), Is.True);
            Assert.That(colour.Source.Origin, Is.Not.EqualTo(StyleOrigin.Author));
            Assert.That(colour.Value, Is.Not.EqualTo(authorColour));
            Assert.That(status.TryGetEffectiveStyle(StyleProperties.FontSize, out fontSize), Is.True);
            Assert.That(fontSize.Source.Origin, Is.Not.EqualTo(StyleOrigin.Author));
            Assert.That(fontSize.Value, Is.Not.EqualTo(authorFontSize));
            Assert.That(filter.TryGetEffectiveStyle(LayoutProperties.Width, out filterWidth), Is.True);
            Assert.That(filterWidth.Source.Origin, Is.Not.EqualTo(StyleOrigin.Author));
            Assert.That(filterWidth.Value, Is.Not.EqualTo(LayoutLength.Pixels(authorFilterWidth)));
            Assert.That(actions.TryGetEffectiveStyle(LayoutProperties.Display, out display), Is.True);
            Assert.That((display.Value, display.Source.Origin),
                Is.EqualTo((LayoutDisplay.Flex, StyleOrigin.Framework)));
            Assert.That(actions.TryGetEffectiveStyle(LayoutProperties.Gap, out actionGap), Is.True);
            Assert.That((actionGap.Value, actionGap.Source.Origin), Is.EqualTo((8d, StyleOrigin.Framework)));

            child.RequestClose();
            Assert.That(styledOperation.IsCompleted, Is.True);
            Assert.That(styledOperation.Result.Status, Is.EqualTo(UiFilePickerStatus.Cancelled));
            Close(owner);
        });
    }



    [Test]
    public void Context_menu_anchor_detach_retires_old_capture_once_on_next_paint()
    {
        object form = CreateOwnerFixture();
        int subsequentActions = 0;
        RunActualForm((UiForm)form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Button anchor = FormInstance(window).Find<Button>("button")!;
            Assert.That(window.Content.Root.TryGetLayoutBounds(anchor, out LayoutBox bounds), Is.True);
            using IDisposable registration = window.RegisterContextMenu(anchor,
                () => [new UiMenuAction("Run", true, static () => { })]);
            TestNativeWindow native = window.GetOpenNativeWindow<TestNativeWindow>();
            Assert.That(window.TryOpenContextMenu(false, bounds.BorderBox.X + 4, bounds.BorderBox.Y + 4), Is.True);
            ContextMenuSession session = OpenMenuSession(window);
            Assert.That(session.Target, Is.SameAs(anchor));
            Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));

            UiElement anchorParent = (UiElement)anchor.Parent!;
            Assert.That(anchorParent.RemoveChild(anchor), Is.True);
            Assert.That(anchor.IsAttached, Is.False);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(session.IsOpen, Is.False);
            Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
            Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1));

            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
            Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1));

            var subsequentButton = new Button { Caption = "Subsequent action" };
            subsequentButton.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
            subsequentButton.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
            subsequentButton.Click += (_, _) => subsequentActions++;
            anchorParent.AddChild(subsequentButton);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.TryInvoke(subsequentButton), Is.True);
            Assert.That(subsequentActions, Is.EqualTo(1));
            Close(window);
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));
        });
    }



    [TestCase("missing")]
    public void Missing_compiled_event_handler_fails_before_form_load(string mode)
    {
        Type formType = HostedFormFixture.Value;
        object form = Activator.CreateInstance(formType, mode, null, null, null, null)!;

        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            RunActualForm((UiForm)form, _ => Assert.Fail("OnLoad must not run for an invalid handler map.")))!;

        Assert.That(error.Message, Is.Not.Empty);
        Assert.That(ReadFixtureInt(form, "HandlerMapCalls"), Is.EqualTo(1));
        Assert.That(ReadFixtureInt(form, "LoadCalls"), Is.Zero);
    }

    [Test]
    public void Hosted_form_ignores_unused_invalid_and_null_handler_entries()
    {
        Type formType = HostedFormFixture.Value;
        object form = Activator.CreateInstance(formType, "unused-invalid", null, null, null, null)!;
        RunActualForm((UiForm)form, window =>
        {
            Assert.That(ReadFixtureInt(form, "HandlerMapCalls"), Is.EqualTo(1));
            Assert.That(window.Content.Root.Children.OfType<UiInstance>().Count(), Is.EqualTo(1));
        });
        Assert.That(ReadFixtureInt(form, "HandlerMapCalls"), Is.EqualTo(1));
        Assert.That(ReadFixtureInt(form, "LoadCalls"), Is.EqualTo(1));
    }

    [Test]
    public void Partial_on_load_failure_keeps_original_errors_and_retires_owned_resources_once()
    {
        Type formType = HostedFormFixture.Value;
        var log = new List<string>();
        var borrowed = new BorrowedProbe();
        var loadFailure = new InvalidOperationException("OnLoad sentinel E");
        var cleanupFailure = new InvalidOperationException("Owned cleanup sentinel C");
        object form = Activator.CreateInstance(formType, "cleanup", log, loadFailure, cleanupFailure, borrowed)!;
        Assert.That(ReadFixtureProperty(form, "Borrowed"), Is.SameAs(borrowed));

        Exception failure = Assert.Catch<Exception>(() => RunActualForm((UiForm)form, _ => { }))!;

        Assert.That(ContainsExceptionIdentity(failure, loadFailure), Is.True);
        Assert.That(ContainsExceptionIdentity(failure, cleanupFailure), Is.True);
        Assert.That(CountExceptionIdentity(failure, loadFailure), Is.EqualTo(1));
        Assert.That(CountExceptionIdentity(failure, cleanupFailure), Is.EqualTo(1));
        Assert.That(log, Is.EqualTo(new[] { "C", "action", "A" }),
            "Owned resources retire in reverse order; re-entering the action token does not retire it twice.");
        Assert.That(ReadFixtureProperty(form, "Borrowed"), Is.SameAs(borrowed),
            "The borrowed object remains the same instance after form retirement.");
        Assert.That(borrowed.DisposeCount, Is.Zero, "A borrowed object remains outside form ownership.");
    }

    [Test]
    public void Instance_and_ownership_are_available_only_during_the_owner_run()
    {
        Type formType = HostedFormFixture.Value;
        var borrowed = new BorrowedProbe();
        var beforeRun = new BorrowedProbe();
        var wrongThread = new BorrowedProbe();
        var afterClose = new BorrowedProbe();
        object form = Activator.CreateInstance(formType, "valid", null, null, null, borrowed)!;

        Assert.Throws<InvalidOperationException>(() => InvokeFixtureMethod(form, "ReadCurrentInstance"));
        Assert.Throws<InvalidOperationException>(() => InvokeFixtureMethod(form, "OwnResource", beforeRun));
        Assert.That(beforeRun.DisposeCount, Is.Zero);

        UiInstance? visibleInstance = null;
        RunActualForm((UiForm)form, window =>
        {
            visibleInstance = window.Content.Root.Children.OfType<UiInstance>().Single();
            Assert.That(InvokeFixtureMethod(form, "ReadCurrentInstance"), Is.SameAs(visibleInstance));
            Assert.That(ReadFixtureProperty(form, "InstanceDuringLoad"), Is.SameAs(visibleInstance));

            int ownerThread = Environment.CurrentManagedThreadId;
            var wrongThreadResults = Task.Run(() =>
            {
                Assert.That(Environment.CurrentManagedThreadId, Is.Not.EqualTo(ownerThread));
                Exception? instanceFailure = CaptureFailure(() => InvokeFixtureMethod(form, "ReadCurrentInstance"));
                Exception? ownFailure = CaptureFailure(() => InvokeFixtureMethod(form, "OwnResource", wrongThread));
                return (instanceFailure, ownFailure);
            }).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Assert.That(wrongThreadResults.instanceFailure, Is.TypeOf<InvalidOperationException>());
            Assert.That(wrongThreadResults.ownFailure, Is.TypeOf<InvalidOperationException>());
            Assert.That(InvokeFixtureMethod(form, "ReadCurrentInstance"), Is.SameAs(visibleInstance),
                "A rejected background access leaves the owner-thread instance available.");
        });

        Assert.That(wrongThread.DisposeCount, Is.Zero, "A rejected cross-thread Own does not adopt the resource.");
        Assert.That(ReadFixtureProperty(form, "Borrowed"), Is.SameAs(borrowed));
        Assert.That(borrowed.DisposeCount, Is.Zero);
        Assert.Throws<InvalidOperationException>(() => InvokeFixtureMethod(form, "ReadCurrentInstance"));
        Assert.Throws<InvalidOperationException>(() => InvokeFixtureMethod(form, "OwnResource", afterClose));
        Assert.That(afterClose.DisposeCount, Is.Zero, "A rejected post-close Own does not adopt the resource.");
        Assert.That(beforeRun.DisposeCount, Is.Zero, "A rejected pre-run Own remains caller-owned after the form closes.");
    }

    [Test]
    public void Code_built_form_uses_the_normal_window_and_resource_lifetime()
    {
        int factoryCalls = 0;
        var instance = new UiInstance { Tag = "div" };
        var button = new Button("Save") { Id = "save" };
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        instance.AddChild(button);
        var owned = new BorrowedProbe();
        RgbaColor firstColour = new(20, 40, 60, 255);
        RgbaColor lastColour = new(160, 180, 200, 255);
        StyleSheet[] sheets =
        [
            new([new StyleRule("#save", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(firstColour)))]),
            new([new StyleRule("#save", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(lastColour)))])
        ];
        var form = new CodeBuiltFixtureForm(() =>
        {
            factoryCalls++;
            return instance;
        }, owned, sheets);
        sheets[1] = sheets[0];

        RunActualForm(form, window =>
        {
            Assert.That(window.Content.Root.Children.OfType<UiInstance>().Single(), Is.SameAs(instance));
            Assert.That(form.LoadedButton, Is.SameAs(button));
            Assert.That(button.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> colour), Is.True);
            Assert.That(colour.Value, Is.EqualTo(lastColour));
            Assert.That(factoryCalls, Is.EqualTo(1));
            Assert.That(owned.DisposeCount, Is.Zero);
            Close(window);
        });

        Assert.That(factoryCalls, Is.EqualTo(1));
        Assert.That(owned.DisposeCount, Is.EqualTo(1));
        Assert.That(instance.IsDisposed, Is.True);
    }

    [Test]
    public void Code_built_form_rejects_a_factory_failure_and_an_instance_owned_by_another_root()
    {
        var factoryFailure = new InvalidOperationException("Code form factory sentinel.");
        var factoryForm = new CodeBuiltFixtureForm(() => throw factoryFailure, new BorrowedProbe());
        Exception observed = Assert.Catch<Exception>(() => RunActualForm(factoryForm, _ =>
            Assert.Fail("OnLoad must not run when code-built content creation fails.")))!;
        Assert.That(ContainsExceptionIdentity(observed, factoryFailure), Is.True);
        Assert.Throws<InvalidOperationException>(() => RunActualForm(
            new CodeBuiltFixtureForm(() => null!, new BorrowedProbe()), _ =>
                Assert.Fail("OnLoad must not run when the factory returns null.")));

        var disposedInstance = new UiInstance();
        disposedInstance.Dispose();
        Assert.Throws<ObjectDisposedException>(() => RunActualForm(
            new CodeBuiltFixtureForm(() => disposedInstance, new BorrowedProbe()), _ =>
                Assert.Fail("OnLoad must not run for a disposed instance.")));

        var parent = new UiElement();
        var parentedInstance = new UiInstance();
        parent.AddChild(parentedInstance);
        Assert.Throws<InvalidOperationException>(() => RunActualForm(
            new CodeBuiltFixtureForm(() => parentedInstance, new BorrowedProbe()), _ =>
                Assert.Fail("OnLoad must not run for a parented instance.")));
        Assert.That(parentedInstance.IsDisposed, Is.False);
        Assert.That(parentedInstance.Parent, Is.SameAs(parent));

        using var foreignRoot = new UiRoot();
        foreignRoot.AttachWithChangeDetails(static (_, _) => { });
        try
        {
            var foreignInstance = new UiInstance();
            foreignInstance.AddChild(new Button("Foreign") { Id = "save" });
            foreignRoot.AddChild(foreignInstance);
            var ownedFormResource = new BorrowedProbe();
            var attachedForm = new CodeBuiltFixtureForm(() => foreignInstance, ownedFormResource);

            Assert.Throws<InvalidOperationException>(() => RunActualForm(attachedForm, _ =>
                Assert.Fail("OnLoad must not run for an instance owned by another root.")));

            Assert.That(foreignInstance.IsDisposed, Is.False);
            Assert.That(foreignInstance.Parent, Is.SameAs(foreignRoot));
            Assert.That(ownedFormResource.DisposeCount, Is.Zero);
        }
        finally { foreignRoot.Detach(); }
    }

    [Test]
    public void Closing_one_form_keeps_shared_borrowed_model_bindings_in_the_other_form()
    {
        Type formType = HostedFormFixture.Value;
        var model = new BorrowedProbe();
        object firstForm = Activator.CreateInstance(formType, "borrowed", null, null, null, model)!;

        RunActualForm((UiForm)firstForm, firstWindow =>
        {
            Label firstValue = FormInstance(firstWindow).Find<Label>("model-value")!;
            object secondForm = Activator.CreateInstance(formType, "borrowed", null, null, null, model)!;
            UiWindow secondWindow = OpenSecondary((UiForm)secondForm, firstWindow);
            Label secondValue = FormInstance(secondWindow).Find<Label>("model-value")!;

            Assert.That(ReadFixtureProperty(firstForm, "Borrowed"), Is.SameAs(model));
            Assert.That(ReadFixtureProperty(secondForm, "Borrowed"), Is.SameAs(model));
            Assert.That(EventHandlerCount(model), Is.EqualTo(2), "Each open form owns one subscription to the same borrowed model.");

            model.RaiseChanged();
            Assert.That(ReadFixtureInt(firstForm, "ModelUpdateCount"), Is.EqualTo(1));
            Assert.That(ReadFixtureInt(secondForm, "ModelUpdateCount"), Is.EqualTo(1));
            Assert.That(firstValue.Text, Is.EqualTo("1"));
            Assert.That(secondValue.Text, Is.EqualTo("1"));

            Close(firstWindow);
            Assert.That(EventHandlerCount(model), Is.EqualTo(1), "Closing the first form retires only its own subscription.");
            Assert.That(ReadFixtureInt(firstForm, "ModelUpdateCount"), Is.EqualTo(1));

            model.RaiseChanged();
            Assert.That(ReadFixtureInt(firstForm, "ModelUpdateCount"), Is.EqualTo(1));
            Assert.That(ReadFixtureInt(secondForm, "ModelUpdateCount"), Is.EqualTo(2));
            Assert.That(secondValue.Text, Is.EqualTo("2"));

            var failedOpen = new InvalidOperationException("Secondary borrowed subscription sentinel");
            object failedForm = Activator.CreateInstance(formType, "borrowed-fail", null, failedOpen, null, model)!;
            TargetInvocationException openFailure = Assert.Throws<TargetInvocationException>(() =>
                OpenSecondary((UiForm)failedForm, secondWindow))!;
            Assert.That(openFailure.InnerException, Is.SameAs(failedOpen));
            Assert.That(EventHandlerCount(model), Is.EqualTo(1), "A failed secondary open retires only its attempted subscription.");
            Assert.That(secondWindow.State, Is.EqualTo(UiWindowState.Open));

            model.RaiseChanged();
            Assert.That(ReadFixtureInt(secondForm, "ModelUpdateCount"), Is.EqualTo(3));
            Assert.That(secondValue.Text, Is.EqualTo("3"));

            Close(secondWindow);
            Assert.That(EventHandlerCount(model), Is.Zero);
            Assert.That(model.DisposeCount, Is.Zero, "Form-owned subscriptions do not transfer ownership of the shared model.");
        });

        Assert.That(model.DisposeCount, Is.Zero);
    }

    [Test]
    public void Run_reports_callback_cleanup_and_independent_native_loop_errors_once()
    {
        Type formType = HostedFormFixture.Value;
        var log = new List<string>();
        var borrowed = new BorrowedProbe();
        var callbackFailure = new InvalidOperationException("Posted callback sentinel E");
        var cleanupFailure = new InvalidOperationException("Owned cleanup sentinel C");
        var loopFailure = new InvalidOperationException("Native loop sentinel P");
        object form = Activator.CreateInstance(formType, "error-handover", log, null, cleanupFailure, borrowed)!;
        Label? value = null;

        Exception failure = Assert.Catch<Exception>(() => RunActualForm((UiForm)form, (window, pumpPosted) =>
        {
            value = FormInstance(window).Find<Label>("model-value")!;
            Assert.That(window.Posts.TryPost(() => throw callbackFailure), Is.True);
            pumpPosted();
        }, loopFailure, captureNativeFailures: true))!;

        Assert.That(CountExceptionIdentity(failure, callbackFailure), Is.EqualTo(1));
        Assert.That(CountExceptionIdentity(failure, cleanupFailure), Is.EqualTo(1));
        Assert.That(CountExceptionIdentity(failure, loopFailure), Is.EqualTo(1));
        Assert.That(log, Is.EqualTo(new[] { "C", "A" }), "The throwing token retires first; independent cleanup still completes once.");
        Assert.That(value!.IsDisposed, Is.True);
        Assert.That(ReadFixtureProperty(form, "Borrowed"), Is.SameAs(borrowed));
        Assert.That(borrowed.DisposeCount, Is.Zero);
    }

    [Test]
    public void Context_await_resumes_on_another_live_window_after_its_starting_window_closes()
    {
        object firstForm = CreateOwnerFixture();
        object secondForm = CreateOwnerFixture();
        int droppedWindowPost = 0;

        RunActualForm((UiForm)firstForm, window =>
        {
            UiContext context = window.Context;
            var loop = new UiContextNativeLoopClient(context);
            UiWindow second = OpenSecondary((UiForm)secondForm, window);
            Button secondButton = FormInstance(second).Find<Button>("button")!;
            Label secondValue = FormInstance(second).Find<Label>("model-value")!;
            var completion = new TaskCompletionSource<int>();

            async Task UpdateOtherWindowAsync()
            {
                int value = await completion.Task;
                secondValue.Text = value.ToString();
            }

            Task pending = UpdateOtherWindowAsync();
            Assert.That(window.Posts.TryPost(() => droppedWindowPost++), Is.True);

            Close(window);
            CompleteFromWorker(completion, 42);

            Assert.That(loop.ProcessContextPosts(), Is.False,
                "Closing the first window does not end an Explicit context while the second window remains open.");
            Assert.That(pending.IsCompletedSuccessfully, Is.True);
            Assert.That(secondValue.Text, Is.EqualTo("42"));
            Assert.That(droppedWindowPost, Is.Zero,
                "The first window's post is discarded when that window closes.");
            Assert.That(second.TryInvoke(secondButton), Is.True);
            Assert.That(ReadFixtureInt(secondForm, "DirectButtonCalls"), Is.EqualTo(1));

            Close(second);
            context.RequestExit();
            Assert.That(loop.ProcessContextPosts(), Is.True);
        });
    }

    [Test]
    public void Context_await_resumes_with_no_windows_in_explicit_exit_mode()
    {
        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            UiContext context = window.Context;
            var loop = new UiContextNativeLoopClient(context);
            var completion = new TaskCompletionSource<bool>();
            bool resumed = false;

            async Task MarkResumedAsync()
            {
                await completion.Task;
                resumed = true;
            }

            Task pending = MarkResumedAsync();
            Close(window);
            CompleteFromWorker(completion, true);

            Assert.That(loop.ProcessContextPosts(), Is.False,
                "Explicit mode keeps the context alive after its last window closes.");
            Assert.That(pending.IsCompletedSuccessfully, Is.True);
            Assert.That(resumed, Is.True);

            context.RequestExit();
            Assert.That(loop.ProcessContextPosts(), Is.True);
        });
    }

    [Test]
    public void Context_exit_veto_keeps_pending_await_work_for_a_later_close()
    {
        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            UiContext context = window.Context;
            var loop = new UiContextNativeLoopClient(context);
            Label value = FormInstance(window).Find<Label>("model-value")!;
            var completion = new TaskCompletionSource<bool>();
            int closeRequests = 0;
            string? resumedValue = null;

            EventHandler<CancelEventArgs> close = (_, args) =>
            {
                closeRequests++;
                args.Cancel = closeRequests == 1;
            };
            window.CloseRequested += close;

            async Task ResumeThenCloseAsync()
            {
                await completion.Task;
                value.Text = "resumed after veto";
                resumedValue = value.Text;
                window.RequestClose();
            }

            Task pending = ResumeThenCloseAsync();
            CompleteFromWorker(completion, true);
            context.RequestExit();

            Assert.That(loop.ProcessContextPosts(), Is.False);
            Assert.That(closeRequests, Is.EqualTo(1), "The first context exit request reaches the normal close veto.");
            Assert.That(pending.IsCompleted, Is.False, "Pending continuations wait while the exit request is being decided.");
            Assert.That(window.State, Is.EqualTo(UiWindowState.Open));

            Assert.That(loop.ProcessContextPosts(), Is.False);
            Assert.That(pending.IsCompletedSuccessfully, Is.True);
            Assert.That(resumedValue, Is.EqualTo("resumed after veto"));
            Assert.That(closeRequests, Is.EqualTo(2), "The resumed continuation can make a fresh normal close request.");
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));

            context.RequestExit();
            Assert.That(loop.ProcessContextPosts(), Is.True);
            window.CloseRequested -= close;
        });
    }

    [Test]
    public void Context_post_and_exit_callback_failures_stop_later_work()
    {
        var callbackFailure = new InvalidOperationException("Context post sentinel.");
        int laterContextWork = 0;
        int laterWindowWork = 0;
        Exception? postedFailure = null;

        Exception combined = Assert.Catch<Exception>(() => RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            SynchronizationContext current = SynchronizationContext.Current!;
            var loop = new UiContextNativeLoopClient(window.Context);
            current.Post(_ => throw callbackFailure, null);
            current.Post(_ => laterContextWork++, null);
            postedFailure = CaptureFailure(() => loop.ProcessContextPosts());
        }))!;

        Assert.That(CountExceptionIdentity(combined, callbackFailure), Is.EqualTo(1));
        Assert.That(CountExceptionIdentity(postedFailure!, callbackFailure), Is.EqualTo(1));
        Assert.That(laterContextWork, Is.Zero);

        var closeFailure = new InvalidOperationException("Context exit close sentinel.");
        Exception? exitFailure = null;
        combined = Assert.Catch<Exception>(() => RunActualForm((UiForm)CreateOwnerFixture(), (window, drainPosted) =>
        {
            UiContext context = window.Context;
            var loop = new UiContextNativeLoopClient(context);
            EventHandler<CancelEventArgs> throwingClose = (_, _) => throw closeFailure;
            window.CloseRequested += throwingClose;
            try
            {
                SynchronizationContext current = SynchronizationContext.Current!;
                current.Post(_ => context.RequestExit(), null);
                current.Post(_ => laterContextWork++, null);
                Assert.That(window.Posts.TryPost(() => laterWindowWork++), Is.True);
                exitFailure = CaptureFailure(() =>
                {
                    loop.ProcessContextPosts();
                    _ = drainPosted();
                });
            }
            finally
            {
                window.CloseRequested -= throwingClose;
            }
        }, captureNativeFailures: true))!;

        Assert.That(CountExceptionIdentity(combined, closeFailure), Is.EqualTo(1));
        Assert.That(CountExceptionIdentity(exitFailure!, closeFailure), Is.EqualTo(1));
        Assert.That(laterContextWork, Is.Zero,
            "A failed exit callback clears the rest of the context batch.");
        Assert.That(laterWindowWork, Is.Zero,
            "The native loop does not run window posts after a managed exit callback fails.");
    }

    [Test]
    public void Context_installation_restores_the_previous_context_after_open_and_loop_errors()
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        var sentinel = new SynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(sentinel);

        try
        {
            object form = CreateOwnerFixture();
            SynchronizationContext? onLoad = null;
            SetFixtureAction(form, "LoadAction", (Action<UiWindow>)(_ => onLoad = SynchronizationContext.Current));

            RunActualForm((UiForm)form, _ =>
                Assert.That(SynchronizationContext.Current, Is.SameAs(onLoad)));
            Assert.That(SynchronizationContext.Current, Is.SameAs(sentinel));

            object failedOpenForm = CreateOwnerFixture();
            var openFailure = new InvalidOperationException("OnLoad failure.");
            SetFixtureAction(failedOpenForm, "LoadAction", (Action<UiWindow>)(_ => throw openFailure));
            Exception openError = Assert.Catch<Exception>(() => RunActualForm((UiForm)failedOpenForm, _ =>
                Assert.Fail("The failing OnLoad must not enter the native event loop.")))!;
            Assert.That(CountExceptionIdentity(openError, openFailure), Is.EqualTo(1));
            Assert.That(SynchronizationContext.Current, Is.SameAs(sentinel));

            var loopFailure = new InvalidOperationException("Native loop failure.");
            Exception loopError = Assert.Catch<Exception>(() => RunActualForm((UiForm)CreateOwnerFixture(), (_, _) => { },
                independentLoopFailure: loopFailure))!;
            Assert.That(CountExceptionIdentity(loopError, loopFailure), Is.EqualTo(1));
            Assert.That(SynchronizationContext.Current, Is.SameAs(sentinel));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Test]
    public void Wayland_geometry_callback_failure_is_contextualised_once_before_independent_and_cleanup_errors()
    {
        var log = new List<string>();
        var geometryFailure = new InvalidOperationException("Geometry invalidate sentinel E");
        var independentFailure = new InvalidOperationException("Independent callback sentinel I");
        var cleanupFailure = new InvalidOperationException("Owned cleanup sentinel C");
        object form = Activator.CreateInstance(HostedFormFixture.Value,
            "error-handover", log, null, cleanupFailure, null)!;
        Exception? firstReported = null;
        Exception? independentReported = null;

        Exception failure = Assert.Catch<Exception>(() => RunActualForm((UiForm)form, (window, _) =>
        {
            TestNativeWindow native = window.GetOpenNativeWindow<TestNativeWindow>();
            var client = new UiWindowNativeClient(window, observer: null, onInitialised: null);
            native.NextInvalidateFailure = geometryFailure;
            native.Resize(321, 201);
            Exception callbackError = CaptureFailure(client.OnGeometryChanged)!;
            Assert.That(callbackError, Is.SameAs(geometryFailure));
            Assert.That(callbackError.StackTrace, Does.Contain(nameof(TestNativeWindow.Invalidate)));

            WaylandCallbackFailure.CaptureSafeCallbackError(client, callbackError);
            Exception contextualError = CaptureFailure(() => WaylandCallbackFailure.ThrowIfCallbackFailed(client, null))!;
            firstReported = contextualError;
            Assert.That(contextualError, Is.TypeOf<WaylandNativeContext.WaylandWindowCallbackException>());
            Assert.That(contextualError.InnerException, Is.SameAs(geometryFailure));

            WaylandCallbackFailure.CaptureSafeCallbackError(client, contextualError);
            Assert.That(CaptureFailure(() => WaylandCallbackFailure.ThrowIfCallbackFailed(client, null)),
                Is.SameAs(contextualError), "An already-reported contextual error must not be captured again.");

            WaylandCallbackFailure.CaptureSafeCallbackError(client, independentFailure);
            independentReported = CaptureFailure(() => WaylandCallbackFailure.ThrowIfCallbackFailed(client, null));
            Assert.That(independentReported, Is.TypeOf<AggregateException>());
            Assert.That(CountExceptionIdentity(independentReported!, geometryFailure), Is.EqualTo(1));
            Assert.That(CountExceptionIdentity(independentReported!, independentFailure), Is.EqualTo(1));
            WaylandNativeContext.WaylandWindowCallbackException[] contextualErrors =
                EnumerateExceptions(independentReported!).OfType<WaylandNativeContext.WaylandWindowCallbackException>().ToArray();
            Assert.That(contextualErrors, Has.Length.EqualTo(2));
            Assert.That(contextualErrors[0], Is.SameAs(contextualError));
            Assert.That(contextualErrors[1].InnerException, Is.SameAs(independentFailure));
        }, captureNativeFailures: true))!;

        Assert.That(firstReported, Is.Not.Null);
        Assert.That(independentReported, Is.Not.Null);
        Assert.That(CountExceptionIdentity(failure, geometryFailure), Is.EqualTo(1));
        Assert.That(CountExceptionIdentity(failure, independentFailure), Is.EqualTo(1));
        Assert.That(CountExceptionIdentity(failure, cleanupFailure), Is.EqualTo(1));
        Exception[] errors = EnumerateExceptions(failure).ToArray();
        int geometryIndex = Array.FindIndex(errors, error => ReferenceEquals(error, geometryFailure));
        int independentIndex = Array.FindIndex(errors, error => ReferenceEquals(error, independentFailure));
        int cleanupIndex = Array.FindIndex(errors, error => ReferenceEquals(error, cleanupFailure));
        Assert.That(geometryIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(independentIndex, Is.GreaterThan(geometryIndex));
        Assert.That(cleanupIndex, Is.GreaterThan(independentIndex));
        Assert.That(log, Is.EqualTo(new[] { "C", "A" }), "Owned cleanup continues after the throwing token.");
    }

    [Test]
    public void Wayland_game_client_keeps_its_original_sticky_callback_error()
    {
        var original = new InvalidOperationException("Game callback sentinel E");
        var client = new WaylandGameWindowClient(
            new WaylandGameWindowOptions("callback failure", "org.gubb.test", 160, 90,
                WaylandGameWindowFrameMode.GubbDrawn), UiFrameMode.GubbDrawn);
        client.CaptureNativeFailure(original);

        Exception first = Assert.Catch<Exception>(() => WaylandCallbackFailure.ThrowIfCallbackFailed(client,
            new InvalidOperationException("A later callback error must not replace the sticky cause.")))!;
        Exception second = Assert.Catch<Exception>(() => WaylandCallbackFailure.ThrowIfCallbackFailed(client, null))!;

        Assert.That(first, Is.SameAs(original));
        Assert.That(second, Is.SameAs(original));
    }

    [Test]
    public void Paint_failure_and_owned_cleanup_are_each_reported_once()
    {
        var log = new List<string>();
        var borrowed = new BorrowedProbe();
        var paintFailure = new InvalidOperationException("Host paint sentinel E");
        var cleanupFailure = new InvalidOperationException("Owned cleanup sentinel C");
        object form = Activator.CreateInstance(HostedFormFixture.Value,
            "error-handover", log, null, cleanupFailure, borrowed)!;

        Exception failure = Assert.Catch<Exception>(() => RunActualForm((UiForm)form, (window, _) =>
        {
            TestRenderSession renderer = (TestRenderSession)Field(window, "_renderSession");
            renderer.NextDrawFailure = paintFailure;
            window.PaintWithOutcome();
        }, captureNativeFailures: true))!;

        Assert.That(CountExceptionIdentity(failure, paintFailure), Is.EqualTo(1));
        Assert.That(CountExceptionIdentity(failure, cleanupFailure), Is.EqualTo(1));
        Assert.That(log, Is.EqualTo(new[] { "C", "A" }),
            "Owned cleanup continues after the throwing token and each token retires once.");
        Assert.That(ReadFixtureProperty(form, "Borrowed"), Is.SameAs(borrowed));
        Assert.That(borrowed.DisposeCount, Is.Zero);
    }

    [TestCase("accept", UiFormDialogOutcome.Accepted)]
    [TestCase("cancel", UiFormDialogOutcome.Cancelled)]
    [TestCase("window-close", UiFormDialogOutcome.Cancelled)]
    public void OwnerModalForm_returns_handle_and_publishes_normal_outcome_after_retirement(
        string closeMode, UiFormDialogOutcome expectedOutcome)
    {
        var cleanup = new List<string>();
        object childForm = CreateOwnerModalFixture(cleanup);
        UiWindow? childWindow = null;
        SetFixtureAction(childForm, "LoadAction", (Action<UiWindow>)(window => childWindow = window));
        if (closeMode == "accept")
            SetFixtureAction(childForm, "ButtonAction", () => InvokeFixtureMethod(childForm, "AcceptFromButton"));

        int callbackCount = 0;
        UiFormDialogOutcome? callbackOutcome = null;
        UiWindowState? callbackChildState = null;
        bool? callbackOwnerBlocked = null;
        string? acceptedDraft = null;
        string? liveDraft = "original";
        UiFormDialog? dialog = null;

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            dialog = owner.OpenModalForm((UiForm)childForm, outcome =>
            {
                callbackCount++;
                callbackOutcome = outcome;
                callbackChildState = childWindow!.State;
                callbackOwnerBlocked = owner.IsOwnerModalInputBlocked;
                Assert.That(cleanup, Is.EqualTo(new[] { "modal" }), "Owned cleanup has finished before completion.");
                if (outcome == UiFormDialogOutcome.Accepted) acceptedDraft = (string)ReadFixtureProperty(childForm, "DraftValue")!;
            });

            Assert.That(childWindow, Is.Not.Null);
            Assert.That(childWindow!.State, Is.EqualTo(UiWindowState.Open));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.True);
            Assert.That(dialog.Outcome, Is.Null);
            Assert.That(callbackCount, Is.Zero, "Opening a non-blocking dialog does not wait for its completion.");

            UiWindow independent = owner.Context.OpenWindow(UiContent.Automatic(new UiRoot()),
                new UiWindowOptions("Independent", 320, 200));
            Assert.That(independent.State, Is.EqualTo(UiWindowState.Open));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.True);
            Assert.That(childWindow.State, Is.EqualTo(UiWindowState.Open));
            independent.RequestClose();
            Assert.That(independent.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.True,
                "Closing an independent window does not release the owner's modal reservation.");
            Assert.That(childWindow.State, Is.EqualTo(UiWindowState.Open));

            TextBox draft = FormInstance(childWindow).Find<TextBox>("draft")!;
            draft.Text = "edited draft";
            if (closeMode == "accept")
                Dispatch(FormInstance(childWindow).Find<Button>("button")!);
            else if (closeMode == "cancel")
                Assert.That(dialog.Cancel(), Is.True);
            else
                childWindow.RequestClose();

            Assert.That(childWindow.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
            Assert.That(callbackCount, Is.EqualTo(1));
            Assert.That(callbackOutcome, Is.EqualTo(expectedOutcome));
            Assert.That(callbackChildState, Is.EqualTo(UiWindowState.Closed));
            Assert.That(callbackOwnerBlocked, Is.False);
            Assert.That(dialog.Outcome, Is.EqualTo(expectedOutcome));
            Assert.That(dialog.Accept(), Is.False);
            Assert.That(dialog.Cancel(), Is.False);
            if (expectedOutcome == UiFormDialogOutcome.Accepted) liveDraft = acceptedDraft;
        });

        Assert.That(callbackCount, Is.EqualTo(1));
        Assert.That(cleanup, Is.EqualTo(new[] { "modal" }), "The child-owned resource retires once.");
        Assert.That(liveDraft, Is.EqualTo(expectedOutcome == UiFormDialogOutcome.Accepted ? "edited draft" : "original"));
    }

    [Test]
    public void Application_modal_form_returns_to_context_theme_and_tracks_later_context_changes()
    {
        var childForm = CreateOwnerModalFixture(new List<string>());
        UiWindow? childWindow = null;
        SetFixtureAction(childForm, "LoadAction", (Action<UiWindow>)(window => childWindow = window));

        StyleSheet contextTheme = new([], ThemeAppearance.Light);
        StyleSheet ownerTheme = new([], ThemeAppearance.Dark);
        StyleSheet nextContextTheme = new([], ThemeAppearance.Light);

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            owner.Context.SetFixedThemeStyleSheets([contextTheme]);
            owner.Content.Root.SetThemeStyleSheets([ownerTheme]);
            owner.OpenModalForm((UiForm)childForm, _ => { });

            Assert.That(childWindow, Is.Not.Null);
            Assert.That(childWindow!.Content.Root.ThemeStyleSheets, Is.EqualTo(new[] { contextTheme }),
                "An application modal form starts with the context theme, even when its owner is pinned.");

            StyleSheet pin = new([], ThemeAppearance.Dark);
            childWindow.Content.Root.SetThemeStyleSheets([pin]);
            owner.Context.InheritContextTheme(childWindow);
            Assert.That(childWindow.Content.Root.ThemeStyleSheets, Is.EqualTo(new[] { contextTheme }),
                "Reset clears the modal's pin and returns it to the source used when it opened.");

            StyleSheet nextOwnerTheme = new([], ThemeAppearance.Dark);
            owner.Content.Root.SetThemeStyleSheets([nextOwnerTheme]);
            Assert.That(childWindow.Content.Root.ThemeStyleSheets, Is.EqualTo(new[] { contextTheme }),
                "An application modal follows the context independently of later owner-only changes.");

            owner.Context.SetFixedThemeStyleSheets([nextContextTheme]);
            Assert.That(childWindow.Content.Root.ThemeStyleSheets, Is.EqualTo(new[] { nextContextTheme }),
                "A later app-wide context replacement updates the reset modal too.");
        });
    }

    [Test]
    public void Owned_native_modal_blocks_owner_restores_focus_and_returns_the_show_result()
    {
        object form = CreateOwnerFixture();
        int buttonActionCount = 0;
        SetFixtureAction(form, "ButtonAction", () => buttonActionCount++);
        RunActualForm((UiForm)form, owner =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            // The managed native window fixture does not send the ordinary WM_SETFOCUS notification.
            owner.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
            Button priorFocus = FormInstance(owner).Find<Button>("button")!;
            Assert.That(owner.TryFocus(priorFocus), Is.True);
            TestNativeWindow native = owner.GetOpenNativeWindow<TestNativeWindow>();
            bool enabled = true;
            int cancelCount = 0;
            int nestedShowCount = 0;
            int nestedCancelCount = 0;
            object expected = new();

            object result = owner.RunOwnedNativeModal(() =>
            {
                Assert.That(owner.IsOwnerModalInputBlocked, Is.True);
                Assert.That(enabled, Is.False);
                Assert.That(native.DestroyCount, Is.Zero);
                Assert.That(owner.TryInvoke(priorFocus), Is.False);
                InvalidOperationException? nestedFailure = Assert.Throws<InvalidOperationException>(() =>
                    owner.RunOwnedNativeModal(() => { nestedShowCount++; return new object(); },
                        () => nestedCancelCount++, () => enabled, value => enabled = value));
                Assert.That(nestedFailure, Is.Not.Null);
                Assert.That(owner.IsOwnerModalInputBlocked, Is.True);
                return expected;
            }, () => cancelCount++, () => enabled, value => enabled = value);

            Assert.That(result, Is.SameAs(expected));
            Assert.That(cancelCount, Is.Zero);
            Assert.That(nestedShowCount, Is.Zero);
            Assert.That(nestedCancelCount, Is.Zero);
            Assert.That(buttonActionCount, Is.Zero);
            Assert.That(enabled, Is.True);
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
            Assert.That(owner.Coordinator!.CaptureKeyboardFocus().Control, Is.SameAs(priorFocus));

            owner.NotifyNativeClosing();
            Assert.That(cancelCount, Is.Zero, "A late close notification cannot cancel a completed operation.");
            Close(owner);
        });
    }

    [Test]
    public void Owner_modal_focus_restoration_retries_after_activation_and_keeps_newer_focus()
    {
        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiInstance instance = FormInstance(owner);
            Button prior = instance.Find<Button>("button")!;
            LinkLabel newer = instance.Find<LinkLabel>("link")!;
            owner.HandleInput(coordinator =>
            {
                coordinator.SetKeyboardFocus(true);
                Assert.That(coordinator.SetKeyboardTarget(prior), Is.True);
            });
            TestNativeWindow native = owner.GetOpenNativeWindow<TestNativeWindow>();
            bool enabled = true;
            native.InputFacts = new(true, false, false, false, false);

            owner.RunOwnedNativeModal(static () => true, static () => { }, () => enabled, value => enabled = value);
            Assert.That(Field(owner, "_ownerModalRestorePending"), Is.EqualTo(true),
                "Focus restoration remains pending while the native owner is inactive.");

            native.InputFacts = new(true, true, true, false, false);
            owner.RestoreOwnerModalFocusIfEligible();
            Assert.That(prior.IsFocused, Is.True, "The delayed route restores the original eligible control after activation.");
            Assert.That(Field(owner, "_ownerModalRestorePending"), Is.EqualTo(false));

            native.InputFacts = new(true, false, false, false, false);
            owner.RunOwnedNativeModal(static () => true, static () => { }, () => enabled, value => enabled = value);
            native.InputFacts = new(true, true, true, false, false);
            owner.HandleInput(coordinator => Assert.That(coordinator.SetKeyboardTarget(newer), Is.True));
            owner.RestoreOwnerModalFocusIfEligible();
            Assert.That(newer.IsFocused, Is.True,
                "A newer eligible focus chosen after the owner reactivates is not replaced by the old modal target.");
            Assert.That(prior.IsFocused, Is.False);
            Assert.That(Field(owner, "_ownerModalRestorePending"), Is.EqualTo(false));
        });
    }

    [Test]
    public void Owned_native_modal_preserves_an_initially_disabled_native_owner()
    {
        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            bool enabled = false;
            int enableChanges = 0;
            int cancelCount = 0;
            object expected = new();

            object result = owner.RunOwnedNativeModal(() =>
            {
                Assert.That(enabled, Is.False);
                return expected;
            }, () => cancelCount++, () => enabled, value => { enableChanges++; enabled = value; });

            Assert.That(result, Is.SameAs(expected));
            Assert.That(enabled, Is.False);
            Assert.That(enableChanges, Is.Zero);
            Assert.That(cancelCount, Is.Zero);
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
            Close(owner);
        });
    }

    [Test]
    public void Owned_native_modal_admission_does_not_call_or_replace_an_existing_native_closing_callback()
    {
        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            int existingCloseCount = 0;
            int showCount = 0;
            int cancelCount = 0;
            int enableReadCount = 0;
            Action existingClose = () => existingCloseCount++;
            owner.RegisterNativeClosing(existingClose);

            Assert.That(owner.TryShowMessageBox(
                UiMessageBoxOptions.ForButtons("Busy", "Another native operation is active.",
                    UiMessageBoxKind.Information, UiMessageBoxButtonSet.Ok), _ => { }),
                Is.EqualTo(UiPromptStartResult.Busy), "A registered native close operation occupies the owner modal slot.");
            Assert.That(owner.PickFileAsync(new UiFilePickerOptions(UiFilePickerMode.Open)).Result.Status,
                Is.EqualTo(UiFilePickerStatus.Busy), "The Gubb file picker must not open over a native close operation.");
            Assert.Throws<InvalidOperationException>(() => owner.OpenModalForm(
                (UiForm)CreateOwnerFixture(), _ => { }), "A compiled owner-modal form uses the same occupied-owner admission.");

            Assert.Throws<InvalidOperationException>(() => owner.RunOwnedNativeModal(() =>
            {
                showCount++;
                return new object();
            }, () => cancelCount++, () => { enableReadCount++; return true; }, _ => enableReadCount++));

            owner.NotifyNativeClosing();
            Assert.That(showCount, Is.Zero);
            Assert.That(cancelCount, Is.Zero);
            Assert.That(enableReadCount, Is.Zero);
            Assert.That(existingCloseCount, Is.EqualTo(1));
            owner.UnregisterNativeClosing(existingClose);
            Close(owner);
        });
    }

    [Test]
    public void Owned_native_modal_close_veto_keeps_the_operation_open_without_cancelling()
    {
        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            owner.CloseRequested += (_, args) => args.Cancel = true;
            bool enabled = true;
            int cancelCount = 0;
            object expected = new();

            object result = owner.RunOwnedNativeModal(() =>
            {
                owner.RequestClose();
                Assert.That(owner.State, Is.EqualTo(UiWindowState.Open));
                Assert.That(owner.IsOwnerModalInputBlocked, Is.True);
                return expected;
            }, () => cancelCount++, () => enabled, value => enabled = value);

            Assert.That(result, Is.SameAs(expected));
            Assert.That(cancelCount, Is.Zero);
            Assert.That(enabled, Is.True);
            Assert.That(owner.State, Is.EqualTo(UiWindowState.Open));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
            Close(owner);
        });
    }

    [Test]
    public void Owned_native_modal_approved_close_cancels_once_and_defers_owner_destruction()
    {
        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            TestNativeWindow native = owner.GetOpenNativeWindow<TestNativeWindow>();
            bool enabled = true;
            int cancelCount = 0;
            object expected = new();

            object result = owner.RunOwnedNativeModal(() =>
            {
                owner.RequestClose();
                owner.NotifyNativeClosing();
                Assert.That(cancelCount, Is.EqualTo(1));
                Assert.That(native.DestroyCount, Is.Zero, "The borrowed owner window remains alive while show is unwinding.");
                return expected;
            }, () => cancelCount++, () => enabled, value => enabled = value);

            Assert.That(result, Is.SameAs(expected));
            Assert.That(cancelCount, Is.EqualTo(1));
            Assert.That(owner.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(native.DestroyCount, Is.EqualTo(1), "Native destruction runs after the modal call releases its operation.");
        });
    }

    [Test]
    public void Owned_native_modal_reports_cancel_failure_after_releasing_the_owner()
    {
        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            TestNativeWindow native = owner.GetOpenNativeWindow<TestNativeWindow>();
            bool enabled = true;
            int cancelCount = 0;
            var cancelFailure = new InvalidOperationException("Native cancel sentinel C");

            Exception failure = CaptureFailure(() => owner.RunOwnedNativeModal(() =>
            {
                owner.RequestClose();
                Assert.That(cancelCount, Is.EqualTo(1));
                Assert.That(native.DestroyCount, Is.Zero);
                return new object();
            }, () =>
            {
                cancelCount++;
                throw cancelFailure;
            }, () => enabled, value => enabled = value))!;

            Assert.That(failure, Is.SameAs(cancelFailure));
            Assert.That(cancelCount, Is.EqualTo(1));
            Assert.That(owner.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(native.DestroyCount, Is.EqualTo(1));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
        });
    }

    [Test]
    public void Message_box_suppresses_pending_yes_when_child_cleanup_fails()
    {
        var cleanupFailure = new InvalidOperationException("Message box child cleanup sentinel");
        int actionCount = 0;

        Exception failure = Assert.Catch<Exception>(() => RunActualForm((UiForm)CreateOwnerFixture(), (owner, _) =>
        {
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(owner.TryShowMessageBox(UiMessageBoxOptions.ForButtons("Confirm", "Run the operation?",
                UiMessageBoxKind.Question, UiMessageBoxButtonSet.YesNo), action =>
            {
                Assert.That(action, Is.EqualTo("yes"));
                actionCount++;
            }), Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(owner.TryGetOwnerModalTestingChild(out UiWindow child,
                out OwnerModalTestingRole role, out long revision), Is.True);
            Assert.That(role, Is.EqualTo(OwnerModalTestingRole.MessageBox));

            Button yes = PickerPart<Button>(owner, child, revision, "ButtonLabel", "Yes");
            TestRenderSession renderer = (TestRenderSession)Field(child, "_renderSession");
            renderer.NextRetireFailure = cleanupFailure;
            Assert.That(child.TryInvoke(yes), Is.True);

            Assert.That(child.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
        }, captureNativeFailures: true))!;

        Assert.That(actionCount, Is.Zero);
        AssertOnlyLeafError(failure, cleanupFailure);
    }

    [Test]
    public void Owned_native_modal_preserves_show_and_enable_restoration_errors_and_releases_reservation()
    {
        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            var order = new List<string>();
            bool enabled = true;
            var showFailure = new InvalidOperationException("Native show sentinel E");
            var restoreFailure = new InvalidOperationException("Owner enable restoration sentinel R");

            Exception failure = CaptureFailure(() => owner.RunOwnedNativeModal<object>(() =>
            {
                order.Add("show");
                throw showFailure;
            }, static () => { }, () => enabled, value =>
            {
                order.Add(value ? "restore" : "disable");
                enabled = value;
                if (value) throw restoreFailure;
            }))!;

            Assert.That(ContainsExceptionIdentity(failure, showFailure), Is.True);
            Assert.That(ContainsExceptionIdentity(failure, restoreFailure), Is.True);
            Assert.That(CountExceptionIdentity(failure, showFailure), Is.EqualTo(1));
            Assert.That(CountExceptionIdentity(failure, restoreFailure), Is.EqualTo(1));
            Exception[] errors = EnumerateExceptions(failure).ToArray();
            Assert.That(Array.FindIndex(errors, error => ReferenceEquals(error, showFailure)), Is.LessThan(
                Array.FindIndex(errors, error => ReferenceEquals(error, restoreFailure))));
            Assert.That(order, Is.EqualTo(new[] { "disable", "show", "restore" }));
            Assert.That(enabled, Is.True);
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
            owner.NotifyNativeClosing();
            Close(owner);
        });
    }

    [Test]
    public void OwnerModalForm_vetoed_accept_does_not_leave_a_stale_accepted_outcome()
    {
        object childForm = CreateOwnerModalFixture(new List<string>());
        UiWindow? childWindow = null;
        bool allowClose = false;
        SetFixtureAction(childForm, "LoadAction", (Action<UiWindow>)(window =>
        {
            childWindow = window;
            window.CloseRequested += (_, args) => args.Cancel = !allowClose;
        }));
        int callbackCount = 0;
        UiFormDialogOutcome? callbackOutcome = null;

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            UiFormDialog dialog = owner.OpenModalForm((UiForm)childForm, outcome =>
            {
                callbackCount++;
                callbackOutcome = outcome;
            });

            Assert.That(dialog.Accept(), Is.False);
            Assert.That(dialog.Outcome, Is.Null);
            Assert.That(childWindow!.State, Is.EqualTo(UiWindowState.Open));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.True);
            allowClose = true;
            childWindow.RequestClose();

            Assert.That(dialog.Outcome, Is.EqualTo(UiFormDialogOutcome.Cancelled));
            Assert.That(callbackOutcome, Is.EqualTo(UiFormDialogOutcome.Cancelled));
            Assert.That(callbackCount, Is.EqualTo(1));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
        });
    }

    [TestCase(UiFormDialogOutcome.Accepted)]
    [TestCase(UiFormDialogOutcome.Cancelled)]
    public void OwnerModalForm_can_complete_during_OnLoad(UiFormDialogOutcome expectedOutcome)
    {
        var cleanup = new List<string>();
        object childForm = CreateOwnerModalFixture(cleanup);
        UiWindow? childWindow = null;
        bool requestApproved = false;
        SetFixtureAction(childForm, "LoadAction", (Action<UiWindow>)(window =>
        {
            childWindow = window;
            requestApproved = (bool)InvokeFixtureMethod(childForm,
                expectedOutcome == UiFormDialogOutcome.Accepted ? "AcceptFromButton" : "CancelFromButton")!;
        }));
        int callbackCount = 0;
        UiFormDialogOutcome? callbackOutcome = null;
        bool? callbackOwnerBlocked = null;
        UiFormDialog? returnedDialog = null;

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            returnedDialog = owner.OpenModalForm((UiForm)childForm, outcome =>
            {
                callbackCount++;
                callbackOutcome = outcome;
                callbackOwnerBlocked = owner.IsOwnerModalInputBlocked;
                Assert.That(cleanup, Is.EqualTo(new[] { "modal" }), "Early completion follows owned cleanup.");
                Assert.That(childWindow!.State, Is.EqualTo(UiWindowState.Closed), "Early completion follows child retirement.");
            });

            Assert.That(requestApproved, Is.True);
            Assert.That(childWindow!.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
            Assert.That(returnedDialog.Outcome, Is.EqualTo(expectedOutcome));
            Assert.That(callbackOutcome, Is.EqualTo(expectedOutcome));
            Assert.That(callbackCount, Is.EqualTo(1));
            Assert.That(callbackOwnerBlocked, Is.False);
            Assert.That(cleanup, Is.EqualTo(new[] { "modal" }));
        });
    }

    [Test]
    public void Ordinary_primary_form_can_close_during_OnLoad_before_native_show()
    {
        var owned = new BorrowedProbe();
        object form = CreateOwnerFixture();
        SetFixtureAction(form, "LoadAction", (Action<UiWindow>)(window =>
        {
            _ = InvokeFixtureMethod(form, "OwnResource", owned);
            window.RequestClose();
        }));
        var showCounts = new Dictionary<UiWindow, int>(ReferenceEqualityComparer.Instance);
        Action<UiWindow> recordShow = window => showCounts[window] = showCounts.GetValueOrDefault(window) + 1;

        RunActualForm((UiForm)form, (window, _) =>
        {
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(showCounts, Is.Empty, "A form retired during OnLoad must not enter native Show.");
        }, nativeShowObserved: recordShow);

        Assert.That(ReadFixtureInt(form, "LoadCalls"), Is.EqualTo(1));
        Assert.That(owned.DisposeCount, Is.EqualTo(1));
        Assert.That(showCounts, Is.Empty, "The ordinary primary window retires before native Show.");
    }

    [Test]
    public void Ordinary_secondary_form_can_close_during_OnLoad_and_leave_owner_usable()
    {
        var owned = new BorrowedProbe();
        object ownerForm = CreateOwnerFixture();
        object childForm = CreateOwnerFixture();
        UiWindow? childWindow = null;
        SetFixtureAction(childForm, "LoadAction", (Action<UiWindow>)(window =>
        {
            childWindow = window;
            _ = InvokeFixtureMethod(childForm, "OwnResource", owned);
            window.RequestClose();
        }));
        var showCounts = new Dictionary<UiWindow, int>(ReferenceEqualityComparer.Instance);
        Action<UiWindow> recordShow = window => showCounts[window] = showCounts.GetValueOrDefault(window) + 1;

        RunActualForm((UiForm)ownerForm, owner =>
        {
            _ = OpenSecondary((UiForm)childForm, owner);
            Assert.That(ReadFixtureInt(childForm, "LoadCalls"), Is.EqualTo(1));
            Assert.That(childWindow, Is.Not.Null);
            Assert.That(childWindow!.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(owner.State, Is.EqualTo(UiWindowState.Open));
            Assert.That(showCounts.Count, Is.EqualTo(1));
            Assert.That(showCounts[owner], Is.EqualTo(1));
            Assert.That(childWindow, Is.Not.SameAs(owner));
            Assert.That(showCounts.ContainsKey(childWindow!), Is.False,
                "The ordinary secondary retires during its own OnLoad without showing or closing its owner.");

            object nextForm = CreateOwnerFixture();
            UiWindow nextWindow = OpenSecondary((UiForm)nextForm, owner);
            Assert.That(nextWindow.State, Is.EqualTo(UiWindowState.Open), "The surviving owner can open another secondary form.");
            Assert.That(showCounts.Count, Is.EqualTo(2));
            Assert.That(showCounts[owner], Is.EqualTo(1));
            Assert.That(showCounts[nextWindow], Is.EqualTo(1));
            nextWindow.RequestClose();
            Assert.That(nextWindow.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(owner.State, Is.EqualTo(UiWindowState.Open));
        }, nativeShowObserved: recordShow);

        Assert.That(ReadFixtureInt(childForm, "LoadCalls"), Is.EqualTo(1));
        Assert.That(owned.DisposeCount, Is.EqualTo(1));
    }

    [Test]
    public void Ordinary_OnLoad_close_veto_shows_form_and_later_approved_close_retires_once()
    {
        var owned = new BorrowedProbe();
        object form = CreateOwnerFixture();
        int closeRequests = 0;
        SetFixtureAction(form, "LoadAction", (Action<UiWindow>)(window =>
        {
            _ = InvokeFixtureMethod(form, "OwnResource", owned);
            window.CloseRequested += (_, args) =>
            {
                closeRequests++;
                if (closeRequests == 1) args.Cancel = true;
            };
            window.RequestClose();
        }));
        var showCounts = new Dictionary<UiWindow, int>(ReferenceEqualityComparer.Instance);
        Action<UiWindow> recordShow = window => showCounts[window] = showCounts.GetValueOrDefault(window) + 1;

        RunActualForm((UiForm)form, window =>
        {
            Assert.That(window.State, Is.EqualTo(UiWindowState.Open));
            Assert.That(closeRequests, Is.EqualTo(1), "The OnLoad close request is vetoed before native Show.");
            Assert.That(showCounts.Count, Is.EqualTo(1));
            Assert.That(showCounts[window], Is.EqualTo(1));
            Assert.That(owned.DisposeCount, Is.Zero, "Vetoing the opening close keeps the form-owned resource alive.");
            window.RequestClose();
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(closeRequests, Is.EqualTo(2));
        }, nativeShowObserved: recordShow);

        Assert.That(ReadFixtureInt(form, "LoadCalls"), Is.EqualTo(1));
        Assert.That(owned.DisposeCount, Is.EqualTo(1), "The later approved close retires the owned resource once.");
    }

    [Test]
    public void Ordinary_close_handler_title_change_does_not_veto_close_or_resource_retirement()
    {
        var owned = new BorrowedProbe();
        object form = CreateOwnerFixture();
        int closeRequests = 0;
        string? titleDuringClose = null;
        SetFixtureAction(form, "LoadAction", (Action<UiWindow>)(window =>
        {
            _ = InvokeFixtureMethod(form, "OwnResource", owned);
            window.CloseRequested += (_, _) =>
            {
                closeRequests++;
                window.Title = "Updated while closing";
                titleDuringClose = window.Title;
            };
        }));

        RunActualForm((UiForm)form, window =>
        {
            window.RequestClose();

            Assert.That(closeRequests, Is.EqualTo(1));
            Assert.That(titleDuringClose, Is.EqualTo("Updated while closing"));
            Assert.That(window.State, Is.EqualTo(UiWindowState.Closed));
        });

        Assert.That(ReadFixtureInt(form, "LoadCalls"), Is.EqualTo(1));
        Assert.That(owned.DisposeCount, Is.EqualTo(1));
    }

    [Test]
    public void OwnerModalForm_releases_reservation_before_completion_opens_a_successor()
    {
        object firstForm = CreateOwnerModalFixture(new List<string>());
        object secondForm = CreateOwnerModalFixture(new List<string>());
        UiFormDialog? firstDialog = null;
        UiFormDialog? secondDialog = null;
        UiWindow? secondWindow = null;
        int firstCallbacks = 0;
        int secondCallbacks = 0;

        SetFixtureAction(secondForm, "LoadAction", (Action<UiWindow>)(window => secondWindow = window));
        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            firstDialog = owner.OpenModalForm((UiForm)firstForm, _ =>
            {
                firstCallbacks++;
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
                secondDialog = owner.OpenModalForm((UiForm)secondForm, _ => secondCallbacks++);
            });
            Assert.That(firstDialog.Accept(), Is.True);

            Assert.That(firstDialog.Outcome, Is.EqualTo(UiFormDialogOutcome.Accepted));
            Assert.That(firstCallbacks, Is.EqualTo(1));
            Assert.That(secondDialog, Is.Not.Null);
            Assert.That(secondDialog!.Outcome, Is.Null);
            Assert.That(secondWindow!.State, Is.EqualTo(UiWindowState.Open));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.True);
            Assert.That(firstDialog.Accept(), Is.False);
            Assert.That(firstDialog.Cancel(), Is.False);
            Assert.That(owner.IsOwnerModalInputBlocked, Is.True, "An old handle cannot release its successor's reservation.");
            Assert.That(secondDialog.Cancel(), Is.True);
            Assert.That(secondDialog.Outcome, Is.EqualTo(UiFormDialogOutcome.Cancelled));
            Assert.That(secondCallbacks, Is.EqualTo(1));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
        });
    }

    [Test]
    public void Context_menu_capture_retires_before_blocking_prompt_and_prompt_action_is_exact()
    {
        object form = CreateOwnerFixture();
        int backgroundActions = 0;
        int menuActions = 0;
        int promptActions = 0;
        string? completedAction = null;
        SetFixtureAction(form, "ButtonAction", () => backgroundActions++);

        RunActualForm((UiForm)form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Button background = FormInstance(window).Find<Button>("button")!;
            Assert.That(window.TryDescribe(background, out ButtonDescription description), Is.True);
            Assert.That(description.CanInvoke, Is.True);
            Assert.That(window.Content.Root.TryGetLayoutBounds(background, out LayoutBox buttonBounds), Is.True);

            using IDisposable registration = window.RegisterContextMenu(background,
                () => [new UiMenuAction("Run", true, () => menuActions++)]);
            TestNativeWindow native = window.GetOpenNativeWindow<TestNativeWindow>();
            Assert.That(window.TryOpenContextMenu(false,
                buttonBounds.BorderBox.X + buttonBounds.BorderBox.Width / 2,
                buttonBounds.BorderBox.Y + buttonBounds.BorderBox.Height / 2), Is.True);
            Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));

            var prompt = new UiPromptOptions("Choose", [new UiPromptAction("ok", "OK")], "ok");
            Assert.That(window.TryShowPrompt(prompt, action => { promptActions++; completedAction = action; }),
                Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }),
                "The menu acquired native capture once; retirement uses the native ownership end operation.");
            Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1),
                "Starting the blocking prompt ends the popup's owned native capture exactly once.");
            Assert.That(menuActions, Is.Zero, "Retiring the menu for a prompt does not invoke its action.");
            Assert.That(window.TryInvoke(background), Is.False,
                "The blocking prompt refuses semantic invocation of the background control.");
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted),
                "The normal next paint publishes the prompt action's current geometry.");

            TestingDialogPartLookup action = GubbTestHost.ResolvePromptActionForTesting(window, "ok", "OK", null);
            Assert.That(action.Status, Is.EqualTo("ok"));
            Assert.That(action.Control, Is.TypeOf<Button>());
            Assert.That(window.TryInvoke((Button)action.Control!), Is.True);
            Assert.That(promptActions, Is.EqualTo(1));
            Assert.That(completedAction, Is.EqualTo("ok"));
            Assert.That(window.TryInvoke((Button)action.Control!), Is.False,
                "A retired prompt action cannot be invoked through its stale control reference.");
            Assert.That(window.TryInvoke(background), Is.True);
            Assert.That(backgroundActions, Is.EqualTo(1));
        });
    }

    [Test]
    public void Fresh_prompt_action_lookup_distinguishes_absence_from_a_retired_identity()
    {
        int completionCount = 0;
        string? completedAction = null;
        var prompt = new UiPromptOptions("Choose", [new UiPromptAction("ok", "OK")], "ok");

        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            TestingDialogPartLookup legacyAbsence = GubbTestHost.ResolvePromptActionForTesting(window, "ok", "OK", null);
            Assert.That(legacyAbsence.Status, Is.EqualTo("stale"));
            Assert.That(legacyAbsence.Control, Is.Null);

            TestingDialogPartLookup freshAbsence = GubbTestHost.ResolvePromptActionForTesting(window,
                "ok", "OK", expectedIdentity: null, freshObservation: true);
            Assert.That(freshAbsence.Status, Is.EqualTo("not-ready"));
            Assert.That(freshAbsence.Control, Is.Null);
            Assert.That(freshAbsence.Identity, Is.Null);

            Assert.That(window.TryShowPrompt(prompt, action =>
            {
                completionCount++;
                completedAction = action;
            }), Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            TestingDialogPartLookup current = GubbTestHost.ResolvePromptActionForTesting(window,
                "ok", "OK", expectedIdentity: null, freshObservation: true);
            Assert.That(current.Status, Is.EqualTo("ok"));
            Assert.That(current.ActionId, Is.EqualTo("ok"));
            Assert.That(current.Identity, Is.Not.Null.And.Not.Empty);
            Assert.That(current.Control, Is.TypeOf<Button>());
            Button actionButton = (Button)current.Control!;
            Assert.That(window.TryInvoke(actionButton), Is.True);
            Assert.That(completionCount, Is.EqualTo(1));
            Assert.That(completedAction, Is.EqualTo("ok"));

            TestingDialogPartLookup retired = GubbTestHost.ResolvePromptActionForTesting(window,
                "ok", "OK", current.Identity, freshObservation: true);
            Assert.That(retired.Status, Is.EqualTo("stale"));
            Assert.That(retired.Control, Is.Null);
        });
    }

    [Test]
    public void Blocking_prompt_capture_release_callback_preserves_successor_prompt()
    {
        int firstCallbacks = 0;
        int successorCallbacks = 0;
        string? firstAction = null;
        string? successorAction = null;
        UiPromptStartResult successorStart = UiPromptStartResult.Unavailable;
        bool releaseCallbackRoutedPrompt = false;
        var first = new UiPromptOptions("First",
            [new UiPromptAction("cancel", "Cancel"), new UiPromptAction("ok", "OK")], "cancel");
        var successor = new UiPromptOptions("Successor", [new UiPromptAction("ok", "OK")], "ok",
            blockOwnerInput: false);

        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Button anchor = FormInstance(window).Find<Button>("button")!;
            Assert.That(window.Content.Root.TryGetLayoutBounds(anchor, out LayoutBox bounds), Is.True);
            using IDisposable registration = window.RegisterContextMenu(anchor,
                () => [new UiMenuAction("Run", true, static () => { })]);
            TestNativeWindow native = window.GetOpenNativeWindow<TestNativeWindow>();
            Assert.That(window.TryOpenContextMenu(false,
                bounds.BorderBox.X + bounds.BorderBox.Width / 2,
                bounds.BorderBox.Y + bounds.BorderBox.Height / 2), Is.True);

            var right = new MenuPointerButton(MenuPointerButtonKind.Right);
            Assert.That(window.HasOwnedMenuPointerRelease(right), Is.True);
            native.EndMenuNativeOwnershipCallback = () =>
                releaseCallbackRoutedPrompt = window.RoutePromptKey(
                    MenuKeyInput.Escape, repeat: false, UiKeyModifiers.None);

            Assert.That(window.TryShowPrompt(first, action =>
            {
                firstCallbacks++;
                firstAction = action;
                successorStart = window.TryShowPrompt(successor, selected =>
                {
                    successorCallbacks++;
                    successorAction = selected;
                });
            }), Is.EqualTo(UiPromptStartResult.Unavailable),
                "The original open is superseded after its own prompt completes in the native release callback.");

            Assert.That(releaseCallbackRoutedPrompt, Is.True);
            Assert.That(firstCallbacks, Is.EqualTo(1));
            Assert.That(firstAction, Is.EqualTo("cancel"));
            Assert.That(successorStart, Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(successorCallbacks, Is.Zero);
            Assert.That(successorAction, Is.Null);
            Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1));
            Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true }));
            Assert.That(window.HasOwnedMenuPointerRelease(right), Is.False);
            Assert.That(window.ConsumePromptKeyRelease(MenuKeyInput.Escape), Is.True);
            Assert.That(window.ConsumePromptKeyRelease(MenuKeyInput.Escape), Is.False);

            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Button action = UiNode.EnumerateAllElements(window.Content.Root)
                .Where(element => element.Classes.Contains("gubb-prompt-actions"))
                .SelectMany(element => element.Children.OfType<Button>())
                .Single(button => button.Caption == "OK");
            Assert.That(window.TryInvoke(action), Is.True);
            Assert.That(successorCallbacks, Is.EqualTo(1));
            Assert.That(successorAction, Is.EqualTo("ok"));
            Assert.That(window.TryInvoke(action), Is.False,
                "A completed successor prompt retires its own action.");
        });
    }

    [Test]
    public void Prompt_pointer_release_from_retired_action_does_not_activate_successor()
    {
        int firstCallbacks = 0;
        int successorCallbacks = 0;
        string? firstAction = null;
        string? successorAction = null;
        UiPromptStartResult successorStart = UiPromptStartResult.Unavailable;
        var first = new UiPromptOptions("First",
            [new UiPromptAction("cancel", "Cancel"), new UiPromptAction("ok", "OK")], "cancel");
        var successor = new UiPromptOptions("Successor", [new UiPromptAction("ok", "OK")], "ok",
            blockOwnerInput: false);

        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            window.HandleInput(input => input.SetKeyboardFocus(true));
            Button priorFocus = FormInstance(window).Find<Button>("button")!;
            Assert.That(window.TryFocus(priorFocus), Is.True);
            Assert.That(window.Coordinator, Is.Not.Null);
            ControlCoordinator coordinator = window.Coordinator!;
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(priorFocus));

            Assert.That(window.TryShowPrompt(first, action =>
            {
                firstCallbacks++;
                firstAction = action;
                successorStart = window.TryShowPrompt(successor, selected =>
                {
                    successorCallbacks++;
                    successorAction = selected;
                });
            }), Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            TestingDialogPartLookup firstPart = GubbTestHost.ResolvePromptActionForTesting(window, "ok", "OK", null);
            Assert.That(firstPart.Status, Is.EqualTo("ok"));
            Assert.That(firstPart.Control, Is.TypeOf<Button>());
            Button oldAction = (Button)firstPart.Control!;
            Assert.That(window.Content.Root.TryGetLayoutBounds(oldAction, out LayoutBox oldBounds), Is.True);
            double downX = oldBounds.BorderBox.X + oldBounds.BorderBox.Width / 2;
            double downY = oldBounds.BorderBox.Y + oldBounds.BorderBox.Height / 2;

            Assert.That(window.RoutePromptPointerDown(downX, downY, primary: true,
                button: MenuPointerButtonKind.Left), Is.False,
                "A primary press on the actual blocking-prompt action continues through the host's normal control route.");
            Assert.That(coordinator.PointerPressed(downX, downY), Is.True);
            Assert.That(oldAction.IsPressed, Is.True,
                "The old prompt action owns a real pressed state before prompt replacement.");

            Assert.That(window.RoutePromptKey(MenuKeyInput.Escape, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(firstCallbacks, Is.EqualTo(1));
            Assert.That(firstAction, Is.EqualTo("cancel"));
            Assert.That(successorStart, Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(successorCallbacks, Is.Zero);
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(priorFocus),
                "Replacing the blocking prompt restores the exact pre-prompt focus while its nonblocking successor remains open.");
            Assert.That(window.ConsumePromptKeyRelease(MenuKeyInput.Escape), Is.True,
                "The Escape key-up is consumed separately after its completion opens the successor.");
            Assert.That(window.ConsumePromptKeyRelease(MenuKeyInput.Escape), Is.False);

            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Button successorActionButton = UiNode.EnumerateAllElements(window.Content.Root)
                .Where(element => element.Classes.Contains("gubb-prompt-actions"))
                .SelectMany(element => element.Children.OfType<Button>())
                .Single(button => button.Caption == "OK");
            Assert.That(window.Content.Root.TryGetLayoutBounds(successorActionButton, out LayoutBox successorBounds), Is.True);
            double upX = successorBounds.BorderBox.X + successorBounds.BorderBox.Width / 2;
            double upY = successorBounds.BorderBox.Y + successorBounds.BorderBox.Height / 2;

            Assert.That(window.RoutePromptPointerUp(upX, upY, MenuPointerButtonKind.Left), Is.True,
                "The release belongs once to the retired blocking prompt action press.");
            Assert.That(window.RoutePromptPointerUp(upX, upY, MenuPointerButtonKind.Left), Is.False,
                "The retired action release cannot be consumed a second time by the nonblocking successor.");
            Assert.That(oldAction.IsDisposed, Is.True);
            Assert.That(coordinator.HasMouseInteraction, Is.False);
            Assert.That(window.TryInvoke(oldAction), Is.False,
                "The retired prompt action cannot be invoked through its old control reference.");
            Assert.That(successorCallbacks, Is.Zero);
            Assert.That(successorAction, Is.Null);

            Assert.That(window.TryInvoke(successorActionButton), Is.True);
            Assert.That(successorCallbacks, Is.EqualTo(1));
            Assert.That(successorAction, Is.EqualTo("ok"));
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(priorFocus),
                "Completing the successor leaves focus on the exact control that was focused before the first prompt.");
            Assert.That(window.TryInvoke(successorActionButton), Is.False,
                "The completed successor action cannot be invoked again.");
        });
    }

    [Test]
    public void Popup_capture_acquisition_failure_rolls_back_and_allows_later_open()
    {
        object form = CreateOwnerFixture();
        var sentinel = new InvalidOperationException("capture acquisition failed");
        bool failNextAcquisition = true;

        RunActualForm((UiForm)form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Button anchor = FormInstance(window).Find<Button>("button")!;
            Assert.That(window.Content.Root.TryGetLayoutBounds(anchor, out LayoutBox bounds), Is.True);
            using IDisposable registration = window.RegisterContextMenu(anchor,
                () => [new UiMenuAction("Run", true, static () => { })]);
            TestNativeWindow native = window.GetOpenNativeWindow<TestNativeWindow>();
            native.MenuPointerCaptureCallback = required =>
            {
                if (!required || !failNextAcquisition) return;
                failNextAcquisition = false;
                throw sentinel;
            };
            var right = new MenuPointerButton(MenuPointerButtonKind.Right);
            double hitX = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
            double hitY = bounds.BorderBox.Y + bounds.BorderBox.Height / 2;

            Exception failure = Assert.Catch<InvalidOperationException>(() =>
                window.TryOpenContextMenu(false, hitX, hitY))!;
            Assert.That(failure, Is.SameAs(sentinel));
            Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, false }),
                "The failed native acquisition is retired through the matching release call.");
            Assert.That(window.HasOwnedMenuPointerRelease(right), Is.False,
                "A failed capture acquisition does not leave this window claiming popup capture.");
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, right, hitX, hitY), Is.True,
                "The failed menu opening still retires its consumed right-button release.");
            window.CancelMenuInput(restoreFocus: false);

            Assert.That(window.TryOpenContextMenu(false, hitX, hitY), Is.True,
                "The same registration can acquire capture on a later opening.");
            Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, false, true }));
            Assert.That(window.HasOwnedMenuPointerRelease(right), Is.True);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, right, hitX, hitY), Is.True);
            Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, false, true, false }));
            Assert.That(window.HasOwnedMenuPointerRelease(right), Is.False);
            window.CancelMenuInput(restoreFocus: false);
            Assert.That(window.HasOwnedMenuPointerRelease(right), Is.False);
        });
    }

    [Test]
    public void Content_menu_registration_cleanup_failure_releases_input_and_allows_reopen()
    {
        object form = CreateOwnerFixture();
        var sentinel = new InvalidOperationException("native ownership release failed");
        bool failNextRelease = true;

        RunActualForm((UiForm)form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Button anchor = FormInstance(window).Find<Button>("button")!;
            Assert.That(window.Content.Root.TryGetLayoutBounds(anchor, out LayoutBox bounds), Is.True);
            double hitX = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
            double hitY = bounds.BorderBox.Y + bounds.BorderBox.Height / 2;
            var right = new MenuPointerButton(MenuPointerButtonKind.Right);
            IDisposable registration = window.RegisterContextMenu(anchor,
                () => [new UiMenuAction("Run", true, static () => { })]);
            TestNativeWindow native = window.GetOpenNativeWindow<TestNativeWindow>();

            Assert.That(window.TryOpenContextMenu(false, hitX, hitY), Is.True);
            ContextMenuSession retiredSession = OpenMenuSession(window);
            Assert.That(window.HasOwnedMenuPointerRelease(right), Is.True);
            Assert.That(native.IsMenuPointerCaptureHeld, Is.True);
            native.EndMenuNativeOwnershipCallback = () =>
            {
                if (!failNextRelease) return;
                failNextRelease = false;
                throw sentinel;
            };

            Exception failure = Assert.Catch<InvalidOperationException>(() => registration.Dispose())!;
            Assert.That(failure, Is.SameAs(sentinel));
            Assert.That(retiredSession.IsOpen, Is.False);
            Assert.That(window.HasOwnedMenuPointerRelease(right), Is.False);
            Assert.That(native.IsMenuPointerCaptureHeld, Is.False);
            Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1));

            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, right, hitX, hitY), Is.False,
                "The retired opening no longer owns the held right-button release.");
            registration.Dispose();
            Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1),
                "Disposing the failed registration again does not release its native ownership twice.");

            using IDisposable successorRegistration = window.RegisterContextMenu(anchor,
                () => [new UiMenuAction("Run", true, static () => { })]);
            Assert.That(window.TryOpenContextMenu(false, hitX, hitY), Is.True);
            ContextMenuSession successorSession = OpenMenuSession(window);
            Assert.That(window.HasOwnedMenuPointerRelease(right), Is.True);
            Assert.That(native.IsMenuPointerCaptureHeld, Is.True);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, right, hitX, hitY), Is.True,
                "The new registration consumes the release belonging to its own opening.");
            Assert.That(successorSession.IsOpen, Is.True,
                "Consuming the opening release leaves the new menu available for the next input.");
            Assert.That(window.HasOwnedMenuPointerRelease(right), Is.False);
            Assert.That(native.IsMenuPointerCaptureHeld, Is.False);
            Assert.That(native.MenuPointerCaptureChanges, Is.EqualTo(new[] { true, true, false }));
            Assert.That(window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
            Assert.That(successorSession.IsOpen, Is.False,
                "The reopened menu can still dismiss after consuming its opening release.");
            Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(1),
                "The matching right release already gave up the second capture.");
        });
    }

    [Test]
    public void Prompt_completion_debt_survives_a_nonblocking_successor_once()
    {
        int firstCallbacks = 0;
        int successorCallbacks = 0;
        UiPromptStartResult successorStart = UiPromptStartResult.Unavailable;
        var first = new UiPromptOptions("First", [new UiPromptAction("ok", "OK")], "ok");
        var successor = new UiPromptOptions("Next", [new UiPromptAction("ok", "OK")], "ok", blockOwnerInput: false);

        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            Assert.That(window.TryShowPrompt(first, _ =>
            {
                firstCallbacks++;
                successorStart = window.TryShowPrompt(successor, _ => successorCallbacks++);
            }), Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            Assert.That(window.RoutePromptKey(MenuKeyInput.Enter, repeat: false, UiKeyModifiers.None,
                characterFollows: true), Is.True);
            Assert.That(firstCallbacks, Is.EqualTo(1));
            Assert.That(successorStart, Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(successorCallbacks, Is.Zero);
            Assert.That(window.TryShowPrompt(first, _ => Assert.Fail("The active successor must keep the prompt slot busy.")),
                Is.EqualTo(UiPromptStartResult.Busy));

            Assert.That(window.ConsumePromptCharacter('\r'), Is.True);
            Assert.That(window.ConsumePromptCharacter('\r'), Is.False);
            Assert.That(window.ConsumePromptKeyRelease(MenuKeyInput.Enter), Is.True);
            Assert.That(window.ConsumePromptKeyRelease(MenuKeyInput.Enter), Is.False);
            Assert.That(successorCallbacks, Is.Zero);
        });
    }

    [Test]
    public void Prompt_successors_keep_semantic_admission_and_retired_enter_character_debt_scoped()
    {
        object form = CreateOwnerFixture();
        int backgroundActions = 0;
        int firstCompletions = 0;
        int blockingSuccessorCompletions = 0;
        int nonblockingSuccessorCompletions = 0;
        int submitted = 0;
        UiPromptStartResult blockingStart = UiPromptStartResult.Unavailable;
        UiPromptStartResult nonblockingStart = UiPromptStartResult.Unavailable;
        SetFixtureAction(form, "ButtonAction", () => backgroundActions++);

        var first = new UiPromptOptions("First", [new UiPromptAction("ok", "OK")], "ok");
        var blockingSuccessor = new UiPromptOptions("Blocking successor",
            [new UiPromptAction("cancel", "Cancel")], "cancel");
        var nonblockingSuccessor = new UiPromptOptions("Nonblocking successor",
            [new UiPromptAction("ok", "OK")], "ok", blockOwnerInput: false);

        RunActualForm((UiForm)form, window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiInstance instance = FormInstance(window);
            Button background = instance.Find<Button>("button")!;
            TextBox draft = instance.Find<TextBox>("draft")!;
            draft.Submitted += (_, _) => submitted++;
            window.HandleInput(coordinator =>
            {
                coordinator.SetKeyboardFocus(true);
                Assert.That(coordinator.SetKeyboardTarget(draft), Is.True);
            });

            Assert.That(window.TryShowPrompt(first, _ =>
            {
                firstCompletions++;
                blockingStart = window.TryShowPrompt(blockingSuccessor, action =>
                {
                    Assert.That(action, Is.EqualTo("cancel"));
                    blockingSuccessorCompletions++;
                    nonblockingStart = window.TryShowPrompt(nonblockingSuccessor, _ => nonblockingSuccessorCompletions++);
                });
            }), Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            TestingDialogPartLookup firstAction = GubbTestHost.ResolvePromptActionForTesting(window, "ok", "OK", null);
            Assert.That(firstAction.Status, Is.EqualTo("ok"));
            Assert.That(firstAction.Control, Is.TypeOf<Button>());
            Assert.That(window.TryDescribe((Button)firstAction.Control!, out ButtonDescription firstDescription), Is.True);
            Assert.That(firstDescription.CanInvoke, Is.True,
                "The current blocking prompt action remains eligible even while the background is blocked.");
            Assert.That(window.TryDescribe(background, out ButtonDescription backgroundDescription), Is.True);
            Assert.That(backgroundDescription.CanInvoke, Is.False,
                "Description stays available while a blocking prompt refuses background invocation.");
            Assert.That(window.TryInvoke(background), Is.False);
            Assert.That(backgroundActions, Is.Zero);

            Assert.That(window.RoutePromptKey(MenuKeyInput.Enter, repeat: false, UiKeyModifiers.None,
                characterFollows: true), Is.True);
            Assert.That(firstCompletions, Is.EqualTo(1));
            Assert.That(blockingStart, Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(window.IsPromptInputBlocked, Is.True,
                "The completion callback's blocking successor remains active after the old Enter route returns.");
            Assert.That(window.TryInvoke((Button)firstAction.Control!), Is.False,
                "The old action cannot invoke through its blocking successor.");
            TestingDialogPartLookup currentAction = GubbTestHost.ResolvePromptActionForTesting(window, "cancel", "Cancel", null);
            Assert.That(currentAction.Status, Is.EqualTo("ok"));
            Assert.That(window.TryDescribe((Button)currentAction.Control!, out ButtonDescription currentDescription), Is.True);
            Assert.That(currentDescription.CanInvoke, Is.True,
                "The exact current blocking successor action remains eligible.");

            Assert.That(window.ConsumePromptCharacter('\r'), Is.True,
                "The retired first prompt owns the matching character while its blocking successor is active.");
            Assert.That(window.ConsumePromptKeyRelease(MenuKeyInput.Enter), Is.True,
                "The matching Enter key-up is delivered after its character while the blocking successor is active.");

            Assert.That(window.RoutePromptKey(MenuKeyInput.Escape, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(window.ConsumePromptKeyRelease(MenuKeyInput.Escape), Is.True,
                "The matching Escape key-up is delivered after its completion opens the nonblocking successor.");
            Assert.That(blockingSuccessorCompletions, Is.EqualTo(1));
            Assert.That(nonblockingStart, Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(window.IsPromptInputBlocked, Is.False,
                "The cancellation callback's nonblocking successor remains active without blocking the owner.");
            Assert.That(window.ConsumePromptCharacter('\r'), Is.False,
                "After the nonblocking successor opens, the retired Enter debt is already consumed.");
            Assert.That(window.TryShowPrompt(first, _ => Assert.Fail("The replacement prompt must retain the prompt slot.")),
                Is.EqualTo(UiPromptStartResult.Busy));
            Assert.That(window.TryDescribe(background, out backgroundDescription), Is.True);
            Assert.That(backgroundDescription.CanInvoke, Is.True);
            Assert.That(window.TryInvoke(background), Is.True,
                "A nonblocking prompt admits the appropriate background semantic action.");
            Assert.That(backgroundActions, Is.EqualTo(1));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted),
                "The normal paint publishes geometry after the admitted background action.");

            Button finalAction = UiNode.EnumerateAllElements(window.Content.Root).OfType<Button>()
                .Single(button => button.Caption == "OK" && button.Parent?.HasClass("gubb-prompt-actions") == true);
            Assert.That(window.TryInvoke(finalAction), Is.True);
            Assert.That(nonblockingSuccessorCompletions, Is.EqualTo(1));
            Assert.That(window.IsPromptInputBlocked, Is.False);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            window.HandleInput(coordinator =>
            {
                coordinator.SetKeyboardFocus(true);
                Assert.That(coordinator.SetKeyboardTarget(draft), Is.True);
            });
            bool editorHandled = false;
            var submit = new NativeTextBoxSubmitIntent(IsRepeat: false, Shift: false, Control: false,
                Alt: false, Super: false, LevelThree: false);
            window.HandleInput(coordinator => editorHandled = coordinator.HandleFocusedKey(EditorKey.Enter,
                repeat: false, shift: false, control: false, alt: false, super: false,
                shortcut: false, nativeSubmitIntent: submit));
            Assert.That(editorHandled, Is.True,
                "After all successors close, ordinary focused-editor Return reaches the existing TextBox route.");
            Assert.That(submitted, Is.EqualTo(1));
        });
    }

    [Test]
    public void Prompt_retirement_invalidation_failure_completes_once_and_allows_a_new_prompt()
    {
        var sentinel = new InvalidOperationException("Prompt invalidate sentinel");
        int completionCount = 0;
        int subsequentCompletionCount = 0;
        var options = new UiPromptOptions("First", [new UiPromptAction("ok", "OK")], "ok");
        var next = new UiPromptOptions("Next", [new UiPromptAction("ok", "OK")], "ok");

        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            TestNativeWindow native = window.GetOpenNativeWindow<TestNativeWindow>();
            Assert.That(window.TryShowPrompt(options, _ => completionCount++), Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            TestingDialogPartLookup action = GubbTestHost.ResolvePromptActionForTesting(window, "ok", "OK", null);
            Assert.That(action.Status, Is.EqualTo("ok"));

            native.NextInvalidateFailure = sentinel;
            Exception failure = Assert.Catch<Exception>(() =>
                window.RoutePromptKey(MenuKeyInput.Enter, repeat: false, UiKeyModifiers.None))!;

            Assert.That(failure, Is.SameAs(sentinel));
            Assert.That(completionCount, Is.EqualTo(1), "The completion callback runs despite the captured retirement failure.");
            Assert.That(window.TryInvoke((Button)action.Control!), Is.False,
                "The old action is retired before the native invalidation failure is reported.");
            Assert.That(window.TryShowPrompt(next, _ => subsequentCompletionCount++),
                Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            TestingDialogPartLookup nextAction = GubbTestHost.ResolvePromptActionForTesting(window, "ok", "OK", null);
            Assert.That(nextAction.Status, Is.EqualTo("ok"));
            Assert.That(window.TryInvoke((Button)nextAction.Control!), Is.True);
            Assert.That(subsequentCompletionCount, Is.EqualTo(1));
        });
    }

    [Test]
    public void OwnerModalForm_owner_shutdown_cancels_the_child_and_completes_once()
    {
        var cleanup = new List<string>();
        object childForm = CreateOwnerModalFixture(cleanup);
        UiWindow? childWindow = null;
        SetFixtureAction(childForm, "LoadAction", (Action<UiWindow>)(window => childWindow = window));
        int callbackCount = 0;
        UiFormDialogOutcome? callbackOutcome = null;
        UiFormDialog? dialog = null;

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            dialog = owner.OpenModalForm((UiForm)childForm, outcome =>
            {
                callbackCount++;
                callbackOutcome = outcome;
                Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
                Assert.That(childWindow!.State, Is.EqualTo(UiWindowState.Closed));
            });
            Assert.That(owner.IsOwnerModalInputBlocked, Is.True);
            owner.RequestClose();

            Assert.That(owner.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(childWindow!.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(dialog.Outcome, Is.EqualTo(UiFormDialogOutcome.Cancelled));
            Assert.That(callbackOutcome, Is.EqualTo(UiFormDialogOutcome.Cancelled));
            Assert.That(callbackCount, Is.EqualTo(1));
            Assert.That(cleanup, Is.EqualTo(new[] { "modal" }));
        });
    }

    [Test]
    public void OwnerModalForm_load_and_cleanup_failures_remain_faults_without_completion()
    {
        var cleanup = new List<string>();
        var loadFailure = new InvalidOperationException("Owner-modal load sentinel E");
        var cleanupFailure = new InvalidOperationException("Owner-modal cleanup sentinel C");
        object childForm = Activator.CreateInstance(HostedFormFixture.Value,
            "cleanup", cleanup, loadFailure, cleanupFailure, null)!;
        int callbackCount = 0;

        Exception? openFailure = null;
        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            openFailure = CaptureFailure(() => owner.OpenModalForm((UiForm)childForm, _ => callbackCount++));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False, "A failed open releases its owner reservation.");
            Assert.That(callbackCount, Is.Zero);
        });

        Assert.That(openFailure, Is.Not.Null);
        Assert.That(ContainsExceptionIdentity(openFailure!, loadFailure), Is.True);
        Assert.That(ContainsExceptionIdentity(openFailure!, cleanupFailure), Is.True);
        Assert.That(CountExceptionIdentity(openFailure!, loadFailure), Is.EqualTo(1));
        Assert.That(CountExceptionIdentity(openFailure!, cleanupFailure), Is.EqualTo(1));
        Assert.That(cleanup, Is.EqualTo(new[] { "C", "action", "A" }));
        Assert.That(callbackCount, Is.Zero, "Faults are not published as cancellation or success.");
    }

    [Test]
    public void Actual_form_loads_distinct_initial_addresses_and_one_way_summary()
    {
        RunForm((form, window) =>
        {
            TextBox shipping = Partial(window, "shipping").Find<TextBox>("postcode")!;
            TextBox billing = Partial(window, "billing").Find<TextBox>("postcode")!;
            Label shippingLabel = Partial(window, "shipping").Find<Label>("postcode-label")!;
            Label billingLabel = Partial(window, "billing").Find<Label>("postcode-label")!;
            UiInstance formInstance = FormInstance(window);
            TextBox manual = formInstance.Find<TextBox>("manual-postcode")!;
            Label manualLabel = formInstance.Find<Label>("manual-label")!;
            Label manualValue = formInstance.Find<Label>("manual-value")!;
            Label summary = formInstance.Find<Label>("summary")!;
            Button firstAction = formInstance.Find<Button>("update-billing")!;

            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            UiRoot root = window.Content.Root;
            TestingObservation windowInspection = window.ObserveForTesting("shipping-billing",
                LiveInspectionRequest(new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionWindowScopeName)),
                CancellationToken.None);
            Assert.That(windowInspection.Status, Is.EqualTo("ok"));
            TestingLiveInspectionPage inspectionPage = windowInspection.LiveInspection!;
            TestingLiveInspectionElement shippingScopeRow = inspectionPage.Elements.Single(element => element.Id == "shipping");
            TestingLiveInspectionElement billingScopeRow = inspectionPage.Elements.Single(element => element.Id == "billing");
            TestingLiveInspectionElement[] postcodeRows = inspectionPage.Elements
                .Where(element => element.Id == "postcode").ToArray();
            Assert.That(postcodeRows, Has.Length.EqualTo(2));
            Assert.That(postcodeRows.Select(element => element.NearestInstanceIdentity),
                Is.EquivalentTo(new[] { shippingScopeRow.Identity, billingScopeRow.Identity }));
            Assert.That(postcodeRows.All(element => element.CaptionStatus == "omitted" && element.Caption is null),
                Is.True);

            TestingLiveInspectionElement summaryRow = inspectionPage.Elements.Single(element => element.Id == "summary");
            TestingObservation summarySubtree = window.ObserveForTesting("shipping-billing",
                LiveInspectionRequest(new TestingLiveInspectionRequest(TestingProtocol.LiveInspectionSubtreeScopeName,
                    TargetId: "summary")), CancellationToken.None);
            Assert.That(summarySubtree.Status, Is.EqualTo("ok"));
            TestingLiveInspectionElement subtreeSummaryRow = summarySubtree.LiveInspection!.Elements.Single();
            Assert.That(subtreeSummaryRow.Identity, Is.EqualTo(summaryRow.Identity));
            Assert.That(subtreeSummaryRow.Caption, Is.EqualTo(summary.Text));
            Assert.That(subtreeSummaryRow.LogicalBounds, Is.EqualTo(summaryRow.LogicalBounds));
            Assert.That(subtreeSummaryRow.ClippedBounds, Is.EqualTo(summaryRow.ClippedBounds));

            TestingObservation knownSummary = window.ObserveForTesting("shipping-billing",
                new TestingRequest("summary") { ControlStateProtocol = TestingProtocol.ControlStateProtocolName },
                CancellationToken.None);
            Assert.That(knownSummary.Status, Is.EqualTo("ok"));
            Assert.That(knownSummary.ControlState!.Caption, Is.EqualTo(summaryRow.Caption));
            Assert.That(knownSummary.ControlState.Bounds, Is.EqualTo(summaryRow.LogicalBounds));
            Assert.That(knownSummary.ControlState.ClipBounds, Is.EqualTo(summaryRow.ClippedBounds));

            Assert.That(root.TryGetLayoutBounds(shipping, out var shippingBounds), Is.True);
            Assert.That(root.TryGetLayoutBounds(billing, out var billingBounds), Is.True);
            Assert.That(root.TryGetLayoutBounds(shippingLabel, out var shippingLabelBounds), Is.True);
            Assert.That(root.TryGetLayoutBounds(billingLabel, out var billingLabelBounds), Is.True);
            Assert.That(root.TryGetLayoutBounds(manual, out var manualBounds), Is.True);
            Assert.That(root.TryGetLayoutBounds(manualLabel, out var manualLabelBounds), Is.True);
            Assert.That(root.TryGetLayoutBounds(firstAction, out var actionBounds), Is.True);
            Assert.That(shippingBounds.BorderBox.Height, Is.GreaterThan(0));
            Assert.That(billingBounds.BorderBox.Height, Is.GreaterThan(0));
            Assert.That(manualBounds.BorderBox.Height, Is.GreaterThan(0));
            Assert.That(shippingBounds.BorderBox.X - shippingLabelBounds.BorderBox.Right, Is.InRange(0, 12));
            Assert.That(billingBounds.BorderBox.X - billingLabelBounds.BorderBox.Right, Is.InRange(0, 12));
            Assert.That(manualBounds.BorderBox.X - manualLabelBounds.BorderBox.Right, Is.InRange(0, 12));
            Assert.That(Math.Abs(CentreY(shippingBounds) - CentreY(shippingLabelBounds)), Is.LessThanOrEqualTo(2));
            Assert.That(Math.Abs(CentreY(billingBounds) - CentreY(billingLabelBounds)), Is.LessThanOrEqualTo(2));
            Assert.That(Math.Abs(CentreY(manualBounds) - CentreY(manualLabelBounds)), Is.LessThanOrEqualTo(2));
            Assert.That(actionBounds.BorderBox.Y, Is.GreaterThanOrEqualTo(Math.Max(
                shippingBounds.BorderBox.Bottom, billingBounds.BorderBox.Bottom)));

            static double CentreY(LayoutBox bounds) => bounds.BorderBox.Y + bounds.BorderBox.Height / 2;

            Assert.That(shipping.Text, Is.EqualTo("SW1A 2AA"));
            Assert.That(billing.Text, Is.EqualTo("EH1 1YZ"));
            Assert.That(manual.Text, Is.EqualTo("AB1 2CD"));
            Assert.That(manualValue.Text, Is.EqualTo("AB1 2CD"));
            AssertSummary(summary, "SW1A 2AA", "EH1 1YZ");
            Assert.That(summary.Text, Does.Not.Contain("AB1 2CD"));

            static TestingRequest LiveInspectionRequest(TestingLiveInspectionRequest live) => new()
            {
                LiveInspectionProtocol = TestingProtocol.LiveInspectionProtocolName,
                LiveInspection = live
            };
        });
    }

    [Test]
    public void Editing_either_compiled_partial_updates_only_its_own_model_and_summary()
    {
        RunForm((form, window) =>
        {
            TextBox shipping = Partial(window, "shipping").Find<TextBox>("postcode")!;
            TextBox billing = Partial(window, "billing").Find<TextBox>("postcode")!;
            UiInstance formInstance = FormInstance(window);
            TextBox manual = formInstance.Find<TextBox>("manual-postcode")!;
            Label manualValue = formInstance.Find<Label>("manual-value")!;
            Label summary = formInstance.Find<Label>("summary")!;
            object order = Field(form, "_order");
            object shippingModel = Property(order, "ShippingAddress");
            object billingModel = Property(order, "BillingAddress");
            object manualModel = Field(form, "_manualAddress");

            shipping.Text = "SW2 1AA";
            Assert.That(Property(shippingModel, "Postcode"), Is.EqualTo("SW2 1AA"));
            Assert.That(Property(billingModel, "Postcode"), Is.EqualTo("EH1 1YZ"));
            Assert.That(Property(manualModel, "Postcode"), Is.EqualTo("AB1 2CD"));
            AssertSummary(summary, "SW2 1AA", "EH1 1YZ");

            billing.Text = "EH2 3YZ";
            Assert.That(Property(shippingModel, "Postcode"), Is.EqualTo("SW2 1AA"));
            Assert.That(Property(billingModel, "Postcode"), Is.EqualTo("EH2 3YZ"));
            Assert.That(Property(manualModel, "Postcode"), Is.EqualTo("AB1 2CD"));
            AssertSummary(summary, "SW2 1AA", "EH2 3YZ");

            manual.Text = "AB3 4CD";
            Assert.That(Property(manualModel, "Postcode"), Is.EqualTo("AB3 4CD"));
            Assert.That(manualValue.Text, Is.EqualTo("AB3 4CD"));
            Assert.That(Property(shippingModel, "Postcode"), Is.EqualTo("SW2 1AA"));
            Assert.That(Property(billingModel, "Postcode"), Is.EqualTo("EH2 3YZ"));
            AssertSummary(summary, "SW2 1AA", "EH2 3YZ");
        });
    }

    [Test]
    public void Update_billing_button_dispatch_updates_billing_control_and_summary()
    {
        RunForm((form, window) =>
        {
            Button update = FormInstance(window).Find<Button>("update-billing")!;
            TextBox billing = Partial(window, "billing").Find<TextBox>("postcode")!;
            Label summary = FormInstance(window).Find<Label>("summary")!;
            object previousBilling = Property(Field(form, "_order"), "BillingAddress");

            update.DispatchClick();

            Assert.That(billing.Text, Is.EqualTo("EH2 2YZ"));
            AssertSummary(summary, "SW1A 2AA", "EH2 2YZ");
            Assert.That(EventHandlerCount(previousBilling), Is.Zero,
                "Replacing the billing child releases its old model and control subscriptions.");
        });
    }

    [Test]
    public void Programmatic_model_changes_flow_to_their_bound_controls()
    {
        RunForm((form, window) =>
        {
            object order = Field(form, "_order");
            object shippingModel = Property(order, "ShippingAddress");
            object billingModel = Property(order, "BillingAddress");
            object manualModel = Field(form, "_manualAddress");
            TextBox shipping = Partial(window, "shipping").Find<TextBox>("postcode")!;
            TextBox billing = Partial(window, "billing").Find<TextBox>("postcode")!;
            UiInstance formInstance = FormInstance(window);
            TextBox manual = formInstance.Find<TextBox>("manual-postcode")!;
            Label manualValue = formInstance.Find<Label>("manual-value")!;
            Label summary = formInstance.Find<Label>("summary")!;

            SetProperty(shippingModel, "Postcode", "SW3 5AA");
            Assert.That(shipping.Text, Is.EqualTo("SW3 5AA"));
            Assert.That(billing.Text, Is.EqualTo("EH1 1YZ"));
            Assert.That(manual.Text, Is.EqualTo("AB1 2CD"));
            AssertSummary(summary, "SW3 5AA", "EH1 1YZ");

            SetProperty(billingModel, "Postcode", "EH3 6YZ");
            SetProperty(manualModel, "Postcode", "AB5 6CD");
            Assert.That(shipping.Text, Is.EqualTo("SW3 5AA"));
            Assert.That(billing.Text, Is.EqualTo("EH3 6YZ"));
            Assert.That(manual.Text, Is.EqualTo("AB5 6CD"));
            Assert.That(manualValue.Text, Is.EqualTo("AB5 6CD"));
            AssertSummary(summary, "SW3 5AA", "EH3 6YZ");
        });
    }

    [Test]
    public void Long_postcodes_keep_model_values_and_bound_label_readouts_fit()
    {
        RunForm((form, window) =>
        {
            object order = Field(form, "_order");
            object shippingModel = Property(order, "ShippingAddress");
            object billingModel = Property(order, "BillingAddress");
            object manualModel = Field(form, "_manualAddress");
            Label summary = FormInstance(window).Find<Label>("summary")!;
            Label manualValue = FormInstance(window).Find<Label>("manual-value")!;
            string shippingPostcode = new string('S', 5000);
            string billingPostcode = new string('B', 5000);
            string manualPostcode = new string('M', 5000);

            SetProperty(shippingModel, "Postcode", shippingPostcode);
            SetProperty(billingModel, "Postcode", billingPostcode);
            SetProperty(manualModel, "Postcode", manualPostcode);

            Assert.That(Property(shippingModel, "Postcode"), Is.EqualTo(shippingPostcode));
            Assert.That(Property(billingModel, "Postcode"), Is.EqualTo(billingPostcode));
            Assert.That(Property(manualModel, "Postcode"), Is.EqualTo(manualPostcode));
            Assert.That(summary.Text.Length, Is.LessThanOrEqualTo(4096));
            Assert.That(summary.Text, Does.Contain("    Billing: "));
            Assert.That(summary.Text, Does.EndWith("…"));
            Assert.That(manualValue.Text.Length, Is.EqualTo(4096));
            Assert.That(manualValue.Text, Does.EndWith("…"));

            SetProperty(billingModel, "Postcode", "EH2 3YZ");
            SetProperty(shippingModel, "Postcode", "SW2 1AA");
            SetProperty(manualModel, "Postcode", "AB3 4CD");

            AssertSummary(summary, "SW2 1AA", "EH2 3YZ");
            Assert.That(manualValue.Text, Is.EqualTo("AB3 4CD"));
        });
    }

    [Test]
    public void Repeated_partial_control_ids_resolve_inside_each_partial_scope()
    {
        RunForm((_, window) =>
        {
            UiInstance shippingScope = Partial(window, "shipping");
            UiInstance billingScope = Partial(window, "billing");
            TextBox shipping = shippingScope.Find<TextBox>("postcode")!;
            TextBox billing = billingScope.Find<TextBox>("postcode")!;

            Assert.That(shippingScope, Is.Not.SameAs(billingScope));
            Assert.That(shipping, Is.Not.SameAs(billing));
            Assert.That(shippingScope.Find<TextBox>("postcode"), Is.SameAs(shipping));
            Assert.That(billingScope.Find<TextBox>("postcode"), Is.SameAs(billing));
            Assert.That(shippingScope.Find<TextBox>("manual-postcode"), Is.Null);
            Assert.That(billingScope.Find<TextBox>("manual-postcode"), Is.Null);
        });
    }

    [Test]
    public void Closing_form_disposes_bindings_and_button_handlers_with_the_controls()
    {
        RunForm((form, window) =>
        {
            object order = Field(form, "_order");
            object shippingModel = Property(order, "ShippingAddress");
            object billingModel = Property(order, "BillingAddress");
            object manualModel = Field(form, "_manualAddress");
            TextBox shipping = Partial(window, "shipping").Find<TextBox>("postcode")!;
            TextBox billing = Partial(window, "billing").Find<TextBox>("postcode")!;
            UiInstance formInstance = FormInstance(window);
            TextBox manual = formInstance.Find<TextBox>("manual-postcode")!;
            Label manualValue = formInstance.Find<Label>("manual-value")!;
            Label summary = formInstance.Find<Label>("summary")!;
            Button update = formInstance.Find<Button>("update-billing")!;

            Assert.That(EventHandlerCount(shippingModel), Is.EqualTo(2), "Order summary and generated TextBox binding subscribe to shipping.");
            Assert.That(EventHandlerCount(billingModel), Is.EqualTo(2), "Order summary and generated TextBox binding subscribe to billing.");
            Assert.That(EventHandlerCount(manualModel), Is.EqualTo(2), "The manual TextBox and readout each subscribe once.");
            Close(window);

            Assert.That(EventHandlerCount(shippingModel), Is.Zero);
            Assert.That(EventHandlerCount(billingModel), Is.Zero);
            Assert.That(EventHandlerCount(manualModel), Is.Zero);
            Assert.That(EventHandlerCount(update, "_click"), Is.Zero);

            SetProperty(shippingModel, "Postcode", "SW9 8AA");
            SetProperty(billingModel, "Postcode", "EH9 8YZ");
            SetProperty(manualModel, "Postcode", "AB9 8CD");
            Assert.That(shipping.IsDisposed, Is.True);
            Assert.That(billing.IsDisposed, Is.True);
            Assert.That(manual.IsDisposed, Is.True);
            Assert.That(manualValue.IsDisposed, Is.True);
            Assert.That(summary.IsDisposed, Is.True);
            Assert.That(update.IsDisposed, Is.True);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public void UiElement_context_menu_chooses_the_deepest_group_box_registration(bool keyboard)
    {
        int groupProviderCalls = 0;
        int buttonProviderCalls = 0;
        int groupActions = 0;
        int buttonActions = 0;
        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
            GroupBox group = AddMenuFixtureGroupBox(window, withButton: true, out Button? child);
            Button button = child!;
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.Content.Root.TryGetLayoutBounds(button, out LayoutBox buttonBox), Is.True);
            double hitX = buttonBox.BorderBox.X + buttonBox.BorderBox.Width / 2;
            double hitY = buttonBox.BorderBox.Y + buttonBox.BorderBox.Height / 2;

            using IDisposable groupRegistration = window.RegisterContextMenu((UiElement)group, () =>
            {
                groupProviderCalls++;
                return [new UiMenuAction("Group action", true, () => groupActions++)];
            });
            using IDisposable buttonRegistration = window.RegisterContextMenu((UiElement)button, () =>
            {
                buttonProviderCalls++;
                return [new UiMenuAction("Button action", true, () => buttonActions++)];
            });

            if (keyboard) Assert.That(window.TryFocus(button), Is.True);
            Assert.That(window.TryOpenContextMenu(keyboard, hitX, hitY), Is.True);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            ContextMenuSession session = OpenMenuSession(window);
            Assert.That(session.Target, Is.SameAs(button));
            Assert.That((buttonProviderCalls, groupProviderCalls), Is.EqualTo((1, 0)));
            Assert.That((buttonActions, groupActions), Is.EqualTo((0, 0)));
            if (!keyboard)
                Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release,
                    new MenuPointerButton(MenuPointerButtonKind.Right), hitX, hitY), Is.True);
            Assert.That(window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
            Close(window);
        });
    }

    [Test]
    public void UiElement_context_menu_does_not_bubble_empty_child_provider_and_uses_parent_after_disposal()
    {
        int groupProviderCalls = 0;
        int childProviderCalls = 0;
        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
            GroupBox group = AddMenuFixtureGroupBox(window, withButton: true, out Button? child);
            Button button = child!;
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.Content.Root.TryGetLayoutBounds(button, out LayoutBox buttonBox), Is.True);
            double hitX = buttonBox.BorderBox.X + buttonBox.BorderBox.Width / 2;
            double hitY = buttonBox.BorderBox.Y + buttonBox.BorderBox.Height / 2;

            using IDisposable groupRegistration = window.RegisterContextMenu((UiElement)group, () =>
            {
                groupProviderCalls++;
                return [new UiMenuAction("Group action", true, static () => { })];
            });
            IDisposable childRegistration = window.RegisterContextMenu((UiElement)button, () =>
            {
                childProviderCalls++;
                return Array.Empty<UiMenuItem>();
            });

            Assert.That(window.TryOpenContextMenu(false, hitX, hitY), Is.False,
                "An empty provider refuses this target; it must not fall back to an ancestor registration.");
            Assert.That((childProviderCalls, groupProviderCalls), Is.EqualTo((1, 0)));
            childRegistration.Dispose();

            Assert.That(window.TryOpenContextMenu(false, hitX, hitY), Is.True);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(OpenMenuSession(window).Target, Is.SameAs(group));
            Assert.That((childProviderCalls, groupProviderCalls), Is.EqualTo((1, 1)));
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release,
                new MenuPointerButton(MenuPointerButtonKind.Right), hitX, hitY), Is.True);
            Assert.That(window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
            Close(window);
        });
    }

    [Test]
    public void UiElement_context_menu_uses_tree_view_row_without_changing_selection()
    {
        int providerCalls = 0;
        int selectionChanges = 0;
        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
            Button existingFocus = FormInstance(window).Find<Button>("button")!;
            Assert.That(window.TryFocus(existingFocus), Is.True);
            var tree = new TreeView();
            SetMenuFixtureSize(tree, 280, 92);
            tree.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
            tree.AddNode(new TreeNode("First row", "first"));
            tree.SelectionChanged += (_, _) => selectionChanges++;
            FormInstance(window).AddChild(tree);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            Button caption = UiNode.EnumerateAllElements(tree).OfType<Button>()
                .Single(button => button.HasClass("tree-caption"));
            Assert.That(window.Content.Root.TryGetLayoutBounds(caption, out LayoutBox captionBox), Is.True);
            double hitX = captionBox.BorderBox.X + captionBox.BorderBox.Width / 2;
            double hitY = captionBox.BorderBox.Y + captionBox.BorderBox.Height / 2;
            using IDisposable registration = window.RegisterContextMenu((UiElement)tree, () =>
            {
                providerCalls++;
                return [new UiMenuAction("Tree action", true, static () => { })];
            });

            Assert.That(window.TryOpenContextMenu(false, hitX, hitY), Is.True);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(OpenMenuSession(window).Target, Is.SameAs(tree));
            Assert.That(providerCalls, Is.EqualTo(1));
            Assert.That(tree.SelectedNode, Is.Null);
            Assert.That(selectionChanges, Is.Zero);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release,
                new MenuPointerButton(MenuPointerButtonKind.Right), hitX, hitY), Is.True);
            Assert.That(window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
            Assert.That(tree.SelectedNode, Is.Null);
            Assert.That(selectionChanges, Is.Zero);
            Close(window);
        });
    }

    [Test]
    public void UiElement_context_menu_opens_from_empty_group_box_content_geometry()
    {
        int providerCalls = 0;
        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
            GroupBox group = AddMenuFixtureGroupBox(window, withButton: false, out _);
            group.Content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.Content.Root.TryGetLayoutBounds(group.Content, out LayoutBox contentBox), Is.True);
            Assert.That(contentBox.BorderBox.Width, Is.GreaterThan(0));
            Assert.That(contentBox.BorderBox.Height, Is.GreaterThan(0));
            double hitX = contentBox.BorderBox.X + contentBox.BorderBox.Width / 2;
            double hitY = contentBox.BorderBox.Y + contentBox.BorderBox.Height / 2;
            using IDisposable registration = window.RegisterContextMenu((UiElement)group, () =>
            {
                providerCalls++;
                return [new UiMenuAction("Group action", true, static () => { })];
            });

            Assert.That(window.TryOpenContextMenu(false, hitX, hitY), Is.True);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(OpenMenuSession(window).Target, Is.SameAs(group));
            Assert.That(providerCalls, Is.EqualTo(1));
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release,
                new MenuPointerButton(MenuPointerButtonKind.Right), hitX, hitY), Is.True);
            Assert.That(window.RouteMenuKey(MenuKeyInput.Escape, repeat: false), Is.True);
            Close(window);
        });
    }

    [TestCase("enter")]
    [TestCase("pointer-release")]
    [TestCase("paint")]
    public void UiElement_context_menu_retires_opening_when_clicked_child_is_replaced(string staleInput)
    {
        int menuActions = 0;
        int childClicks = 0;
        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            GroupBox group = AddMenuFixtureGroupBox(window, withButton: true, out Button? initialChild);
            Button child = initialChild!;
            child.Click += (_, _) => childClicks++;
            using IDisposable registration = window.RegisterContextMenu((UiElement)group,
                () => [new UiMenuAction("Run", true, () => menuActions++)]);
            TestNativeWindow native = window.GetOpenNativeWindow<TestNativeWindow>();

            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.Content.Root.TryGetLayoutBounds(child, out LayoutBox childBounds), Is.True);
            double childX = childBounds.BorderBox.X + childBounds.BorderBox.Width / 2;
            double childY = childBounds.BorderBox.Y + childBounds.BorderBox.Height / 2;
            Assert.That(window.TryOpenContextMenu(false, childX, childY), Is.True);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            ContextMenuSession staleSession = OpenMenuSession(window);
            Assert.That(staleSession.Target, Is.SameAs(group));
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release,
                new MenuPointerButton(MenuPointerButtonKind.Right), childX, childY), Is.True);

            TestingMenuRowPlacement placement = GetMenuActionPlacement(staleSession, "Run");
            double actionX = placement.HitX!.Value;
            double actionY = placement.HitY!.Value;
            var left = new MenuPointerButton(MenuPointerButtonKind.Left);
            if (staleInput == "enter")
                Assert.That(window.RouteMenuKey(MenuKeyInput.Down, repeat: false), Is.True);
            else if (staleInput == "pointer-release")
            {
                Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Press, left,
                    actionX, actionY), Is.True);
                Assert.That(window.HasOwnedMenuPointerRelease(left), Is.True);
                Assert.That(native.IsMenuPointerCaptureHeld, Is.True);
            }

            Assert.That(group.Content.RemoveChild(child), Is.True);
            var replacement = new Button("Child action");
            SetMenuFixtureSize(replacement, 150, 28);
            replacement.Click += (_, _) => childClicks++;
            group.Content.AddChild(replacement);

            if (staleInput == "enter")
                Assert.That(window.RouteMenuKey(MenuKeyInput.Enter, repeat: false), Is.True,
                    "Enter belongs to the stale menu and must not reach the replacement child.");
            else if (staleInput == "pointer-release")
                Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, left,
                    actionX, actionY), Is.True,
                    "The matching release is consumed after the clicked child is replaced.");
            else
                Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Skipped),
                    "Retiring the menu during observation invalidates the frame being prepared.");

            Assert.That(staleSession.IsOpen, Is.False);
            Assert.That(Field(window, "_activeContentMenuOpening"), Is.Null);
            Assert.That(menuActions, Is.Zero);
            Assert.That(childClicks, Is.Zero);
            Assert.That(native.IsMenuPointerCaptureHeld, Is.False);
            Assert.That(window.HasOwnedMenuPointerRelease(left), Is.False);
            Assert.That(native.EndMenuNativeOwnershipCount, Is.EqualTo(staleInput == "pointer-release" ? 1 : 0));

            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.Content.Root.TryGetLayoutBounds(replacement, out LayoutBox replacementBounds), Is.True);
            double replacementX = replacementBounds.BorderBox.X + replacementBounds.BorderBox.Width / 2;
            double replacementY = replacementBounds.BorderBox.Y + replacementBounds.BorderBox.Height / 2;
            Assert.That(window.TryOpenContextMenu(false, replacementX, replacementY), Is.True);
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            ContextMenuSession currentSession = OpenMenuSession(window);
            Assert.That(currentSession.Target, Is.SameAs(group));
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release,
                new MenuPointerButton(MenuPointerButtonKind.Right), replacementX, replacementY), Is.True);
            TestingMenuRowPlacement currentPlacement = GetMenuActionPlacement(currentSession, "Run");
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Press, left,
                currentPlacement.HitX!.Value, currentPlacement.HitY!.Value), Is.True);
            Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, left,
                currentPlacement.HitX.Value, currentPlacement.HitY.Value), Is.True);
            Assert.That(menuActions, Is.EqualTo(1));
            Assert.That(childClicks, Is.Zero);
            Assert.That(native.IsMenuPointerCaptureHeld, Is.False);
            Close(window);
        });
    }

    private static GroupBox AddMenuFixtureGroupBox(UiWindow window, bool withButton, out Button? button)
    {
        var group = new GroupBox { Caption = "Container" };
        SetMenuFixtureSize(group, 280, 92);
        group.Content.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        button = null;
        if (withButton)
        {
            button = new Button("Child action");
            SetMenuFixtureSize(button, 150, 28);
            group.Content.AddChild(button);
        }
        FormInstance(window).AddChild(group);
        return group;
    }

    private static void SetMenuFixtureSize(UiElement element, double width, double height)
    {
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(height));
        element.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
    }

    private sealed class FocusReturnButton(string caption) : Button(caption)
    {
        public Action? OnFocused { get; set; }

        internal override void NotifyFocusChanged()
        {
            // Resume notifies the control before synchronising the visual focus state.
            Action? onFocused = OnFocused;
            OnFocused = null;
            onFocused?.Invoke();
        }
    }

    private static void RunForm(Action<object, UiWindow> exercise)
    {
        Assembly assembly = SampleAssembly.Value;
        Type formType = assembly.GetType(SampleNamespace + ".ShippingBillingForm", throwOnError: true)!;
        var form = (UiForm)Activator.CreateInstance(formType, nonPublic: true)!;
        RunActualForm(form, window => exercise(form, window));
    }

    private static void RunWorkbench(DirectoryInfo fixtureRoot, Action<UiWindow> exercise) =>
        RunWorkbench(fixtureRoot, (window, _) => exercise(window));

    private static void RunWorkbench(DirectoryInfo fixtureRoot, Action<UiWindow, ProjectWorkbenchView> exercise)
    {
        SampleProject project = SampleProject.OpenOrCreate(fixtureRoot.FullName);
        using var view = new ProjectWorkbenchView(project, null,
            new WorkbenchPreferences(250d, "notes.txt"), fixtureRoot.FullName);
        var native = new TestNativeContext((window, _) => exercise(window, view),
            independentLoopFailure: null, captureNativeFailures: false, nativeShowObserved: null,
            clipboardNative: false, fileDropNative: false);
        using var context = new UiContext(native, new UiRendering(new TestRenderFactory()),
            new UiContextOptions(UiExitMode.Explicit));
        UiWindow window = context.OpenWindow(UiContent.Automatic(view.Root),
            new UiWindowOptions("Project Workbench test", 1000, 680, Frame: UiFrameMode.GubbDrawn)
            {
                MinimumContentWidth = 520,
                MinimumContentHeight = 320
            });
        view.AttachWindow(window);
        EventHandler<System.ComponentModel.CancelEventArgs> closeRequested =
            (_, args) => view.OnCloseRequested(args);
        window.CloseRequested += closeRequested;
        try
        {
            context.Run();
        }
        finally
        {
            window.CloseRequested -= closeRequested;
        }
    }

    private static void StartWorkbenchFolderScan(UiWindow owner, string fixtureRoot)
    {
        UiInstance instance = FormInstance(owner);
        Button openFolder = instance.Find<Button>("open-folder")!;
        Assert.That(owner.TryInvoke(openFolder), Is.True);

        (UiWindow child, long revision) = GetCurrentPickerChild(owner);
        UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
        DrainPickerUntil(child, () => browser.CurrentDirectory == fixtureRoot && !browser.NavigationPending);
        Assert.That(child.TryInvoke(PickerPart<Button>(owner, child, revision, "ButtonLabel", "Select folder")), Is.True);
        DrainPickerUntil(child, () => child.State == UiWindowState.Closed);

        Label status = instance.Find<Label>("status")!;
        DrainPickerUntil(owner,
            () => status.Text.StartsWith("Listing ", StringComparison.Ordinal) && !openFolder.IsEnabled);

        Button cancelScan = instance.Find<Button>("cancel-scan")!;
        Assert.That(cancelScan.IsEnabled, Is.True);
        Assert.That(owner.Content.Root.TryGetLayoutBounds(cancelScan, out LayoutBox cancelBounds), Is.True);
        Assert.That(cancelBounds.BorderBox.Width, Is.GreaterThan(0));
        Assert.That(cancelBounds.BorderBox.Height, Is.GreaterThan(0));
    }

    [Test]
    public void Message_box_uses_its_authored_styles_without_inheriting_parent_or_prior_sheets()
    {
        static T ReadStyle<T>(UiElement element, StyleProperty<T> property, StyleOrigin origin)
        {
            Assert.That(element.TryGetEffectiveStyle(property, out EffectiveStyle<T> value), Is.True);
            Assert.That(value.Source.Origin, Is.EqualTo(origin));
            return value.Value;
        }

        var parentStyles = new StyleSheet([
            new StyleRule(".gubb-message-dialog-shell",
                new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(3d)))
        ]);
        var dialogStyles = new StyleSheet([
            new StyleRule(".gubb-message-dialog-shell",
                new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(23d)),
                new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(21d)),
                new StyleDeclaration<double>(LayoutProperties.PaddingTop, StyleValue<double>.From(12d)),
                new StyleDeclaration<double>(LayoutProperties.PaddingBottom, StyleValue<double>.From(14d)),
                new StyleDeclaration<double>(LayoutProperties.RowGap, StyleValue<double>.From(17d))),
            new StyleRule(".gubb-message-dialog-actions",
                new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(7d)),
                new StyleDeclaration<double>(LayoutProperties.ColumnGap, StyleValue<double>.From(13d)),
                new StyleDeclaration<double>(LayoutProperties.RowGap, StyleValue<double>.From(15d)),
                new StyleDeclaration<LayoutLength>(LayoutProperties.MaxWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(144d)))),
            new StyleRule(".gubb-message-dialog-cue",
                new StyleDeclaration<FontWeight>(StyleProperties.FontWeight, StyleValue<FontWeight>.From(FontWeight.Normal))),
            new StyleRule(".gubb-message-dialog-body",
                new StyleDeclaration<WhiteSpaceMode>(StyleProperties.WhiteSpace, StyleValue<WhiteSpaceMode>.From(WhiteSpaceMode.PreWrap)),
                new StyleDeclaration<OverflowWrapMode>(StyleProperties.OverflowWrap, StyleValue<OverflowWrapMode>.From(OverflowWrapMode.Normal)))
        ]);

        string? firstAction = null;
        string? secondAction = null;
        int firstCallbackCount = 0;
        int secondCallbackCount = 0;
        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            owner.Content.Root.SetStyleSheets([parentStyles]);
            var styledOptions = new UiMessageBoxOptions("Styled", new string('W', 180),
                UiMessageBoxKind.Warning,
                [new UiPromptAction("ok", "OK"), new UiPromptAction("cancel", "Cancel")],
                "ok", "cancel", [dialogStyles]);
            Assert.That(owner.TryShowMessageBox(styledOptions, action => { firstCallbackCount++; firstAction = action; }),
                Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(owner.TryGetOwnerModalTestingChild(out UiWindow styled, out OwnerModalTestingRole styledRole, out _), Is.True);
            Assert.That(styledRole, Is.EqualTo(OwnerModalTestingRole.MessageBox));
            Assert.That(styled.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(styled.Content.Root.StyleSheets.Count, Is.EqualTo(1));
            Assert.That(styled.Content.Root.StyleSheets[0], Is.SameAs(dialogStyles));

            UiElement shell = UiNode.EnumerateAllElements(styled.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-shell"));
            UiElement actions = UiNode.EnumerateAllElements(styled.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-actions"));
            UiElement cue = UiNode.EnumerateAllElements(styled.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-cue"));
            UiElement body = UiNode.EnumerateAllElements(styled.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-body"));
            Button[] buttons = actions.Children.OfType<Button>().ToArray();
            Assert.That(buttons.Select(button => button.Caption), Is.EqualTo(new[] { "OK", "Cancel" }));

            Assert.That(ReadStyle(shell, LayoutProperties.PaddingLeft, StyleOrigin.Author), Is.EqualTo(23d));
            Assert.That(ReadStyle(shell, LayoutProperties.PaddingRight, StyleOrigin.Author), Is.EqualTo(21d));
            Assert.That(ReadStyle(actions, LayoutProperties.PaddingLeft, StyleOrigin.Author), Is.EqualTo(7d));
            Assert.That(ReadStyle(actions, LayoutProperties.ColumnGap, StyleOrigin.Author), Is.EqualTo(13d));
            Assert.That(ReadStyle(actions, LayoutProperties.RowGap, StyleOrigin.Author), Is.EqualTo(15d));
            Assert.That(ReadStyle(actions, LayoutProperties.JustifyContent, StyleOrigin.Framework), Is.EqualTo(FlexJustifyContent.Center));
            Assert.That(ReadStyle(actions, LayoutProperties.MaxWidth, StyleOrigin.Author), Is.EqualTo(LayoutLength.Pixels(144d)));
            Assert.That(ReadStyle(cue, StyleProperties.FontWeight, StyleOrigin.Author), Is.EqualTo(FontWeight.Normal));
            Assert.That(ReadStyle(body, StyleProperties.WhiteSpace, StyleOrigin.Author), Is.EqualTo(WhiteSpaceMode.PreWrap));
            Assert.That(ReadStyle(body, StyleProperties.OverflowWrap, StyleOrigin.Author), Is.EqualTo(OverflowWrapMode.Normal));

            Assert.That(styled.Content.Root.TryGetLayoutBounds(shell, out LayoutBox shellBounds), Is.True);
            Assert.That(styled.Content.Root.TryGetLayoutBounds(actions, out LayoutBox actionBounds), Is.True);
            Assert.That(styled.Content.Root.TryGetLayoutBounds(buttons[0], out LayoutBox firstButton), Is.True);
            Assert.That(styled.Content.Root.TryGetLayoutBounds(buttons[1], out LayoutBox secondButton), Is.True);
            Assert.That(actionBounds.BorderBox.X - shellBounds.BorderBox.X, Is.EqualTo(23d).Within(0.01));
            Assert.That(actionBounds.ContentBox.X - actionBounds.BorderBox.X, Is.EqualTo(7d).Within(0.01));
            Assert.That(actionBounds.ContentBox.Width,
                Is.LessThan(firstButton.MarginBox.Width + secondButton.MarginBox.Width + 13d),
                "The authored content width cannot contain both buttons and their column gap on one row.");
            double actionContentCentre = actionBounds.ContentBox.X + actionBounds.ContentBox.Width / 2;
            Assert.That(firstButton.MarginBox.X + firstButton.MarginBox.Width / 2,
                Is.EqualTo(actionContentCentre).Within(0.01), "The first wrapped action row is centred in the content box.");
            Assert.That(secondButton.MarginBox.X + secondButton.MarginBox.Width / 2,
                Is.EqualTo(actionContentCentre).Within(0.01), "The second wrapped action row is centred in the content box.");
            Assert.That(secondButton.MarginBox.Y - (firstButton.MarginBox.Y + firstButton.MarginBox.Height),
                Is.EqualTo(15d).Within(0.01));
            Assert.That(firstButton.BorderBox.Width, Is.GreaterThan(0));
            Assert.That(secondButton.BorderBox.Width, Is.GreaterThan(0));
            foreach (LayoutBox buttonBounds in new[] { firstButton, secondButton })
            {
                Assert.That(buttonBounds.BorderBox.X, Is.GreaterThanOrEqualTo(shellBounds.BorderBox.X));
                Assert.That(buttonBounds.BorderBox.X + buttonBounds.BorderBox.Width,
                    Is.LessThanOrEqualTo(shellBounds.BorderBox.X + shellBounds.BorderBox.Width));
                Assert.That(buttonBounds.BorderBox.Y, Is.GreaterThanOrEqualTo(shellBounds.BorderBox.Y));
                Assert.That(buttonBounds.BorderBox.Y + buttonBounds.BorderBox.Height,
                    Is.LessThanOrEqualTo(shellBounds.BorderBox.Y + shellBounds.BorderBox.Height));
            }
            Assert.That(styled.TryInvoke(buttons[0]), Is.True);
            Assert.That(firstAction, Is.EqualTo("ok"));
            Assert.That(styled.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);

            UiMessageBoxOptions plainOptions = UiMessageBoxOptions.ForButtons(
                "Plain", new string('W', 180), UiMessageBoxKind.Information, UiMessageBoxButtonSet.Ok);
            Assert.That(owner.TryShowMessageBox(plainOptions, action => { secondCallbackCount++; secondAction = action; }),
                Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(owner.TryGetOwnerModalTestingChild(out UiWindow plain, out OwnerModalTestingRole plainRole, out _), Is.True);
            Assert.That(plainRole, Is.EqualTo(OwnerModalTestingRole.MessageBox));
            Assert.That(plain.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(owner.Content.Root.StyleSheets.Single(), Is.SameAs(parentStyles));
            Assert.That(plain.Content.Root.StyleSheets, Is.Empty);

            shell = UiNode.EnumerateAllElements(plain.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-shell"));
            actions = UiNode.EnumerateAllElements(plain.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-actions"));
            cue = UiNode.EnumerateAllElements(plain.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-cue"));
            body = UiNode.EnumerateAllElements(plain.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-body"));
            Assert.That(ReadStyle(shell, LayoutProperties.PaddingLeft, StyleOrigin.Framework), Is.EqualTo(16d));
            Assert.That(ReadStyle(actions, LayoutProperties.Gap, StyleOrigin.Framework), Is.EqualTo(8d));
            Assert.That(ReadStyle(cue, StyleProperties.FontWeight, StyleOrigin.Framework), Is.EqualTo(FontWeight.Bold));
            Assert.That(ReadStyle(body, StyleProperties.WhiteSpace, StyleOrigin.Framework), Is.EqualTo(WhiteSpaceMode.PreWrap));
            Assert.That(ReadStyle(body, StyleProperties.OverflowWrap, StyleOrigin.Framework), Is.EqualTo(OverflowWrapMode.Anywhere));
            Button plainOk = actions.Children.OfType<Button>().Single(button => button.Caption == "OK");
            Assert.That(ReadStyle(plainOk, LayoutProperties.Width, StyleOrigin.Framework), Is.EqualTo(LayoutLength.Pixels(88)));
            Assert.That(plain.TryInvoke(plainOk), Is.True);
            Assert.That(secondAction, Is.EqualTo("ok"));
            Assert.That(plain.State, Is.EqualTo(UiWindowState.Closed));
            Assert.That(owner.IsOwnerModalInputBlocked, Is.False);
        });
        Assert.That(firstCallbackCount, Is.EqualTo(1));
        Assert.That(firstAction, Is.EqualTo("ok"));
        Assert.That(secondCallbackCount, Is.EqualTo(1));
        Assert.That(secondAction, Is.EqualTo("ok"));
    }

    [Test]
    public void Message_box_minimum_and_action_rows_include_a_wider_later_action()
    {
        var actionsStyle = new StyleSheet([
            new StyleRule(".gubb-message-dialog-actions",
                new StyleDeclaration<LayoutLength>(LayoutProperties.MaxWidth,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(280)))),
            new StyleRule(".gubb-message-dialog-actions > .gubb-message-dialog-action:nth-child(2)",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(220))))
        ]);
        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            var options = new UiMessageBoxOptions("Wider later action", "Choose an action.",
                UiMessageBoxKind.Question,
                [new UiPromptAction("short", "Short"), new UiPromptAction("wide", "Wide action")],
                "short", "short", [actionsStyle]);
            Assert.That(owner.TryShowMessageBox(options, _ => { }), Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(owner.TryGetOwnerModalTestingChild(out UiWindow child, out _, out _), Is.True);
            Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            UiElement shell = UiNode.EnumerateAllElements(child.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-shell"));
            UiElement actionRow = UiNode.EnumerateAllElements(child.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-actions"));
            Button[] buttons = actionRow.Children.OfType<Button>().ToArray();
            Assert.That(buttons, Has.Length.EqualTo(2));
            Assert.That(child.Content.Root.TryGetLayoutBounds(shell, out LayoutBox shellBounds), Is.True);
            Assert.That(child.Content.Root.TryGetLayoutBounds(actionRow, out LayoutBox actionRowBounds), Is.True);
            Assert.That(child.Content.Root.TryGetLayoutBounds(buttons[0], out LayoutBox shortBounds), Is.True);
            Assert.That(child.Content.Root.TryGetLayoutBounds(buttons[1], out LayoutBox wideBounds), Is.True);
            Assert.That(wideBounds.MarginBox.Width, Is.EqualTo(220).Within(0.01));
            Assert.That(wideBounds.MarginBox.Y, Is.GreaterThan(shortBounds.MarginBox.Y),
                "The wider second action wraps onto its own row.");
            Assert.That(actionRowBounds.ContentBox.Width, Is.LessThan(shortBounds.MarginBox.Width + wideBounds.MarginBox.Width + 8));
            Assert.That(wideBounds.BorderBox.X, Is.GreaterThanOrEqualTo(shellBounds.BorderBox.X));
            Assert.That(wideBounds.BorderBox.X + wideBounds.BorderBox.Width,
                Is.LessThanOrEqualTo(shellBounds.BorderBox.X + shellBounds.BorderBox.Width));
            Assert.That(wideBounds.BorderBox.Y + wideBounds.BorderBox.Height,
                Is.LessThanOrEqualTo(shellBounds.BorderBox.Y + shellBounds.BorderBox.Height),
                "The dialog minimum keeps the final action row inside the message window.");
            Assert.That(child.TryInvoke(buttons[0]), Is.True);
            Assert.That(child.State, Is.EqualTo(UiWindowState.Closed));
        });
    }

    [TestCase(8d, false)]
    [TestCase(24d, true)]
    public void Message_box_action_gap_controls_wrapping_at_the_same_maximum_width(double columnGap,
        bool expectWrappedRow)
    {
        static T ReadAuthorStyle<T>(UiElement element, StyleProperty<T> property)
        {
            Assert.That(element.TryGetEffectiveStyle(property, out EffectiveStyle<T> value), Is.True);
            Assert.That(value.Source.Origin, Is.EqualTo(StyleOrigin.Author));
            return value.Value;
        }

        const double actionWidth = 88d;
        const double actionHeight = 52d;
        const double rowGap = 11d;
        const double maximumActionWidth = 188d;
        var styles = new StyleSheet([
            new StyleRule(".gubb-message-dialog-actions",
                new StyleDeclaration<LayoutLength>(LayoutProperties.MaxWidth,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(maximumActionWidth))),
                new StyleDeclaration<double>(LayoutProperties.ColumnGap, StyleValue<double>.From(columnGap)),
                new StyleDeclaration<double>(LayoutProperties.RowGap, StyleValue<double>.From(rowGap))),
            new StyleRule(".gubb-message-dialog-action",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(actionHeight))))
        ]);

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            var options = new UiMessageBoxOptions("Action spacing", "Choose one action.",
                UiMessageBoxKind.Question,
                [new UiPromptAction("continue", "Continue"), new UiPromptAction("cancel", "Cancel")],
                "continue", "continue", [styles]);
            Assert.That(owner.TryShowMessageBox(options, _ => { }), Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(owner.TryGetOwnerModalTestingChild(out UiWindow child, out _, out _), Is.True);
            Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            UiElement shell = UiNode.EnumerateAllElements(child.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-shell"));
            UiElement actions = UiNode.EnumerateAllElements(child.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-actions"));
            ScrollPanel message = UiNode.EnumerateAllElements(child.Content.Root).OfType<ScrollPanel>().Single();
            Button[] buttons = actions.Children.OfType<Button>().ToArray();
            Assert.That(buttons.Select(button => button.Caption), Is.EqualTo(new[] { "Continue", "Cancel" }));
            Assert.That(ReadAuthorStyle(actions, LayoutProperties.MaxWidth),
                Is.EqualTo(LayoutLength.Pixels(maximumActionWidth)));
            Assert.That(ReadAuthorStyle(actions, LayoutProperties.ColumnGap), Is.EqualTo(columnGap));
            foreach (Button button in buttons)
                Assert.That(ReadAuthorStyle(button, LayoutProperties.Height), Is.EqualTo(LayoutLength.Pixels(actionHeight)));

            Assert.That(child.Content.Root.TryGetLayoutBounds(shell, out LayoutBox shellBounds), Is.True);
            Assert.That(child.Content.Root.TryGetLayoutBounds(actions, out LayoutBox actionBounds), Is.True);
            Assert.That(child.Content.Root.TryGetLayoutBounds(buttons[0], out LayoutBox first), Is.True);
            Assert.That(child.Content.Root.TryGetLayoutBounds(buttons[1], out LayoutBox second), Is.True);
            Assert.That(child.Content.Root.TryGetLayoutBounds(message, out LayoutBox messageBounds), Is.True);
            Assert.That(first.MarginBox.Width, Is.EqualTo(actionWidth).Within(0.01));
            Assert.That(second.MarginBox.Width, Is.EqualTo(actionWidth).Within(0.01));
            Assert.That(first.BorderBox.Height, Is.EqualTo(actionHeight).Within(0.01));
            Assert.That(second.BorderBox.Height, Is.EqualTo(actionHeight).Within(0.01));
            Assert.That(actionBounds.ContentBox.Width, Is.LessThanOrEqualTo(maximumActionWidth));
            Assert.That(messageBounds.ContentBox.Width, Is.GreaterThan(0));
            Assert.That(messageBounds.ContentBox.Height, Is.GreaterThan(0),
                "The message retains a usable viewport beside the action row.");
            Assert.That(actionBounds.BorderBox.Y, Is.GreaterThanOrEqualTo(messageBounds.BorderBox.Bottom),
                "The action row stays below the message viewport.");

            if (expectWrappedRow)
            {
                Assert.That(second.MarginBox.Y - first.MarginBox.Bottom, Is.EqualTo(rowGap).Within(0.01));
                Assert.That(actionBounds.ContentBox.Width, Is.LessThan(first.MarginBox.Width + second.MarginBox.Width + columnGap));
                Assert.That(second.MarginBox.X + second.MarginBox.Width / 2,
                    Is.EqualTo(actionBounds.ContentBox.X + actionBounds.ContentBox.Width / 2).Within(0.01));
            }
            else
            {
                Assert.That(second.MarginBox.Y, Is.EqualTo(first.MarginBox.Y).Within(0.01));
                Assert.That(second.MarginBox.X - first.MarginBox.Right, Is.EqualTo(columnGap).Within(0.01));
                Assert.That(actionBounds.ContentBox.Width,
                    Is.GreaterThanOrEqualTo(first.MarginBox.Width + second.MarginBox.Width + columnGap));
            }

            foreach (LayoutBox button in new[] { first, second })
            {
                Assert.That(button.BorderBox.X, Is.GreaterThanOrEqualTo(shellBounds.BorderBox.X));
                Assert.That(button.BorderBox.Right, Is.LessThanOrEqualTo(shellBounds.BorderBox.Right));
                Assert.That(button.BorderBox.Y, Is.GreaterThanOrEqualTo(shellBounds.BorderBox.Y));
                Assert.That(button.BorderBox.Bottom, Is.LessThanOrEqualTo(shellBounds.BorderBox.Bottom));
            }
            child.RequestClose();
        });
    }

    [Test]
    public void Message_box_remeasures_action_rows_when_focus_css_changes_button_size()
    {
        var styles = new StyleSheet([
            new StyleRule(".gubb-message-dialog-actions",
                new StyleDeclaration<LayoutLength>(LayoutProperties.MaxWidth,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(280)))),
            new StyleRule(".gubb-message-dialog-action:nth-child(2)",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(72))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(28))),
                new StyleDeclaration<double>(LayoutProperties.FlexShrink, StyleValue<double>.From(0d))),
            new StyleRule(".gubb-message-dialog-action:nth-child(2):focus",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(220))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(54))))
        ]);

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            var options = new UiMessageBoxOptions("Focused action", "The message remains visible.",
                UiMessageBoxKind.Question,
                [new UiPromptAction("first", "First"), new UiPromptAction("second", "Second")],
                "first", "first", [styles]);
            Assert.That(owner.TryShowMessageBox(options, _ => { }), Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(owner.TryGetOwnerModalTestingChild(out UiWindow child, out _, out _), Is.True);
            Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            UiElement shell = UiNode.EnumerateAllElements(child.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-shell"));
            UiElement actions = UiNode.EnumerateAllElements(child.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-actions"));
            ScrollPanel message = UiNode.EnumerateAllElements(child.Content.Root).OfType<ScrollPanel>().Single();
            Button[] buttons = actions.Children.OfType<Button>().ToArray();
            Assert.That(buttons, Has.Length.EqualTo(2));
            Assert.That(child.Content.Root.TryGetLayoutBounds(actions, out LayoutBox initialActions), Is.True);
            Assert.That(child.Content.Root.TryGetLayoutBounds(buttons[0], out LayoutBox firstBefore), Is.True);
            Assert.That(child.Content.Root.TryGetLayoutBounds(buttons[1], out LayoutBox secondBefore), Is.True);
            Assert.That(secondBefore.MarginBox.Y, Is.EqualTo(firstBefore.MarginBox.Y).Within(0.01),
                "The authored 72px second action fits on the first row while the default action has focus.");

            child.HandleInput(coordinator => Assert.That(coordinator.SetKeyboardTarget(buttons[1]), Is.True));
            Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(buttons[1].IsFocused, Is.True);
            Assert.That(child.Content.Root.TryGetLayoutBounds(actions, out LayoutBox focusedActions), Is.True);
            Assert.That(child.Content.Root.TryGetLayoutBounds(buttons[0], out LayoutBox firstAfter), Is.True);
            Assert.That(child.Content.Root.TryGetLayoutBounds(buttons[1], out LayoutBox secondAfter), Is.True);
            Assert.That(secondAfter.MarginBox.Y, Is.GreaterThan(firstAfter.MarginBox.Y),
                "The focused 220px action wraps after its author CSS state changes.");
            Assert.That(focusedActions.BorderBox.Height, Is.GreaterThan(initialActions.BorderBox.Height),
                "The action row allocation follows the new two-row height instead of retaining its one-row allocation.");
            Assert.That(child.Content.Root.TryGetLayoutBounds(shell, out LayoutBox shellBounds), Is.True);
            Assert.That(secondAfter.BorderBox.Y + secondAfter.BorderBox.Height,
                Is.LessThanOrEqualTo(shellBounds.BorderBox.Y + shellBounds.BorderBox.Height),
                "The dialog minimum continues to contain the newly wrapped action.");
            Assert.That(child.Content.Root.TryGetLayoutBounds(message, out LayoutBox messageBounds), Is.True);
            Assert.That(messageBounds.BorderBox.Height, Is.GreaterThan(0),
                "The message keeps its reserved viewport when the action row grows.");
            child.RequestClose();
        });
    }

    [Test]
    public void Message_box_action_row_remeasures_auto_minimum_height_when_hover_changes_without_resizing()
    {
        var styles = new StyleSheet([
            new StyleRule(".gubb-message-dialog-actions:hover",
                new StyleDeclaration<LayoutLength>(LayoutProperties.MinHeight,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(80))))
        ]);

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            Assert.That(owner.TryShowMessageBox(
                new UiMessageBoxOptions("Row state", "Keep the message viewport beside the actions.",
                    UiMessageBoxKind.Information, [new UiPromptAction("ok", "OK")], "ok", "ok", [styles]), _ => { }),
                Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(owner.TryGetOwnerModalTestingChild(out UiWindow child, out _, out _), Is.True);
            Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            UiElement actionRow = UiNode.EnumerateAllElements(child.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-actions"));
            Button action = actionRow.Children.OfType<Button>().Single();
            ScrollPanel message = UiNode.EnumerateAllElements(child.Content.Root).OfType<ScrollPanel>().Single();
            Assert.That(child.Content.Root.TryGetLayoutBounds(actionRow, out LayoutBox initialRow), Is.True);
            Assert.That(initialRow.BorderBox.Height, Is.LessThan(80));
            double initialMinimumHeight = child.EffectiveMinimumContentHeight!.Value;
            double initialViewportHeight = message.ViewportHeight;
            WindowGeometry initialGeometry = child.Geometry!;
            double pointerX = initialRow.BorderBox.X + initialRow.BorderBox.Width / 2;
            double pointerY = initialRow.BorderBox.Y + initialRow.BorderBox.Height / 2;

            child.HandleInput(coordinator => coordinator.PointerMoved(pointerX, pointerY));
            Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(actionRow.TryGetEffectiveStyle(LayoutProperties.MinHeight,
                out EffectiveStyle<LayoutLength> hoveredMinimum), Is.True);
            Assert.That(hoveredMinimum.Source.Origin, Is.EqualTo(StyleOrigin.Author));
            Assert.That(hoveredMinimum.Value, Is.EqualTo(LayoutLength.Pixels(80)));
            Assert.That(child.Content.Root.TryGetLayoutBounds(actionRow, out LayoutBox hoveredRow), Is.True);
            Assert.That(hoveredRow.BorderBox.Height, Is.EqualTo(80).Within(0.01));
            Assert.That(child.Content.Root.TryGetLayoutBounds(action, out LayoutBox hoveredAction), Is.True);
            Assert.That(hoveredAction.BorderBox.Y, Is.GreaterThanOrEqualTo(hoveredRow.ContentBox.Y));
            Assert.That(hoveredAction.BorderBox.Bottom, Is.LessThanOrEqualTo(hoveredRow.ContentBox.Bottom));
            Assert.That(message.ViewportHeight, Is.LessThan(initialViewportHeight));
            Assert.That(child.EffectiveMinimumContentHeight, Is.GreaterThan(initialMinimumHeight));
            Assert.That(child.Geometry!.ContentBounds, Is.EqualTo(initialGeometry.ContentBounds),
                "The hover state changes while the message window keeps the same content size.");
            double hoveredViewportHeight = message.ViewportHeight;
            double hoveredMinimumHeight = child.EffectiveMinimumContentHeight!.Value;

            Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(child.Content.Root.TryGetLayoutBounds(actionRow, out LayoutBox repeatedRow), Is.True);
            Assert.That(repeatedRow.BorderBox, Is.EqualTo(hoveredRow.BorderBox));
            Assert.That(message.ViewportHeight, Is.EqualTo(hoveredViewportHeight).Within(0.01));
            Assert.That(child.EffectiveMinimumContentHeight, Is.EqualTo(hoveredMinimumHeight).Within(0.01));

            child.HandleInput(coordinator => coordinator.PointerMoved(-8, -8));
            Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(actionRow.TryGetEffectiveStyle(LayoutProperties.MinHeight,
                out EffectiveStyle<LayoutLength> restoredMinimum), Is.True);
            Assert.That(restoredMinimum.Value.IsAuto, Is.True);
            Assert.That(child.Content.Root.TryGetLayoutBounds(actionRow, out LayoutBox restoredRow), Is.True);
            Assert.That(restoredRow.BorderBox.Height, Is.EqualTo(initialRow.BorderBox.Height).Within(0.01));
            Assert.That(message.ViewportHeight, Is.EqualTo(initialViewportHeight).Within(0.01));
            Assert.That(child.EffectiveMinimumContentHeight, Is.EqualTo(initialMinimumHeight).Within(0.01));
            Assert.That(child.Geometry!.ContentBounds, Is.EqualTo(initialGeometry.ContentBounds));
            child.RequestClose();
        });
    }

    [Test]
    public void Message_box_action_row_keeps_authored_height_limits_during_state_changes()
    {
        var styles = new StyleSheet([
            new StyleRule(".gubb-message-dialog-actions",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(48))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.MinHeight,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(56))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.MaxHeight,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(72)))),
            new StyleRule(".gubb-message-dialog-actions:hover",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                    StyleValue<LayoutLength>.From(LayoutLength.Pixels(96))))
        ]);

        RunActualForm((UiForm)CreateOwnerFixture(), owner =>
        {
            Assert.That(owner.TryShowMessageBox(
                new UiMessageBoxOptions("Authored row size", "The authored row limits remain active.",
                    UiMessageBoxKind.Information, [new UiPromptAction("ok", "OK")], "ok", "ok", [styles]), _ => { }),
                Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(owner.TryGetOwnerModalTestingChild(out UiWindow child, out _, out _), Is.True);
            Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            UiElement actionRow = UiNode.EnumerateAllElements(child.Content.Root)
                .Single(element => element.Classes.Contains("gubb-message-dialog-actions"));
            ScrollPanel message = UiNode.EnumerateAllElements(child.Content.Root).OfType<ScrollPanel>().Single();
            Assert.That(child.Content.Root.TryGetLayoutBounds(actionRow, out LayoutBox initialRow), Is.True);
            Assert.That(initialRow.BorderBox.Height, Is.EqualTo(56).Within(0.01),
                "The authored minimum exceeds the 48px row height.");
            Assert.That(actionRow.TryGetEffectiveStyle(LayoutProperties.MinHeight,
                out EffectiveStyle<LayoutLength> authoredMinimum), Is.True);
            Assert.That(authoredMinimum.Source.Origin, Is.EqualTo(StyleOrigin.Author));
            Assert.That(authoredMinimum.Value, Is.EqualTo(LayoutLength.Pixels(56)));
            Assert.That(actionRow.TryGetEffectiveStyle(LayoutProperties.MaxHeight,
                out EffectiveStyle<LayoutLength> authoredMaximum), Is.True);
            Assert.That(authoredMaximum.Source.Origin, Is.EqualTo(StyleOrigin.Author));
            Assert.That(authoredMaximum.Value, Is.EqualTo(LayoutLength.Pixels(72)));
            Assert.That(actionRow.TryGetEffectiveStyle(LayoutProperties.Height,
                out EffectiveStyle<LayoutLength> authoredHeight), Is.True);
            Assert.That(authoredHeight.Source.Origin, Is.EqualTo(StyleOrigin.Author));
            Assert.That(authoredHeight.Value, Is.EqualTo(LayoutLength.Pixels(48)));
            double initialMinimumHeight = child.EffectiveMinimumContentHeight!.Value;
            double initialViewportHeight = message.ViewportHeight;
            double pointerX = initialRow.BorderBox.X + initialRow.BorderBox.Width / 2;
            double pointerY = initialRow.BorderBox.Y + initialRow.BorderBox.Height / 2;

            child.HandleInput(coordinator => coordinator.PointerMoved(pointerX, pointerY));
            Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(actionRow.TryGetEffectiveStyle(LayoutProperties.Height,
                out EffectiveStyle<LayoutLength> hoveredHeight), Is.True);
            Assert.That(hoveredHeight.Source.Origin, Is.EqualTo(StyleOrigin.Author));
            Assert.That(hoveredHeight.Value, Is.EqualTo(LayoutLength.Pixels(96)));
            Assert.That(child.Content.Root.TryGetLayoutBounds(actionRow, out LayoutBox hoveredRow), Is.True);
            Assert.That(hoveredRow.BorderBox.Height, Is.EqualTo(72).Within(0.01),
                "The authored maximum clamps the 96px state height.");
            Assert.That(message.ViewportHeight, Is.LessThan(initialViewportHeight));
            Assert.That(child.EffectiveMinimumContentHeight, Is.GreaterThan(initialMinimumHeight));

            child.HandleInput(coordinator => coordinator.PointerMoved(-8, -8));
            Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(child.Content.Root.TryGetLayoutBounds(actionRow, out LayoutBox restoredRow), Is.True);
            Assert.That(restoredRow.BorderBox.Height, Is.EqualTo(56).Within(0.01));
            Assert.That(message.ViewportHeight, Is.EqualTo(initialViewportHeight).Within(0.01));
            Assert.That(child.EffectiveMinimumContentHeight, Is.EqualTo(initialMinimumHeight).Within(0.01));
            child.RequestClose();
        });
    }

    [Test]
    public void Dark_prompt_uses_translucent_blur_card_and_keeps_action_invokable()
    {
        string? completedAction = null;
        int callbackCount = 0;
        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            window.Content.Root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
            var options = new UiPromptOptions("Continue with the selected changes?",
                [new UiPromptAction("continue", "Continue"), new UiPromptAction("cancel", "Cancel")], "cancel");
            Assert.That(window.TryShowPrompt(options, action =>
            {
                callbackCount++;
                completedAction = action;
            }), Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            UiElement card = UiNode.EnumerateAllElements(window.Content.Root)
                .Single(element => element.Classes.Contains("gubb-prompt"));
            Assert.That(card.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
                out EffectiveStyle<RgbaColor?> cardBackground), Is.True);
            Assert.That(cardBackground.Value, Is.EqualTo(new RgbaColor(39, 62, 82, 199)));
            Assert.That(card.TryGetEffectiveStyle(StyleProperties.BackdropFilterBlur,
                out EffectiveStyle<double?> cardBlur), Is.True);
            Assert.That(cardBlur.Value, Is.EqualTo(8d));

            UiElement actions = UiNode.EnumerateAllElements(window.Content.Root)
                .Single(element => element.Classes.Contains("gubb-prompt-actions"));
            Button continueButton = actions.Children.OfType<Button>().Single(button => button.Caption == "Continue");
            Assert.That(window.TryInvoke(continueButton), Is.True);
            Assert.That(callbackCount, Is.EqualTo(1));
            Assert.That(completedAction, Is.EqualTo("continue"));
        });
    }

    [Test]
    public void Prompt_after_mouse_input_shows_focus_visible_cues_and_enter_invokes_focused_action_once()
    {
        int callbackCount = 0;
        string? completedAction = null;
        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            TextBox draft = FormInstance(window).Find<TextBox>("draft")!;
            Assert.That(window.Content.Root.TryGetLayoutBounds(draft, out LayoutBox draftLayout), Is.True);
            double pointerX = draftLayout.BorderBox.X + draftLayout.BorderBox.Width / 2;
            double pointerY = draftLayout.BorderBox.Y + draftLayout.BorderBox.Height / 2;
            ControlCoordinator coordinator = window.Coordinator!;
            Assert.That(coordinator.PointerPressed(pointerX, pointerY), Is.True);
            coordinator.PointerReleased(pointerX, pointerY);
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(draft));
            Assert.That(draft.IsFocusVisible, Is.False);

            var options = new UiPromptOptions("Continue with the selected changes?",
                [new UiPromptAction("continue", "Continue"), new UiPromptAction("cancel", "Cancel")], "cancel");
            Assert.That(window.TryShowPrompt(options, action =>
            {
                callbackCount++;
                completedAction = action;
            }), Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            Button continueButton = UiNode.EnumerateAllElements(window.Content.Root)
                .Where(element => element.Classes.Contains("gubb-prompt-actions"))
                .SelectMany(element => element.Children.OfType<Button>())
                .Single(button => button.Caption == "Continue");
            Button cancelButton = UiNode.EnumerateAllElements(window.Content.Root)
                .Where(element => element.Classes.Contains("gubb-prompt-actions"))
                .SelectMany(element => element.Children.OfType<Button>())
                .Single(button => button.Caption == "Cancel");
            Assert.That(cancelButton.IsFocused && cancelButton.IsFocusVisible, Is.True,
                "The prompt initially focuses its safe Cancel action with a keyboard-visible cue.");
            Assert.That(continueButton.IsFocusVisible, Is.False);

            Assert.That(window.RoutePromptKey(MenuKeyInput.Tab, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(continueButton.IsFocused && continueButton.IsFocusVisible, Is.True,
                "Tab moves the cue to Continue after opening from pointer input.");
            Assert.That(cancelButton.IsFocusVisible, Is.False);

            Assert.That(window.RoutePromptKey(MenuKeyInput.Enter, repeat: false, UiKeyModifiers.None), Is.True);
            Assert.That(callbackCount, Is.EqualTo(1));
            Assert.That(completedAction, Is.EqualTo("continue"));
            Assert.That(window.ConsumePromptKeyRelease(MenuKeyInput.Enter), Is.True);
            Assert.That(window.ConsumePromptKeyRelease(MenuKeyInput.Enter), Is.False);
        });
    }

    [Test]
    public void Prompt_card_uses_author_styles_then_restores_inherited_font_and_framework_layout_defaults()
    {
        static T ReadStyle<T>(UiElement element, StyleProperty<T> property, StyleOrigin origin)
        {
            Assert.That(element.TryGetEffectiveStyle(property, out EffectiveStyle<T> value), Is.True);
            Assert.That(value.Source.Origin, Is.EqualTo(origin));
            return value.Value;
        }

        var authorStyles = new StyleSheet([
            new StyleRule(".gubb-prompt",
                new StyleDeclaration<LayoutLength>(LayoutProperties.MaxWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(280d))),
                new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(13d)),
                new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(13d)),
                new StyleDeclaration<double>(LayoutProperties.PaddingTop, StyleValue<double>.From(11d)),
                new StyleDeclaration<double>(LayoutProperties.PaddingBottom, StyleValue<double>.From(11d))),
            new StyleRule(".gubb-prompt-message",
                new StyleDeclaration<double>(StyleProperties.FontSize, StyleValue<double>.From(17d))),
            new StyleRule(".gubb-prompt-actions",
                new StyleDeclaration<double>(LayoutProperties.Gap, StyleValue<double>.From(11d)))
        ]);
        string message = string.Join(" ", Enumerable.Repeat("ordinary prompt text", 12));
        string? authoredAction = null;
        string? frameworkAction = null;
        int authoredCallbackCount = 0;
        int frameworkCallbackCount = 0;

        RunActualForm((UiForm)CreateOwnerFixture(), window =>
        {
            window.Content.Root.SetStyleSheets([authorStyles]);
            var authoredOptions = new UiPromptOptions(message,
                [new UiPromptAction("ok", "OK"), new UiPromptAction("cancel", "Cancel")], "cancel");
            Assert.That(window.TryShowPrompt(authoredOptions, action =>
            {
                authoredCallbackCount++;
                authoredAction = action;
            }), Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));

            UiElement card = UiNode.EnumerateAllElements(window.Content.Root)
                .Single(element => element.Classes.Contains("gubb-prompt"));
            UiElement body = UiNode.EnumerateAllElements(window.Content.Root)
                .Single(element => element.Classes.Contains("gubb-prompt-message"));
            UiElement actions = UiNode.EnumerateAllElements(window.Content.Root)
                .Single(element => element.Classes.Contains("gubb-prompt-actions"));
            Button[] buttons = actions.Children.OfType<Button>().ToArray();
            Assert.That(buttons.Select(button => button.Caption), Is.EqualTo(new[] { "OK", "Cancel" }));
            Assert.That(ReadStyle(card, LayoutProperties.MaxWidth, StyleOrigin.Author), Is.EqualTo(LayoutLength.Pixels(280d)));
            Assert.That(ReadStyle(card, LayoutProperties.PaddingLeft, StyleOrigin.Author), Is.EqualTo(13d));
            Assert.That(ReadStyle(card, LayoutProperties.PaddingTop, StyleOrigin.Author), Is.EqualTo(11d));
            Assert.That(ReadStyle(body, StyleProperties.FontSize, StyleOrigin.Author), Is.EqualTo(17d));
            Assert.That(ReadStyle(actions, LayoutProperties.Gap, StyleOrigin.Author), Is.EqualTo(11d));

            Assert.That(window.Content.Root.TryGetLayoutBounds(card, out LayoutBox cardBounds), Is.True);
            Assert.That(window.Content.Root.TryGetLayoutBounds(body, out LayoutBox bodyBounds), Is.True);
            Assert.That(window.Content.Root.TryGetLayoutBounds(actions, out LayoutBox actionBounds), Is.True);
            Assert.That(window.Content.Root.TryGetLayoutBounds(buttons[0], out LayoutBox firstButton), Is.True);
            Assert.That(window.Content.Root.TryGetLayoutBounds(buttons[1], out LayoutBox secondButton), Is.True);
            Assert.That(cardBounds.BorderBox.Width, Is.LessThanOrEqualTo(280d));
            Assert.That(cardBounds.ContentBox.X - cardBounds.BorderBox.X, Is.EqualTo(13d).Within(0.01));
            Assert.That(cardBounds.ContentBox.Y - cardBounds.BorderBox.Y, Is.EqualTo(11d).Within(0.01));
            Assert.That(bodyBounds.BorderBox.Height, Is.GreaterThan(0));
            Assert.That(secondButton.MarginBox.X - firstButton.MarginBox.X - firstButton.MarginBox.Width,
                Is.EqualTo(11d).Within(0.01));

            Assert.That(window.TryInvoke(buttons[0]), Is.True);
            Assert.That(authoredCallbackCount, Is.EqualTo(1));
            Assert.That(authoredAction, Is.EqualTo("ok"));
            Assert.That(window.TryInvoke(buttons[0]), Is.False);

            window.Content.Root.SetStyleSheets([]);
            var frameworkOptions = new UiPromptOptions(message,
                [new UiPromptAction("ok", "OK"), new UiPromptAction("cancel", "Cancel")], "cancel");
            Assert.That(window.TryShowPrompt(frameworkOptions, action =>
            {
                frameworkCallbackCount++;
                frameworkAction = action;
            }), Is.EqualTo(UiPromptStartResult.Started));
            Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            Assert.That(window.Content.Root.StyleSheets, Is.Empty);

            card = UiNode.EnumerateAllElements(window.Content.Root)
                .Single(element => element.Classes.Contains("gubb-prompt"));
            body = UiNode.EnumerateAllElements(window.Content.Root)
                .Single(element => element.Classes.Contains("gubb-prompt-message"));
            actions = UiNode.EnumerateAllElements(window.Content.Root)
                .Single(element => element.Classes.Contains("gubb-prompt-actions"));
            buttons = actions.Children.OfType<Button>().ToArray();
            Assert.That(ReadStyle(card, LayoutProperties.MaxWidth, StyleOrigin.Framework), Is.EqualTo(LayoutLength.Pixels(720d)));
            Assert.That(ReadStyle(card, LayoutProperties.PaddingLeft, StyleOrigin.Framework), Is.EqualTo(24d));
            Assert.That(ReadStyle(card, LayoutProperties.PaddingTop, StyleOrigin.Framework), Is.EqualTo(20d));
            Assert.That(ReadStyle(body, StyleProperties.FontSize, StyleOrigin.Inherited), Is.EqualTo(14d));
            Assert.That(body.TryGetEffectiveStyle(StyleProperties.FontSize,
                out EffectiveStyle<double> inheritedFontSize), Is.True);
            Assert.That(inheritedFontSize.Source.InheritedFrom, Is.SameAs(card),
                "The supplied theme's inherit rule takes the reset message size from its prompt card.");
            Assert.That(ReadStyle(actions, LayoutProperties.Gap, StyleOrigin.Framework), Is.EqualTo(8d));

            Assert.That(window.Content.Root.TryGetLayoutBounds(card, out cardBounds), Is.True);
            Assert.That(window.Content.Root.TryGetLayoutBounds(buttons[0], out firstButton), Is.True);
            Assert.That(window.Content.Root.TryGetLayoutBounds(buttons[1], out secondButton), Is.True);
            Assert.That(cardBounds.BorderBox.Width, Is.LessThanOrEqualTo(720d));
            Assert.That(cardBounds.ContentBox.X - cardBounds.BorderBox.X, Is.EqualTo(24d).Within(0.01));
            Assert.That(cardBounds.ContentBox.Y - cardBounds.BorderBox.Y, Is.EqualTo(20d).Within(0.01));
            Assert.That(secondButton.MarginBox.X - firstButton.MarginBox.X - firstButton.MarginBox.Width,
                Is.EqualTo(8d).Within(0.01));
            Assert.That(window.TryInvoke(buttons[0]), Is.True);
            Assert.That(frameworkCallbackCount, Is.EqualTo(1));
            Assert.That(frameworkAction, Is.EqualTo("ok"));
        });
        Assert.That(authoredCallbackCount, Is.EqualTo(1));
        Assert.That(authoredAction, Is.EqualTo("ok"));
        Assert.That(frameworkCallbackCount, Is.EqualTo(1));
        Assert.That(frameworkAction, Is.EqualTo("ok"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Generated_task_command_bindings_follow_cancellation_failure_retry_and_newer_edits(bool xaml)
    {
        TaskCommandFixture fixture = CompileTaskCommandFixture(xaml);
        using PreparedUi prepared = CompiledUiLoader.Prepare(fixture.Description);
        var form = new GeneratedTaskCommandFixtureForm(prepared.Instance, fixture.Bindings, fixture.Model);

        try
        {
            RunActualForm(form, window =>
            {
                UiInstance root = FormInstance(window);
                Button save = root.Find<Button>("save")!;
                TextBox editor = root.Find<TextBox>("text")!;
                Label status = root.Find<Label>("status")!;
                Label busy = root.Find<Label>("busy")!;

                Assert.That(save.IsEnabled, Is.True);
                Assert.That(busy.HasBindingVisibilityHide, Is.True);
                Assert.That(window.TryInvoke(save), Is.True);
                Assert.That(save.IsEnabled, Is.False);
                Assert.That(busy.HasBindingVisibilityHide, Is.False);
                Assert.That(status.Text, Is.EqualTo("Saving"));
                Assert.That((bool)Property(fixture.Model, "IsSaveRunning"), Is.True);
                Assert.That(save.Command, Is.SameAs(Property(fixture.Model, "SaveCommand")));
                Assert.That(window.TryInvoke(save), Is.False);
                Assert.That(Property(fixture.Model, "SaveCount"), Is.EqualTo(1));

                editor.Text = "edited during cancellation";
                ((TaskCompletionSource<bool>)Property(fixture.Model, "Completion")).SetCanceled();
                DrainWindowUntil(window, () => !(bool)Property(fixture.Model, "IsSaveRunning"));

                Assert.That(busy.HasBindingVisibilityHide, Is.True);
                Assert.That(status.Text, Is.EqualTo("Ready"), "Cancellation does not report a save error or success.");
                Assert.That(save.IsEnabled, Is.True);

                Assert.That(window.TryInvoke(save), Is.True,
                    "A completed cancellation must not prevent a later command invocation.");
                Assert.Multiple(() =>
                {
                    Assert.That(Property(fixture.Model, "SaveCount"), Is.EqualTo(2));
                    Assert.That(Property(fixture.Model, "IsSaveRunning"), Is.False);
                    Assert.That(Property(fixture.Model, "Text"), Is.EqualTo("edited during cancellation"));
                    Assert.That(Property(fixture.Model, "SavedText"), Is.Empty);
                    Assert.That(status.Text, Is.EqualTo("Ready"));
                    Assert.That(save.IsEnabled, Is.True);
                    Assert.That(busy.HasBindingVisibilityHide, Is.True);
                });

                SetProperty(fixture.Model, "Completion", NewTaskCompletion());
                Assert.That(window.TryInvoke(save), Is.True);
                Assert.That(busy.HasBindingVisibilityHide, Is.False);
                editor.Text = "newer edit after the save started";
                ((TaskCompletionSource<bool>)Property(fixture.Model, "Completion"))
                    .SetException(new IOException("expected write failure"));
                DrainWindowUntil(window, () => !(bool)Property(fixture.Model, "IsSaveRunning"));

                Assert.That(status.Text, Is.EqualTo("Expected save failure"));
                Assert.That(busy.HasBindingVisibilityHide, Is.True);
                Assert.That(save.IsEnabled, Is.True, "The app handled the expected error, so the command can be retried.");

                SetProperty(fixture.Model, "Completion", NewTaskCompletion());
                Assert.That(window.TryInvoke(save), Is.True);
                Assert.That(busy.HasBindingVisibilityHide, Is.False);
                editor.Text = "edit after the saved snapshot";
                ((TaskCompletionSource<bool>)Property(fixture.Model, "Completion")).SetResult(true);
                DrainWindowUntil(window, () => !(bool)Property(fixture.Model, "IsSaveRunning"));

                Assert.Multiple(() =>
                {
                    Assert.That(Property(fixture.Model, "Text"), Is.EqualTo("edit after the saved snapshot"));
                    Assert.That(Property(fixture.Model, "SavedText"), Is.EqualTo("newer edit after the save started"));
                    Assert.That(Property(fixture.Model, "CanSave"), Is.True,
                        "A later edit remains dirty after the captured save succeeds.");
                    Assert.That(Property(fixture.Model, "SaveCount"), Is.EqualTo(4));
                    Assert.That(Property(fixture.Model, "IsSaveRunning"), Is.False);
                    Assert.That(status.Text, Is.EqualTo("Saved"));
                    Assert.That(save.IsEnabled, Is.True);
                    Assert.That(busy.HasBindingVisibilityHide, Is.True);
                });

                SetProperty(fixture.Model, "Completion", NewTaskCompletion());
                Assert.That(window.TryInvoke(save), Is.True);
                Assert.That(status.Text, Is.EqualTo("Saving"));
                form.Detach();
                Assert.That(save.Command, Is.Null);

                ((TaskCompletionSource<bool>)Property(fixture.Model, "Completion")).SetResult(true);
                DrainWindowUntil(window, () => !(bool)Property(fixture.Model, "IsSaveRunning"));

                Assert.Multiple(() =>
                {
                    Assert.That(save.Command, Is.Null);
                    Assert.That(status.Text, Is.EqualTo("Saving"), "The detached binding must not update its old controls.");
                    Assert.That(Property(fixture.Model, "SavedText"), Is.EqualTo("edit after the saved snapshot"));
                    Assert.That(Property(fixture.Model, "IsSaveRunning"), Is.False);
                });
            });
        }
        finally
        {
            form.Detach();
        }
    }

    [Test]
    public void Hosted_task_command_failures_reach_the_context_once_and_stop_later_callbacks()
    {
        TaskCommandFixture immediateFixture = CompileTaskCommandFixture(xaml: false);
        using PreparedUi immediatePrepared = CompiledUiLoader.Prepare(immediateFixture.Description);
        var immediateForm = new GeneratedTaskCommandFixtureForm(immediatePrepared.Instance,
            immediateFixture.Bindings, immediateFixture.Model);
        Exception immediateError = (Exception)Property(immediateFixture.Model, "ImmediateError");
        int immediateLaterContextCalls = 0;

        Exception immediateFailure;
        try
        {
            immediateFailure = Assert.Catch<Exception>(() => RunActualForm(immediateForm, (window, _) =>
            {
                SynchronizationContext.Current!.Post(_ => immediateLaterContextCalls++, null);
                Button immediate = FormInstance(window).Find<Button>("immediate")!;
                window.TryInvoke(immediate);
            }, captureNativeFailures: true))!;
        }
        finally
        {
            immediateForm.Detach();
        }

        Assert.That(CountExceptionIdentity(immediateFailure, immediateError), Is.EqualTo(1));
        Assert.That(Property(immediateFixture.Model, "IsFailImmediatelyRunning"), Is.False);
        Assert.That(immediateLaterContextCalls, Is.Zero);

        using PreparedUi delayedPrepared = CompiledUiLoader.Prepare(immediateFixture.Description);
        var delayedForm = new GeneratedTaskCommandFixtureForm(delayedPrepared.Instance,
            immediateFixture.Bindings, immediateFixture.Model);
        Exception delayedError = (Exception)Property(immediateFixture.Model, "DelayedError");
        int laterContextCalls = 0;
        int laterWindowCalls = 0;

        Exception delayedFailure;
        try
        {
            delayedFailure = Assert.Catch<Exception>(() => RunActualForm(delayedForm, (window, drainPosted) =>
            {
                Button delayed = FormInstance(window).Find<Button>("delayed")!;
                Assert.That(window.TryInvoke(delayed), Is.True);
                Assert.That(delayed.Command!.CanExecute(null), Is.False,
                    "The generated command is unavailable while its own operation is running.");

                TestNativeWindow native = window.GetOpenNativeWindow<TestNativeWindow>();
                CompleteFromWorker((TaskCompletionSource<bool>)Property(immediateFixture.Model, "Completion"), true);
                DrainWindowUntil(window, () => !(bool)Property(immediateFixture.Model, "IsFailLaterRunning"));
                Assert.That(delayed.Command!.CanExecute(null), Is.True);
                Assert.That(SpinWait.SpinUntil(() => native.HasPendingContextPosts, TimeSpan.FromSeconds(5)), Is.True,
                    "The completed command posts its fault to the live context after its awaited work faults.");

                SynchronizationContext.Current!.Post(_ => laterContextCalls++, null);
                Assert.That(window.Posts.TryPost(() => laterWindowCalls++), Is.True);
                _ = drainPosted();
            }, captureNativeFailures: true))!;
        }
        finally
        {
            delayedForm.Detach();
        }

        Assert.Multiple(() =>
        {
            Assert.That(CountExceptionIdentity(delayedFailure, delayedError), Is.EqualTo(1));
            Assert.That(Property(immediateFixture.Model, "IsFailLaterRunning"), Is.False);
            Assert.That(laterContextCalls, Is.Zero, "The failing context callback retires the later callbacks in its batch.");
            Assert.That(laterWindowCalls, Is.Zero, "Window posts do not run after the live context reports the failure.");
        });
    }

    private static TaskCompletionSource<bool> NewTaskCompletion() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static TaskCommandFixture CompileTaskCommandFixture(bool xaml)
    {
        const string html = "<div id=\"form\" gubb-model=\"Samples.SaveModel\"><input id=\"text\" type=\"text\" bind-value.two-way=\"Text\" /><button id=\"save\" bind-command=\"SaveCommand\" bind-enabled=\"CanSave\">Save</button><button id=\"immediate\" bind-command=\"FailImmediatelyCommand\">Immediate failure</button><button id=\"delayed\" bind-command=\"FailLaterCommand\">Delayed failure</button><label id=\"busy\" bind-visible=\"IsSaveRunning\">Saving</label><label id=\"status\" bind-text=\"Status\">Ready</label></div>";
        string directory = Path.Combine(Path.GetTempPath(), "gubb-task-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            string sourcePath = Path.Combine(directory, xaml ? "form.xaml" : "form.html");
            HtmlBindingPlan? plan = null;
            CompiledUiDescription description;

            if (xaml)
            {
                File.WriteAllText(sourcePath, """
                    <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="form" Model="Samples.SaveModel">
                      <TextBox x:Name="text" BindValue.TwoWay="Text" />
                      <Button x:Name="save" Text="Save" BindCommand="SaveCommand" BindIsEnabled="CanSave" />
                      <Button x:Name="immediate" Text="Immediate failure" BindCommand="FailImmediatelyCommand" />
                      <Button x:Name="delayed" Text="Delayed failure" BindCommand="FailLaterCommand" />
                      <Label x:Name="busy" Text="Saving" BindVisible="IsSaveRunning" />
                      <Label x:Name="status" Text="Ready" BindText="Status" />
                    </View>
                    """);
                description = XamlUiCompiler.CompileRelativeXamlFile(sourcePath, "form.xaml", includeSourceMap: false,
                    projectRoot: directory, bindings: observed => plan = observed).Description;
            }
            else
            {
                description = HtmlUiCompiler.CompileWithBindings(html, "form.html", includeSourceMap: false,
                    bindings: observed => plan = observed);
            }

            const string modelSource = """
            using System;
            using System.IO;
            using System.Threading.Tasks;
            using Gubb.Notifications;
            namespace Samples;
            [NotifyChanges]
            public partial class SaveModel
            {
                public SaveModel()
                {
                    Text = "draft";
                    SavedText = string.Empty;
                    Error = "Ready";
                }

                [Notify] public partial string Text { get; set; }
                [Notify] public partial string SavedText { get; set; }
                [Notify] public partial string Error { get; set; }
                public TaskCompletionSource<bool> Completion { get; set; } = NewCompletion();
                public int SaveCount { get; private set; }
                public Exception ImmediateError { get; } = new InvalidOperationException("Immediate command failure.");
                public Exception DelayedError { get; } = new InvalidOperationException("Delayed command failure.");

                [DependsOn(nameof(IsSaveRunning), nameof(Text), nameof(SavedText))]
                public bool CanSave => !IsSaveRunning && Text != SavedText;

                [DependsOn(nameof(IsSaveRunning), nameof(Error))]
                public string Status => IsSaveRunning ? "Saving" : Error;

                [Command(CanExecute = nameof(CanSave))]
                private async Task Save()
                {
                    string text = Text;
                    SaveCount++;
                    try
                    {
                        await Completion.Task;
                        SavedText = text;
                        Error = "Saved";
                    }
                    catch (IOException)
                    {
                        Error = "Expected save failure";
                    }
                }

                [Command]
                private Task FailImmediately() => Task.FromException(ImmediateError);

                [Command]
                private async Task FailLater()
                {
                    await Completion.Task;
                    throw DelayedError;
                }

                public static TaskCompletionSource<bool> NewCompletion() =>
                    new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            """;
            string generatedBindings = plan!.GenerateCSharp("Samples.CommandBindings");
            MetadataReference[] references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator)
                .Append(typeof(UiForm).Assembly.Location)
                .Append(typeof(HtmlUiCompiler).Assembly.Location)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path => MetadataReference.CreateFromFile(path))
                .ToArray();
            var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
            SyntaxTree[] trees = [CSharpSyntaxTree.ParseText(modelSource, parseOptions),
                CSharpSyntaxTree.ParseText(generatedBindings, parseOptions)];
            CSharpCompilation compilation = CSharpCompilation.Create("TaskCommandFixture_" + Guid.NewGuid().ToString("N"),
                trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                    nullableContextOptions: NullableContextOptions.Enable));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new NotifyChangesGenerator().AsSourceGenerator()],
                parseOptions: parseOptions);
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var generatedCompilation, out _);
            using var image = new MemoryStream();
            EmitResult emitted = generatedCompilation.Emit(image);
            Assert.That(emitted.Success, Is.True, string.Join(Environment.NewLine,
                emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
            image.Position = 0;
            Assembly assembly = Assembly.Load(image.ToArray());
            Type modelType = assembly.GetType("Samples.SaveModel", throwOnError: true)!;
            Type bindings = assembly.GetType("Samples.CommandBindings", throwOnError: true)!;
            object model = Activator.CreateInstance(modelType)!;
            return new TaskCommandFixture(description, bindings, model);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static Assembly CompileSample()
    {
        string sampleDirectory = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
            "..", "..", "..", "..", "..", "samples", "ShippingBilling.Binding"));
        string htmlPath = Path.Combine(sampleDirectory, "Form.html");
        string html = File.ReadAllText(htmlPath);
        HtmlBindingPlan? bindingPlan = null;
        var compiled = HtmlUiCompiler.CompileWithRelativeCss(html, htmlPath, includeSourceMap: true,
            projectRoot: sampleDirectory, bindings: plan => bindingPlan = plan);
        string generated = bindingPlan!.GenerateCSharp(SampleNamespace + ".FormView");
        string controls = ControlsClassEmitter.Generate(compiled.Description,
            SampleNamespace + ".ShippingBillingControls", htmlPath);
        string formSource = File.ReadAllText(Path.Combine(sampleDirectory, "ShippingBillingForm.cs"));
        const string globals = "global using System; global using System.Collections.Generic; global using System.Linq; global using System.Threading; global using System.Threading.Tasks;";
        string[] referencePaths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Concat(new[] { typeof(UiForm).Assembly.Location, typeof(UiInstance).Assembly.Location,
                typeof(HtmlUiCompiler).Assembly.Location, typeof(RgbColor).Assembly.Location })
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        MetadataReference[] references = referencePaths.Select(path => MetadataReference.CreateFromFile(path)).ToArray();
        string modelsSource = File.ReadAllText(Path.Combine(sampleDirectory, "ShippingBillingModels.cs"));
        var trees = new[] { CSharpSyntaxTree.ParseText(globals), CSharpSyntaxTree.ParseText(generated),
            CSharpSyntaxTree.ParseText(controls),
            CSharpSyntaxTree.ParseText(modelsSource), CSharpSyntaxTree.ParseText(formSource) };
        CSharpCompilation compilation = CSharpCompilation.Create("ShippingBillingSample_" + Guid.NewGuid().ToString("N"), trees,
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ModelBindingSourceGenerator().AsSourceGenerator(), new NotifyChangesGenerator().AsSourceGenerator()],
            parseOptions: (CSharpParseOptions)trees[0].Options);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var generatedCompilation, out _);
        GeneratorDriverRunResult generatorResult = driver.GetRunResult();
        Diagnostic[] generatorErrors = generatorResult.Diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.That(generatorErrors, Is.Empty, string.Join(Environment.NewLine, generatorErrors));
        compilation = (CSharpCompilation)generatedCompilation;
        using var image = new MemoryStream();
        using var resource = new MemoryStream();
        CompiledUiCodec.Write(resource, compiled.Description);
        resource.Position = 0;
        EmitResult emitted = compilation.Emit(image, manifestResources:
            [new ResourceDescription(ResourceName, () => resource, isPublic: false)]);
        Assert.That(emitted.Success, Is.True, string.Join(Environment.NewLine,
            emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;
        return Assembly.Load(image.ToArray());
    }

    private static UiInstance FormInstance(UiWindow window) =>
        window.Content.Root.Children.OfType<UiInstance>().Single();

    private static (UiWindow Child, long Revision) GetCurrentPickerChild(UiWindow owner)
    {
        Assert.That(owner.TryGetOwnerModalTestingChild(out UiWindow child, out OwnerModalTestingRole role,
            out long revision), Is.True);
        Assert.That(role, Is.EqualTo(OwnerModalTestingRole.FilePicker));
        Assert.That(child.Owner, Is.SameAs(owner));
        return (child, revision);
    }

    private static T PickerPart<T>(UiWindow owner, UiWindow child, long revision, string part, string? label)
        where T : Control
    {
        Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted),
            "The fake-host picker must publish its ordinary child frame before observing a dialog part.");
        TestingDialogPartLookup lookup = GubbTestHost.ResolveDialogPartForTesting(owner, child, revision, part, label);
        Assert.That(lookup.Status, Is.EqualTo("ok"), lookup.Detail);
        return (T)(lookup.Control ?? throw new InvalidOperationException($"Picker testing part '{part}' returned no control."));
    }

    private static void DrainPickerUntil(UiWindow child, Func<bool> ready)
    {
        TestNativeWindow native = child.GetOpenNativeWindow<TestNativeWindow>();
        bool reached = SpinWait.SpinUntil(() =>
        {
            if (ready()) return true;
            if (native.HasPendingContextPosts)
            {
                _ = native.ProcessContextPosts();
                if (child.State == UiWindowState.Open)
                    Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
                return ready();
            }
            if (!native.Posts.HasPending) return false;
            _ = native.WaitAndDrainPosted();
            if (child.State == UiWindowState.Open)
                Assert.That(child.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
            return ready();
        }, TimeSpan.FromSeconds(5));
        Assert.That(reached, Is.True, "The picker child did not reach the requested current listing or operation result.");
    }

    internal static void DrainWindowUntil(UiWindow window, Func<bool> ready) => DrainPickerUntil(window, ready);

    internal static void OpenLogExplorerFile(UiWindow owner, string path)
    {
        string fileName = Path.GetFileName(path);
        UiInstance root = FormInstance(owner);
        Label status = root.Find<Label>("status")!;
        DataGrid grid = root.Find<DataGrid>("grid")!;

        ChooseLogExplorerFile(owner, path);
        DrainWindowUntil(owner, () =>
            status.Text.StartsWith($"{fileName} ·", StringComparison.Ordinal) && grid.RowCount > 0);
    }

    internal static void ChooseLogExplorerFile(UiWindow owner, string path)
    {
        string directory = Path.GetDirectoryName(path)!;
        string fileName = Path.GetFileName(path);
        UiInstance root = FormInstance(owner);
        Button open = root.Find<Button>("open")!;

        Assert.That(owner.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(owner.TryInvoke(open), Is.True);
        (UiWindow child, long revision) = GetCurrentPickerChild(owner);
        UiFileBrowser browser = UiNode.EnumerateAllElements(child.Content.Root).OfType<UiFileBrowser>().Single();
        browser.Navigate(directory);
        DrainPickerUntil(child, () => browser.CurrentDirectory == directory && !browser.NavigationPending);

        ListBox list = UiNode.EnumerateAllElements(child.Content.Root).OfType<ListBox>().Single();
        ListItem item = list.Items.Single(candidate => candidate.Text == fileName);
        ClickPickerRow(child, list, item);
        Button choose = PickerPart<Button>(owner, child, revision, "ButtonLabel", "Open");
        Assert.That(child.TryInvoke(choose), Is.True);
        DrainPickerUntil(child, () => child.State == UiWindowState.Closed);
    }

    private static void ClickPickerRow(UiWindow child, ListBox list, ListItem item, bool shift = false, bool control = false)
    {
        Button row = list.Row(item) ?? throw new InvalidOperationException("The current picker item has no owned row button.");
        Assert.That(child.Content.Root.TryGetLayoutBounds(row, out LayoutBox bounds), Is.True);
        double x = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
        double y = bounds.BorderBox.Y + bounds.BorderBox.Height / 2;
        Assert.That(child.Coordinator, Is.Not.Null);
        var coordinator = child.Coordinator!;
        Assert.That(coordinator.PointerPressed(x, y, shift, control), Is.True,
            "The row press is admitted by the current child coordinator.");
        coordinator.PointerReleased(x, y, shift, control);
    }

    private static void SetPopupWitnessSize(UiElement element)
    {
        element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(36));
        if (element is DropDownList)
            element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
    }

    private static void OpenPopupBySpace(UiWindow window, UiElement owner)
    {
        // Win32 WM_SETFOCUS uses this normal UiWindow input callback before keyboard focus requests.
        window.HandleInput(coordinator => coordinator.SetKeyboardFocus(true));
        UiElement focusTarget = owner is DatePicker picker ? picker.Children.OfType<Button>().Single() : owner;
        Assert.That(window.TryFocus(focusTarget), Is.True);
        Assert.That(window.RoutePopupKey(PopupKey.Space, repeat: false, UiKeyModifiers.None), Is.True);
        Assert.That(window.ConsumePopupKeyRelease(PopupKey.Space), Is.True);
        Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
    }

    private static DropDownListSession CurrentDropDownSession(UiWindow window) =>
        window.TestingDropDownSession ?? throw new InvalidOperationException("The window has no active list popup session.");

    private static DatePickerSession CurrentDatePickerSession(UiWindow window) =>
        window.TestingDatePickerSession ?? throw new InvalidOperationException("The window has no active calendar popup session.");

    private static PopupOpenRequest? CurrentDatePickerRequest(DatePickerSession session) =>
        Field(session, "_request") as PopupOpenRequest;

    private static (double X, double Y) PopupRowCentre(DropDownListSession session, string caption)
    {
        ControlCoordinator controls = session.Controls ?? throw new InvalidOperationException("The drop-down popup has no current controls.");
        Button row = UiNode.EnumerateAllElements(controls.Root).OfType<Button>().Single(button => button.Caption == caption);
        Assert.That(controls.TryGetDisplayPlacement(row, out LogicalBounds bounds, out LogicalBounds clip,
            completedLayoutOnly: true), Is.True, "The popup row has current captured layout geometry.");
        LogicalBounds visible = bounds.Intersect(clip).Intersect(session.Bounds);
        Assert.That(visible.Width, Is.GreaterThan(0));
        Assert.That(visible.Height, Is.GreaterThan(0));
        return (visible.X + visible.Width / 2, visible.Y + visible.Height / 2);
    }

    private sealed record BoundDropDownChoice(string Id, string Name);

    private sealed class BoundDropDownModel(ObservableCollection<BoundDropDownChoice> items, string selectedId)
        : INotifyPropertyChanged
    {
        private ObservableCollection<BoundDropDownChoice> _items = items;
        private string? _selectedId = selectedId;
        public int SelectedIdWriteCount { get; private set; }

        public event PropertyChangedEventHandler? PropertyChanged;
        public ObservableCollection<BoundDropDownChoice> Items
        {
            get => _items;
            set
            {
                if (ReferenceEquals(_items, value)) return;
                _items = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Items)));
            }
        }

        public string? SelectedId
        {
            get => _selectedId;
            set
            {
                SelectedIdWriteCount++;
                if (StringComparer.Ordinal.Equals(_selectedId, value)) return;
                _selectedId = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedId)));
            }
        }
    }

    private static (double X, double Y) PopupOutsidePoint(LogicalBounds popup, double width, double height)
    {
        (double X, double Y)[] candidates = [(2, 2), (width - 2, 2), (2, height - 2), (width - 2, height - 2)];
        return candidates.First(point => !popup.Contains(point.X, point.Y));
    }

    private static ContextMenuSession OpenMenuSession(UiWindow window) =>
        (ContextMenuSession)typeof(UiWindow).GetField("_menuSession", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    private static ContextMenuSession OpenSiblingContextMenu(UiWindow window, Control target)
    {
        Assert.That(window.Content.Root.TryGetLayoutBounds(target, out LayoutBox bounds), Is.True);
        double x = bounds.BorderBox.X + bounds.BorderBox.Width / 2;
        double y = bounds.BorderBox.Y + bounds.BorderBox.Height / 2;
        Assert.That(window.TryOpenContextMenu(false, x, y), Is.True);
        Assert.That(window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        var right = new MenuPointerButton(MenuPointerButtonKind.Right);
        Assert.That(window.RouteMenuPointer(UiMenuPointerEvent.Release, right, x, y), Is.True,
            "The ordinary matching right release clears the pointer-opened menu's release debt.");
        ContextMenuSession session = OpenMenuSession(window);
        Assert.That(session.Target, Is.SameAs(target));
        Assert.That(session.HasConsumedReleases, Is.False);
        return session;
    }

    private static TestingMenuRowPlacement GetMenuActionPlacement(ContextMenuSession session, string label)
    {
        Assert.That(session.TryGetTestingSnapshot(out PopupMenuTestingSnapshot? snapshot), Is.True);
        PopupMenuTestingRow row = snapshot!.Rows.Single(candidate => candidate.Label == label);
        var target = new TestingMenuActionTarget("context", snapshot.SessionVersion, snapshot.OperationSerial,
            snapshot.RegistrationId, snapshot.Attachment, row.Level, row.Index, label, "action", row.PaneGeneration,
            row.PaneOpenerIndex, snapshot.ChildGeneration, snapshot.ChildOpenerIndex, snapshot.HasOpenSubmenu,
            ExpectedPlacement: null, X: null, Y: null);
        Assert.That(PopupTestingAdapter.TryGetMenuActionPlacement(session, target,
            out TestingMenuRowPlacement? placement, out string? detail), Is.True, detail);
        return placement!;
    }

    private static UiInstance Partial(UiWindow window, string id) =>
        FormInstance(window).FindAll<UiInstance>(id).Single();

    private static void AssertSummary(Label summary, string shipping, string billing) =>
        Assert.That(summary.Text, Is.EqualTo($"Shipping: {shipping}    Billing: {billing}"));

    private static object Field(object instance, string name)
    {
        Type type = instance.GetType();
        FieldInfo? field = type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        if (field is not null) return field.GetValue(instance)!;
        return type.GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;
    }

    private sealed class PassiveFilePickerRequest : IUiFilePickerRequest
    {
        public bool ValidationPending => false;
        public bool IsCurrent(UiFilePickerBrowser browser, UiWindow child) => true;
        public void Accept(UiFilePickerBrowser browser) { }
        public void SelectionChanged(UiFilePickerBrowser browser) { }
    }

    private static object Property(object instance, string name) =>
        instance.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)!.GetValue(instance)
            ?? throw new InvalidOperationException($"Required sample model property '{name}' returned null.");

    private static void SetProperty(object instance, string name, object value) =>
        instance.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)!.SetValue(instance, value);

    private static int EventHandlerCount(object instance, string eventName = "PropertyChanged")
    {
        FieldInfo? backing = instance.GetType().GetField(eventName, BindingFlags.Instance | BindingFlags.NonPublic);
        return (backing?.GetValue(instance) as Delegate)?.GetInvocationList().Length ?? 0;
    }

    private static void Close(UiWindow window) => window.RequestClose();

    private static void CompleteFromWorker<T>(TaskCompletionSource<T> completion, T result)
    {
        var worker = new Thread(() => completion.SetResult(result));
        worker.Start();
        worker.Join();
    }

    private static object CreateOwnerFixture() => Activator.CreateInstance(HostedFormFixture.Value,
        "valid", null, null, null, null)!;

    private static object CreateOwnerModalFixture(List<string>? log = null) =>
        Activator.CreateInstance(HostedFormFixture.Value, "owner-modal", log, null, null, null)!;

    private static UiForm CreateInteractionFormFixture() =>
        (UiForm)Activator.CreateInstance(InteractionFormFixture.Value)!;

    private static UiForm CreateResolvedInteractionFormFixture() =>
        (UiForm)Activator.CreateInstance(ResolvedInteractionFormFixture.Value, new object?[] { false, true })!;

    private static Type CompileInteractionFormFixture(bool extendedResolverMenu = false)
    {
        string html = extendedResolverMenu ? """
            <div style="display: flex; flex-direction: column; width: 320px; height: 200px">
              <gubb-menu-bar id="app-menu" role="menubar" aria-label="Application" style="display: flex; flex-direction: row; width: 320px; height: 32px; flex-basis: 32px; min-height: 32px; flex-shrink: 0">
                <li role="none" style="display: flex; flex-direction: row; width: 72px; height: 32px; flex-basis: 72px; min-width: 72px; min-height: 32px; flex-shrink: 0">
                  <button type="button" id="file-menu" role="menuitem" aria-haspopup="menu" aria-expanded="false" style="display: block; width: 72px; height: 32px; flex-basis: 72px; min-width: 72px; min-height: 32px; flex-shrink: 0">File</button>
                  <ul role="menu" aria-labelledby="file-menu" hidden>
                    <li role="separator"></li>
                    <li role="none"><button type="button" role="menuitem" gubb-command="file.open">Open</button></li>
                    <li role="separator"></li><li role="separator"></li>
                    <li role="none"><button type="button" role="menuitem" aria-haspopup="menu">Recent</button>
                      <ul role="menu"><li role="separator"></li><li role="none"><button type="button" role="menuitem" gubb-command="file.open">Open again</button></li><li role="separator"></li></ul>
                    </li>
                    <li role="none"><button type="button" role="menuitem" aria-haspopup="menu">Diagnostics</button>
                      <ul role="menu"><li role="none"><button type="button" role="menuitem" gubb-command="file.hidden">Optional report</button></li></ul>
                    </li>
                    <li role="separator"></li>
                  </ul>
                </li>
                <li role="none" style="display: flex; flex-direction: row; width: 72px; height: 32px; flex-basis: 72px; min-width: 72px; min-height: 32px; flex-shrink: 0">
                  <button type="button" id="edit-menu" role="menuitem" aria-haspopup="menu" aria-expanded="false" style="display: block; width: 72px; height: 32px; flex-basis: 72px; min-width: 72px; min-height: 32px; flex-shrink: 0">Edit</button>
                  <ul role="menu" aria-labelledby="edit-menu" hidden>
                    <li role="none"><button type="button" role="menuitem" gubb-command="edit.copy">Copy</button></li>
                  </ul>
                </li>
              </gubb-menu-bar>
              <button type="button" id="underlying-action" style="height: 28px; flex-basis: 28px; flex-shrink: 0">Underlying action</button>
              <button type="button" id="outside-target" style="height: 28px; flex-basis: 28px; flex-shrink: 0">Outside target</button>
              <input id="menu-focus-editor" type="text" value="original" style="height: 28px; flex-basis: 28px; flex-shrink: 0">
            </div>
            """ : """
            <div style="display: flex; flex-direction: column; width: 320px; height: 200px">
              <gubb-menu-bar id="app-menu" role="menubar" aria-label="Application" style="display: flex; flex-direction: row; width: 320px; height: 32px; flex-basis: 32px; min-height: 32px; flex-shrink: 0">
                <li role="none" style="display: flex; flex-direction: row; width: 72px; height: 32px; flex-basis: 72px; min-width: 72px; min-height: 32px; flex-shrink: 0">
                  <button type="button" id="file-menu" role="menuitem" aria-haspopup="menu" aria-expanded="false" style="display: block; width: 72px; height: 32px; flex-basis: 72px; min-width: 72px; min-height: 32px; flex-shrink: 0">File</button>
                  <ul role="menu" aria-labelledby="file-menu" hidden>
                    <li role="none"><button type="button" role="menuitem" gubb-command="file.open">Open</button></li>
                  </ul>
                </li>
                <li role="none" style="display: flex; flex-direction: row; width: 72px; height: 32px; flex-basis: 72px; min-width: 72px; min-height: 32px; flex-shrink: 0">
                  <button type="button" id="edit-menu" role="menuitem" aria-haspopup="menu" aria-expanded="false" style="display: block; width: 72px; height: 32px; flex-basis: 72px; min-width: 72px; min-height: 32px; flex-shrink: 0">Edit</button>
                  <ul role="menu" aria-labelledby="edit-menu" hidden>
                    <li role="none"><button type="button" role="menuitem" gubb-command="edit.copy">Copy</button></li>
                  </ul>
                </li>
              </gubb-menu-bar>
              <button type="button" id="underlying-action" style="height: 28px; flex-basis: 28px; flex-shrink: 0">Underlying action</button>
              <button type="button" id="outside-target" style="height: 28px; flex-basis: 28px; flex-shrink: 0">Outside target</button>
              <input id="menu-focus-editor" type="text" value="original" style="height: 28px; flex-basis: 28px; flex-shrink: 0">
            </div>
            """;
        const string source = """
            using System;
            using System.Collections.Generic;
            using Gubb.Controls;
            using Gubb.Hosting;
            using Gubb.Ui;
            namespace HostedInteractionFixture;
            public sealed class FixtureForm : UiForm
            {
                private readonly bool _omitEditCommand;
                public bool ReturnNullResolverSnapshot { get; set; }
                public Action<UiWindow>? ResolverAction { get; set; }
                public int ResolverCalls { get; private set; }
                public List<string> ResolvedRoots { get; } = new();
                public IReadOnlyDictionary<string, UiResolvedMenuCommand>? ResolverSnapshot { get; set; }
                public Action? FileAction { get; set; }
                public Action? EditAction { get; set; }
                public int MenuCommandMapCalls { get; private set; }
                public int OnLoadCalls { get; private set; }
                public FixtureForm() : this(false) { }
                public FixtureForm(bool omitEditCommand) : this(omitEditCommand, false) { }
                public FixtureForm(bool omitEditCommand, bool useResolver) : base("HostedInteraction.Form.gubb", new UiWindowOptions("Hosted interaction", 320, 200))
                {
                    _omitEditCommand = omitEditCommand;
                    if (useResolver) MenuOpeningResolver = ResolveMenu;
                }
                protected override IReadOnlyDictionary<string, UiMenuCommand> GetMenuCommands()
                {
                    MenuCommandMapCalls++;
                    var commands = new Dictionary<string, UiMenuCommand>(StringComparer.Ordinal)
                    {
                        ["file.open"] = new(window => FileAction?.Invoke()),
                        ["file.hidden"] = new(window => { }),
                        ["edit.copy"] = new(window => EditAction?.Invoke())
                    };
                    if (_omitEditCommand) commands.Remove("edit.copy");
                    return commands;
                }
                private IReadOnlyDictionary<string, UiResolvedMenuCommand>? ResolveMenu(UiWindow window, string rootId)
                {
                    ResolverCalls++;
                    ResolvedRoots.Add(rootId);
                    ResolverAction?.Invoke(window);
                    return ReturnNullResolverSnapshot ? null : ResolverSnapshot;
                }
                protected override void OnLoad(UiWindow window) => OnLoadCalls++;
            }
            """;

        CompiledUiDescription compiled = HtmlUiCompiler.Compile(html, "HostedInteractionFixture.html");
        using var resource = new MemoryStream();
        CompiledUiCodec.Write(resource, compiled);
        byte[] resourceBytes = resource.ToArray();
        string[] paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Concat([typeof(UiForm).Assembly.Location, typeof(UiInstance).Assembly.Location,
                typeof(HtmlUiCompiler).Assembly.Location])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        MetadataReference[] references = paths.Select(path => MetadataReference.CreateFromFile(path)).ToArray();
        CSharpCompilation compilation = CSharpCompilation.Create("HostedInteractionFixture_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        EmitResult emitted = compilation.Emit(image, manifestResources:
            [new ResourceDescription(InteractionResourceName,
                () => new MemoryStream(resourceBytes, writable: false), isPublic: false)]);
        Assert.That(emitted.Success, Is.True, string.Join(Environment.NewLine,
            emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;
        return Assembly.Load(image.ToArray()).GetType("HostedInteractionFixture.FixtureForm", throwOnError: true)!;
    }

    private static Type CompileHostedFormFixture(bool authoredRoles = false, bool componentFailure = false,
        bool missingComponentRegistration = false)
    {
        string defaultRole = authoredRoles ? " gubb-default=\"true\"" : string.Empty;
        string cancelRole = authoredRoles ? " gubb-cancel=\"true\"" : string.Empty;
        string html = componentFailure || missingComponentRegistration
            ? "<div><div id=\"failed-reference\" gubb-component=\"sample.failure\"></div></div>"
            : $"<div style=\"display: flex; flex-direction: column; width: 320px; height: 200px\"><button id=\"button\" on-click=\"button-action\">Button</button><gubb-link-label id=\"link\" on-click=\"link-action\">Link</gubb-link-label><label id=\"model-value\" style=\"display: block; height: 24px; min-height: 24px; flex-shrink: 0\">0</label><input id=\"draft\" type=\"text\" value=\"original\"><gubb-combo-box id=\"owner-combo\" text=\"Alpha\" style=\"display: none; height: 32px; flex-basis: 32px; min-height: 32px; flex-shrink: 0\"><option>Alpha</option></gubb-combo-box><button id=\"default-action\"{defaultRole} style=\"display: none\">Default</button><button id=\"cancel-action\"{cancelRole} style=\"display: none\">Cancel</button></div>";
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.ComponentModel;
            using Gubb.Compilation;
            using Gubb.Controls;
            using Gubb.Hosting;
            using Gubb.Layout;
            using Gubb.Ui;
            namespace FormLifetimeFixture;
            public sealed class FixtureForm : UiForm
            {
                private readonly string _mode;
                private readonly List<string>? _log;
                private readonly Exception? _loadFailure;
                private readonly Exception? _cleanupFailure;
                private readonly object? _borrowed;
                private readonly bool _componentFailure;
                public Exception ComponentFactoryError { get; } = new System.IO.InvalidDataException("Application component key was rejected by its own policy.");
                public int HandlerMapCalls { get; private set; }
                public int LoadCalls { get; private set; }
                public int DirectButtonCalls { get; private set; }
                public int DefaultCalls { get; private set; }
                public int CancelCalls { get; private set; }
                public int ModelUpdateCount { get; private set; }
                public Action ButtonAction { get; set; } = static () => { };
                public Action LinkAction { get; set; } = static () => { };
                public Action<UiWindow>? LoadAction { get; set; }
                public IDisposable? DefaultToken { get; private set; }
                public IDisposable? CancelToken { get; private set; }
                public string DraftValue { get; private set; } = "original";
                public object? Borrowed => _borrowed;
                public UiInstance? InstanceDuringLoad { get; private set; }
                public UiInstance ReadCurrentInstance() => Instance;
                public IDisposable OwnResource(IDisposable resource) => Own(resource);
                public bool AcceptFromButton() => RequestAccept();
                public bool CancelFromButton() => RequestCancel();
                public FixtureForm(string mode, List<string>? log, Exception? loadFailure, Exception? cleanupFailure, object? borrowed)
                    : this(mode, log, loadFailure, cleanupFailure, borrowed, false) { }
                public FixtureForm(string mode, List<string>? log, Exception? loadFailure, Exception? cleanupFailure, object? borrowed, bool componentFailure)
                    : base("FormLifetime.Form.gubb", new UiWindowOptions("Form lifetime", 320, 200,
                        Frame: mode == "native-theme" ? UiFrameMode.Native : UiFrameMode.GubbDrawn))
                { _mode = mode; _log = log; _loadFailure = loadFailure; _cleanupFailure = cleanupFailure; _borrowed = borrowed; _componentFailure = componentFailure; }
                protected override IReadOnlyList<CompiledComponentRegistration> GetCompiledComponents() =>
                    _componentFailure
                        ? new[] { new CompiledComponentRegistration("sample.failure", () => throw ComponentFactoryError) }
                        : Array.Empty<CompiledComponentRegistration>();
                protected override IReadOnlyDictionary<string, EventHandler> GetEventHandlers()
                {
                    HandlerMapCalls++;
                    if (_mode == "unused-invalid") return new Dictionary<string, EventHandler>
                    {
                        ["bad\rkey"] = (_, _) => { },
                        ["unused-null"] = null!,
                        ["button-action"] = (_, _) => ButtonAction(),
                        ["link-action"] = (_, _) => LinkAction()
                    };
                    if (_mode == "missing") return new Dictionary<string, EventHandler> { ["button-action"] = (_, _) => ButtonAction() };
                    return new Dictionary<string, EventHandler>
                    {
                        ["button-action"] = (_, _) => ButtonAction(),
                        ["link-action"] = (_, _) => LinkAction()
                    };
                }
                protected override void OnLoad(UiWindow window)
                {
                    LoadCalls++;
                    InstanceDuringLoad = Instance;
                    if (_mode == "middle")
                        GetControl<ComboBox>("owner-combo").LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
                    if (_mode == "cleanup")
                    {
                        Probe first = Own(new Probe("A", _log!));
                        Own(first);
                        IDisposable? action = null;
                        action = Own(() => { _log!.Add("action"); action!.Dispose(); });
                        Own(new Probe("C", _log!, _cleanupFailure));
                        throw _loadFailure!;
                    }
                    if (_mode == "owner-modal") Own(new Probe("modal", _log ?? new List<string>()));
                    if (_mode == "error-handover")
                    {
                        Own(new Probe("A", _log!));
                        Own(new Probe("C", _log!, _cleanupFailure));
                    }
                    if (_mode is "borrowed" or "borrowed-fail")
                    {
                        INotifyPropertyChanged model = (INotifyPropertyChanged)_borrowed!;
                        Label value = GetControl<Label>("model-value");
                        PropertyChangedEventHandler changed = (_, _) =>
                        {
                            ModelUpdateCount++;
                            value.Text = ModelUpdateCount.ToString();
                        };
                        model.PropertyChanged += changed;
                        Own((Action)(() => model.PropertyChanged -= changed));
                        if (_mode == "borrowed-fail") throw _loadFailure!;
                    }
                    if (_mode is "roles" or "roles-modal" or "compiled-roles")
                    {
                        Button defaultButton = GetControl<Button>("default-action");
                        Button cancelButton = GetControl<Button>("cancel-action");
                        defaultButton.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                        cancelButton.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                        defaultButton.Click += (_, _) => DefaultCalls++;
                        cancelButton.Click += (_, _) => CancelCalls++;
                        if (_mode == "roles") DefaultToken = Own(window.RegisterDefaultButton(defaultButton));
                        else if (_mode == "roles-modal") CancelToken = Own(window.RegisterCancelButton(cancelButton));
                    }
                    GetControl<Button>("button").Click += (_, _) => DirectButtonCalls++;
                    _ = GetControl<LinkLabel>("link");
                    TextBox draft = GetControl<TextBox>("draft");
                    DraftValue = draft.Text;
                    EventHandler draftChanged = (_, _) => DraftValue = draft.Text;
                    draft.TextChanged += draftChanged;
                    Own((Action)(() => draft.TextChanged -= draftChanged));
                    LoadAction?.Invoke(window);
                }
                private sealed class Probe(string name, List<string> log, Exception? failure = null) : IDisposable
                {
                    public void Dispose() { log.Add(name); if (failure is not null) throw failure; }
                }
            }
            """;
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(html, "FormLifetimeFixture.html");
        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        byte[] resourceBytes = encoded.ToArray();
        string[] paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Concat([typeof(UiForm).Assembly.Location, typeof(UiInstance).Assembly.Location,
                typeof(HtmlUiCompiler).Assembly.Location, typeof(LinkLabel).Assembly.Location,
                typeof(CompiledComponentRegistration).Assembly.Location])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        MetadataReference[] references = paths.Select(path => MetadataReference.CreateFromFile(path)).ToArray();
        CSharpCompilation compilation = CSharpCompilation.Create("FormLifetimeFixture_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        EmitResult emitted = compilation.Emit(image, manifestResources: [new ResourceDescription(
            "FormLifetime.Form.gubb", () => new MemoryStream(resourceBytes, writable: false), isPublic: false)]);
        Assert.That(emitted.Success, Is.True, string.Join(Environment.NewLine,
            emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;
        return Assembly.Load(image.ToArray()).GetType("FormLifetimeFixture.FixtureForm", throwOnError: true)!;
    }

    private static void SetFixtureAction(object form, string name, Action action) =>
        form.GetType().GetProperty(name)!.SetValue(form, action);

    private static void SetFixtureAction(object form, string name, Action<UiWindow> action) =>
        form.GetType().GetProperty(name)!.SetValue(form, action);

    private static int ReadFixtureInt(object form, string name) =>
        (int)form.GetType().GetProperty(name)!.GetValue(form)!;

    private static object? ReadFixtureProperty(object form, string name) =>
        form.GetType().GetProperty(name)!.GetValue(form);

    private static UiWindow OpenSecondary(UiForm form, UiWindow initiator) =>
        (UiWindow)typeof(UiForm).GetMethod("OpenSecondary", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, [initiator])!;

    private static object? InvokeFixtureMethod(object form, string name, params object?[] arguments)
    {
        try { return form.GetType().GetMethod(name)!.Invoke(form, arguments); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }

    private static void Dispatch(Control control) => control.GetType().GetMethod("DispatchClick",
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
        .Invoke(control, null);

    private static bool ContainsExceptionIdentity(Exception exception, Exception expected) =>
        EnumerateExceptions(exception).Any(error => ReferenceEquals(error, expected));

    private static int CountExceptionIdentity(Exception exception, Exception expected) =>
        EnumerateExceptions(exception).Count(error => ReferenceEquals(error, expected));

    private static void AssertOnlyLeafError(Exception failure, Exception expected)
    {
        Assert.That(CountExceptionIdentity(failure, expected), Is.EqualTo(1));
        Exception[] leafErrors = EnumerateExceptions(failure)
            .Where(error => error is AggregateException aggregate
                ? aggregate.InnerExceptions.Count == 0
                : error.InnerException is null)
            .ToArray();
        Assert.That(leafErrors, Is.EqualTo(new[] { expected }));
    }

    private static IEnumerable<Exception> EnumerateExceptions(Exception exception)
    {
        yield return exception;
        if (exception is AggregateException aggregate)
        {
            foreach (Exception inner in aggregate.InnerExceptions)
                foreach (Exception nested in EnumerateExceptions(inner)) yield return nested;
        }
        else if (exception.InnerException is { } inner)
        {
            foreach (Exception nested in EnumerateExceptions(inner)) yield return nested;
        }
    }

    private sealed record TaskCommandFixture(CompiledUiDescription Description, Type Bindings, object Model);

    private sealed class GeneratedTaskCommandFixtureForm : UiForm
    {
        private readonly Type _bindings;
        private readonly object _model;

        internal GeneratedTaskCommandFixtureForm(UiInstance instance, Type bindings, object model)
            : base(new UiWindowOptions("Generated Task command", 360, 200), () => instance)
        {
            _bindings = bindings;
            _model = model;
        }

        internal IDisposable? Attachment { get; private set; }

        protected override void OnLoad(UiWindow window)
        {
            MethodInfo attach = _bindings.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
                .Single(method => method.Name == "Bind" && method.GetParameters().Length == 2);
            Attachment = (IDisposable)attach.Invoke(null, [FormInstance(window), _model])!;
        }

        internal void Detach()
        {
            Attachment?.Dispose();
            Attachment = null;
        }
    }

    private sealed class CodeBuiltFixtureForm : UiForm
    {
        private readonly IDisposable _ownedResource;
        public Button? LoadedButton { get; private set; }

        internal CodeBuiltFixtureForm(Func<UiInstance> createContent, IDisposable ownedResource,
            params StyleSheet[] styleSheets)
            : base(new UiWindowOptions("Code-built form", 320, 200), createContent, styleSheets) =>
            _ownedResource = ownedResource;

        protected override void OnLoad(UiWindow window)
        {
            LoadedButton = GetControl<Button>("save");
            Own(_ownedResource);
        }
    }

    private sealed class BorrowedProbe : IDisposable, INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public int DisposeCount { get; private set; }
        public int ChangeCount { get; private set; }
        public void RaiseChanged()
        {
            ChangeCount++;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ChangeCount)));
        }
        public void Dispose() => DisposeCount++;
    }
}
