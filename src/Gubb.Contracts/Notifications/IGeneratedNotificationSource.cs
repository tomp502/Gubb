using System.ComponentModel;

namespace Gubb.Notifications;

/// <summary>Lets generated models observe a property without starting unrelated child or collection subscriptions.</summary>
/// <remarks>For use by the Gubb notification generator across assemblies.</remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IGeneratedNotificationSource
{
    /// <summary>Raised for local changes and for a refresh of all properties.</summary>
    event PropertyChangedEventHandler? LocalPropertyChanged;

    /// <summary>Whether the property needs child or collection subscriptions. The answer is fixed for the type.</summary>
    bool RequiresActiveObservation(string propertyName);
}
