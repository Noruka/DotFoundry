#!/bin/sh
# Runs once, when the PostgreSQL volume is created. The image's superuser ($POSTGRES_USER) is only used here and from
# the container's own shell (docker exec ... psql -U postgres): the web host connects as "dotfoundry", which can create
# the environment databases and their roles but is not a superuser, so the per-environment roles hold
# (docs/security.md, "Environment isolation").
set -eu
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname postgres -v app_password="$POSTGRES_PASSWORD" -v superuser="$POSTGRES_USER" <<'SQL'
create role dotfoundry login nosuperuser createdb createrole password :'app_password';
create database dotfoundry owner dotfoundry;
revoke connect, temporary on database dotfoundry from public;
revoke connect, temporary on database postgres from public;
revoke connect on database template1 from public;
-- Without a password the superuser cannot sign in over the network, only through the container's local socket.
alter role :"superuser" password null;
SQL
