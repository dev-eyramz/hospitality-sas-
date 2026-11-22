-- 071_storefront_settings.sql
-- Per-tenant storefront presentation + ordering switches. One row per
-- tenant; absence of a row means "defaults".
-- Delivery fees/zones are intentionally NOT here: charging a fee needs a
-- change to the root order totals, so a stored-but-uncharged fee would
-- mislead customers.

CREATE TABLE IF NOT EXISTS storefront_settings (
    tenant_id UUID PRIMARY KEY REFERENCES tenants(id) ON DELETE CASCADE,
    tagline TEXT CHECK (tagline IS NULL OR char_length(tagline) <= 160),
    description TEXT CHECK (description IS NULL OR char_length(description) <= 2000),
    logo_url TEXT CHECK (logo_url IS NULL OR (logo_url ~ '^https://[^\s]+$' AND char_length(logo_url) <= 500)),
    primary_color TEXT CHECK (primary_color IS NULL OR primary_color ~ '^#[0-9a-fA-F]{6}$'),
    contact_phone TEXT CHECK (contact_phone IS NULL OR char_length(contact_phone) <= 32),
    contact_email TEXT CHECK (contact_email IS NULL OR char_length(contact_email) <= 254),
    address TEXT CHECK (address IS NULL OR char_length(address) <= 300),
    opening_hours TEXT CHECK (opening_hours IS NULL OR char_length(opening_hours) <= 500),
    min_order_amount NUMERIC(12,2) NOT NULL DEFAULT 0 CHECK (min_order_amount >= 0),
    -- Lets a venue pause online ordering (kitchen overwhelmed, closed early).
    ordering_paused BOOLEAN NOT NULL DEFAULT false,
    paused_message TEXT CHECK (paused_message IS NULL OR char_length(paused_message) <= 300),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

ALTER TABLE storefront_settings ENABLE ROW LEVEL SECURITY;
ALTER TABLE storefront_settings FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation_select ON storefront_settings FOR SELECT USING (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_insert ON storefront_settings FOR INSERT WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_update ON storefront_settings FOR UPDATE USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id());
CREATE POLICY tenant_isolation_delete ON storefront_settings FOR DELETE USING (tenant_id = current_tenant_id());
GRANT SELECT, INSERT, UPDATE, DELETE ON storefront_settings TO app_user;
