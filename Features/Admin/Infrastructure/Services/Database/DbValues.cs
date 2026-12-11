using System.Globalization;
using System.Text.Json;

namespace Wedding_Proposal_BE.Features.Admin.Infrastructure.Services.Database;

/// Converts column values to and from their JSON form.
internal static class DbValues
{
    private const string Mask = "••••••••";

    public static object? ToJson(DbColumn column, object? value) => value switch
    {
        null => null,
        _ when column.IsSecret => Mask,
        Enum e => e.ToString(),
        _ => value
    };

    /// Returns an error message, or null when the value was converted.
    public static string? TryParse(DbColumn column, JsonElement json, out object? value)
    {
        value = null;
        if (json.ValueKind == JsonValueKind.String && json.GetString() is { } blank && string.IsNullOrWhiteSpace(blank))
        {
            if (column.IsRequired) return $"{column.Name} is required.";
            if (column.Type != typeof(string) || column.Property.IsNullable) return Null(column);
        }

        if (json.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return Null(column);

        value = Convert(column.Type, json);
        if (value is null) return $"{column.Name} is not a valid {Describe(column)}.";

        // The password's limits are Identity's; this column's own length is that of the hash.
        if (value is string text && column.Kind != "password" && column.Property.GetMaxLength() is { } max && text.Length > max)
        {
            return $"{column.Name} must be at most {max} characters.";
        }

        return null;
    }

    private static string? Null(DbColumn column) =>
        column.Property.IsNullable && !column.IsRequired ? null : $"{column.Name} is required.";

    private static object? Convert(Type type, JsonElement json)
    {
        var text = json.ValueKind == JsonValueKind.String ? json.GetString()! : null;

        if (type == typeof(string)) return text;
        if (type == typeof(bool)) return json.ValueKind is JsonValueKind.True or JsonValueKind.False ? json.GetBoolean() : null;
        if (type == typeof(int)) return json.ValueKind == JsonValueKind.Number && json.TryGetInt32(out var i) ? i : null;
        if (type == typeof(decimal)) return json.ValueKind == JsonValueKind.Number && json.TryGetDecimal(out var d) ? d : null;
        if (type == typeof(List<string>))
        {
            return json.ValueKind == JsonValueKind.Array && json.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String)
                ? json.EnumerateArray().Select(e => e.GetString()!.Trim()).Where(s => s.Length > 0).ToList()
                : null;
        }

        if (text is null) return null;
        if (type == typeof(Guid)) return Guid.TryParse(text, out var guid) ? guid : null;
        if (type == typeof(DateOnly))
        {
            return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
        }

        // Names only: Enum.TryParse would also accept any number, defined or not.
        if (type.IsEnum) return Enum.GetNames(type).Contains(text) ? Enum.Parse(type, text) : null;

        // Postgres stores these as UTC instants and rejects anything else.
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var moment))
        {
            return null;
        }

        return type == typeof(DateTimeOffset) ? (object)moment : moment.UtcDateTime;
    }

    private static string Describe(DbColumn column) => column.Kind switch
    {
        "guid" => "id",
        "integer" => "whole number",
        "decimal" => "number",
        "boolean" => "true/false value",
        "datetime" => "date and time",
        "enum" => $"option ({string.Join(", ", Enum.GetNames(column.Type))})",
        "list" => "list of text values",
        _ => column.Kind
    };
}
