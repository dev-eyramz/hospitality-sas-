-- =====================================================================
-- 040_kitchen_ticket_amendments.sql (originally 035_kitchen_ticket_amendments.sql in the phase4 branch; renumbered twice while merging)
--
-- Closes the "add-line/void-line only work before Preparing" gap.
-- A ticket can now receive additional lines or have a line voided
-- after it's already fired. is_amended/last_amended_at let a KDS
-- screen visually flag "this ticket changed after I started it" —
-- the actual UI for that isn't in scope here, but the data to drive
-- one now exists. kitchen_ticket_line_items.is_voided is the per-line
-- counterpart to kitchen_tickets.status = Voided: a whole ticket can
-- still be voided (order cancelled), but now one line on an otherwise
-- live ticket can be pulled without killing the rest of the ticket.
-- =====================================================================

ALTER TABLE kitchen_tickets ADD COLUMN is_amended BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE kitchen_tickets ADD COLUMN last_amended_at TIMESTAMPTZ;

ALTER TABLE kitchen_ticket_line_items ADD COLUMN is_voided BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE kitchen_ticket_line_items ADD COLUMN voided_at TIMESTAMPTZ;
