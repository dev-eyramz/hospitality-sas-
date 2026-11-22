-- =====================================================================
-- 034_time_clock_corrections_and_breaks.sql (originally 029_time_clock_corrections_and_breaks.sql in the phase4 branch; renumbered twice while merging)
--
-- Closes two audit gaps: "Edit time entry (manager correction)" and
-- "Break start/end" both had no columns to land in. Kept in the same
-- table rather than a separate breaks table — a shift is usually one
-- or two breaks, not enough volume to justify the join, and it keeps
-- "am I on break right now" a single-row check.
-- =====================================================================

ALTER TABLE time_clock_entries ADD COLUMN break_start_time TIMESTAMPTZ;
ALTER TABLE time_clock_entries ADD COLUMN break_end_time TIMESTAMPTZ;
ALTER TABLE time_clock_entries ADD COLUMN corrected_by_staff_id UUID REFERENCES staff_members(id);
ALTER TABLE time_clock_entries ADD COLUMN correction_reason TEXT;
ALTER TABLE time_clock_entries ADD COLUMN corrected_at TIMESTAMPTZ;

ALTER TABLE time_clock_entries
    ADD CONSTRAINT chk_break_within_shift CHECK (
        break_start_time IS NULL OR break_start_time >= clock_in_time
    );
ALTER TABLE time_clock_entries
    ADD CONSTRAINT chk_break_end_after_start CHECK (
        break_end_time IS NULL OR (break_start_time IS NOT NULL AND break_end_time > break_start_time)
    );
