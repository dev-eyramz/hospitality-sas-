ALTER TABLE platform_admins DROP CONSTRAINT IF EXISTS ck_platform_admins_role;
ALTER TABLE platform_admins DROP COLUMN IF EXISTS role;
