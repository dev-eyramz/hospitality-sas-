ALTER TABLE staff_members
    DROP CONSTRAINT IF EXISTS staff_members_role_present,
    ADD COLUMN position_title text;

UPDATE staff_members staff
SET position_title = role.title
FROM staff_roles role
WHERE staff.staff_role_id = role.id
  AND staff.position_title IS NULL;

CREATE TABLE tenant_operational_roles (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    role_key text NOT NULL,
    name text NOT NULL,
    is_custom boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, role_key)
);

CREATE UNIQUE INDEX idx_tenant_operational_roles_tenant_name
    ON tenant_operational_roles (tenant_id, lower(name));

CREATE TABLE staff_operational_roles (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id uuid NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    staff_member_id uuid NOT NULL REFERENCES staff_members(id) ON DELETE CASCADE,
    operational_role_id uuid NOT NULL REFERENCES tenant_operational_roles(id) ON DELETE CASCADE,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (staff_member_id, operational_role_id)
);

CREATE INDEX idx_staff_operational_roles_tenant_staff
    ON staff_operational_roles (tenant_id, staff_member_id);

CREATE INDEX idx_staff_operational_roles_tenant_role
    ON staff_operational_roles (tenant_id, operational_role_id);

CREATE OR REPLACE FUNCTION assert_staff_operational_role_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM staff_members
        WHERE id = NEW.staff_member_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'staff member % does not belong to tenant %', NEW.staff_member_id, NEW.tenant_id;
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM tenant_operational_roles
        WHERE id = NEW.operational_role_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'operational role % does not belong to tenant %', NEW.operational_role_id, NEW.tenant_id;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_staff_operational_roles_tenant_check
    BEFORE INSERT OR UPDATE ON staff_operational_roles
    FOR EACH ROW EXECUTE FUNCTION assert_staff_operational_role_same_tenant();

ALTER TABLE operational_shifts
    ADD COLUMN required_operational_role_id uuid
        REFERENCES tenant_operational_roles(id) ON DELETE RESTRICT;

CREATE OR REPLACE FUNCTION assert_shift_operational_role_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.required_operational_role_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM tenant_operational_roles
        WHERE id = NEW.required_operational_role_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'operational role % does not belong to tenant %', NEW.required_operational_role_id, NEW.tenant_id;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_shift_operational_role_tenant_check
    BEFORE INSERT OR UPDATE ON operational_shifts
    FOR EACH ROW EXECUTE FUNCTION assert_shift_operational_role_same_tenant();

CREATE OR REPLACE FUNCTION assert_shift_required_operational_role_for_assignments()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.required_operational_role_id IS NOT NULL
       AND NEW.required_operational_role_id IS DISTINCT FROM OLD.required_operational_role_id
       AND EXISTS (
           SELECT 1
           FROM shift_assignments assignment
           WHERE assignment.shift_id = NEW.id
             AND assignment.tenant_id = NEW.tenant_id
             AND NEW.starts_at > now()
             AND assignment.status NOT IN ('cancelled', 'completed', 'no_show')
             AND NOT EXISTS (
                 SELECT 1 FROM staff_operational_roles staff_role
                 WHERE staff_role.staff_member_id = assignment.staff_member_id
                   AND staff_role.tenant_id = assignment.tenant_id
                   AND staff_role.operational_role_id = NEW.required_operational_role_id
             )
       ) THEN
        RAISE EXCEPTION 'assigned staff do not hold the required operational role';
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_shift_required_operational_role_assignments_check
    BEFORE UPDATE OF required_operational_role_id ON operational_shifts
    FOR EACH ROW EXECUTE FUNCTION assert_shift_required_operational_role_for_assignments();

CREATE OR REPLACE FUNCTION assert_assignment_required_operational_role()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.status NOT IN ('cancelled', 'completed', 'no_show')
       AND EXISTS (
           SELECT 1 FROM operational_shifts shift
           WHERE shift.id = NEW.shift_id
             AND shift.tenant_id = NEW.tenant_id
             AND shift.required_operational_role_id IS NOT NULL
       )
       AND NOT EXISTS (
           SELECT 1
           FROM operational_shifts shift
           JOIN staff_operational_roles staff_role
             ON staff_role.operational_role_id = shift.required_operational_role_id
            AND staff_role.tenant_id = shift.tenant_id
           WHERE shift.id = NEW.shift_id
             AND shift.tenant_id = NEW.tenant_id
             AND staff_role.staff_member_id = NEW.staff_member_id
       ) THEN
        RAISE EXCEPTION 'staff member does not hold the shift required operational role';
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_shift_assignment_required_operational_role_check
    BEFORE INSERT OR UPDATE OF shift_id, staff_member_id, status ON shift_assignments
    FOR EACH ROW EXECUTE FUNCTION assert_assignment_required_operational_role();

