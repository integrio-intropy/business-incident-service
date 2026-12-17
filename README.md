# Intropy Business Incident Service

A service for ingesting, deduplicating, and distributing business incident events, with a .NET client library for producing incidents from your applications.

This repository contains:

- **`client/`** — `Intropy.BusinessIncidentService.Client` NuGet package for triggering and resolving incidents via Dapr service invocation.
- **`service/`** — The ASP.NET Core service that receives CloudEvents, persists incidents to PostgreSQL, and passes them on to the install's one subscriber (see [Who receives the incidents](#who-receives-the-incidents)).
- **`charts/`** — Helm chart for deploying the service.
- **`migrations/`** — Database migrations, applied by the migrate image as an init container before the service starts.
- **`local/`** — Docker Compose stack for running the service locally.
- **`api/openapi.yaml`** — OpenAPI specification for the service.
- **`.github/`** — CI, release and auto-release workflows, and the shared CVE scan.
- **`renovate.json`** — Renovate configuration for dependency updates.
- **`AGENTS.md`** — Guide for coding agents (`CLAUDE.md` points to it).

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
            source: new Uri("urn:entrovia:order-importer"),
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
            source: new Uri("urn:entrovia:order-importer"),
            subject: "order-processing",
            id: "order-88231",
            batchId: "run-2026-11-22T14:00");
}
```

### What to send

- **`source`** is `urn:<organization>:<component>`: the organization's key and the component that
  failed. Only the component is kept: an install serves one organization, and the subscriber knows
  which from its own setup. An incident is identified by component and `id`, so the same `id`
  again while it is open is a retry, and again after it was resolved, a new incident that
  recurs the previous one.
- **`subject`** names the kind of failure, the same way every time (`order-processing`,
  `invoice-booking`), not the individual item, so the subscriber can group incidents on it.
- **`batchId`** is the same for every incident of one run (`run-2026-11-22T14:00`). A
  subscriber can then treat a batch gone wrong as one case, not thousands. Leave it `null`
  only when there is no run.
- **`data.context`** holds key/value facts about the failure (`OrderNo`), passed on as they
  are.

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
| `webhook` | An incident management system that takes webhooks, such as a service desk. | The [webhook](#the-webhook) below, with the whole incident in every delivery. |

Each event is queued in the transaction that records it (`outbox_event`), with the incident as
it stood after the event, and a Dapr cron (`/outbox/process`, every 10 s) sends what is queued
to the subscriber, whichever it is. An incident's events go out one at a time, in the order
they happened: an event waits while an older one of the same incident is still being sent or
waiting to be tried again. Events that can't be delivered are tried again after 30 s, doubling
to an hour, 10 attempts in all (about three hours), and then given up (the outbox row's
`attempt_count` is 10, and the reason is in the log); the incident's later events go on.

After a switch of subscriber, what is still queued goes to the new one.

| Setting | Chart value | |
| ------- | ----------- | - |
| `Subscriber__Type` | `subscriber` | `notifications` or `webhook`. |
| `DaprComponentsConfig__NotificationPubSubName`, `__NotificationTopicName` | `dapr.notificationPubSub` | Required for `notifications`. |
| `Subscriber__Webhook__Url` | `webhook.url` | Required for `webhook`. The organization's own address at the subscriber. |
| `Subscriber__Webhook__Secret` | `webhook.existingSecret` or `webhook.secret` | Required for `webhook`. The organization's own secret at the subscriber. |
| | `outbox.schedule` | How often the outbox is sent, `@every 10s`. |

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
secret's own UTF-8 bytes.

The body doesn't say whose incident it is. An install serves one organization, and is given
that organization's own URL and secret: the URL says whose incidents they are, and the
signature proves it, since no other install has the secret.

```json
{
  "type": "triggered",
  "occurredAt": "2026-11-22T14:05:00+00:00",
  "incident": {
    "id": "0b7d6c1e-4f9a-4e43-9f3c-2a0c6f6f5d11",
    "previousId": null,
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
| `incident` | The incident as it stood after the event, never read again at sending, so a late delivery still says what happened then (except for events queued before the service kept it with them: those carry the incident as it is when sent). `component` is the last part of the source `urn:<organization>:<component>`. |

What the service does with the answer:

| Answer | |
| ------ | - |
| `2xx` | Delivered. |
| `400` | Refused for good, never tried again (the outbox row's `attempt_count` is set to 10, and the reason is in the log): the subscriber can't read the body. |
| Anything else, or no answer (`401` too: a wrong URL, secret or clock can be put right) | Tried again with the same `webhook-id`, after 30 s, doubling to an hour, 10 attempts in all (about three hours), then given up. |

Each run of the cron sends while there is work, up to 20 s, 8 at a time, so a batch gone wrong
(tens of thousands at once) goes out in a run or a few. The 8 are always different incidents:
one incident's deliveries arrive in order, each only after the one before was answered with a
`2xx` or given up. A delivery can still arrive more than once (a timeout after the subscriber
kept it): keep a `webhook-id` once.

Locally, start a receiver on the host, then this stack with
`SUBSCRIBER=webhook WEBHOOK_URL=http://host.docker.internal:<port>/<path> WEBHOOK_SECRET=<secret>`.

## Dependency updates

[Renovate](https://docs.renovatebot.com) (the Mend-hosted app) keeps dependencies up to date. The configuration is in [`renovate.json`](renovate.json).

- It runs on Monday mornings (Europe/Stockholm) and only targets `main`.
- It updates NuGet packages, the base images of both images, the `golang-migrate` version in `migrations/Dockerfile` and GitHub Actions. Images and actions are pinned by digest. It does not touch `local/`, `service/Dockerfile.debug` or Trivy.
- It stays on .NET 10 (LTS).
- A new version must be at least 3 days old. Our own `Intropy.*` packages, base images and security fixes do not wait.
- Security fixes skip the schedule, come as one `vulnerable dependencies` PR and get the `security` label.

Updates are grouped. The commit type says whether the update ships, not how big it is: a new dependency version is a fix for us, not a feature. So every update that ships is `fix(deps)`.

| Group | Patch and digest | Minor | Major |
|---|---|---|---|
| Service (`service/src/`) | `fix(deps)`, automerged | `fix(deps)`, review | `fix(deps)`, review |
| Client (`client/src/`) | `fix(deps)`, automerged | `fix(deps)`, review | `fix(deps)!`, review |
| Base images (`service/Dockerfile`) | `fix(deps)`, automerged | `fix(deps)`, review | `fix(deps)`, review |
| Migrate image (`migrations/Dockerfile`: Go, `golang-migrate`, Alpine) | `fix(deps)`, automerged | `fix(deps)`, review | `fix(deps)`, review |
| Security fixes (any package) | `fix(deps)`, review | `fix(deps)`, review | `fix(deps)`, review |
| Test dependencies | `chore(deps)`, automerged | `chore(deps)`, automerged | `chore(deps)`, review |
| GitHub Actions | `ci(deps)`, automerged | `ci(deps)`, automerged | `ci(deps)`, review |

Major updates get a PR only after someone ticks them in the Dependency Dashboard issue. Automerge waits for the required checks on `main`.

A major update of a client dependency is `fix(deps)!`: apps that use the client get that new major too, so it is a breaking change for them. It is not released automatically. An admin releases a new major version.

Keep the PR title when you merge a Renovate PR. The [automatic patch release](#automatic-patch-releases) reads it. If a Renovate PR needs a code change, push it to the PR branch. The release then waits for an admin, see below.

## Releasing

A release starts when a version tag is pushed. Admins push tags by hand. The auto-release workflow pushes patch tags for Renovate updates, see [Automatic patch releases](#automatic-patch-releases).

To release by hand (admins only):

```bash
git checkout main && git pull
git tag v1.2.3
git push origin v1.2.3
```

| Tag | Use for | Allowed from |
|---|---|---|
| `vX.Y.Z` | Final release | A commit on `main` |
| `vX.Y.Z-rc.N` | Release candidate (pre-release) | Any branch |

The release workflow runs these steps in order. Each step runs only if the one before it passed:

1. **Validate** the tag format. A final release must be on `main`.
2. **Test** and pack the NuGet package.
3. **Build and scan** both images. The release stops here if either image has a fixable HIGH or CRITICAL CVE. See [Vulnerability scanning](#vulnerability-scanning).
4. **Push both images**, tagged with the version. Final releases also move `latest`.
   - `harbor.intropy.io/platform/business-incident-service`
   - `harbor.intropy.io/platform/business-incident-service-migrate`
5. **Push the Helm chart** to `oci://harbor.intropy.io/platform-charts`. The chart uses the version for both images, so both must be pushed first.
6. **Push the NuGet package** to nuget.org.
7. **Create the GitHub release** with generated release notes. Release candidates are marked as pre-releases. A final release also closes the open `release-needed` issue.

Nothing is published until both scans have passed. The images pushed in step 4 are the images scanned in step 3.

Do not use "Publish release" in the GitHub UI. It does not start a release, and the workflow fails if a GitHub release for the tag already exists.

### When a release fails

If the release stops before step 4, nothing has been published. Only the tag exists. Fix the problem, then either:

- release the next patch version (for example `v1.2.4`), or
- delete the tag and push it again on the fixed commit (admins only):

  ```bash
  git push --delete origin v1.2.3
  git tag -d v1.2.3
  git tag v1.2.3 <fixed-commit>
  git push origin v1.2.3
  ```

If it stops after step 4, some packages were already published. Release the next patch version instead of reusing the tag.

### Automatic patch releases

The auto-release workflow runs every Monday at 09:00 UTC, after Renovate's automerges. It looks at every commit on `main` since the last stable tag (`vX.Y.Z`; release candidates do not count).

Renovate's updates are released automatically. Our own changes are not: an admin releases them by hand. A Renovate update counts as verified once it is on `main`: patches passed CI and were automerged, and minor, major and security updates were also reviewed by the person who merged them.

| Commits since the last release | Result |
|---|---|
| All by Renovate, at least one `fix(deps)` | Tags the next patch version. The release workflow does the rest. |
| All by Renovate, only `chore(deps)` and `ci(deps)` | Nothing. Nothing that ships has changed. |
| At least one of our own commits, a `fix(deps)!` client major, or a Renovate PR that someone pushed a change to | Nothing is tagged. If Renovate updates that ship are waiting, it opens a `release-needed` issue (or updates the open one) and assigns the people in `RELEASE_ASSIGNEES`. An admin releases by hand. |

A commit counts as Renovate's when its author is `renovate[bot]`, its type is `fix(deps)`, `chore(deps)` or `ci(deps)`, and it has no `Co-authored-by` line for a person. When a person pushes to a Renovate PR, GitHub adds that line on squash merge. Pressing **Update branch** on a Renovate PR adds it too. Let Renovate rebase its own PRs instead.

The job summary of each run lists the commits and the decision. To check by hand, run the workflow from the Actions tab. It runs as a dry run unless you untick **dry-run**.

The workflow needs:

| Name | Kind | Value |
|---|---|---|
| `RELEASE_APP_CLIENT_ID` | Variable | Client ID of the release GitHub App |
| `RELEASE_APP_PRIVATE_KEY` | Secret in the `release` environment | Private key of the release GitHub App |
| `RELEASE_ASSIGNEES` | Variable (optional) | Comma-separated GitHub user names to assign to the `release-needed` issue, for example `alice,bob` |
| `BOT_AUTHORS` | Variable (optional) | Extended regex of bot author names. Default `renovate\[bot\]`. |

The `release` environment only allows the `main` branch and `v*` tags. A workflow on any other branch cannot read its secrets.

The release app has only **Contents: write** and is a bypass actor on the `tags` ruleset. Tags pushed with the workflow's own `GITHUB_TOKEN` would not start the release workflow.

## Vulnerability scanning

Every pull request, every push to `main` and every release scans both images with [Trivy](https://trivy.dev). The scan covers the base image, OS packages, .NET libraries and the Go `migrate` binary, including indirect dependencies.

- **Blocks:** any HIGH or CRITICAL CVE that has a fix. On a pull request the check fails. On a release, nothing is published.
- **Does not block:** CVEs with no fix, and lower severities.
- **Also blocks:** a scan that cannot run, for example when the vulnerability database download fails. Re-run the job.

Results show up in the job summary of each workflow run, and under **Security → Code scanning** in GitHub (categories `trivy-service` and `trivy-migrate`).

The migrate image builds `migrate` from source with only the Postgres driver, because the official `migrate/migrate` image includes every database driver and their CVEs.

### Skipping a CVE

If a CVE cannot be fixed right away (for example, there is no fixed base image yet), add it to the ignore file of the image it was found in: `service/.trivyignore.yaml` or `migrations/.trivyignore.yaml`.

```yaml
vulnerabilities:
  - id: CVE-2026-12345
    statement: No fixed base image yet. Tracked in INTROPY-123.
    expired_at: 2027-01-31
```

- `statement` says why we skip it and where the fix is tracked.
- `expired_at` is at most 45 days ahead. After that date the CVE blocks again.
- The entry is reviewed like any other change.

## License

[MIT](LICENSE)
