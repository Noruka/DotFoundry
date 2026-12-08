-- Moves an instance created before the non-superuser setup (docker-compose.yml with POSTGRES_USER=dotfoundry, which made
-- the web host's user the cluster's superuser) to an application user without superuser rights.
--
-- Run it once, after deploying a version with per-environment database roles (the host must have started once so every
-- environment database already has its role), from the server:
--
--   docker exec -i <postgres container> sh -c 'psql -U dotfoundry -d dotfoundry -v app_password="$POSTGRES_PASSWORD"' < deploy/postgres/move-to-app-user.sql
--
-- then set DOTFOUNDRY_DB_USER=dotfoundry_app on the web service and redeploy (docs/deployment.md, "Database user").
-- The old superuser keeps its name but loses its password: it can only sign in from inside the container.
\set ON_ERROR_STOP on

create role dotfoundry_app login nosuperuser createdb createrole password :'app_password';

-- The control plane database and everything in it.
alter database dotfoundry owner to dotfoundry_app;
revoke connect, temporary on database dotfoundry from public;

do $own$
declare
  target name := 'dotfoundry_app';
  old_oid oid := (select oid from pg_roles where rolname = session_user);
  r record;
begin
  for r in select n.nspname from pg_namespace n
           where n.nspname not like 'pg\_%' and n.nspname <> 'information_schema' and n.nspowner = old_oid
             and not exists (select 1 from pg_depend d where d.classid = 'pg_namespace'::regclass and d.objid = n.oid and d.deptype = 'e')
  loop execute format('alter schema %I owner to %I', r.nspname, target); end loop;

  for r in select n.nspname, c.relname, c.relkind from pg_class c join pg_namespace n on n.oid = c.relnamespace
           where n.nspname not like 'pg\_%' and n.nspname <> 'information_schema' and c.relkind in ('r', 'p', 'v', 'm', 'f') and c.relowner = old_oid
             and not exists (select 1 from pg_depend d where d.classid = 'pg_class'::regclass and d.objid = c.oid and d.deptype = 'e')
  loop
    execute format('alter %s %I.%I owner to %I',
      case r.relkind when 'v' then 'view' when 'm' then 'materialized view' when 'f' then 'foreign table' else 'table' end,
      r.nspname, r.relname, target);
  end loop;

  for r in select n.nspname, c.relname from pg_class c join pg_namespace n on n.oid = c.relnamespace
           where n.nspname not like 'pg\_%' and n.nspname <> 'information_schema' and c.relkind = 'S' and c.relowner = old_oid
             and not exists (select 1 from pg_depend d where d.classid = 'pg_class'::regclass and d.objid = c.oid and d.deptype in ('a', 'i', 'e'))
  loop execute format('alter sequence %I.%I owner to %I', r.nspname, r.relname, target); end loop;

  for r in select p.oid::regprocedure as routine from pg_proc p join pg_namespace n on n.oid = p.pronamespace
           where n.nspname not like 'pg\_%' and n.nspname <> 'information_schema' and p.prokind in ('f', 'p') and p.proowner = old_oid
             and not exists (select 1 from pg_depend d where d.classid = 'pg_proc'::regclass and d.objid = p.oid and d.deptype = 'e')
  loop execute format('alter routine %s owner to %I', r.routine, target); end loop;

  for r in select t.oid::regtype as type from pg_type t join pg_namespace n on n.oid = t.typnamespace
           where n.nspname not like 'pg\_%' and n.nspname <> 'information_schema' and t.typowner = old_oid
             and (t.typtype in ('e', 'd', 'r') or (t.typtype = 'c' and exists (select 1 from pg_class c where c.oid = t.typrelid and c.relkind = 'c')))
             and not exists (select 1 from pg_depend d where d.classid = 'pg_type'::regclass and d.objid = t.oid and d.deptype = 'e')
  loop execute format('alter type %s owner to %I', r.type, target); end loop;

  -- Other databases the old user still owns (backups, trash): the platform drops them later.
  for r in select datname from pg_database where datdba = old_oid and datname not in ('postgres', 'template0', 'template1')
  loop execute format('alter database %I owner to %I', r.datname, target); end loop;

  -- Every environment role, so the platform can administer, copy and drop their databases.
  for r in select a.rolname from pg_authid a join pg_shdescription s on s.objoid = a.oid and s.classoid = 'pg_authid'::regclass
           where s.description = 'dotfoundry:environment'
  loop execute format('grant %I to %I with inherit true, set true', r.rolname, target); end loop;
end
$own$;

revoke connect, temporary on database postgres from public;
revoke connect on database template1 from public;
alter role session_user password null;
