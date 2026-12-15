# Intropy Business Incident Service

A service for ingesting, deduplicating, and distributing business incident events, with a .NET client library for producing incidents from your applications.

This repository contains:

- **`client/`** — `Intropy.BusinessIncidentService.Client` NuGet package for triggering and resolving incidents via Dapr service invocation.
- **`service/`** — The ASP.NET Core service that receives CloudEvents, persists incidents to PostgreSQL, and republishes them.
- **`charts/`** — Helm chart for deploying the service.
- **`migrations/`** — Database migrations, applied by the migrate image as an init container before the service starts.
- **`local/`** — Docker Compose stack for running the service locally.
- **`api/openapi.yaml`** — OpenAPI specification for the service.
- **`.github/`** — CI and release workflows, and the shared CVE scan.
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
            source: new Uri("urn:myservice"),
            subject: "order-processing",
            id: "unique-event-id",
            data: new BusinessIncidentData { Description = "Payment failed" },
            batchId: null);

    public Task ResolveIncident() =>
        client.Resolve(
            source: new Uri("urn:myservice"),
            subject: "order-processing",
            id: "unique-event-id",
            batchId: null);
}
```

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

## Releasing

Only admins can release. A release starts when an admin pushes a version tag:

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
7. **Create the GitHub release** with generated release notes. Release candidates are marked as pre-releases.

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
