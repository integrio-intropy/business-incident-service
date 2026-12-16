# renovate: datasource=github-releases depName=golang-migrate/migrate
ARG GOLANG_MIGRATE_VERSION=v4.20.1

# migrate is built from source with only the Postgres driver (postgres://,
# postgresql://) and the file source. The official migrate/migrate image
# includes every driver, and their dependencies carry CVEs we do not use.
FROM golang:1.27.5-alpine AS migrate
ARG GOLANG_MIGRATE_VERSION
RUN CGO_ENABLED=0 go install -trimpath \
      -ldflags="-s -w -X main.Version=${GOLANG_MIGRATE_VERSION#v}" \
      -tags postgres \
      github.com/golang-migrate/migrate/v4/cmd/migrate@${GOLANG_MIGRATE_VERSION}

FROM alpine:3.24.4

# apk upgrade picks up security fixes released after the alpine image was built.
RUN apk upgrade --no-cache && apk add --no-cache wget

COPY --from=migrate /go/bin/migrate /usr/local/bin/migrate
COPY scripts /migrations
COPY entrypoint.sh /entrypoint.sh

USER 1000

ENTRYPOINT ["/entrypoint.sh"]
