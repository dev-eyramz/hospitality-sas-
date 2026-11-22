-- Distinguish an unentered physical count from a count that matches
-- the snapshot quantity. Existing draft counts must be explicitly recounted.
ALTER TABLE inventory_count_lines
    ADD COLUMN IF NOT EXISTS is_counted BOOLEAN NOT NULL DEFAULT FALSE;
