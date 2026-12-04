-- 007 granted sequence access only to sequences that already existed.
-- audit_logs_id_seq is created later by 009, so app_user could insert into
-- audit_logs only until PostgreSQL needed nextval() for its BIGSERIAL id.
GRANT USAGE ON SEQUENCE public.audit_logs_id_seq TO app_user;

-- Ensure future sequences created by the migration role receive the same
-- runtime permission without requiring another one-off grant.
ALTER DEFAULT PRIVILEGES IN SCHEMA public
    GRANT USAGE ON SEQUENCES TO app_user;
