#!/bin/bash
# Runs once, when the volume of the database is empty. Creates the account of the application, which owns only its own
# database and is no administrator. As the last step the administrator loses the password, so that nobody can sign in
# with this account over the network.
set -euo pipefail

psql --no-psqlrc --set ON_ERROR_STOP=1 --username postgres --dbname postgres \
  --set app_password="$POSTGRES_PASSWORD" <<'SQL'
CREATE ROLE order_app LOGIN PASSWORD :'app_password'
  NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
CREATE DATABASE order_processing OWNER order_app;
REVOKE ALL ON DATABASE order_processing FROM PUBLIC;
ALTER ROLE postgres PASSWORD NULL;
SQL
