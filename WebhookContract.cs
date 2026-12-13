using System.Text.Json;
using System.Text.Json.Serialization;

namespace ResilientSchemaParser;

/// <summary>
/// The webhook as it arrives on the wire. Only the three critical root fields are typed. Every other
/// root field (metadata, billing_address, anything the vendor adds next) lands in
/// <see cref="NonEssentialFields"/> as an untyped <see cref="JsonElement"/>. A JsonElement accepts any
/// JSON value, so drift in those fields cannot make this deserialization fail.
/// </summary>
internal sealed class WebhookEnvelope
{
    // `required` makes the serializer reject a payload that omits a critical field, instead of quietly
    // leaving TotalAmount at 0 and CustomerId at null.
    public required string CustomerId { get; init; }

    public required string SubscriptionStatus { get; init; }

    // decimal, not double: money must come through exactly (150.50 stays 150.50).
    public required decimal TotalAmount { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? NonEssentialFields { get; init; }
}

/// <summary>Strict model of the <c>metadata</c> node, as the vendor documents it.</summary>
public sealed record PayloadMetadata
{
    [JsonPropertyName("zipCode")]
    public int? ZipCode { get; init; }

    [JsonPropertyName("notes")]
    public string? Notes { get; init; }
}

/// <summary>Strict model of the <c>billing_address</c> node, documented as a single object.</summary>
public sealed record BillingAddress
{
    [JsonPropertyName("line1")]
    public string? Line1 { get; init; }

    [JsonPropertyName("city")]
    public string? City { get; init; }

    [JsonPropertyName("country")]
    public string? Country { get; init; }
}
