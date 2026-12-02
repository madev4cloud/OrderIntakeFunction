# Order Intake Function App

## 1. What this is

Northwind Parts (a fictional company) sells vehicle components to trade customers. Its web shop puts each new order as a JSON message on the Service Bus queue **`orders-inbound`**. This Azure Function app:

1. picks the order up from the queue,
2. validates it,
3. prices every line with the Pricing API and works out the total (with a discount for large orders),
4. stores the order with status `Accepted`,
5. announces it to downstream systems on the Service Bus topic **`orders-accepted`**.

Orders that can never succeed (invalid data, unknown products) go to the queue's **dead-letter queue (DLQ)** with a reason. Support staff can check any order through **`GET /api/orders/{orderId}`**.

Tech: C#, **.NET 10**, **Azure Functions v4, isolated worker model**, Azure Service Bus, NUnit + Moq. No Azure subscription is needed: Cosmos DB and the Pricing API sit behind interfaces with local implementations, and Service Bus runs in the official local emulator.

Example inbound message:

```json
{
  "orderId": "3f2a6c1e-5b7d-4e8a-9c21-7d4e5f6a8b90",
  "customerId": "C-10482",
  "currency": "GBP",
  "placedAtUtc": "2026-11-02T09:14:00Z",
  "lines": [
    { "sku": "BRK-0042", "quantity": 2 },
    { "sku": "FLT-0107", "quantity": 10 }
  ]
}
```

## Contents

