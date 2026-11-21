-- =====================================================================
-- 043_file_uploads.sql
-- Backs the generic POST /files upload endpoint and the two concrete
-- consumers this round wires it to: staff photos and menu item photos.
-- See IFileStorage / LocalFileStorage in the Infrastructure project
-- for the actual storage mechanism.
-- =====================================================================

ALTER TABLE staff_members ADD COLUMN photo_url TEXT;
ALTER TABLE menu_items ADD COLUMN photo_url TEXT;

-- Generic upload registry — every file stored via IFileStorage gets a
-- row here regardless of what (if anything) ends up referencing it,
-- so an orphaned upload (uploaded, never attached to anything) is
-- still visible for cleanup rather than being pure filesystem-only
-- state nothing in the DB knows about.
CREATE TABLE file_uploads (
    id             UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id      UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    uploaded_by    UUID REFERENCES user_accounts(id) ON DELETE SET NULL,
    file_name      TEXT NOT NULL,
    content_type   TEXT NOT NULL,
    size_bytes     BIGINT NOT NULL,
    storage_path   TEXT NOT NULL,   -- opaque to callers — only IFileStorage implementations interpret this (a relative disk path today; an S3 key if/when that implementation replaces LocalFileStorage)
    url            TEXT NOT NULL,   -- what callers actually use — the serveable URL, not storage_path
    created_at     TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_file_uploads_tenant ON file_uploads (tenant_id, created_at DESC);

ALTER TABLE file_uploads ENABLE ROW LEVEL SECURITY;
ALTER TABLE file_uploads FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_select ON file_uploads
    FOR SELECT USING (tenant_id = current_tenant_id());

CREATE POLICY tenant_isolation_insert ON file_uploads
    FOR INSERT WITH CHECK (tenant_id = current_tenant_id());

CREATE POLICY tenant_isolation_delete ON file_uploads
    FOR DELETE USING (tenant_id = current_tenant_id());

GRANT SELECT, INSERT, DELETE ON file_uploads TO app_user;
-- No UPDATE grant — an upload row is immutable once created; a
-- replacement photo is a new upload + a new file_uploads row + the
-- referencing column (staff_members.photo_url etc.) repointed, not an
-- edit of the original row. The old row and its underlying file are
-- deliberately left behind rather than auto-deleted (no "is this
-- still referenced anywhere" check exists) — a real gap, same
-- character as the ones already flagged in this codebase (e.g.
-- password_reset_tokens' unbounded row growth): harmless correctness-
-- wise, a genuine storage-cost cleanup job someone needs to write.
