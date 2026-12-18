-- pgaadauth principal management runs in the postgres database, not agentteam.
SELECT pg_catalog.pgaadauth_create_principal_with_oid('agentteam_api', :'principal', 'service', false, false)
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'agentteam_api');

SELECT EXISTS (
    SELECT FROM pg_catalog.pgaadauth_list_principals(false) AS p(role_name, principal_type, object_id)
    WHERE role_name = 'agentteam_api' AND principal_type = 'service' AND object_id = :'principal'
) AS identity_matches \gset
\if :identity_matches
    GRANT CONNECT ON DATABASE agentteam TO agentteam_api;
    \connect agentteam
    GRANT USAGE, CREATE ON SCHEMA public TO agentteam_api;
\else
    DO $$ BEGIN
        RAISE EXCEPTION 'agentteam_api is mapped to a different principal. Review the existing database role.';
    END $$;
\endif
