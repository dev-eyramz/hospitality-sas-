-- =====================================================================
-- 037_kitchen_ticket_void_reason.sql (originally 032_kitchen_ticket_void_reason.sql in the phase4 branch; renumbered twice while merging)
-- Closes "Ticket void with reason" — Voided already existed as a
-- status (021_kitchen_tickets.sql) but nothing captured WHY.
-- =====================================================================

ALTER TABLE kitchen_tickets ADD COLUMN voided_at TIMESTAMPTZ;
ALTER TABLE kitchen_tickets ADD COLUMN void_reason TEXT;
