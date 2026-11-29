using System.Windows;
using System.Windows.Data;

namespace XCL2.App.Services;

/// <summary>Temporary preview layout values, restored with their original
/// dependency-property precedence (unset/local/binding) when preview ends.</summary>
internal sealed class PreviewLayoutOverrides
{
    private sealed record SavedValue(object LocalValue, BindingBase? Binding, object Applied);
    private readonly Dictionary<(DependencyObject Element, DependencyProperty Property), SavedValue> _values = new();

    internal bool TrySet(DependencyObject element, DependencyProperty property, object value)
    {
        var key = (element, property);
        if (_values.TryGetValue(key, out var previous) && !Equals(element.ReadLocalValue(property), previous.Applied))
        {
            // A responsive/appearance owner changed the property since our last write.
            // That newer value is now the baseline; do not resurrect an obsolete snapshot.
            _values.Remove(key);
        }
        if (!_values.ContainsKey(key))
        {
            var local = element.ReadLocalValue(property);
            var binding = BindingOperations.GetBindingBase(element, property);
            // Layout values are structs. An opaque DynamicResource expression
            // cannot be recreated through SetValue, so retain its explicit owner.
            if (local != DependencyProperty.UnsetValue && local is not ValueType && binding == null) return false;
            _values[key] = new SavedValue(local, binding, value);
        }
        // Repeated resize/appearance passes commonly resolve to the same metrics.
        // Avoid invalidating the entire layout tree for an unchanged value.
        if (!Equals(element.ReadLocalValue(property), value)) element.SetValue(property, value);
        _values[key] = _values[key] with { Applied = element.ReadLocalValue(property) };
        return true;
    }

    internal void Restore()
    {
        foreach (var entry in _values)
        {
            // Never undo a deliberate later local value or a newly installed binding.
            if (!Equals(entry.Key.Element.ReadLocalValue(entry.Key.Property), entry.Value.Applied)) continue;
            if (entry.Value.Binding != null)
                BindingOperations.SetBinding(entry.Key.Element, entry.Key.Property, entry.Value.Binding);
            else if (entry.Value.LocalValue == DependencyProperty.UnsetValue)
                entry.Key.Element.ClearValue(entry.Key.Property);
            else entry.Key.Element.SetValue(entry.Key.Property, entry.Value.LocalValue);
        }
        _values.Clear();
    }
}
