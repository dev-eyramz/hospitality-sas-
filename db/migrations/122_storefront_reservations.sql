ALTER TABLE customer_accounts
    ADD CONSTRAINT uq_customer_accounts_tenant_id_id UNIQUE (tenant_id, id);

ALTER TABLE reservations
    ADD COLUMN customer_account_id UUID;

ALTER TABLE reservations
    ADD CONSTRAINT fk_reservations_customer_account_tenant
    FOREIGN KEY (tenant_id, customer_account_id)
    REFERENCES customer_accounts (tenant_id, id)
    ON DELETE SET NULL (customer_account_id);

CREATE INDEX idx_reservations_tenant_customer_time
    ON reservations (tenant_id, customer_account_id, reservation_time);
