CREATE TABLE meal_type_options (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    code varchar(40) NOT NULL CHECK (code ~ '^[A-Z0-9][A-Z0-9_]{0,39}$'),
    display_name varchar(80) NOT NULL CHECK (length(trim(display_name)) BETWEEN 1 AND 80),
    sort_order integer NOT NULL DEFAULT 0,
    is_active boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_meal_type_options_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT uq_meal_type_options_tenant_code UNIQUE (tenant_id, code)
);

CREATE INDEX idx_meal_type_options_tenant_active_order
    ON meal_type_options (tenant_id, is_active, sort_order, display_name);

ALTER TABLE meal_type_options ENABLE ROW LEVEL SECURITY;
ALTER TABLE meal_type_options FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_meal_type_options ON meal_type_options
    USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON meal_type_options TO app_user;

WITH legacy_types AS (
    SELECT tenant_id, meal_type AS value FROM meal_plan_schedules
    UNION ALL
    SELECT tenant_id, meal_type FROM meal_orders
    UNION ALL
    SELECT tenant_id, meal_type FROM team_meal_order_requests
    UNION ALL
    SELECT link.tenant_id, meal_type.value
    FROM entity_access_links AS link
    CROSS JOIN LATERAL unnest(string_to_array(link.allowed_meal_types, ',')) AS meal_type(value)
    UNION ALL
    SELECT tenant.id, defaults.code
    FROM tenants AS tenant
    CROSS JOIN (VALUES ('BREAKFAST'), ('LUNCH'), ('DINNER'), ('SNACK')) AS defaults(code)
),
normalized_types AS (
    SELECT DISTINCT tenant_id,
        left(trim(both '_' FROM regexp_replace(upper(trim(value)), '[^A-Z0-9]+', '_', 'g')), 40) AS code
    FROM legacy_types
    WHERE value IS NOT NULL AND trim(value) <> ''
),
valid_types AS (
    SELECT tenant_id, code
    FROM normalized_types
    WHERE code ~ '^[A-Z0-9][A-Z0-9_]{0,39}$'
)
INSERT INTO meal_type_options (id, tenant_id, code, display_name, sort_order)
SELECT gen_random_uuid(), tenant_id, code,
    initcap(replace(lower(code), '_', ' ')),
    row_number() OVER (PARTITION BY tenant_id ORDER BY code) * 10
FROM valid_types
ON CONFLICT (tenant_id, code) DO NOTHING;

UPDATE meal_plan_schedules
SET meal_type = left(trim(both '_' FROM regexp_replace(upper(trim(meal_type)), '[^A-Z0-9]+', '_', 'g')), 40)
WHERE meal_type IS NOT NULL
  AND left(trim(both '_' FROM regexp_replace(upper(trim(meal_type)), '[^A-Z0-9]+', '_', 'g')), 40)
      ~ '^[A-Z0-9][A-Z0-9_]{0,39}$';

UPDATE meal_orders
SET meal_type = left(trim(both '_' FROM regexp_replace(upper(trim(meal_type)), '[^A-Z0-9]+', '_', 'g')), 40)
WHERE meal_type IS NOT NULL
  AND left(trim(both '_' FROM regexp_replace(upper(trim(meal_type)), '[^A-Z0-9]+', '_', 'g')), 40)
      ~ '^[A-Z0-9][A-Z0-9_]{0,39}$';

UPDATE team_meal_order_requests
SET meal_type = left(trim(both '_' FROM regexp_replace(upper(trim(meal_type)), '[^A-Z0-9]+', '_', 'g')), 40)
WHERE meal_type IS NOT NULL
  AND left(trim(both '_' FROM regexp_replace(upper(trim(meal_type)), '[^A-Z0-9]+', '_', 'g')), 40)
      ~ '^[A-Z0-9][A-Z0-9_]{0,39}$';

UPDATE entity_access_links AS link
SET allowed_meal_types = COALESCE((
    SELECT string_agg(codes.code, ',' ORDER BY codes.code)
    FROM (
        SELECT DISTINCT left(trim(both '_' FROM regexp_replace(upper(trim(value)), '[^A-Z0-9]+', '_', 'g')), 40) AS code
        FROM unnest(string_to_array(link.allowed_meal_types, ',')) AS meal_type_value(value)
        WHERE value IS NOT NULL
          AND left(trim(both '_' FROM regexp_replace(upper(trim(value)), '[^A-Z0-9]+', '_', 'g')), 40)
              ~ '^[A-Z0-9][A-Z0-9_]{0,39}$'
    ) AS codes
), '');

ALTER TABLE meal_plan_schedules ALTER COLUMN meal_type DROP DEFAULT;
ALTER TABLE meal_orders ALTER COLUMN meal_type DROP DEFAULT;
ALTER TABLE entity_access_links ALTER COLUMN allowed_meal_types DROP DEFAULT;

CREATE TRIGGER trg_audit_meal_type_options
    AFTER INSERT OR UPDATE OR DELETE ON meal_type_options
    FOR EACH ROW EXECUTE FUNCTION write_audit_log();
