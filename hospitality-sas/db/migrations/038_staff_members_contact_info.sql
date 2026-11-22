-- =====================================================================
-- 038_staff_members_contact_info.sql (originally 033_staff_members_contact_info.sql in the phase4 branch; renumbered twice while merging)
-- Closes "Update staff (name, email, phone, address)" — phone/address
-- didn't exist as columns at all yet.
-- =====================================================================

ALTER TABLE staff_members ADD COLUMN phone TEXT;
ALTER TABLE staff_members ADD COLUMN address_line1 TEXT;
ALTER TABLE staff_members ADD COLUMN address_line2 TEXT;
ALTER TABLE staff_members ADD COLUMN city TEXT;
ALTER TABLE staff_members ADD COLUMN region TEXT;
ALTER TABLE staff_members ADD COLUMN postal_code TEXT;
