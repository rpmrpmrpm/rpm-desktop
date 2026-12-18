using System.Text.Json;

namespace RPM.Fingerprint;

/// <summary>
/// Reads a number from JSON. Each method returns null when the value is missing, is <c>null</c>, is not a
/// number (a string, for example), or does not fit the type.
///
/// <para><see cref="JsonElement.TryGetInt32"/> and the other <c>TryGet</c> methods for numbers return false
/// only for a number that does not fit. For a value that is not a number, such as <c>null</c>, they throw,
/// and so do <see cref="JsonElement.GetInt32"/> and the other <c>Get</c> methods. Services send
/// <c>"duration": null</c> or <c>"score": null</c>, so a direct call makes the whole read fail because of
/// one empty field. Rule RPM021 allows those methods only in this class.</para>
/// </summary>
public static class JsonNumber
{
    public static int? Int32(JsonElement value)
        => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? n : null;

    public static uint? UInt32(JsonElement value)
        => value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out var n) ? n : null;

    public static long? Int64(JsonElement value)
        => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var n) ? n : null;

    public static double? Double(JsonElement value)
        => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var n) ? n : null;

    /// <summary>The number in the property <paramref name="name"/> of <paramref name="owner"/>. Null also
    /// when <paramref name="owner"/> is not an object.</summary>
    public static int? Int32(JsonElement owner, string name)
        => Property(owner, name) is { } value ? Int32(value) : null;

    /// <inheritdoc cref="Int32(JsonElement, string)"/>
    public static uint? UInt32(JsonElement owner, string name)
        => Property(owner, name) is { } value ? UInt32(value) : null;

    /// <inheritdoc cref="Int32(JsonElement, string)"/>
    public static long? Int64(JsonElement owner, string name)
        => Property(owner, name) is { } value ? Int64(value) : null;

    /// <inheritdoc cref="Int32(JsonElement, string)"/>
    public static double? Double(JsonElement owner, string name)
        => Property(owner, name) is { } value ? Double(value) : null;

    /// <summary>A whole number, also when it is written with a fraction or an exponent (<c>12.0</c>,
    /// <c>1e3</c>). The fraction is dropped. Null when the value is not a number, or is too large for a
    /// <see cref="long"/>.</summary>
    public static long? WholeInt64(JsonElement value)
        // (double)long.MaxValue is 2^63, one more than long.MaxValue, so the upper bound is strict.
        => Int64(value) ?? (Double(value) is { } d && d >= long.MinValue && d < long.MaxValue ? (long)d : null);

    /// <remarks><see cref="JsonElement.TryGetProperty(string, out JsonElement)"/> throws for an element that is
    /// not an object, for example a <c>null</c> where an object was expected.</remarks>
    private static JsonElement? Property(JsonElement owner, string name)
        => owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out var value) ? value : null;
}
