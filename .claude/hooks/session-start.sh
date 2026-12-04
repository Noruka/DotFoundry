#!/usr/bin/env bash
# Prepares a Claude Code cloud session: .NET 10 SDK and a local PostgreSQL for the tests.
# Does nothing outside the cloud.
set -euo pipefail
[ "${CLAUDE_CODE_REMOTE:-}" = "true" ] || exit 0

if ! command -v dotnet >/dev/null 2>&1; then
  if ! apt-cache policy dotnet-sdk-10.0 2>/dev/null | grep -q Candidate; then
    curl -sSL https://packages.microsoft.com/config/ubuntu/24.04/packages-microsoft-prod.deb -o /tmp/msprod.deb && dpkg -i /tmp/msprod.deb >/dev/null
  fi
  apt-get update -qq && apt-get install -y -qq dotnet-sdk-10.0 >/dev/null
fi

cd "$CLAUDE_PROJECT_DIR"
# The AppHost fails to restore in the container (Aspire vulnerability warnings as errors); do not let that stop PostgreSQL.
dotnet restore DotFoundry.slnx >/dev/null || true

# Local PostgreSQL for DOTFOUNDRY_TEST_PG (tests create and drop their own databases).
PG_BIN=$(ls -d /usr/lib/postgresql/*/bin 2>/dev/null | sort -V | tail -1)
PG_DATA=/tmp/dotfoundry-pg
if [ -n "$PG_BIN" ] && [ -x "$PG_BIN/initdb" ]; then
  id postgres >/dev/null 2>&1 || useradd -m postgres
  if [ ! -d "$PG_DATA" ]; then
    mkdir -p "$PG_DATA" && chown postgres "$PG_DATA"
    su postgres -c "$PG_BIN/initdb -D $PG_DATA -U postgres --auth=trust" >/dev/null
  fi
  su postgres -c "$PG_BIN/pg_ctl -D $PG_DATA -o '-p 5432 -k /tmp' -l /tmp/dotfoundry-pg.log status" >/dev/null 2>&1 \
    || su postgres -c "$PG_BIN/pg_ctl -D $PG_DATA -o '-p 5432 -k /tmp' -l /tmp/dotfoundry-pg.log start" >/dev/null || echo 'PostgreSQL did not start (is port 5432 in use?)' >&2
  if [ -n "${CLAUDE_ENV_FILE:-}" ]; then
    echo 'export DOTFOUNDRY_TEST_PG="Host=localhost;Username=postgres;Password=postgres"' >> "$CLAUDE_ENV_FILE"
  fi
fi
