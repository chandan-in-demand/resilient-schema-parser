using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ResilientSchemaParser;

// The Resilient Schema Parser: map vendor webhooks to a CustomerSubscription without letting drift in
// non-essential fields drop the critical data.
//
// First reproduces the bug (a plain JsonSerializer.Deserialize<Model> throws on Input B), then runs each
// input through WebhookProcessor and checks the result. The reasoning behind the design is in the
// comments at the top of WebhookProcessor.cs.
//
// Exit code: 0 if every check passed, 1 if any failed.

Console.OutputEncoding = Encoding.UTF8;

// Inputs A and B are verbatim from the brief. Input C adds the other drift the vendor is known for
// (billing_address as an array instead of an object), zipCode as "12345", and a field nobody announced.
// Input D breaks a critical field, which must be rejected rather than defaulted.
const string inputA = """{ "CustomerId": "CUST-999", "SubscriptionStatus": "Active", "TotalAmount": 150.50, "metadata": { "zipCode": 12345, "notes": "New user" } }""";
const string inputB = """{ "CustomerId": "CUST-999", "SubscriptionStatus": "Active", "TotalAmount": 150.50, "metadata": { "zipCode": "12345-678", "notes": ["New user", "VIP"] } }""";
const string inputC = """{ "CustomerId": "CUST-123", "SubscriptionStatus": "PastDue", "TotalAmount": 49.99, "metadata": { "zipCode": "12345", "notes": "Renewal", "referrer": "partner" }, "billing_address": [{ "line1": "1 Main St", "city": "Springfield", "country": "US" }] }""";
const string inputD = """{ "CustomerId": "CUST-999", "SubscriptionStatus": "Active", "metadata": { "zipCode": 12345 } }""";

var log = new ConsoleLog();
var processor = new WebhookProcessor(log);
var cust999 = new CustomerSubscription("CUST-999", "Active", 150.50m);
var passed = true;

Section("BEFORE: the current pipeline, JsonSerializer.Deserialize<Model>(json), on Input B");
try
{
    JsonSerializer.Deserialize<NaiveWebhookModel>(inputB);
    Console.WriteLine("  Did not throw.");
}
catch (JsonException ex)
{
    log.Error($"JsonException at {ex.Path}: {ex.Message}");
    Console.WriteLine("  The whole payload is lost, including CUST-999's CustomerId, SubscriptionStatus and TotalAmount.");
}

var a = Process("INPUT A: standard JSON", inputA);
passed &= Check(a?.Subscription == cust999, $"Critical fields extracted: {a?.Subscription}");
passed &= Check(a?.Metadata == new PayloadMetadata { ZipCode = 12345, Notes = "New user" }, $"metadata passed strict validation: {a?.Metadata}");
passed &= Check(a?.HasSchemaDrift == false, "No schema drift reported");

var b = Process("INPUT B: drifted JSON (zipCode is a string, notes is an array)", inputB);
passed &= Check(b?.Subscription == cust999, $"Critical fields extracted despite the drift: {b?.Subscription}");
passed &= CheckDrift(b, inputB, ["$.metadata"]);
passed &= Check(b is not null && b.Metadata is null, "metadata left null rather than half-filled");

var c = Process("INPUT C: drift in two nodes (zipCode \"12345\", extra field, billing_address is an array)", inputC);
passed &= Check(c?.Subscription == new CustomerSubscription("CUST-123", "PastDue", 49.99m), $"Critical fields extracted despite the drift: {c?.Subscription}");
passed &= CheckDrift(c, inputC, ["$.metadata", "$.billing_address"]);

Section("INPUT D: TotalAmount, a critical field, is missing");
Console.WriteLine($"  {inputD}");
Console.WriteLine();
try
{
    processor.ProcessPayload(inputD);
    passed &= Check(false, "Payload was accepted, so TotalAmount would have silently become 0");
}
catch (InvalidWebhookPayloadException ex)
{
    log.Error($"Rejected, send to dead-letter queue: {ex.Message}");
    PrintChecksHeader();
    passed &= Check(true, "Rejected with InvalidWebhookPayloadException instead of defaulting TotalAmount to 0");
}

return passed ? 0 : 1;

WebhookResult? Process(string title, string json)
{
    Section(title);
    Console.WriteLine($"  {json}");
    Console.WriteLine();
    try
    {
        var result = processor.ProcessPayload(json);
        PrintChecksHeader();
        Check(true, "No exception thrown");
        return result;
    }
    catch (Exception ex)
    {
        PrintChecksHeader();
        Check(false, $"ProcessPayload threw {ex.GetType().Name}: {ex.Message}");
        return null;
    }
}

// The expected nodes, and only those, are reported, each with its raw JSON exactly as it was received.
static bool CheckDrift(WebhookResult? result, string json, string[] expectedNodes)
{
    var drift = result?.DriftWarnings ?? [];
    var passed = Check(
        drift.Select(w => w.NodePath).SequenceEqual(expectedNodes),
        $"Schema drift detected on {string.Join(", ", drift.Select(w => w.NodePath))}");

    using var document = JsonDocument.Parse(json);
    foreach (var warning in drift)
    {
        var raw = document.RootElement.GetProperty(warning.NodePath["$.".Length..]).GetRawText();
        passed &= Check(warning.RawJson == raw, $"Warning for {warning.NodePath} carries its raw JSON: {warning.RawJson}");
    }
    return passed;
}

static void Section(string title)
{
    Console.WriteLine();
    Console.WriteLine(new string('=', 100));
    Console.WriteLine(title);
    Console.WriteLine(new string('=', 100));
}

static void PrintChecksHeader()
{
    Console.WriteLine();
    Console.WriteLine("Checks");
}

static bool Check(bool condition, string text)
{
    Console.ForegroundColor = condition ? ConsoleColor.Green : ConsoleColor.Red;
    Console.WriteLine($"  {(condition ? "✓" : "✗")} {text}");
    Console.ResetColor();
    return condition;
}

/// <summary>The model the current pipeline deserializes into: one typed graph, so one bad field sinks it all.</summary>
file sealed class NaiveWebhookModel
{
    public string? CustomerId { get; init; }

    public string? SubscriptionStatus { get; init; }

    public decimal TotalAmount { get; init; }

    [JsonPropertyName("metadata")]
    public PayloadMetadata? Metadata { get; init; }
}
