# Resilient Schema Parser

A .NET 8 console app that maps third-party webhook payloads to a strongly typed `CustomerSubscription`. The three critical fields (`CustomerId`, `SubscriptionStatus`, `TotalAmount`) always get through. If a non-essential node such as `metadata` drifts from its schema, the app logs a **Schema Drift Warning** that includes the node's raw JSON, and processing continues.

## Run

```bash
git clone https://github.com/chandan-in-demand/resilient-schema-parser.git

cd resilient-schema-parser
dotnet run
```

The exit code is `0` when every check passes and `1` when any check fails.

The app first reproduces the bug: a plain `JsonSerializer.Deserialize<Model>(json)` throws on Input B. It then runs four inputs through `WebhookProcessor.ProcessPayload`:

| Input | What it contains | Expected result |
|---|---|---|
| **A** (from the brief) | The standard payload | Critical data returned, `metadata` parsed, no warning |
| **B** (from the brief) | `zipCode` is `"12345-678"` and `notes` is an array | Critical data returned, drift warning for `$.metadata` |
| **C** | `zipCode` is `"12345"`, an unannounced field, and `billing_address` is an array | Critical data returned, one drift warning for each of the two nodes |
| **D** | `TotalAmount` is missing | Rejected with `InvalidWebhookPayloadException`, not defaulted to `0` |

## Approach: type only what matters, validate the rest one node at a time

```
payload --Deserialize<WebhookEnvelope>--+--> CustomerId, SubscriptionStatus, TotalAmount  (typed, required)
                                        +--> [JsonExtensionData]: every other root field as a JsonElement
                                               |
                                               +-- "metadata"        --strict--> PayloadMetadata, or a drift warning
                                               +-- "billing_address" --strict--> BillingAddress, or a drift warning
```

- **The critical fields are isolated from drift.** `WebhookEnvelope` declares only the three critical fields. `[JsonExtensionData]` captures every other root field as a `JsonElement`, which accepts any JSON value, so a change in `metadata` cannot make this step throw.
- **Each volatile node is validated on its own.** The node is deserialized from the `JsonElement` already in memory, so the whole payload is not parsed again. A failure stays inside that node: its model is left `null`, a warning is logged with `GetRawText()`, and nothing else is affected.
- **Strict detection.** The strict options reject `"12345"` where an integer is expected, an array where an object is expected, and fields the model does not declare. Drift is reported, never silently coerced into the model.
- **A full report, not just the first error.** The serializer stops at the first bad field. On the drift path, each field is then checked against its declared type, so the warning lists *every* offending field.
- **The critical fields stay strict too.** They are `required`, so a missing `TotalAmount` is rejected instead of quietly becoming `0`.
- **The normal path throws no exceptions.** Exceptions are thrown and caught only when a node has drifted.

The comment at the top of [WebhookProcessor.cs](WebhookProcessor.cs) explains the alternatives that were considered and rejected: hand-reading every field from `JsonDocument`/`JsonNode`, a custom `JsonConverter` that swallows errors, and a try-full-model-then-fall-back approach.

## Sample output (Input B)

```
[INFO ] Processed CUST-999: SubscriptionStatus=Active, TotalAmount=150.50
[WARN ] Schema Drift Warning: $.metadata failed strict validation against PayloadMetadata (customer CUST-999). Critical fields were processed; this node was skipped.
        - $.metadata.zipCode: expected integer, got string "12345-678"
        - $.metadata.notes: expected string, got array of 2
        Raw JSON of corrupted node: { "zipCode": "12345-678", "notes": ["New user", "VIP"] }

Checks
  ✓ No exception thrown
  ✓ Critical fields extracted despite the drift: CustomerSubscription { CustomerId = CUST-999, SubscriptionStatus = Active, TotalAmount = 150.50 }
  ✓ Schema drift detected on $.metadata
  ✓ Warning for $.metadata carries its raw JSON: { "zipCode": "12345-678", "notes": ["New user", "VIP"] }
  ✓ metadata left null rather than half-filled
```

## Files

| File | Purpose |
|---|---|
| [WebhookProcessor.cs](WebhookProcessor.cs) | `ProcessPayload`, drift logging, and the design rationale |
| [StrictSchema.cs](StrictSchema.cs) | Strict validation of one node, and the field-by-field drift report |
| [WebhookContract.cs](WebhookContract.cs) | The wire envelope (critical fields plus `[JsonExtensionData]`) and the strict `PayloadMetadata` / `BillingAddress` models |
| [WebhookResult.cs](WebhookResult.cs) | `CustomerSubscription`, `WebhookResult`, `SchemaDriftWarning` |
| [Program.cs](Program.cs) | Reproduces the bug, runs Inputs A–D, and checks the results |
| [ConsoleLog.cs](ConsoleLog.cs) | A stand-in for the pipeline's logger |

## Beyond this exercise (production notes)

- **Structured logging.** Use `ILogger` with `NodePath`, `CustomerId` and `RawJson` as structured properties, so alerts can group warnings by node and show when a drift started.
- **Raw payloads may contain PII.** Billing addresses and notes in logs may need redacting or a restricted log sink.
- **Adding a volatile node takes one line.** Add a strict model and one `ReadNonEssential<T>` call. Root fields that are not registered stay in `NonEssentialFields` and are not validated.
- **Once a drift is understood, update the model.** For example, `zipCode` should really be a string, because postal codes can have leading zeros or a `+4` suffix. The warning is what tells you a change is needed.
- **Accept UTF-8 bytes.** A webhook endpoint can pass the request body's `ReadOnlySpan<byte>` straight to the serializer instead of building a `string` first.
