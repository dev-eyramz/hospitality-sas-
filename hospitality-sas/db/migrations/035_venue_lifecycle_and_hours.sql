-- =====================================================================
-- 035_venue_lifecycle_and_hours.sql (originally 030_venue_lifecycle_and_hours.sql in the phase4 branch; renumbered twice while merging)
--
-- Closes "Venue update / archive" and "Venue operating hours" audit
-- gaps. Operating hours kept as one JSONB blob (day -> open/close)
-- rather than a 7-row table — venues query it as a whole (render a
-- week view) far more often than they query a single day, so there's
-- no join-cost win from normalizing it, and it keeps this migration
-- additive rather than introducing a new child table + FK.
-- =====================================================================

ALTER TABLE venues ADD COLUMN is_active BOOLEAN NOT NULL DEFAULT TRUE;
ALTER TABLE venues ADD COLUMN operating_hours JSONB;
