using System.ComponentModel;
using System.Reflection;

namespace Verdict.Relay;

/// <summary>The <c>Relay</c> section could not be bound: a value that is not a number (or not true/false) or overflows
/// its type, an <c>UpdateChannel</c> other than release, develop or empty, or a key that is not a setting. The
/// message is one line that names the setting (path) and what it allows, never the configured value (the binder's own
/// message holds it).</summary>
internal sealed class RelaySettingsException : Exception
{
    public RelaySettingsException(string message)
        : base(message)
    {
    }

    public RelaySettingsException(string message, Exception inner)
        : base(message, inner)
    {
    }

    /// <summary>Checks every key and value of the section, then binds it with unknown keys refused.</summary>
    public static void Bind(IConfigurationSection section, RelayOptions options)
    {
        foreach (IConfigurationSection child in section.GetChildren())
        {
            Check(child);
        }

        try
        {
            section.Bind(options, binder => binder.ErrorOnUnknownConfiguration = true);
        }
        catch (InvalidOperationException exception)
        {
            // Not reached for the cases Check covers; the binder's text can hold a value, so it is not shown.
            throw new RelaySettingsException("Relay section " + section.Path + " cannot be read.", exception);
        }
    }

    private static void Check(IConfigurationSection child)
    {
        PropertyInfo? property = typeof(RelayOptions).GetProperty(
            child.Key,
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        if (property is null || !property.CanWrite)
        {
            throw new RelaySettingsException("Relay setting " + child.Path + " is not a known setting.");
        }

        if (child.Value is null)
        {
            return;
        }

        if (property.Name == nameof(RelayOptions.UpdateChannel) && !RelayOptions.IsChannel(child.Value))
        {
            throw new RelaySettingsException("Relay setting UpdateChannel must be release, develop or empty.");
        }

        if (property.PropertyType == typeof(string))
        {
            return;
        }

        // The same conversion the binder uses. On .NET 10 the number converters throw ArgumentException (the
        // FormatException or OverflowException inside), BooleanConverter a FormatException; the other two types
        // are listed in case a converter throws them unwrapped.
        TypeConverter converter = TypeDescriptor.GetConverter(property.PropertyType);
        try
        {
            converter.ConvertFromInvariantString(child.Value);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException
            or NotSupportedException)
        {
            throw new RelaySettingsException(Rule(child.Path, property), exception);
        }
    }

    private static string Rule(string path, PropertyInfo property)
    {
        if (property.PropertyType == typeof(bool))
        {
            return "Relay setting " + path + " must be true or false.";
        }

        SettingRange? range = RelayOptions.Ranges.FirstOrDefault(row => row.Name == property.Name);
        if (range is null)
        {
            return "Relay setting " + path + " is not valid.";
        }

        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"Relay setting {path} must be a whole number from {range.Minimum} to {range.Maximum}.");
    }
}
