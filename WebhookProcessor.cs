using System.Text.Json;

namespace ResilientSchemaParser;

// =====================================================================================================
// WHY THIS PARSING STRATEGY: type the critical fields, capture the rest untyped, validate each node alone
// =====================================================================================================
// The bug: JsonSerializer.Deserialize<Model>(json) is all-or-nothing. One field deep inside metadata
// changes type, the serializer throws, and the three fields the business depends on are lost with it.
//
// The fix deserializes in two layers, from a single parse of the payload:
//
//   payload --Deserialize<WebhookEnvelope>--+--> CustomerId, SubscriptionStatus, TotalAmount  (typed, required)
//                                           +--> [JsonExtensionData]: every other root field as a JsonElement
//                                                  |
//                                                  +-- "metadata"        --strict--> PayloadMetadata, or a drift warning
//                                                  +-- "billing_address" --strict--> BillingAddress, or a drift warning
//
//   * Critical data is isolated from drift. WebhookEnvelope declares only the three critical fields.
//     Every other root field is captured by [JsonExtensionData] as a JsonElement, which accepts any JSON
//     value, so no change to a non-essential field can make this step throw.
//   * Each volatile node is validated on its own, from the JsonElement already in memory, without
//     re-parsing the whole payload. A failure stays inside that node: its model comes back null, a
//     Schema Drift Warning is logged with node.GetRawText(), and the critical data and the other nodes
//     are unaffected.
//   * Detection stays strict. The strict options reject "12345" for an int, an array for an object, and
//     fields the model does not declare. Drift is reported, never silently coerced into the model.
//   * The happy path throws nothing. Exceptions only happen on the drift path, one node at a time.
//   * Critical fields stay strict too. They are `required`, so a payload without TotalAmount is rejected
//     with InvalidWebhookPayloadException instead of TotalAmount quietly becoming 0.
//
// Alternatives considered and rejected:
//   * JsonDocument/JsonNode for everything, reading each field by hand. It works, but the critical fields
//     lose the serializer's typing and `required` checks, and every field needs hand-written conversion.
//     [JsonExtensionData] gives the same partial parsing while keeping the critical fields typed.
//   * A custom JsonConverter that swallows errors inside metadata. A converter that recovers from a bad
//     value must still leave the reader at the end of that value, so it has to buffer the value first
//     (JsonElement.ParseValue), which is what logging the raw JSON needs anyway. It takes one converter
//     per volatile type, and a "lenient" converter (accept an int or a string) hides drift instead of
//     detecting it, the opposite of what is required.
//   * Deserialize the full model and, on failure, fall back to a critical-only model. That parses the
//     payload twice whenever drift happens and still cannot say which node drifted.
//
// Trade-off accepted: System.Text.Json has no TryDeserialize, so detecting drift costs one caught
// JsonException per drifted node, plus one per bad field for the detailed report. That cost is only paid
// on the drift path.
// =====================================================================================================

/// <summary>
/// The payload cannot be used at all: it is not valid JSON, or a critical field is missing or malformed.
/// </summary>
public sealed class InvalidWebhookPayloadException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// Maps a vendor webhook to a <see cref="CustomerSubscription"/>. Drift in a non-essential node is logged
/// as a Schema Drift Warning and never stops the critical data from getting through.
/// </summary>
public sealed class WebhookProcessor(ConsoleLog log)
{
    // Default options on purpose: names match the vendor's PascalCase root fields exactly, and numbers
    // are strict, so a structural change to a critical field is rejected rather than guessed at.
    private static readonly JsonSerializerOptions CriticalOptions = new();

    /// <exception cref="InvalidWebhookPayloadException">
    /// The payload is not valid JSON, or a critical field is missing, null or of the wrong type.
    /// Drift in non-essential fields never throws.
    /// </exception>
    public WebhookResult ProcessPayload(string jsonInput)
    {
        ArgumentNullException.ThrowIfNull(jsonInput);

        var envelope = ReadEnvelope(jsonInput);
        var subscription = new CustomerSubscription(envelope.CustomerId, envelope.SubscriptionStatus, envelope.TotalAmount);

        var drift = new List<SchemaDriftWarning>();
        var metadata = ReadNonEssential<PayloadMetadata>(envelope.NonEssentialFields, "metadata", drift);
        var billingAddress = ReadNonEssential<BillingAddress>(envelope.NonEssentialFields, "billing_address", drift);

        log.Info($"Processed {subscription.CustomerId}: SubscriptionStatus={subscription.SubscriptionStatus}, TotalAmount={subscription.TotalAmount}");
        foreach (var warning in drift)
            LogDrift(subscription.CustomerId, warning);

        return new WebhookResult(subscription, metadata, billingAddress, drift);
    }

    private static WebhookEnvelope ReadEnvelope(string jsonInput)
    {
        WebhookEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<WebhookEnvelope>(jsonInput, CriticalOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidWebhookPayloadException($"Critical fields could not be read: {ex.Message}", ex);
        }

        // `required` guarantees the property was present, not that it held a value: "CustomerId": null
        // still binds on .NET 8.
        if (envelope is null || string.IsNullOrWhiteSpace(envelope.CustomerId) || string.IsNullOrWhiteSpace(envelope.SubscriptionStatus))
            throw new InvalidWebhookPayloadException("CustomerId and SubscriptionStatus must be non-empty strings.");

        return envelope;
    }

    private static T? ReadNonEssential<T>(Dictionary<string, JsonElement>? fields, string name, List<SchemaDriftWarning> drift)
        where T : class
    {
        // Absent or null is fine: these fields are optional by definition.
        if (fields is null || !fields.TryGetValue(name, out var node) || node.ValueKind == JsonValueKind.Null)
            return null;

        var value = StrictSchema.Validate<T>(node, "$." + name, out var warning);
        if (warning is not null)
            drift.Add(warning);
        return value;
    }

    private void LogDrift(string customerId, SchemaDriftWarning warning)
    {
        var problems = string.Join(Environment.NewLine, warning.Problems.Select(p => "- " + p));
        log.Warning(
            $"Schema Drift Warning: {warning.NodePath} failed strict validation against {warning.ExpectedSchema} " +
            $"(customer {customerId}). Critical fields were processed; this node was skipped." + Environment.NewLine +
            problems + Environment.NewLine +
            $"Raw JSON of corrupted node: {warning.RawJson}");
    }
}
