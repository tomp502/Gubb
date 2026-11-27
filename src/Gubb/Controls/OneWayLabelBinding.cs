using System.ComponentModel;
using Gubb.Ui;

namespace Gubb.Controls;

internal sealed class OneWayLabelBinding<TSource> : IDisposable where TSource : class, INotifyPropertyChanged
{
    private readonly OneWayElementBinding<Label, string, TSource> _binding;

    internal OneWayLabelBinding(Label target, TSource source, string propertyName,
        Func<TSource, string> getValue, Action<Label, string> setValue) =>
        _binding = new OneWayElementBinding<Label, string, TSource>(target, source, propertyName, getValue, setValue);

    internal void ReplaceSource(TSource source) => _binding.ReplaceSource(source);
    public void Dispose() => _binding.Dispose();
}
