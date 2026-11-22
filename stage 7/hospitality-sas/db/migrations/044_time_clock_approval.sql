-- =====================================================================
-- 044_time_clock_approval.sql
-- Closes the audit's "Time card approval (weekly timesheet approval)"
-- gap. Deliberately per-entry, not a separate "timesheet" aggregate —
-- this codebase has no timesheet/pay-period grouping table (payroll
-- runs compute directly off time_clock_entries — see PayrollService),
-- so "approve the timesheet" here means "approve every entry in the
-- range," done via a bulk endpoint (POST /time-clock/approve) rather
-- than requiring a real timesheet entity that doesn't otherwise exist
-- in this codebase's model. See TimeClockController.ApproveEntries's
-- doc comment.
-- =====================================================================

ALTER TABLE time_clock_entries ADD COLUMN approved_by_staff_id UUID REFERENCES staff_members(id) ON DELETE SET NULL;
ALTER TABLE time_clock_entries ADD COLUMN approved_at TIMESTAMPTZ;

-- Payroll should only ever be run against approved, clocked-out
-- entries — PayrollService is updated in this same round to filter on
-- this (see that class's doc comment) rather than this being enforced
-- by a DB constraint, since a CHECK here would also block the
-- legitimate pre-approval state every entry starts in.
CREATE INDEX idx_time_clock_entries_unapproved
    ON time_clock_entries (tenant_id, venue_id) WHERE approved_at IS NULL AND clock_out_time IS NOT NULL;

-- Deliberately per-entry, not a real timesheet aggregate — see this
-- file's own doc comment above for why. Populated once per line item
-- at RunPayrollAsync time (a snapshot, same reasoning as
-- hourly_rate_snapshot/salary_snapshot on this table: an entry
-- approved AFTER this run is finalized shouldn't silently change what
-- this historical line item reports). Surfaces
-- PayrollService.ComputeTimesheetAsync's counts all the way through
-- to GET /payroll/runs/{id} instead of computing them and discarding
-- them, which is what this codebase did before this migration.
ALTER TABLE payroll_line_items ADD COLUMN open_entry_count INT NOT NULL DEFAULT 0;
ALTER TABLE payroll_line_items ADD COLUMN unapproved_entry_count INT NOT NULL DEFAULT 0;
