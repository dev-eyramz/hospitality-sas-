ALTER TABLE staff_members
    ALTER COLUMN staff_role_id DROP NOT NULL,
    ADD COLUMN operational_role_key TEXT,
    ADD CONSTRAINT staff_members_role_present
        CHECK (staff_role_id IS NOT NULL OR operational_role_key IS NOT NULL);

CREATE OR REPLACE FUNCTION assert_staff_role_same_tenant()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.staff_role_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM staff_roles
        WHERE id = NEW.staff_role_id AND tenant_id = NEW.tenant_id
    ) THEN
        RAISE EXCEPTION 'staff_role_id % does not belong to tenant %', NEW.staff_role_id, NEW.tenant_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;
