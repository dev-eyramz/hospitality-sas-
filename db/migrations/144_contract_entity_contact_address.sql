ALTER TABLE contract_entities
    ADD COLUMN contact_address text,
    ADD COLUMN pay_as_you_eat_collection_days integer;

ALTER TABLE contract_entities
    ADD CONSTRAINT ck_contract_entity_pay_as_you_eat_collection_days
    CHECK (pay_as_you_eat_collection_days IS NULL
        OR pay_as_you_eat_collection_days BETWEEN 1 AND 365);

ALTER TABLE credit_ledger
    ADD COLUMN payment_due_at timestamptz;

DROP TABLE IF EXISTS meal_booking_finance_settings;