1. [What this is](#1-what-this-is)
2. [Requirements](#2-requirements)
3. [Architecture](#3-architecture)
4. [Design decisions](#4-design-decisions)
5. [Assumptions](#5-assumptions)
6. [Install prerequisites](#6-install-prerequisites)
7. [Build and test](#7-build-and-test)
8. [Run locally](#8-run-locally)
9. [Test the workflow end to end](#9-test-the-workflow-end-to-end)
10. [Run against Azure](#10-run-against-azure)
11. [With more time](#11-with-more-time)
12. [How AI tools were used](#12-how-ai-tools-were-used)

## 2. Requirements

These come from the candidate brief. The right-hand column says where each one is met.

| # | Requirement | Where it is met |
|---|---|---|
| R1 | Consume order messages from the queue `orders-inbound`. | [`ProcessOrder`](src/OrderIntake.Functions/Functions/ProcessOrder.cs): Service Bus trigger |
| R2 | Validate: `orderId` is a GUID, `customerId` not empty, `currency` a 3-letter code, 1–50 lines, `sku` matches `AAA-0000`, `quantity` 1–1000. Invalid orders are dead-lettered with a reason and never retried. | [`OrderValidator`](src/OrderIntake.Core/Validation/OrderValidator.cs) |
| R3 | Price each line with the Pricing API (`GET /prices/{sku}`) behind `IPricingClient`. 404 = unknown SKU, dead-letter. 429, 5xx or timeout = transient, retry. | [`IPricingClient`](src/OrderIntake.Core/Pricing/IPricingClient.cs), [`HttpPricingClient`](src/OrderIntake.Infrastructure/Pricing/HttpPricingClient.cs), [`StubPricingClient`](src/OrderIntake.Infrastructure/Pricing/StubPricingClient.cs) |
| R4 | Total = Σ quantity × unit price. Orders over 1,000.00 get 10% off. Round to 2 decimal places using `decimal`. | [`OrderPriceCalculator`](src/OrderIntake.Core/Pricing/OrderPriceCalculator.cs) |
| R5 | Store with status `Accepted` behind `IOrderRepository`. The same `orderId` twice must not create a second record or a second event. | [`OrderProcessor`](src/OrderIntake.Core/Processing/OrderProcessor.cs), [`InMemoryOrderRepository`](src/OrderIntake.Infrastructure/Persistence/InMemoryOrderRepository.cs) |
| R6 | Publish to the topic `orders-accepted` with `MessageId` = `orderId`. | [`ServiceBusOrderEventPublisher`](src/OrderIntake.Infrastructure/Messaging/ServiceBusOrderEventPublisher.cs) |
| R7 | Transient errors are retried and finally dead-lettered by Service Bus. No swallowed exceptions. | [Retries and dead-lettering](#retries-and-dead-lettering) |
| R8 | `GET /api/orders/{orderId}` returns status and totals; sensible responses for not found and invalid id. | [`GetOrderStatus`](src/OrderIntake.Functions/Functions/GetOrderStatus.cs) |
| R9 | Structured logging with `orderId` and `messageId`. | [Observability](#observability) |

Technical constraints from the brief: .NET LTS (10 used), Functions v4 isolated worker, no Azure subscription needed, `dotnet build` and `dotnet test` must work with no external services. Infrastructure as code, CI and real Cosmos DB / Pricing API implementations are out of scope.

## 3. Architecture

```
  Web shop
     │  order JSON
     ▼
  orders-inbound (queue) ── business failure, or 5 failed attempts ──► dead-letter queue
     │
     ▼
  ProcessOrder (Service Bus trigger)
     ├──► IPricingClient     GET /prices/{sku}    (stub locally, HTTP client in production)
     ├──► IOrderRepository   store as Accepted    (in-memory locally, Cosmos DB in production)
     └──► orders-accepted (topic), MessageId = orderId ──► downstream systems

  Support tool ──► GET /api/orders/{orderId} ──► GetOrderStatus (HTTP trigger) ──► IOrderRepository
```

### Projects

| Project | Responsibility | Depends on Azure SDKs? |
|---|---|---|
| [`src/OrderIntake.Core`](src/OrderIntake.Core) | Message contracts, immutable domain records, validation, pricing rules, the `OrderProcessor` workflow, and the interfaces `IPricingClient`, `IOrderRepository`, `IOrderEventPublisher` | No |
| [`src/OrderIntake.Infrastructure`](src/OrderIntake.Infrastructure) | Implementations: HTTP and stub pricing clients, in-memory repository, Service Bus publisher, DI registration | Yes |
| [`src/OrderIntake.Functions`](src/OrderIntake.Functions) | The two functions, host configuration, startup (`Program.cs`) | Functions worker |
| [`tests/OrderIntake.Tests`](tests/OrderIntake.Tests) | NUnit tests for all three projects | – |
| [`tools/OrderIntake.DevClient`](tools/OrderIntake.DevClient) | Console tool for local testing: sends sample orders, peeks at the topic and DLQ | Service Bus |
| [`local/servicebus`](local/servicebus) | Docker Compose and entity config for the Service Bus emulator | – |
| [`samples`](samples) | One sample message per test scenario | – |

### Processing flow (ProcessOrder)

1. **Deserialize** the body. Not JSON or wrong shape → dead-letter `MalformedMessage`.
2. **Validate** (R2). Any rule broken → dead-letter `ValidationFailed`, with every problem listed.
3. **Check the store.** Order already stored and published → complete the message, do nothing else (duplicate). Stored but not yet published → publish it now (a previous attempt crashed half-way).
4. **Price** each distinct SKU (R3). Any SKU unknown → dead-letter `UnknownSku`. Pricing unavailable → throw, so Service Bus retries.
5. **Calculate** totals (R4).
6. **Store** with a create-if-absent insert (R5). If another instance stored it first → complete as a duplicate.
7. **Publish** to `orders-accepted` with `MessageId = orderId` (R6), then mark the order as published.
8. **Complete** the message.

The functions themselves are thin: `ProcessOrder` only converts the message, calls `IOrderProcessor`, and settles the message based on the result. All decisions live in `OrderProcessor`, which has no Service Bus types and is unit-tested directly.

## 4. Design decisions

### Untrusted input vs trusted domain

The inbound message is modelled as `OrderMessage`, where every field is nullable because it comes from outside. `OrderValidator` either returns a fully populated, non-nullable `Order` or a list of errors. Code after validation can only work with `Order`, so the compiler prevents pricing an unvalidated order. Domain types are immutable `record`s; nullable reference types are on and warnings are treated as errors.

### Validation details

- SKU pattern `^[A-Z]{3}-[0-9]{4}\z` and currency `^[A-Z]{3}\z`. `[0-9]` instead of `\d` because `\d` also accepts non-ASCII digits; `\z` instead of `$` because `$` accepts a trailing newline (a test caught this).
- All errors are collected, not just the first, so whoever fixes the message sees everything at once.

### Pricing and totals

- Each distinct SKU is looked up once, at most 4 in parallel, so a 50-line order doesn't flood a rate-limited API.
- Line total = `round(quantity × unitPrice)`. Subtotal = sum of line totals. If subtotal is **over** 1,000.00, total = `round(subtotal × 0.9)`. Discount = `subtotal − total`, so the three figures always add up.
- Rounding: `decimal` throughout, `MidpointRounding.AwayFromZero` (half-up) to 2 decimal places. See [Assumptions](#5-assumptions).

### Retries and dead-lettering

Two layers, each doing what it is good at:

1. **In-process retry (seconds)**, Pricing API only. The HTTP client uses `Microsoft.Extensions.Http.Resilience`: 3 retries with exponential backoff and jitter, **honours `Retry-After`**, 5 s per attempt, 30 s in total (all configurable under `Pricing`). This absorbs short blips without redelivering the whole message, and stays well inside the 1-minute message lock.
2. **Service Bus redelivery (minutes).** If pricing still fails, a `TransientDependencyException` is thrown. `ProcessOrder` logs it and **rethrows** (nothing is swallowed). The host abandons the message, Service Bus redelivers it, and after `MaxDeliveryCount` (5) attempts Service Bus dead-letters it as `MaxDeliveryCountExceeded`. The final attempt is logged at Error.

Business failures (`MalformedMessage`, `ValidationFailed`, `UnknownSku`) are dead-lettered **immediately**, with `DeadLetterReason` and `DeadLetterErrorDescription` set. Retrying would not help.

Unexpected Pricing responses (400/401/403, or a body without a price) are neither "unknown SKU" nor known to be transient. They throw `PricingApiException` and take the redelivery path, so a configuration problem is not misreported as a business rejection. Failures to store or publish also take the redelivery path.

`AutoCompleteMessages = false`, so every message is settled explicitly: complete, dead-letter, or (by throwing) abandon.

### Idempotency and concurrency

| Situation | What happens |
|---|---|
| The same order arrives again after it was processed | The store already has it, published → message completed. No pricing call, no new record, no new event. |
| A crash between storing and publishing | On redelivery the order is found with no "published" marker → it is published, then marked. |
| Two instances process the same `orderId` at the same time | Both see "not stored" and both price it, but the insert is **create-if-absent** (Cosmos `CreateItemAsync` returns 409 on conflict; here `ConcurrentDictionary.TryAdd`). Exactly one wins and publishes; the other completes its message as a duplicate. A unit test forces this race deterministically. |
| An event is re-published after it was in fact sent | The event's `MessageId` is the `orderId` and the topic has **duplicate detection** on, so Service Bus drops the copy. |

So: one record is guaranteed by the conditional insert; one event is guaranteed by the checks above plus broker duplicate detection (as long as the retry happens inside the detection window). Downstream consumers should still be idempotent on `MessageId`, as is normal for at-least-once messaging.

### Publishing with a sender, not an output binding

The isolated-worker Service Bus output binding cannot set `MessageId`, which R6 requires. So the app publishes with a singleton `ServiceBusSender`. The event also carries `CorrelationId` (from the inbound message), `Subject = OrderAccepted` and `ContentType = application/json`.

### Status endpoint

`GET /api/orders/{orderId}`:

- **400** (ProblemDetails) if the id is not a non-empty GUID. The route deliberately has no `:guid` constraint, because that would turn a typo into a misleading 404.
- **404** (ProblemDetails) if no accepted order exists. The message points support to the DLQ, because rejected orders are not stored.
- **200** with `orderId`, `status`, customer, currency, lines (unit price and line total), `subtotal`, `discount`, `total`, `placedAtUtc`, `acceptedAtUtc`.

It uses `AuthorizationLevel.Function` (a function key in Azure; not enforced when running locally).

### Configuration and security

- **No secrets in the repo.** In Azure, Service Bus is reached with a **managed identity** (`ServiceBus__fullyQualifiedNamespace`) for both the trigger and the publisher, with least-privilege roles. The only connection string in the repo is the emulator's public, well-known local value.
- `local.settings.json` and `.env` are git-ignored; sample files are committed instead.
- Settings are strongly typed and **validated at startup**. For example, turning off the stub without a Pricing API URL fails immediately, not on the first order.
- Not implemented (out of scope): Entra ID auth to the real Pricing API, and APIM / Entra ID in front of the status endpoint instead of function keys.

### Observability

- Every log line in `ProcessOrder` carries **`MessageId`, `CorrelationId`, `DeliveryCount` and `OrderId`** as structured properties (log scopes). Key messages also include `OrderId` and `MessageId` in the text.
- Logging uses source-generated `[LoggerMessage]` methods with stable event ids:

| EventId | Level | Meaning |
|---|---|---|
| 3000 | Information | Message received |
| 1000 | Information | Order accepted, with totals |
| 1001 / 1002 | Information | Duplicate acknowledged / lost the race to another instance |
| 1003 | Warning | Stored-but-unpublished order re-published |
| 2000 | Warning | Pricing failed after in-process retries |
| 3100 | Warning | Message dead-lettered, with reason and description |
| 3200 | Warning | Attempt failed; Service Bus will redeliver |
| 3201 | Error | Final attempt failed; Service Bus will dead-letter |

- Application Insights is wired in. To follow one order at 2am:

```kusto
traces
| where customDimensions.OrderId == "3f2a6c1e-5b7d-4e8a-9c21-7d4e5f6a8b90"
| project timestamp, severityLevel, message, customDimensions.MessageId, customDimensions.DeliveryCount
| order by timestamp asc
```

### Libraries

| Package | Why |
|---|---|
| `Microsoft.Azure.Functions.Worker*` | Isolated worker (required). The ASP.NET Core integration gives `HttpRequest` / `IActionResult` and ProblemDetails. |
| `Azure.Messaging.ServiceBus` | Publishing with `MessageId` (see above). |
| `Azure.Identity` | `DefaultAzureCredential` for managed identity. |
| `Microsoft.Extensions.Http.Resilience` | Microsoft's standard Polly-based retry/timeout/circuit-breaker pipeline for `HttpClient`, including `Retry-After`. |
| `NUnit`, `Moq` | Test framework and mocks. The brief prefers xUnit; NUnit was my own preference and the tests would translate one-to-one. |
| `Microsoft.Extensions.TimeProvider.Testing` | Fake clock for deterministic timestamps in tests. |

Versions are pinned centrally in [`Directory.Packages.props`](Directory.Packages.props).

## 5. Assumptions

Where the brief was open, I assumed:

- **Rounding:** "always round up to 2 decimal places" means conventional half-up rounding (`AwayFromZero`), applied to each line and to the discounted total. Strict ceiling rounding would be a one-line change in `OrderPriceCalculator.RoundMoney`.
- **Discount threshold:** "over 1,000.00" means strictly greater than, measured on the subtotal. Exactly 1,000.00 gets no discount.
- **Currency of prices:** the Pricing API returns prices in the order's currency; no conversion.
- **Currency code:** must be 3 upper-case letters. It isn't checked against the ISO 4217 list, and `gbp` is rejected rather than corrected.
- **SKU:** upper-case only; `brk-0042` is rejected rather than corrected. The same SKU may appear on several lines.
- **orderId:** any GUID format is accepted and normalised; the all-zeros GUID is rejected.
- **placedAtUtc:** optional and not validated beyond being a valid date.
- **Rejected orders are not stored.** The DLQ is their record, and `GET` returns 404 for them.
- **Same orderId, different content:** the first one wins; later ones are treated as duplicates.
- **Inbound MessageId:** the web shop is assumed to set `MessageId = orderId` (the DevClient does). Nothing depends on it.
- **Order store:** in-memory, so data lives only while the function host runs and is not shared between instances. Production would use Cosmos DB with `orderId` as id and partition key.

## 6. Install prerequisites

| Tool | Needed for | Install |
|---|---|---|
| .NET 10 SDK (or newer) | Build and test | <https://dotnet.microsoft.com/download> |
| Azure Functions Core Tools v4 | Running the function app | `winget install Microsoft.Azure.FunctionsCoreTools` or `npm i -g azure-functions-core-tools@4` |
| Azurite | Storage the Functions host needs locally | `npm i -g azurite` (or the Azurite VS Code extension) |
| Docker Desktop | Service Bus emulator | <https://docs.docker.com/desktop/> (on Windows, with WSL 2) |

Only the .NET SDK is needed to build and run the tests. The other three are needed to run the app.

Check the installs:

```powershell
dotnet --version
func --version
azurite --version
docker --version
```

## 7. Build and test

From the repository root:

```powershell
dotnet build
dotnet test
```

The tests need no external services. There are 102 of them, covering:

| Area | What is tested |
|---|---|
| Validation | Every rule at and just past its limits (0/1/50/51 lines, quantity 0/1/1000/1001, many bad SKUs and currencies), and that all errors are reported together |
| Pricing | Discount threshold (1,000.00 vs 1,000.01), half-up rounding at the midpoint, totals always adding up |
| Order processing | Happy path; invalid order never calls Pricing; unknown SKU stores nothing; transient failure stores and publishes nothing; duplicates; crash between store and publish; two instances racing on the same order |
| HTTP pricing client | 200, 404, 408/429/5xx, timeouts, network errors, caller cancellation, bad responses, real retry pipeline honouring `Retry-After` |
| Functions | Message completed / dead-lettered / rethrown for each outcome; status endpoint 400 / 404 / 200 |
| Repository and publisher | Concurrent inserts have one winner; event has `MessageId = orderId` and camelCase JSON |

## 8. Run locally

Use four terminals, all starting in the repository root.

**Terminal 1 – Service Bus emulator** (first time: copy and edit `.env`)

```powershell
cd local/servicebus
Copy-Item .env.sample .env
notepad .env        # set ACCEPT_EULA=Y and a strong MSSQL_SA_PASSWORD, e.g. Local-Dev-Pa55!
docker compose up -d
```

Wait until it is healthy (the emulator waits for SQL Server, usually under a minute):

```powershell
curl http://localhost:5300/health
```

The queue `orders-inbound`, the topic `orders-accepted` and its subscription `support` are created from [`Config.json`](local/servicebus/Config.json).

**Terminal 2 – Azurite** (skip if it is already running, e.g. from VS Code)

```powershell
azurite --silent --location .azurite
```

**Terminal 3 – function app** (first time: copy the settings)

```powershell
cd src/OrderIntake.Functions
Copy-Item local.settings.sample.json local.settings.json
func start
```

You should see:

```
Functions:
        GetOrderStatus: [GET] http://localhost:7071/api/orders/{orderId}
        ProcessOrder: serviceBusTrigger
```

Leave this terminal visible: it shows the function's logs.

**Terminal 4** is for sending test orders; see the next section.

To stop everything: `Ctrl+C` in terminals 2 and 3, then `docker compose down` in `local/servicebus`. The emulator keeps no data between restarts, and the in-memory order store is cleared whenever `func` restarts.

## 9. Test the workflow end to end

In terminal 4, from the repository root:

```powershell
$dev = "tools/OrderIntake.DevClient"
```

The DevClient connects to the local emulator by default:

| Command | What it does |
|---|---|
| `dotnet run --project $dev -- send <file> [--new-id]` | Sends a JSON file to `orders-inbound`. `--new-id` gives it a fresh `orderId`, so you can resend a sample as a new order. |
| `dotnet run --project $dev -- peek-accepted` | Shows events on `orders-accepted` (via subscription `support`) |
| `dotnet run --project $dev -- peek-dlq` | Shows dead-lettered messages with their reason and description |

The local stub Pricing API knows these SKUs: `BRK-0042` 24.99, `FLT-0107` 7.45, `ENG-0001` 1249.00, `SPK-0300` 3.335, `WHL-0019` 89.50. Any SKU starting with `ERR-` simulates a Pricing API outage. Any other SKU is unknown (404).

Run the scenarios in order:

### Scenario 1 – a valid order is accepted

```powershell
dotnet run --project $dev -- send samples/valid-order.json
curl http://localhost:7071/api/orders/3f2a6c1e-5b7d-4e8a-9c21-7d4e5f6a8b90
dotnet run --project $dev -- peek-accepted
```

Expect:

- Function log: `Received order …`, then `Order 3f2a… accepted. Subtotal 124.48, discount 0, total 124.48 GBP`, then `Completed message …: Accepted`.
- `GET` returns **200** with `"status": "Accepted"`, lines `49.98` (2 × 24.99) and `74.50` (10 × 7.45), and `"total": 124.48`.
- One event on the topic with `MessageId: 3f2a6c1e-5b7d-4e8a-9c21-7d4e5f6a8b90` and `Subject: OrderAccepted`.

### Scenario 2 – a large order gets the discount

```powershell
dotnet run --project $dev -- send samples/discount-order.json
curl http://localhost:7071/api/orders/8b1d2f0a-6c3e-4f7b-9a12-1e2d3c4b5a69
```

Expect `subtotal` **1259.01** (1249.00 + 3 × 3.335 = 10.005 → 10.01), `discount` **125.90**, `total` **1133.11**.

### Scenario 3 – a duplicate does not create a second record or event

```powershell
dotnet run --project $dev -- send samples/valid-order.json
dotnet run --project $dev -- peek-accepted
```

Expect the log line `Order 3f2a… was already processed; acknowledging duplicate`, and still only **one** event for that order on the topic.

### Scenario 4 – an invalid order is dead-lettered with every reason

```powershell
dotnet run --project $dev -- send samples/invalid-order.json
dotnet run --project $dev -- peek-dlq
```

Expect a DLQ message with `DLQ reason: ValidationFailed`, and a description listing the bad orderId, empty customerId, bad currency, bad SKU and bad quantity. The function log shows a single delivery: it was not retried.

### Scenario 5 – an unknown SKU is dead-lettered

```powershell
dotnet run --project $dev -- send samples/unknown-sku-order.json
dotnet run --project $dev -- peek-dlq
curl http://localhost:7071/api/orders/c4e5f6a7-b8c9-4d0e-8f1a-2b3c4d5e6f70
```

Expect `DLQ reason: UnknownSku` naming `XYZ-0001`, and `GET` returning **404** (rejected orders are not stored).

### Scenario 6 – a message that isn't valid JSON is dead-lettered

```powershell
dotnet run --project $dev -- send samples/malformed-order.json
dotnet run --project $dev -- peek-dlq
```

Expect `DLQ reason: MalformedMessage`.

### Scenario 7 – a Pricing outage is retried, then dead-lettered by Service Bus

```powershell
dotnet run --project $dev -- send samples/transient-failure-order.json
```

Watch the function log: five attempts (`failed on delivery 1 of 5` … `4 of 5` as warnings, then `failed on final delivery 5 of 5` as an error). Then:

```powershell
dotnet run --project $dev -- peek-dlq
```

Expect `DLQ reason: MaxDeliveryCountExceeded`, set by Service Bus itself. Nothing is stored and nothing is published.

### Scenario 8 – the status endpoint handles bad input

```powershell
curl http://localhost:7071/api/orders/not-a-guid                            # 400, application/problem+json
curl http://localhost:7071/api/orders/11111111-1111-1111-1111-111111111111  # 404, application/problem+json
```

### What has been verified

- `dotnet build` (no warnings) and `dotnet test` (102 passing) on .NET SDK 11 targeting .NET 10.
- `func start` with Core Tools 4.17: the host starts and finds both functions; scenario 8 returns 400 and 404 as described.
- Scenarios 1–7 have **not** been run against the emulator, because Docker was not available on the development machine. Their behaviour is covered by the unit tests, and the emulator setup follows Microsoft's documentation.

## 10. Run against Azure

1. Create a Service Bus namespace (Standard tier or above, for topics) with:
   - queue `orders-inbound`: MaxDeliveryCount 5, lock duration 1 minute, dead-lettering on expiry;
   - topic `orders-accepted` with **duplicate detection on** (window e.g. 1 hour) and the subscriptions downstream systems need.
2. Give the function app a managed identity (or use your own account locally after `az login`) with the roles **Azure Service Bus Data Receiver** on the queue and **Azure Service Bus Data Sender** on the topic.
3. App settings (no connection strings or keys):

   ```
   ServiceBus__fullyQualifiedNamespace = <namespace>.servicebus.windows.net
   ServiceBus__credential              = managedidentity       # with a user-assigned identity, plus:
   ServiceBus__clientId                = <client id>
   ProcessOrder__MaxDeliveryCount      = 5                      # must match the queue
   Pricing__UseStub                    = false
   Pricing__BaseUrl                    = https://<pricing-api>/
   APPLICATIONINSIGHTS_CONNECTION_STRING = <from App Insights>
   ```

4. Replace `InMemoryOrderRepository` with a Cosmos DB implementation (not part of this solution).

## 11. With more time

- **Transactional outbox:** store the event inside the order document and publish from the Cosmos DB change feed. This removes the gap between storing and publishing and the reliance on the duplicate-detection window.
- **Real Cosmos DB repository:** `orderId` as id and partition key, `CreateItemAsync` (409) as the race guard, an ETag-guarded update for the "published" marker, managed identity; integration tests against the Cosmos emulator.
- **Backoff between redeliveries:** Service Bus redelivers an abandoned message immediately. I would schedule a delayed copy instead, so a longer outage isn't burned through in seconds.
- **Detect conflicting duplicates:** store a hash of the payload and dead-letter a different order that reuses an existing `orderId`, instead of quietly treating it as a duplicate.
- **Automated end-to-end tests** against the Service Bus emulator (e.g. Testcontainers), run in CI.
- **Operations:** a DLQ replay tool or runbook, and alerts on DLQ depth and on event 3201.
- **OpenTelemetry** traces and metrics (orders accepted, rejections per reason, Pricing latency).
- **Validation:** ISO 4217 currency list; reject `placedAtUtc` in the future.
- **Security:** Entra ID authentication to the Pricing API, and APIM or Entra ID in front of the status endpoint.
- Infrastructure as code (Bicep) and a CI pipeline.

## 12. How AI tools were used

This solution was built with an AI coding assistant (GitHub Copilot in agent mode in VS Code), working from the brief.

- **Decided by me, in conversation with the assistant before any code was written:** half-up rounding, two-layer retries, a real HTTP pricing client next to the stub, not storing rejected orders, NUnit + Moq, and the Service Bus emulator for local runs.
- **Done by the assistant:** drafted the implementation plan; wrote the projects, production code, tests, emulator configuration, DevClient, samples and this README; ran `dotnet build`, `dotnet test` and a local `func start` smoke test.

The assistant touched every file, so this section says so plainly rather than listing files.
