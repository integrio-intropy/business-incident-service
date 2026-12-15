# business-incident-service: agent guide

An ASP.NET Core service (.NET 10) that ingests, deduplicates and distributes business incident events. It runs with Dapr, stores incidents in PostgreSQL, and ships a .NET client library. See [README.md](README.md) for how it works.

## Repository layout

- `service/src/`: the service
- `service/test/`: service unit tests
- `client/src/`: the `Intropy.BusinessIncidentService.Client` NuGet package
- `client/test/`: client unit tests
- `migrations/`: the migrate image. It holds the SQL migrations (`scripts/`), `entrypoint.sh` and its own Dockerfile.
- `charts/business-incident-service/`: Helm chart. It runs the migrate image as an init container.
- `api/openapi.yaml`: OpenAPI spec
- `local/`: `docker compose` setup for local development
- `.github/workflows/`: CI (`ci.yml`) and release (`release.yml`)
- `.github/actions/trivy-scan/`: the CVE scan, shared by CI and release
- `service/.trivyignore.yaml`, `migrations/.trivyignore.yaml`: CVEs the scan skips for now, one file per image

## Commands

```bash
dotnet build                                     # build everything
dotnet test                                      # run all unit tests
docker compose -f local/compose.yaml up --build  # run locally with Dapr, Postgres and RabbitMQ
helm lint charts/business-incident-service       # lint the chart
docker build -f service/Dockerfile .             # build the service image
docker build migrations                          # build the migrate image
```

## Conventions

- Commits use Conventional Commits, usually with a scope, for example `feat(service): ...`, `fix(client): ...`, `fix(helm): ...`, `fix(migrations): ...`, `ci: ...`, `docs: ...`.
- Do not change the versions in `charts/business-incident-service/Chart.yaml`. The release workflow sets both from the tag.
- Migrations are numbered `golang-migrate` files in `migrations/scripts/` (`NNNNNN_name.up.sql` and `.down.sql`). Never edit a migration that has been released. Add a new one.

## The migrate image

`migrations/Dockerfile` builds `migrate` from source, with only the Postgres driver (`postgres://`, `postgresql://`) and the file source. Production uses `postgresql://`.

- Do not switch back to the official `migrate/migrate` image. It includes every database driver, and their dependencies carry CVEs that block the release.
- If you need another driver, add its build tag and check that the CVE scan still passes.
- `entrypoint.sh` reads `DATABASE_URL`. On AKS with `USE_AZURE_AUTH=true`, it fetches a token through workload identity and appends it to the URL as `password=`.

## Releases

Only admins release, by pushing a version tag. **Agents never create, push or delete tags, and never create GitHub releases.** See [Releasing](README.md#releasing) for the process.

The release workflow creates the GitHub release itself as its last step. Using "Publish release" in the GitHub UI does not start a release.

## CVE scan

Every PR and every release scans both images with Trivy. The scan fails on any HIGH or CRITICAL CVE that has a fix. A failed scan blocks the release. See [Vulnerability scanning](README.md#vulnerability-scanning).

When the scan fails:

1. Fix the CVE if you can. Usually that means updating a package version, or rebuilding so the build picks up a newer base image.
2. If it cannot be fixed right away, add an entry to the image's ignore file (`service/.trivyignore.yaml` or `migrations/.trivyignore.yaml`). The entry needs a `statement` (why, and where the fix is tracked) and an `expired_at` date at most 45 days ahead. Never add an entry without an expiry date. A maintainer must approve it in review.

When you change the scan, change it in `.github/actions/trivy-scan/action.yml`, so CI and release stay the same. The same action is also used in idempotency-service, so keep the two copies in sync. Trivy is pinned by version and checksum. Do not replace it with `aquasecurity/trivy-action` or `setup-trivy`, and pin any new third-party action by commit SHA.
