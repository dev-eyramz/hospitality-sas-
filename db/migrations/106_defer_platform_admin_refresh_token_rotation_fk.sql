-- Refresh rotation updates the current token to point at its replacement
-- before EF inserts that replacement in the same transaction. Defer this
-- self-reference check until commit so the transactional rotation can succeed.
ALTER TABLE platform_admin_refresh_tokens
    DROP CONSTRAINT platform_admin_refresh_tokens_replaced_by_token_id_fkey;

ALTER TABLE platform_admin_refresh_tokens
    ADD CONSTRAINT platform_admin_refresh_tokens_replaced_by_token_id_fkey
    FOREIGN KEY (replaced_by_token_id)
    REFERENCES platform_admin_refresh_tokens(id)
    ON DELETE SET NULL
    DEFERRABLE INITIALLY DEFERRED;
