-- Warden's and the edge Switchboard's roles and databases inside the Warden stack's PostgreSQL. The
-- PepperX nodes use the database the container creates itself (POSTGRES_DB, pepperx).
-- Runs once, on a fresh volume (docker-entrypoint-initdb.d). On an existing volume, run it by hand:
--   docker exec -i pepperx-warden-postgres psql -U pepperx -d pepperx < warden/postgres-init/10-warden.sql
CREATE ROLE warden WITH LOGIN PASSWORD 'warden';
CREATE DATABASE warden OWNER warden;

CREATE ROLE edge WITH LOGIN PASSWORD 'edge';
CREATE DATABASE edge OWNER edge;
