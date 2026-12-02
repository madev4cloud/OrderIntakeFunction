# Order Intake Function App

An Azure Functions app (C#, .NET 10, Functions v4, isolated worker) for Northwind Parts. It takes web-shop orders from a Service Bus queue, validates and prices them, stores them, and announces each accepted order on a topic. Support staff can check an order's status over HTTP.

```
 Web shop ──► orders-inbound (queue) ──► ProcessOrder ──► orders-accepted (topic, MessageId = orderId)
                     │                        │   │
                     ▼                        │   └──► IOrderRepository (in-memory; Cosmos DB in prod)
              dead-letter queue               └──────► IPricingClient   (stub or HTTP, GET /prices/{sku})
                                                                ▲
 Support tool ──► GET /api/orders/{orderId} ──► GetOrderStatus ─┘ (reads IOrderRepository)
```

## Contents

- [Requirements map](#requirements-map)
- [Build and test](#build-and-test)
- [Run locally (Service Bus emulator)](#run-locally-service-bus-emulator)
- [Run against Azure Service Bus](#run-against-azure-service-bus)
- [Design decisions](#design-decisions)
- [Assumptions](#assumptions)
- [Libraries](#libraries)
- [With more time](#with-more-time)
- [How AI tools were used](#how-ai-tools-were-used)

## Requirements map

| # | Where |
|---|---|
| R1 consume `orders-inbound` | [`ProcessOrder`](src/OrderIntake.Functions/Functions/ProcessOrder.cs) Service Bus trigger, `AutoCompleteMessages = false` |
| R2 validate, dead-letter invalid | [`OrderValidator`](src/OrderIntake.Core/Validation/OrderValidator.cs) collects all errors. Reasons `MalformedMessage` / `ValidationFailed` |
| R3 pricing behind `IPricingClient` | [`IPricingClient`](src/OrderIntake.Core/Pricing/IPricingClient.cs), [`StubPricingClient`](src/OrderIntake.Infrastructure/Pricing/StubPricingClient.cs), [`HttpPricingClient`](src/OrderIntake.Infrastructure/Pricing/HttpPricingClient.cs). 404 maps to `UnknownSku` and is dead-lettered. 429/5xx/timeout raise `TransientDependencyException` and are retried |
| R4 totals, discount, rounding | [`OrderPriceCalculator`](src/OrderIntake.Core/Pricing/OrderPriceCalculator.cs) |
| R5 store once, idempotent | [`OrderProcessor`](src/OrderIntake.Core/Processing/OrderProcessor.cs) + [`IOrderRepository.TryCreateAsync`](src/OrderIntake.Core/Persistence/IOrderRepository.cs) (conditional insert) |
| R6 publish with `MessageId = orderId` | [`ServiceBusOrderEventPublisher`](src/OrderIntake.Infrastructure/Messaging/ServiceBusOrderEventPublisher.cs) |
| R7 deliberate failure handling | See [Retries and dead-lettering](#retries-and-dead-lettering-r7) |
| R8 `GET /api/orders/{orderId}` | [`GetOrderStatus`](src/OrderIntake.Functions/Functions/GetOrderStatus.cs): 400 / 404 (ProblemDetails) / 200 |
| R9 structured logging | Log scopes with `MessageId`, `CorrelationId`, `DeliveryCount`, `OrderId`, plus source-generated `[LoggerMessage]` events |

## Build and test

Prerequisite: a .NET SDK that can target `net10.0` (.NET 10 SDK or later; [`global.json`](global.json) allows rolling forward to a newer major version).

```powershell
dotnet build
dotnet test
```

The tests use NUnit and Moq. They need no external services: no Service Bus, no Azurite, no network.

## Run locally (Service Bus emulator)

Everything runs on your machine. The only Service Bus is the official emulator in Docker.

### Prerequisites

- [Docker Desktop](https://docs.docker.com/desktop/) (on Windows, with WSL 2)
- [Azure Functions Core Tools v4](https://learn.microsoft.com/azure/azure-functions/functions-run-local)
- [Azurite](https://learn.microsoft.com/azure/storage/common/storage-use-azurite) for `AzureWebJobsStorage` (`npm i -g azurite`, or the VS Code extension)

### Steps

```powershell
# 1. Start the Service Bus emulator. Its entities come from local/servicebus/Config.json.
cd local/servicebus
Copy-Item .env.sample .env          # then set ACCEPT_EULA=Y and a strong MSSQL_SA_PASSWORD
docker compose up -d
curl http://localhost:5300/health   # wait until healthy
cd ../..

# 2. Start Azurite (skip if it is already running, e.g. from VS Code)
azurite --silent --location .azurite

# 3. Start the function app
cd src/OrderIntake.Functions
Copy-Item local.settings.sample.json local.settings.json
func start
```

In a second terminal, send sample orders and inspect the results:

```powershell
$dev = "tools/OrderIntake.DevClient"

dotnet run --project $dev -- send samples/valid-order.json             # accepted, total 124.48
curl http://localhost:7071/api/orders/3f2a6c1e-5b7d-4e8a-9c21-7d4e5f6a8b90

dotnet run --project $dev -- send samples/discount-order.json          # subtotal 1259.01, discount 125.90, total 1133.11
dotnet run --project $dev -- send samples/valid-order.json             # duplicate: completed, no second record or event
dotnet run --project $dev -- send samples/invalid-order.json           # DLQ: ValidationFailed (all errors listed)
dotnet run --project $dev -- send samples/unknown-sku-order.json       # DLQ: UnknownSku
dotnet run --project $dev -- send samples/malformed-order.json         # DLQ: MalformedMessage
dotnet run --project $dev -- send samples/transient-failure-order.json # retried 5 times, then DLQ: MaxDeliveryCountExceeded

dotnet run --project $dev -- peek-accepted   # events on orders-accepted (subscription "support")
dotnet run --project $dev -- peek-dlq        # dead-lettered messages with reason and description
```

Add `--new-id` to `send` to give the sample a fresh `orderId`.

### What the local setup contains

| File | Purpose |
|---|---|
| [`local/servicebus/docker-compose.yml`](local/servicebus/docker-compose.yml) | Emulator plus the SQL Server container it depends on, from Microsoft's template |
| [`local/servicebus/Config.json`](local/servicebus/Config.json) | Queue `orders-inbound` (MaxDeliveryCount 5, lock 1 min). Topic `orders-accepted` with **duplicate detection on** (10 min window) and subscription `support` |
| [`local/servicebus/.env.sample`](local/servicebus/.env.sample) | EULA flag and SQL password placeholders. The real `.env` is git-ignored |
| [`local.settings.sample.json`](src/OrderIntake.Functions/local.settings.sample.json) | Emulator connection string (Microsoft's published, well-known local value, not a secret), `Pricing__UseStub=true`. The real `local.settings.json` is git-ignored |
| [`tools/OrderIntake.DevClient`](tools/OrderIntake.DevClient/Program.cs) | Console tool that sends orders and peeks at the topic and DLQ |
| [`samples/`](samples) | One message per scenario |

The stub pricing client has a small fixed catalogue: `BRK-0042`, `FLT-0107`, `ENG-0001`, `SPK-0300` and `WHL-0019`.

- Any SKU starting with `ERR-` throws a transient failure, so you can watch retry, redelivery and finally dead-lettering.
- Any other SKU is unknown.

The in-memory repository is shared by both functions only because they run in one host process. Restarting `func` clears it.

### What was verified while writing this

- `dotnet build` (0 warnings, warnings treated as errors) and `dotnet test` (102 tests) pass.
- `func start` (Core Tools 4.17) starts the host and finds both functions.
- `GET /api/orders/not-a-guid` returned 400 and an unknown id returned 404, both as `application/problem+json`.
- The emulator walkthrough above could **not** be run on the development machine because Docker was not installed. It follows Microsoft's emulator documentation, but it has not been executed end to end.

## Run against Azure Service Bus

1. Create a Service Bus namespace (Standard tier or above, because topics are needed) with:
   - queue `orders-inbound`: MaxDeliveryCount e.g. 5–10, lock duration 1 min, dead-lettering on expiry
   - topic `orders-accepted`: **RequiresDuplicateDetection = true**, history window longer than the longest possible redelivery chain (e.g. 1 hour)
2. Give the function app a managed identity, or use your own account locally after `az login`, with these roles:
   - **Azure Service Bus Data Receiver** on the queue
   - **Azure Service Bus Data Sender** on the topic
3. Configure it with identity-based connections, so there is no connection string or key anywhere:

   ```
   ServiceBus__fullyQualifiedNamespace = <namespace>.servicebus.windows.net
   ServiceBus__clientId                = <client id>    # only for a user-assigned identity; also add ServiceBus__credential = managedidentity
   ProcessOrder__MaxDeliveryCount      = <same value as the queue>
   Pricing__UseStub                    = false
   Pricing__BaseUrl                    = https://<pricing-api>/
   ```

   The trigger (host) and the publisher (worker) both read the same `ServiceBus` section. The publisher uses `DefaultAzureCredential`. See [`ServiceBusClientFactory`](src/OrderIntake.Infrastructure/Messaging/ServiceBusClientFactory.cs).
4. Set `APPLICATIONINSIGHTS_CONNECTION_STRING` (or use Key Vault references) to collect telemetry.

## Design decisions

### Project layout and thin functions

| Project | Responsibility | Azure dependencies |
|---|---|---|
| `OrderIntake.Core` | Contracts, immutable domain records, validation, pricing rules, `OrderProcessor`, interfaces | none |
| `OrderIntake.Infrastructure` | HTTP/stub pricing, in-memory repository, Service Bus publisher, DI | Service Bus, Identity, Http.Resilience |
| `OrderIntake.Functions` | Triggers, message settlement, HTTP mapping, host wiring | Functions worker |
| `tests/OrderIntake.Tests` | NUnit tests for all three | – |

The functions only translate between the transport and the processor.

- `ProcessOrder` turns the message into an `OrderMessage`, calls `IOrderProcessor`, and turns the `ProcessingOutcome` into *complete*, *dead-letter* or *rethrow*.
- `OrderProcessor` decides; it never touches Service Bus types, so it is unit-tested without them.

Inbound data is modelled as an all-nullable `OrderMessage` (untrusted). The validator either returns a non-nullable `Order` (trusted) or a list of errors, so the compiler makes it impossible to price an unvalidated order.

### Validation (R2)

| Field | Rule |
|---|---|
| `orderId` | A non-empty GUID |
| `customerId` | Not null or whitespace |
| `currency` | `^[A-Z]{3}\z` |
| `lines` | 1–50 lines |
| `sku` | `^[A-Z]{3}-[0-9]{4}\z` |
| `quantity` | 1–1000 |

Notes on the patterns:

- `[0-9]` is used rather than `\d`, which would also accept Arabic-Indic and other Unicode digits.
- `\z` is used rather than `$`, which would accept a trailing newline (a test caught this).
- All errors are collected into the dead-letter description, so whoever fixes the message sees everything at once.
- JSON that doesn't match the contract at all (not JSON, `null`, wrong types) is dead-lettered as `MalformedMessage` before validation.

### Pricing and totals (R3, R4)

- Each distinct SKU is looked up once. Lookups run in parallel, at most 4 at a time, so a 50-line order doesn't flood a rate-limited API.
- Line total = `round(quantity × unitPrice)`. Subtotal = sum of rounded line totals. If subtotal **> 1,000.00**, total = `round(subtotal × 0.9)`. Discount = `subtotal − total`, so the three figures always reconcile.
- Rounding is `MidpointRounding.AwayFromZero` to 2 decimal places, on `decimal` throughout. "Always round up" was read as conventional half-up rounding, not ceiling (see [Assumptions](#assumptions)).

### Retries and dead-lettering (R7)

There are two layers, each doing what it is good at:

1. **In-process (seconds), Pricing API only.** [`AddStandardResilienceHandler`](src/OrderIntake.Infrastructure/InfrastructureServiceCollectionExtensions.cs) retries 408, 429, 5xx, network errors and attempt timeouts.
   - Defaults: 3 retries, exponential backoff with jitter from 1 s, 5 s per attempt, 30 s in total, all configurable under `Pricing`.
   - **`Retry-After` is honoured.**
   - This absorbs short blips without redelivering the whole message.
   - The total timeout is kept well below the lock duration.
2. **Service Bus redelivery (minutes).** If pricing still fails, `HttpPricingClient` throws `TransientDependencyException`.
   - `ProcessOrder` logs it and **rethrows** (`throw;`, nothing is swallowed).
   - The host abandons the message, so Service Bus redelivers it with `DeliveryCount + 1`.
   - When `MaxDeliveryCount` is exceeded, Service Bus itself dead-letters it with reason `MaxDeliveryCountExceeded`.
   - The last attempt is logged at **Error**, earlier ones at **Warning**. This is why `ProcessOrder__MaxDeliveryCount` must match the queue setting.

Business failures (`MalformedMessage`, `ValidationFailed`, `UnknownSku`) are dead-lettered **immediately** with `DeadLetterReason` and `DeadLetterErrorDescription`. Retrying cannot fix them.

Other failure types:

- An unexpected Pricing response (401/403/400, or a body without a price) raises `PricingApiException`. It is neither "unknown SKU" nor known to be transient, so it follows the redelivery path to the DLQ rather than being misreported as a business rejection.
- Service Bus send failures (the Azure SDK has its own retries) and repository failures also take the redelivery path.

Trade-off: Service Bus redelivers an abandoned message immediately, with no backoff. That is acceptable together with the in-process backoff, but see [With more time](#with-more-time).

### Idempotency and concurrency (R5, R6)

The processor runs: validate → **read** → price → **conditional insert** → publish → **mark published**.

| Situation | What happens |
|---|---|
| Same order arrives again after success | Read finds a published order, so the message is completed. No pricing call, no record, no event. |
| Crash between insert and publish (or publish failed) | The redelivery finds the record with `PublishedAtUtc == null`, publishes, then marks it. |
| Two instances process the same `orderId` at the same time (e.g. the web shop sent it twice) | Both read "absent" and both price, but `TryCreateAsync` is a create-if-absent (Cosmos `CreateItemAsync`, 409 on conflict; here `ConcurrentDictionary.TryAdd`). Exactly one wins and publishes. The loser completes its message without publishing. Covered by a deterministic test. |
| Re-publish of an event that was in fact sent | The event's `MessageId` is the `orderId` and the topic has **duplicate detection** on, so Service Bus drops it. |

Guarantees and their limits:

- **One record:** guaranteed by the conditional insert.
- **One event:** guaranteed by the read check and the race handling, plus broker duplicate detection for the crash window. It holds as long as redelivery happens within the duplicate-detection window. Downstream consumers should still be idempotent on `MessageId`; that is normal at-least-once messaging hygiene.
- **Same orderId, different payload:** the first message wins and the later one is acknowledged as a duplicate (see [Assumptions](#assumptions)).

A transactional outbox would close the remaining gap; see [With more time](#with-more-time).

### Status endpoint (R8)

`GET /api/orders/{orderId}`, `AuthorizationLevel.Function`:

- **400 ProblemDetails** if the id isn't a non-empty GUID. The route deliberately has no `:guid` constraint, because that would turn a typo into a misleading 404.
- **404 ProblemDetails** if no accepted order exists. The detail text points support at the DLQ, because rejected orders are not stored.
- **200** with `orderId`, `status` (as a string), customer, currency, lines (unit price and line total), `subtotal`, `discount`, `total`, `placedAtUtc`, `acceptedAtUtc`.

### Configuration and security

- No secrets in the repo. In Azure, Service Bus uses **managed identity** (`ServiceBus__fullyQualifiedNamespace`) for both the trigger and the publisher, with least-privilege data roles (Receiver on the queue, Sender on the topic).
- The only connection string is the emulator's well-known public local value, in a sample file. `local.settings.json` and `.env` are git-ignored.
- Options are strongly typed and validated at startup (`ValidateOnStart`). For example, `Pricing:UseStub=false` without an absolute `Pricing:BaseUrl` fails fast instead of failing on the first order.
- The production Pricing API client would authenticate with an Entra ID token (`DefaultAzureCredential` via a `DelegatingHandler`), or sit behind APIM with a Key Vault–referenced subscription key. It is not implemented because the API is a stub.
- The HTTP endpoint uses function keys. In production I would put it behind APIM and/or Entra ID (App Service Authentication) rather than share keys with support staff.

### Observability (R9)

Every log line from `ProcessOrder` runs inside scopes carrying **`MessageId`, `CorrelationId`, `DeliveryCount` and `OrderId`**. The key events also put `OrderId` and `MessageId` in the message template, so they survive sinks that drop scopes. Logging uses source-generated `[LoggerMessage]` methods with stable event ids:

| EventId | Level | Meaning |
|---|---|---|
| 3000 | Info | Message received |
| 1000 | Info | Order accepted (totals) |
| 1001 / 1002 | Info | Duplicate acknowledged / lost the create race |
| 1003 | Warning | Stored-but-unpublished order re-published |
| 2000 | Warning | Pricing failed after in-process retries |
| 3100 | Warning | Dead-lettered (reason and description) |
| 3200 | Warning | Attempt failed, Service Bus will redeliver |
| 3201 | Error | Final attempt failed, Service Bus will dead-letter |

Application Insights is wired in for the worker, and the SDK's default Warning-only filter is removed so these Information events are kept.

To diagnose a failed order at 2am:

```kusto
traces
| where customDimensions.OrderId == "3f2a6c1e-5b7d-4e8a-9c21-7d4e5f6a8b90"
| project timestamp, severityLevel, message, customDimensions.MessageId, customDimensions.DeliveryCount
| order by timestamp asc
```

The published event carries the inbound `CorrelationId` (or the inbound `MessageId` if there is none), so downstream systems can be traced back to the original message.

## Assumptions

- **Rounding:** "always round up to 2 decimal places" means half-up (`AwayFromZero`) rounding, applied to each line and to the discounted total. Strict ceiling rounding would be a one-line change in `OrderPriceCalculator.RoundMoney`.
- **Discount:** "over 1,000.00" is strictly greater than and is measured on the subtotal. Exactly 1,000.00 gets no discount.
- **Prices** returned by the Pricing API are in the order's currency. No FX conversion is done.
- **Currency:** an upper-case 3-letter code is required. It isn't checked against the ISO 4217 list; `gbp` is rejected rather than normalised.
- **SKU:** upper-case letters only. `brk-0042` is invalid rather than normalised. Duplicate SKUs on separate lines are allowed and priced separately.
- **`orderId`** is accepted in any `Guid.TryParse` format and normalised to its canonical form, so `{...}` and `...` forms are the same order. `Guid.Empty` is rejected.
- **`placedAtUtc`** is optional and not validated. If present it must be a valid ISO-8601 date, otherwise the message is malformed.
- **Rejected orders are not stored.** The DLQ is their record, and `GET` returns 404 for them.
- **Same `orderId` with a different payload:** the first one wins and the later one is acknowledged as a duplicate.
- **Message ids:** the web shop is assumed to set `MessageId = orderId`. Nothing depends on it, but it allows duplicate detection on the inbound queue too.
- **Other Pricing responses:** a Pricing response other than 200/404/408/429/5xx is a contract or configuration problem. It is retried via redelivery and then dead-lettered, not treated as an unknown SKU.

## Libraries

| Package | Why |
|---|---|
| `Microsoft.Azure.Functions.Worker*` | Isolated worker model (required). The ASP.NET Core integration gives `HttpRequest`/`IActionResult` and ProblemDetails |
| `Azure.Messaging.ServiceBus` | Topic publishing. A `ServiceBusSender` is used instead of an output binding, because the isolated output binding can't set `MessageId` (R6) |
| `Azure.Identity` | `DefaultAzureCredential` for managed identity |
| `Microsoft.Extensions.Http.Resilience` | Microsoft's Polly v8-based standard pipeline: retry with jitter and `Retry-After`, attempt and total timeouts, circuit breaker. Less code than hand-written Polly |
| `NUnit`, `Moq` | Test framework and mocks. **The brief prefers xUnit; NUnit was my preference and the tests translate one-to-one.** Moq is used for interfaces and for the SDK's mockable `ServiceBusSender` / `ServiceBusMessageActions` |
| `Microsoft.Extensions.TimeProvider.Testing` | `FakeTimeProvider` for deterministic timestamps |

Package versions are pinned centrally in [`Directory.Packages.props`](Directory.Packages.props). [`Directory.Build.props`](Directory.Build.props) turns on nullable reference types and treats warnings as errors.

## With more time

- **Transactional outbox:** write the event into the order document and publish from the Cosmos DB change feed. That removes the store-then-publish gap and the reliance on the duplicate-detection window.
- **Real `CosmosOrderRepository`:** `id` = partition key = `orderId`, `CreateItemAsync` returning 409 as the race guard, an ETag-guarded patch for `PublishedAtUtc`, and managed identity auth. Plus integration tests against the Cosmos emulator.
- **Backoff between redeliveries:** on a transient failure, schedule a copy of the message with a delay (`ScheduledEnqueueTime`) and complete the original, instead of relying on immediate redelivery. Alternatively use a session or deferral.
- **Detect conflicting duplicates:** store a hash of the inbound payload, and dead-letter a different payload that reuses an existing `orderId` instead of silently acknowledging it.
- **Integration tests on the Service Bus emulator** (e.g. Testcontainers), proving the settlement behaviour end to end in CI.
- **A DLQ replay tool** or runbook, and alerts on DLQ depth and on event 3201.
- **OpenTelemetry** traces with spans for pricing calls and publishing, and metrics for orders accepted or rejected per reason.
- **ISO 4217 currency list,** and validation that `placedAtUtc` is not in the future.
- **Infrastructure as code (Bicep) and CI,** both out of scope for this brief.

## How AI tools were used

This solution was built with an AI coding assistant (GitHub Copilot in agent mode in VS Code), working from this brief.

- **My decisions:** the design choices, made in conversation with the assistant before any code was written. These were half-up rounding, two-layer retries, a real HTTP client alongside the stub, not storing rejected orders, NUnit + Moq, and the Service Bus emulator for local runs.
- **What the assistant did:** drafted the implementation plan. It then wrote the projects, production code, tests, emulator configuration, DevClient, samples and this README. It also ran `dotnet build`, `dotnet test` and a local `func start` smoke test.

Because the assistant touched every file, this section states that plainly rather than listing individual files.
