using System.Collections.ObjectModel;
using Gubb.Hosting;
using Gubb.Notifications;
using Gubb.Shortcuts;
using Gubb.Ui;

namespace Gubb.Contacts;

// Contact is partial so Gubb can add INotifyPropertyChanged for [NotifyChanges].
[NotifyChanges]
internal sealed partial class Contact(string name, string email, string telephone, string note)
{
    // Gubb generates the accessors for each partial [Notify] property. If the name
    // changes, the setter stores it and raises PropertyChanged so both the list row
    // and the details card update.
    [Notify]
    public partial string Name { get; set; } = name;

    [Notify]
    public partial string Email { get; set; } = email;

    [Notify]
    public partial string Telephone { get; set; } = telephone;

    public string Note => note;
}

internal sealed class ContactsForm : UiForm
{
    // The build compiles Form.html into Form.gubb. UiForm loads it before calling OnLoad.
    internal ContactsForm() : base("Form.gubb", new UiWindowOptions("Contacts", 900, 620)) { }

    protected override void OnLoad(UiWindow window)
    {
        // Gubb generates ContactsControls from the IDs in Form.html.
        // Appearance refers to the button with id="appearance" in this instance.
        var controls = new ContactsControls(Instance);
        var appearance = new ContactsAppearance(compact => SetCompactAppearance(Instance, compact));
        var model = new ContactsViewModel(contact =>
            window.OpenModalForm(new ContactEditForm(contact, appearance), _ => { }));
        // The generated Bind method connects the bind-* attributes in Form.html to this model.
        // Own makes the form dispose the binding on close, removing its subscriptions.
        Own(ContactsFormView.Bind(Instance, model));
        controls.Appearance.Click += (_, _) => appearance.Toggle();
        Own(Hotkeys.Register(window, new KeyChord(Hotkey.F6), appearance.Toggle));
        // Only a UiPilot session needs this connection.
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
internal sealed partial class ContactsViewModel
{
    private readonly Action<Contact> _editContact;

    internal ContactsViewModel(Action<Contact> editContact)
    {
        _editContact = editContact;
        SelectedContact = Contacts[0];
    }

    public ObservableCollection<Contact> Contacts { get; } =
    [
        new("Alex Morgan", "alex.morgan@example.test", "020 5550 0101", "Discussed the renewal date and next steps."),
        new("Alex Morgan", "alex.second@example.test", "020 5550 0102", "Sent the updated appointment details."),
        new("Priya Shah", "priya.shah@example.test", "020 5550 0103", "Follow up on the quote by Friday."),
        new("Morgan Lee", "morgan.lee@example.test", "020 5550 0104", "Confirmed delivery for the new address."),
        new("Sam Rivera", "sam.rivera@example.test", "020 5550 0105", "Asked for a call after 14:00."),
        new("Amina Yusuf", "amina.yusuf@example.test", "020 5550 0106", "Received the signed form."),
        new("Jamie Chen", "jamie.chen@example.test", "020 5550 0107", "Shared the revised project schedule."),
        new("Noah Patel", "noah.patel@example.test", "020 5550 0108", "Requested a copy of the last invoice."),
        new("Erin Walsh", "erin.walsh@example.test", "020 5550 0109", "Confirmed the meeting for Tuesday."),
        new("Tariq Ali", "tariq.ali@example.test", "020 5550 0110", "Waiting for the updated contact number."),
        new("Grace Kim", "grace.kim@example.test", "020 5550 0111", "Sent the event details."),
        new("Robin Bell", "robin.bell@example.test", "020 5550 0112", "Asked us to check in next month."),
        new("Luca Moretti", "luca.moretti@example.test", "020 5550 0113", "Confirmed the change of address.")
    ];

    // bind-selected-item passes the Contact behind the row. Select the second
    // Alex Morgan and the details card shows alex.second@example.test.
    [Notify]
    public partial Contact? SelectedContact { get; set; }

    public string EditCaption => "Edit";

    // [DependsOn] makes the generated SelectedContact setter notify bindings
    // for EmptySelectionText and CanEdit when the selection changes.
    [DependsOn(nameof(SelectedContact))]
    public string EmptySelectionText => SelectedContact is null ? "No contact selected." : string.Empty;

    [DependsOn(nameof(SelectedContact))]
    public bool CanEdit => SelectedContact is not null;

    [Command]
    private void Add()
    {
        string name = $"New contact {Contacts.Count + 1}";
        Contacts.Add(new Contact(name, "", "", "No recent activity recorded."));
    }

    // [Command] generates EditCommand. The Edit button passes SelectedContact
    // as its parameter, and the form opens the modal editor for that contact.
    [Command(CanExecute = nameof(CanEdit))]
    private void Edit(Contact contact)
    {
        if (ReferenceEquals(contact, SelectedContact))
            _editContact(contact);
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
    : UiForm("EditForm.gubb", new UiWindowOptions("Edit contact", 360, 340))
{
    protected override void OnLoad(UiWindow window)
    {
        var controls = new EditFormControls(Instance);
        // The inputs in EditForm.html write to this draft. Cancel closes the
        // editor without changing the Contact that the list still shows.
        var model = new EditContactViewModel(contact, RequestAccept, RequestCancel);
        Own(EditFormView.Bind(Instance, model));
        ContactsForm.SetCompactAppearance(Instance, appearance.IsCompact);
        controls.Appearance.Click += (_, _) => ToggleAppearance();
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
        // Keep the draft separate until the window accepts the request to close.
        if (!requestAccept()) return;

        contact.Name = name;
        contact.Email = Email;
        contact.Telephone = Telephone;
    }

    [Command]
    private void Cancel() => requestCancel();
}
