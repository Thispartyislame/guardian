using System.Globalization;
using System.Text.Json;

namespace Guardian.Core;

/// <summary>
/// Turns registry values into text for the change journal and back again, so uninstall can restore the
/// exact previous value. Kinds use the names of Microsoft.Win32.RegistryValueKind.
/// </summary>
public static class RegistryValueCodec
{
    public static string Encode(string kind, object value) => kind switch
    {
        "String" or "ExpandString" => (string)value,
        "DWord" => Convert.ToInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        "QWord" => Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        "MultiString" => JsonSerializer.Serialize((string[])value),
        "Binary" => Convert.ToBase64String((byte[])value),
        _ => throw new NotSupportedException($"Registry value kind '{kind}' is not supported."),
    };

    public static object Decode(string kind, string text) => kind switch
    {
        "String" or "ExpandString" => text,
        "DWord" => int.Parse(text, CultureInfo.InvariantCulture),
        "QWord" => long.Parse(text, CultureInfo.InvariantCulture),
        "MultiString" => JsonSerializer.Deserialize<string[]>(text) ?? Array.Empty<string>(),
        "Binary" => Convert.FromBase64String(text),
        _ => throw new NotSupportedException($"Registry value kind '{kind}' is not supported."),
    };
}
