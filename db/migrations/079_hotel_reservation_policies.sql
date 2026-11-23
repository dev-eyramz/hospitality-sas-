ALTER TABLE hotel_rate_plans
    ADD COLUMN deposit_policy_json JSONB;

ALTER TABLE hotel_reservations
    ADD COLUMN deposit_policy_snapshot_json JSONB,
    ADD COLUMN cancellation_policy_snapshot_json JSONB,
    ADD COLUMN deposit_required_amount NUMERIC(18,4) NOT NULL DEFAULT 0,
    ADD COLUMN deposit_collected_amount NUMERIC(18,4) NOT NULL DEFAULT 0,
    ADD COLUMN deposit_due_date DATE,
    ADD COLUMN cancellation_fee_amount NUMERIC(18,4) NOT NULL DEFAULT 0;

DO $$
DECLARE invalid_reservation UUID;
BEGIN
    SELECT id INTO invalid_reservation
      FROM hotel_reservations
     WHERE deposit_required_amount < 0 OR deposit_collected_amount < 0 OR
           deposit_collected_amount > deposit_required_amount OR cancellation_fee_amount < 0
     LIMIT 1;
    IF FOUND THEN
        RAISE EXCEPTION
            'Cannot enable hotel deposit/cancellation constraints: reservation % has invalid amounts.',
            invalid_reservation;
    END IF;
END $$;

ALTER TABLE hotel_rate_plans
    ADD CONSTRAINT hotel_rate_plans_deposit_policy_object_check
        CHECK (deposit_policy_json IS NULL OR jsonb_typeof(deposit_policy_json) = 'object');

ALTER TABLE hotel_reservations
    ADD CONSTRAINT hotel_reservations_deposit_policy_object_check
        CHECK (deposit_policy_snapshot_json IS NULL OR jsonb_typeof(deposit_policy_snapshot_json) = 'object'),
    ADD CONSTRAINT hotel_reservations_cancellation_policy_object_check
        CHECK (cancellation_policy_snapshot_json IS NULL OR jsonb_typeof(cancellation_policy_snapshot_json) = 'object'),
    ADD CONSTRAINT hotel_reservations_deposit_amounts_check
        CHECK (deposit_required_amount >= 0 AND
               deposit_collected_amount >= 0 AND
               deposit_collected_amount <= deposit_required_amount),
    ADD CONSTRAINT hotel_reservations_cancellation_fee_nonnegative_check
        CHECK (cancellation_fee_amount >= 0);

CREATE INDEX hotel_reservations_deposit_due_idx
    ON hotel_reservations (tenant_id, venue_id, deposit_due_date)
    WHERE deposit_required_amount > deposit_collected_amount AND status = 'Reserved';
