namespace DiskSpaceMonitor;

/// <summary>A phrase by its key. The core has no texts of its own: the program gives them, so another language changes them at once.</summary>
public sealed record Phrase(string Key, params object[] Values)
{
    /// <summary>Set by the program before anything else.</summary>
    public static Func<string, object[], string> Say { get; set; } = (key, values) => values.Length == 0 ? key : key + " " + string.Join(", ", values);

    /// <summary>In the language of the program, not in the one of Windows.</summary>
    public static string Number(double value, string format = "N0") => value.ToString(format, System.Globalization.CultureInfo.CurrentUICulture);

    public static string Of(string key, params object[] values) => Say(key, values);

    // A value may be a phrase itself, it is said in the same language.
    public override string ToString() => Say(Key, [.. Values.Select(value => value is Phrase ? value.ToString()! : value)]);
}
