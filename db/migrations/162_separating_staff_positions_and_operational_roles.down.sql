UPDATE staff_members staff
SET operational_role_key = COALESCE(
    (
        SELECT operational_role.role_key
        FROM staff_operational_roles assignment
        JOIN tenant_operational_roles operational_role
            ON operational_role.id = assignment.operational_role_id
           AND operational_role.tenant_id = assignment.tenant_id
        WHERE assignment.staff_member_id = staff.id
        ORDER BY assignment.created_at, operational_role.role_key
        LIMIT 1
    ),
    'GeneralStaff'
)
WHERE staff.operational_role_key IS NULL;

ALTER TABLE staff_members
    ADD CONSTRAINT staff_members_role_present
    CHECK (staff_role_id IS NOT NULL OR operational_role_key IS NOT NULL);

DROP TRIGGER IF EXISTS trg_shift_operational_role_tenant_check ON operational_shifts;
DROP FUNCTION IF EXISTS assert_shift_operational_role_same_tenant();
DROP TRIGGER IF EXISTS trg_shift_required_operational_role_assignments_check ON operational_shifts;
DROP FUNCTION IF EXISTS assert_shift_required_operational_role_for_assignments();
DROP TRIGGER IF EXISTS trg_shift_assignment_required_operational_role_check ON shift_assignments;
DROP FUNCTION IF EXISTS assert_assignment_required_operational_role();
DROP INDEX IF EXISTS idx_operational_shifts_required_role;
ALTER TABLE operational_shifts DROP COLUMN IF EXISTS required_operational_role_id;

DROP TRIGGER IF EXISTS trg_staff_operational_role_removal_check ON staff_operational_roles;
DROP FUNCTION IF EXISTS prevent_required_operational_role_removal();
DROP TRIGGER IF EXISTS trg_staff_operational_roles_tenant_check ON staff_operational_roles;
DROP FUNCTION IF EXISTS assert_staff_operational_role_same_tenant();
DROP TABLE IF EXISTS staff_operational_roles;
DROP TABLE IF EXISTS tenant_operational_roles;

ALTER TABLE staff_members DROP COLUMN IF EXISTS position_title;
