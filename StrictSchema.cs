using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace ResilientSchemaParser;

/// <summary>
/// Strict validation of one non-essential node against its model. "Strict" means the node must match
/// the model exactly: the right JSON types (no "12345" where an integer is expected), the right shape
/// (an object, not an array), and no fields the model does not declare.
/// </summary>
internal static class StrictSchema
{
    private static readonly JsonSerializerOptions Options = new()
    {
        // The default, spelled out because this is what catches the zipCode drift: "12345" is not 12345.
        NumberHandling = JsonNumberHandling.Strict,

        // A field the model does not declare is drift too, so it is reported instead of skipped.
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,

        // Lets Diagnose list the model's properties through GetTypeInfo.
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    /// <summary>
    /// Deserializes <paramref name="node"/> into <typeparamref name="T"/>. If the node does not match,
    /// returns null and sets <paramref name="drift"/> to a warning that lists every offending field.
    /// </summary>
    public static T? Validate<T>(JsonElement node, string nodePath, out SchemaDriftWarning? drift)
        where T : class
    {
        drift = null;
        try
        {
            return node.Deserialize<T>(Options);
        }
        catch (JsonException ex)
        {
            drift = new SchemaDriftWarning(nodePath, typeof(T).Name, Diagnose(node, nodePath, typeof(T), ex), node.GetRawText());
            return null;
        }
    }

    // The serializer stops at the first bad field, but whoever reads the warning needs the full picture.
    // So on the drift path only, each field is checked on its own against the type the model declares.
    private static List<FieldDrift> Diagnose(JsonElement node, string nodePath, Type model, JsonException firstError)
    {
        var typeInfo = Options.GetTypeInfo(model);
        if (node.ValueKind != JsonValueKind.Object || typeInfo.Kind != JsonTypeInfoKind.Object)
            return [new FieldDrift(nodePath, $"expected {Describe(model)}, got {Describe(node)}")];

        var declared = typeInfo.Properties.ToDictionary(p => p.Name);
        var problems = new List<FieldDrift>();
        foreach (var field in node.EnumerateObject())
        {
            var path = $"{nodePath}.{field.Name}";
            if (!declared.TryGetValue(field.Name, out var property))
            {
                problems.Add(new FieldDrift(path, $"unexpected field, got {Describe(field.Value)}"));
                continue;
            }

            try
            {
                field.Value.Deserialize(property.PropertyType, Options);
            }
            catch (JsonException)
            {
                problems.Add(new FieldDrift(path, $"expected {Describe(property.PropertyType)}, got {Describe(field.Value)}"));
            }
        }

        // Anything the per-field pass cannot see is still reported, using the serializer's own error.
        if (problems.Count == 0)
            problems.Add(new FieldDrift(nodePath + firstError.Path?.TrimStart('$'), firstError.Message));

        return problems;
    }

    private static string Describe(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return Type.GetTypeCode(type) switch
        {
            TypeCode.String => "string",
            TypeCode.Boolean => "boolean",
            TypeCode.Int32 or TypeCode.Int64 => "integer",
            TypeCode.Decimal or TypeCode.Double => "number",
            _ => Options.GetTypeInfo(type).Kind switch
            {
                JsonTypeInfoKind.Enumerable => "array",
                JsonTypeInfoKind.Object or JsonTypeInfoKind.Dictionary => "object",
                _ => type.Name,
            },
        };
    }

    private static string Describe(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => $"string {value.GetRawText()}",
        JsonValueKind.Number => $"number {value.GetRawText()}",
        JsonValueKind.True or JsonValueKind.False => $"boolean {value.GetRawText()}",
        JsonValueKind.Array => $"array of {value.GetArrayLength()}",
        _ => value.ValueKind.ToString().ToLowerInvariant(),
    };
}
