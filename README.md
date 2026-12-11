# Intropy Business Incident Service

A service for ingesting, deduplicating, and distributing business incident events, with a .NET client library for producing incidents from your applications.

This repository contains:

- **`client/`** — `Intropy.BusinessIncidentService.Client` NuGet package for triggering and resolving incidents via Dapr service invocation.
- **`service/`** — The ASP.NET Core service that receives CloudEvents, persists incidents to PostgreSQL, and passes them on to the install's one subscriber (see [Who receives the incidents](#who-receives-the-incidents)).
- **`charts/`** — Helm chart for deploying the service.
- **`migrations/`** — Database migrations applied at startup.
- **`local/`** — Docker Compose stack for running the service locally.
- **`api/openapi.yaml`** — OpenAPI specification for the service.

## Client usage

Install:

```bash
dotnet add package Intropy.BusinessIncidentService.Client
```

Register with DI:

```csharp
services.AddBusinessIncidentServiceClient(options =>
{
    options.AppId = "business-incident-service"; // default
});
```

Or bind from configuration:

```json
{
  "BusinessIncidentService": {
    "AppId": "custom-app-id-business-incident-service"
  }
}
```

```csharp
services.AddBusinessIncidentServiceClient(Configuration);
```

Trigger and resolve incidents:

```csharp
public class MyService(BusinessIncidentServiceClient client)
{
    public Task TriggerIncident() =>
        client.Trigger(
            source: new Uri("urn:maxbo:order-importer"),
            subject: "order-processing",
            id: "order-88231",
            data: new BusinessIncidentData
            {
                Description = "Order 88231 was rejected by Dynamics 365: unknown item 4711.",
                Context = new() { ["OrderNo"] = "88231", ["ItemNo"] = "4711" }
            },
            batchId: "run-2026-11-22T14:00");

    public Task ResolveIncident() =>
        client.Resolve(
            source: new Uri("urn:maxbo:order-importer"),
            subject: "order-processing",
            id: "order-88231",
            batchId: "run-2026-11-22T14:00");
}
```

### What to send

- **`source`** is `urn:<customer>:<component>`: the customer's key and the component that
  failed. Both are kept, since component names repeat across customers. An incident is
  identified by customer, component and `id`, so the same `id` again while it is open is a
  retry, and again after it was resolved, a new incident that recurs the previous one.
- **`subject`** names the kind of failure, the same way every time (`order-processing`,
  `invoice-booking`), not the individual item, so the subscriber can group incidents on it.
- **`batchId`** is the same for every incident of one run (`run-2026-11-22T14:00`). A
  subscriber can then treat a batch gone wrong as one case, not thousands (Pharos makes it one
  issue and one message to the customer). Leave it `null` only when there is no run.
- **`data.context`** holds key/value facts about the failure (`OrderNo`), passed on as they
  are. Pharos looks up the keys that match the integration's message keys in Sluicio.

### API surface

**Events**

- `Trigger(source, subject, id, data, batchId)` — Trigger a new business incident.
- `Resolve(source, subject, id, batchId)` — Auto-resolve an incident.

**Queries**

- `GetById(Guid id)` — Get a single incident (`null` if not found).
- `List(IncidentFilter? filter)` — List with optional filtering and pagination.
- `GetEvents(Guid id)` — Event history for an incident.
- `ResolveManual(Guid id)` — Manually resolve an incident (`false` if not found).

### Requirements

- .NET 10.0 or later
- Dapr runtime with sidecar configured
- Access to the Business Incident Service via Dapr service invocation

## Running the service locally

```bash
docker compose -f local/compose.yaml up --build
```

This starts the service, Dapr sidecar, RabbitMQ, PostgreSQL, migrations, and an `otel-lgtm` stack on `localhost:3000`.

The default Postgres connection string in `service/src/appsettings.json` uses `Password=password` for local development only. Override `ConnectionStrings__Postgres` in production deployments.

## Who receives the incidents

An install has **one subscriber**, chosen with `Subscriber:Type` (`subscriber` in the chart).
Only that one is fed, so nothing piles up in a queue nobody reads.