CREATE OR REPLACE FUNCTION prevent_required_operational_role_removal()
RETURNS TRIGGER AS $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM shift_assignments assignment
        JOIN operational_shifts shift ON shift.id = assignment.shift_id
        WHERE assignment.staff_member_id = OLD.staff_member_id
          AND assignment.tenant_id = OLD.tenant_id
          AND shift.required_operational_role_id = OLD.operational_role_id
          AND shift.starts_at > now()
          AND assignment.status NOT IN ('cancelled', 'completed', 'no_show')
    ) THEN
        RAISE EXCEPTION 'operational role is required by a future shift assignment';
    END IF;

    RETURN OLD;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER trg_staff_operational_role_removal_check
    BEFORE DELETE ON staff_operational_roles
    FOR EACH ROW EXECUTE FUNCTION prevent_required_operational_role_removal();

CREATE INDEX idx_operational_shifts_required_role
    ON operational_shifts (tenant_id, required_operational_role_id)
    WHERE required_operational_role_id IS NOT NULL;

WITH standard_roles(role_key, name) AS (
    VALUES
        ('GeneralStaff', 'General staff'),
        ('FrontDesk', 'Front desk'),
        ('Housekeeping', 'Housekeeping'),
        ('Finance', 'Finance'),
        ('PayrollHr', 'Payroll / HR'),
        ('RestaurantOperations', 'Restaurant operations'),
        ('KitchenManager', 'Kitchen manager'),
        ('KitchenStaff', 'Kitchen staff'),
        ('InventoryPurchasing', 'Inventory / purchasing'),
        ('Server', 'Server'),
        ('Host', 'Host'),
        ('Bartender', 'Bartender'),
        ('Cashier', 'Cashier'),
        ('Cook', 'Cook'),
        ('Chef', 'Chef'),
        ('Assistant', 'Assistant'),
        ('Receptionist', 'Receptionist')
)
INSERT INTO tenant_operational_roles (tenant_id, role_key, name, is_custom)
SELECT tenants.id, standard_roles.role_key, standard_roles.name, false
FROM tenants
CROSS JOIN standard_roles
ON CONFLICT (tenant_id, role_key) DO NOTHING;

INSERT INTO tenant_operational_roles (tenant_id, role_key, name, is_custom)
SELECT DISTINCT staff.tenant_id, staff.operational_role_key,
       CASE
           WHEN EXISTS (
               SELECT 1 FROM tenant_operational_roles existing
               WHERE existing.tenant_id = staff.tenant_id
                 AND lower(existing.name) = lower(COALESCE(custom_role.name, staff.operational_role_key))
           )
           THEN COALESCE(custom_role.name, staff.operational_role_key)
                || ' (' || staff.operational_role_key || ')'
           ELSE COALESCE(custom_role.name, staff.operational_role_key)
       END,
       true
FROM staff_members staff
LEFT JOIN tenant_operational_roles operational_role
    ON operational_role.tenant_id = staff.tenant_id
   AND operational_role.role_key = staff.operational_role_key
LEFT JOIN tenant_custom_job_roles custom_role
    ON custom_role.tenant_id = staff.tenant_id
   AND custom_role.role_key = staff.operational_role_key
WHERE staff.operational_role_key IS NOT NULL
  AND operational_role.id IS NULL
ON CONFLICT (tenant_id, role_key) DO NOTHING;

INSERT INTO staff_operational_roles (tenant_id, staff_member_id, operational_role_id)
SELECT staff.tenant_id, staff.id, operational_role.id
FROM staff_members staff
JOIN tenant_operational_roles operational_role
    ON operational_role.tenant_id = staff.tenant_id
   AND operational_role.role_key = staff.operational_role_key
WHERE staff.operational_role_key IS NOT NULL
ON CONFLICT (staff_member_id, operational_role_id) DO NOTHING;

ALTER TABLE tenant_operational_roles ENABLE ROW LEVEL SECURITY;
ALTER TABLE tenant_operational_roles FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON tenant_operational_roles
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON tenant_operational_roles
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON tenant_operational_roles
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON tenant_operational_roles
    FOR DELETE USING (tenant_id = current_tenant_id());

ALTER TABLE staff_operational_roles ENABLE ROW LEVEL SECURITY;
ALTER TABLE staff_operational_roles FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON staff_operational_roles
    FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON staff_operational_roles
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON staff_operational_roles
    FOR UPDATE USING (tenant_id = current_tenant_id())
    WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON staff_operational_roles
    FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON tenant_operational_roles TO app_user;
GRANT SELECT, INSERT, UPDATE, DELETE ON staff_operational_roles TO app_user;
