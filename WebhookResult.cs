namespace ResilientSchemaParser;

/// <summary>The three fields the business relies on, mapped from the webhook root.</summary>
public sealed record CustomerSubscription(string CustomerId, string SubscriptionStatus, decimal TotalAmount);

/// <summary>
/// The outcome of processing one webhook. <see cref="Subscription"/> is always populated. A non-essential
/// node is null when it was absent, or when it failed strict validation, in which case
/// <see cref="DriftWarnings"/> says why.
/// </summary>
public sealed record WebhookResult(
    CustomerSubscription Subscription,
    PayloadMetadata? Metadata,
    BillingAddress? BillingAddress,
    IReadOnlyList<SchemaDriftWarning> DriftWarnings)
{
    public bool HasSchemaDrift => DriftWarnings.Count > 0;
}

/// <summary>One non-essential node that no longer matches its strict model.</summary>
/// <param name="NodePath">JSON path of the node, for example <c>$.metadata</c>.</param>
/// <param name="ExpectedSchema">Name of the strict model the node was validated against.</param>
/// <param name="Problems">Every field that broke the contract, not just the first one.</param>
/// <param name="RawJson">The node exactly as the vendor sent it, for the log and for replay.</param>
public sealed record SchemaDriftWarning(
    string NodePath,
    string ExpectedSchema,
    IReadOnlyList<FieldDrift> Problems,
    string RawJson);

/// <param name="Path">JSON path of the offending field, for example <c>$.metadata.zipCode</c>.</param>
public sealed record FieldDrift(string Path, string Problem)
{
    public override string ToString() => $"{Path}: {Problem}";
}