| `subscriber` | Who | How |
| ------------ | --- | --- |
| `notifications` (default) | An integration that passes incidents on, to a ticket system such as Jira. | Thin CloudEvents on the Dapr notification queue (`dapr.notificationPubSub`), with the incident ID as subject; the integration reads the incident from the query API. |
| `webhook` | [Pharos](https://github.com/integrio-intropy/intropy-pharos), for customers who buy ops from us. | The [webhook](#the-webhook) below, with the whole incident in every delivery. |

Each event is queued for the subscriber in the transaction that records it (`outbox_event`),
and a Dapr cron sends what is queued: `/outbox/process` every 30 s for the queue,
`/outbox/webhook` every 10 s for the webhook.

| Setting | Chart value | |
| ------- | ----------- | - |
| `Subscriber__Type` | `subscriber` | `notifications` or `webhook`. |
| `DaprComponentsConfig__NotificationPubSubName`, `__NotificationTopicName` | `dapr.notificationPubSub` | Required for `notifications`. |
| `Subscriber__Webhook__Url` | `webhook.url` | Required for `webhook`. |
| `Subscriber__Webhook__Secret` | `webhook.existingSecret` or `webhook.secret` | Required for `webhook`. In Pharos it is `SD_BUSINESS_INCIDENTS_SECRET`. |
| | `webhook.schedule` | How often queued deliveries are sent, `@every 10s`. |

## The webhook

Every lifecycle event is posted to the subscriber's URL, signed:

```
POST <webhook.url>
Content-Type: application/json
webhook-id: <unique per delivery; every attempt of the same delivery reuses it>
webhook-timestamp: <unix seconds>
webhook-signature: v1,<base64 HMAC-SHA256 over "<webhook-id>.<webhook-timestamp>.<body>">
```

The signature is [Standard Webhooks](https://www.standardwebhooks.com/), keyed with the
shared secret's own UTF-8 bytes.

```json
{
  "type": "triggered",
  "occurredAt": "2026-11-22T14:05:00+00:00",
  "incident": {
    "id": "0b7d6c1e-4f9a-4e43-9f3c-2a0c6f6f5d11",
    "previousId": null,
    "customer": "maxbo",
    "component": "order-importer",
    "ceId": "order-88231",
    "subject": "order-processing",
    "description": "Order 88231 was rejected by Dynamics 365: unknown item 4711.",
    "context": { "OrderNo": "88231", "ItemNo": "4711" },
    "batchId": "run-2026-11-22T14:00",
    "status": "open",
    "retryCount": 0,
    "triggeredAt": "2026-11-22T14:05:00+00:00",
    "lastRetriedAt": null,
    "resolvedAt": null,
    "resolvedBy": null
  }
}
```

| Field | Meaning |
| ----- | ------- |
| `type` | `triggered`; `retried` (the same failure again while open); `resolved` (automatically or manually, told apart by `resolvedBy`: `auto`, `manual`); `recurred` (again after it was resolved: a new incident naming the previous one in `previousId`). |
| `occurredAt` | When the event happened. |
| `incident` | The incident as it stood after the event, never read again at sending, so a late delivery still says what happened then. `customer` and `component` are the parts of the source `urn:<customer>:<component>`. |

What the service does with the answer:

| Answer | |
| ------ | - |
| `2xx` | Delivered. |
| `400`, `401` | Refused for good, never tried again (`failed_at`, `last_error` on the outbox row, and an error in the log): the body, or the secret and the clock. |
| Anything else, or no answer | Tried again with the same `webhook-id`, after 30 s, doubling to an hour, 10 attempts in all (about three hours). |

Each run of the cron sends while there is work, up to 20 s, 8 at a time, so a batch gone wrong
(tens of thousands at once) goes out in a run or a few. Deliveries can arrive out of order and
more than once: order by `occurredAt`, and keep a `webhook-id` once.

Locally, start a Pharos desk with `SD_BUSINESS_INCIDENTS_SECRET=local-development-business-incidents task dev`,
then this stack with
`SUBSCRIBER=webhook WEBHOOK_URL=http://host.docker.internal:8070/webhooks/business-incidents`.

## License

[MIT](LICENSE)
