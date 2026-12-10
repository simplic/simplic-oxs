using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Simplic.OxS.ABAC.Runtime;

/// <summary>
/// Adds typed BSON values to a MongoDB filter whose values come from policy JSON.
/// <para>
/// Policies only know text, but MongoDB stores ids as UUID and dates as date, and MongoDB never treats text
/// as equal to a UUID or a date. A condition such as <c>{"GroupId":{"$eq":"aaaa…"}}</c> therefore never
/// matched: an allow rule showed nothing and a deny rule hid nothing. This helper rewrites every comparison
/// whose value looks like a GUID or an ISO 8601 date so that it matches both the text and the typed value
/// (<c>{"$uuid":…}</c>, <c>{"$date":…}</c>). Fields that store text keep matching as before.
/// </para>
/// <list type="bullet">
///   <item><c>$eq</c> and implicit equality become <c>$in</c> with both values, <c>$ne</c> becomes <c>$nin</c>.</item>
///   <item><c>$in</c> and <c>$nin</c> get the typed value next to each text value.</item>
///   <item><c>$gt</c>, <c>$gte</c>, <c>$lt</c>, <c>$lte</c> become an <c>$or</c> of the text and the typed comparison.</item>
/// </list>
/// </summary>
public static partial class AbacMongoTypedValues
{
    private static readonly HashSet<string> LogicalOperators = new(StringComparer.Ordinal) { "$and", "$or", "$nor" };
    private static readonly HashSet<string> RangeOperators = new(StringComparer.Ordinal) { "$gt", "$gte", "$lt", "$lte" };

    /// <summary>
    /// Returns the filter with typed values added, or the input when it is empty or not a JSON object.
    /// </summary>
    public static string? Apply(string? filterJson)
    {
        if (string.IsNullOrWhiteSpace(filterJson))
            return filterJson;

        if (JsonNode.Parse(filterJson) is not JsonObject root)
            return filterJson;

        return RewriteFilter(root).ToJsonString();
    }

    /// <summary>
    /// Returns the typed BSON value for a text value, or <c>null</c> when the text is neither a GUID nor an
    /// ISO 8601 date.
    /// </summary>
    public static JsonObject? ToTypedValue(string text)
    {
        if (text.Length == 36 && Guid.TryParseExact(text, "D", out var guid))
            return new JsonObject { ["$uuid"] = guid.ToString("D") };

        if (IsoDateRegex().IsMatch(text)
            && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date))
            return new JsonObject { ["$date"] = date.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) };

        return null;
    }

    private static JsonObject RewriteFilter(JsonObject filter)
    {
        var clauses = new List<JsonObject>();

        foreach (var (key, child) in filter)
        {
            if (LogicalOperators.Contains(key) && child is JsonArray array)
            {
                var rewritten = new JsonArray();
                foreach (var item in array)
                    rewritten.Add(item is JsonObject obj ? RewriteFilter(obj) : item?.DeepClone());
                clauses.Add(new JsonObject { [key] = rewritten });
            }
            else if (key.StartsWith('$'))
            {
                clauses.Add(new JsonObject { [key] = child?.DeepClone() });
            }
            else if (child is JsonObject operators && operators.Count > 0 && operators.All(o => o.Key.StartsWith('$')))
            {
                foreach (var (op, value) in operators)
                    clauses.Add(RewriteComparison(key, op, value));
            }
            else if (TryGetTypedValue(child, out var text, out var typed))
            {
                clauses.Add(Field(key, "$in", new JsonArray(text, typed)));
            }
            else
            {
                clauses.Add(new JsonObject { [key] = child?.DeepClone() });
            }
        }

        return clauses.Count switch
        {
            0 => new JsonObject(),
            1 => clauses[0],
            _ => new JsonObject { ["$and"] = new JsonArray([.. clauses]) }
        };
    }

    private static JsonObject RewriteComparison(string path, string op, JsonNode? value)
    {
        switch (op)
        {
            case "$eq" when TryGetTypedValue(value, out var text, out var typed):
                return Field(path, "$in", new JsonArray(text, typed));

            case "$ne" when TryGetTypedValue(value, out var text, out var typed):
                return Field(path, "$nin", new JsonArray(text, typed));

            case "$in" or "$nin" when value is JsonArray values:
                var expanded = new JsonArray();
                foreach (var item in values)
                {
                    expanded.Add(item?.DeepClone());
                    if (TryGetTypedValue(item, out _, out var typedItem))
                        expanded.Add(typedItem);
                }
                return Field(path, op, expanded);

            case var range when RangeOperators.Contains(range) && TryGetTypedValue(value, out var text, out var typed):
                return new JsonObject
                {
                    ["$or"] = new JsonArray(Field(path, op, text), Field(path, op, typed))
                };

            default:
                return Field(path, op, value?.DeepClone());
        }
    }

    private static bool TryGetTypedValue(JsonNode? node, out string text, out JsonObject typed)
    {
        text = string.Empty;
        typed = null!;

        if (node is not JsonValue value || !value.TryGetValue<string>(out var s) || s == null)
            return false;

        var result = ToTypedValue(s);
        if (result == null)
            return false;

        text = s;
        typed = result;
        return true;
    }

    private static JsonObject Field(string path, string op, JsonNode? value)
        => new() { [path] = new JsonObject { [op] = value } };

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}(T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})?)?$")]
    private static partial Regex IsoDateRegex();
}
