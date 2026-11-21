-- =====================================================================
-- 036_dining_tables_archive.sql (originally 031_dining_tables_archive.sql in the phase4 branch; renumbered twice while merging)
-- Closes "Delete / archive table" — status stays a closed set
-- (Available/Occupied/Reserved, per the CHECK in 018_dining_tables.sql)
-- describing where a table is in service RIGHT NOW; archiving a table
-- that's been removed from the floor plan is a separate, orthogonal
-- concept, same is_active pattern as venues/menu_items/inventory_items.
-- =====================================================================

ALTER TABLE dining_tables ADD COLUMN is_active BOOLEAN NOT NULL DEFAULT TRUE;
