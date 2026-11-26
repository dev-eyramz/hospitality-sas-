ALTER TABLE platform_admins
    ADD COLUMN IF NOT EXISTS role text NOT NULL DEFAULT 'SuperAdmin';

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1
        FROM pg_constraint
        WHERE conname = 'ck_platform_admins_role'
    ) THEN
        ALTER TABLE platform_admins
            ADD CONSTRAINT ck_platform_admins_role
            CHECK (role IN ('SuperAdmin', 'Admin', 'SupportViewer'));
    END IF;
END $$;
