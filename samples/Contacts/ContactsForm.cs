using System.Collections.ObjectModel;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Notifications;
using Gubb.Shortcuts;
using Gubb.Ui;

namespace Gubb.Contacts;

[NotifyChanges]
internal sealed partial class Contact(string name, string email, string telephone)
{
    [Notify]
    public partial string Name { get; set; } = name;

    [Notify]
    public partial string Email { get; set; } = email;

    [Notify]
    public partial string Telephone { get; set; } = telephone;
}

internal sealed class ContactsForm : UiForm
{
    internal ContactsForm() : base("Gubb.Contacts.Form.gubb", new UiWindowOptions("Contacts", 900, 620)) { }

    protected override void OnLoad(UiWindow window)
    {
        var appearance = new ContactsAppearance(compact => SetCompactAppearance(Instance, compact));
        var model = new ContactsViewModel(contact =>
            window.OpenModalForm(new ContactEditForm(contact, appearance), _ => { }));
        Own(ContactsFormBindings.Attach(Instance, model));
        GetControl<Button>("appearance").Click += (_, _) => appearance.Toggle();
        Own(Hotkeys.Register(window, new KeyChord(Hotkey.F6), appearance.Toggle));
        IDisposable? testing = GubbTestHost.ConnectIfRequested(window);
        if (testing is not null) Own(testing);
    }

    internal static void SetCompactAppearance(UiInstance root, bool compact)
    {
        if (compact) root.AddClass("compact-contacts");
        else root.RemoveClass("compact-contacts");
    }
}

[NotifyChanges]
internal sealed partial class ContactsViewModel(Action<Contact> editContact)
{
    public ObservableCollection<Contact> Contacts { get; } =
    [
        new("Alex Morgan", "alex.morgan@example.test", "020 5550 0101"),
        new("Alex Morgan", "alex.second@example.test", "020 5550 0102"),
        new("Priya Shah", "priya.shah@example.test", "020 5550 0103"),
        new("Morgan Lee", "morgan.lee@example.test", "020 5550 0104"),
        new("Sam Rivera", "sam.rivera@example.test", "020 5550 0105"),
        new("Amina Yusuf", "amina.yusuf@example.test", "020 5550 0106"),
        new("Jamie Chen", "jamie.chen@example.test", "020 5550 0107"),
        new("Noah Patel", "noah.patel@example.test", "020 5550 0108"),
        new("Erin Walsh", "erin.walsh@example.test", "020 5550 0109"),
        new("Tariq Ali", "tariq.ali@example.test", "020 5550 0110"),
        new("Grace Kim", "grace.kim@example.test", "020 5550 0111"),
        new("Robin Bell", "robin.bell@example.test", "020 5550 0112"),
        new("Luca Moretti", "luca.moretti@example.test", "020 5550 0113")
    ];

    [Notify]
    public partial Contact? SelectedContact { get; set; }

    public string EditCaption => "Edit";

    [DependsOn(nameof(SelectedContact))]
    public bool CanEdit => SelectedContact is not null;

    [Command]
    private void Add() => Contacts.Add(new Contact($"New contact {Contacts.Count + 1}", "", ""));

    [Command(CanExecute = nameof(CanEdit))]
    private void Edit(Contact contact)
    {
        if (ReferenceEquals(contact, SelectedContact))
            editContact(contact);
    }

    [Command(CanExecute = nameof(CanEdit))]
    private void Remove()
    {
        if (SelectedContact is { } contact) Contacts.Remove(contact);
    }

    [Command(CanExecute = nameof(CanEdit))]
    private void Move()
    {
        if (SelectedContact is not { } contact) return;
        int index = Contacts.IndexOf(contact);
        if (index >= 0 && index < Contacts.Count - 1) Contacts.Move(index, Contacts.Count - 1);
    }
}

internal sealed class ContactEditForm(Contact contact, ContactsAppearance appearance)
    : UiForm("Gubb.Contacts.EditForm.gubb", new UiWindowOptions("Edit contact", 360, 340))
{
    protected override void OnLoad(UiWindow window)
    {
        var model = new EditContactViewModel(contact, RequestAccept, RequestCancel);
        Own(EditFormBindings.Attach(Instance, model));
        ContactsForm.SetCompactAppearance(Instance, appearance.IsCompact);
        GetControl<Button>("appearance").Click += (_, _) => ToggleAppearance();
        Own(Hotkeys.Register(window, new KeyChord(Hotkey.F6), ToggleAppearance));
    }

    private void ToggleAppearance()
    {
        appearance.Toggle();
        ContactsForm.SetCompactAppearance(Instance, appearance.IsCompact);
    }
}

internal sealed class ContactsAppearance(Action<bool> applyToContacts)
{
    internal bool IsCompact { get; private set; }

    internal void Toggle()
    {
        IsCompact = !IsCompact;
        applyToContacts(IsCompact);
    }
}

[NotifyChanges]
internal sealed partial class EditContactViewModel(Contact contact, Func<bool> requestAccept, Func<bool> requestCancel)
{
    [Notify]
    public partial string Name { get; set; } = contact.Name;

    [Notify]
    public partial string Email { get; set; } = contact.Email;

    [Notify]
    public partial string Telephone { get; set; } = contact.Telephone;

    [Notify]
    public partial string ValidationError { get; set; } = string.Empty;

    [Command]
    private void Save()
    {
        string name = Name.Trim();
        if (name.Length == 0)
        {
            ValidationError = "Name is required.";
            return;
        }

        ValidationError = string.Empty;
        if (!requestAccept()) return;

        contact.Name = name;
        contact.Email = Email;
        contact.Telephone = Telephone;
    }

    [Command]
    private void Cancel() => requestCancel();
}
