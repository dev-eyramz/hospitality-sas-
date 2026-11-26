-- Rider identities and tenant-specific approval/dispatch.
-- These directory tables are global rather than RLS-scoped: rider
-- accounts span tenants. API queries must always bind them to the
-- authenticated rider id or the resolved tenant id.
CREATE TABLE delivery_rider_accounts (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    email           TEXT NOT NULL,
    password_hash   TEXT NOT NULL,
    first_name      TEXT NOT NULL,
    last_name       TEXT NOT NULL,
    phone           TEXT NOT NULL,
    is_active       BOOLEAN NOT NULL DEFAULT TRUE,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX ux_delivery_rider_accounts_email
    ON delivery_rider_accounts (LOWER(email));

CREATE TABLE delivery_rider_tenant_links (
    id                          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    rider_account_id            UUID NOT NULL REFERENCES delivery_rider_accounts(id) ON DELETE CASCADE,
    tenant_id                   UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    status                      TEXT NOT NULL DEFAULT 'Pending'
                                    CHECK (status IN ('Pending', 'Approved', 'Rejected')),
    requested_at                TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    reviewed_at                 TIMESTAMPTZ,
    reviewed_by_user_account_id UUID REFERENCES user_accounts(id) ON DELETE SET NULL,
    UNIQUE (rider_account_id, tenant_id)
);

CREATE INDEX idx_delivery_rider_tenant_links_tenant_status
    ON delivery_rider_tenant_links (tenant_id, status, requested_at DESC);
CREATE INDEX idx_delivery_rider_tenant_links_rider
    ON delivery_rider_tenant_links (rider_account_id, status);

DROP INDEX IF EXISTS idx_deliveries_tenant_order;
CREATE UNIQUE INDEX idx_deliveries_tenant_order
    ON deliveries (tenant_id, order_id);

CREATE TABLE delivery_rider_notifications (
    id                  UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    rider_account_id    UUID NOT NULL REFERENCES delivery_rider_accounts(id) ON DELETE CASCADE,
    title               TEXT NOT NULL,
    body                TEXT NOT NULL,
    is_read             BOOLEAN NOT NULL DEFAULT FALSE,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_delivery_rider_notifications_inbox
    ON delivery_rider_notifications (rider_account_id, created_at DESC);

ALTER TABLE deliveries
    ADD COLUMN assigned_rider_id UUID REFERENCES delivery_rider_accounts(id) ON DELETE SET NULL;

CREATE INDEX idx_deliveries_tenant_rider
    ON deliveries (tenant_id, assigned_rider_id)
    WHERE assigned_rider_id IS NOT NULL;

ALTER TABLE deliveries
    ADD CONSTRAINT ck_deliveries_single_driver
    CHECK (assigned_driver_id IS NULL OR assigned_rider_id IS NULL);

CREATE OR REPLACE FUNCTION assert_delivery_rider_tenant_link()
RETURNS TRIGGER AS $$
BEGIN
    IF NEW.assigned_rider_id IS NOT NULL AND NOT EXISTS (
        SELECT 1
        FROM delivery_rider_tenant_links link
        WHERE link.rider_account_id = NEW.assigned_rider_id
          AND link.tenant_id = NEW.tenant_id
          AND link.status = 'Approved'
    ) THEN
        RAISE EXCEPTION 'Rider is not approved for this tenant';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql SECURITY DEFINER SET search_path = public, pg_temp;

CREATE TRIGGER trg_delivery_rider_tenant_link
    BEFORE INSERT OR UPDATE OF assigned_rider_id, tenant_id ON deliveries
    FOR EACH ROW EXECUTE FUNCTION assert_delivery_rider_tenant_link();

GRANT SELECT, INSERT, UPDATE, DELETE ON delivery_rider_accounts,
    delivery_rider_tenant_links, delivery_rider_notifications TO app_user;
