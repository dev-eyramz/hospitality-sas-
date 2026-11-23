DROP INDEX IF EXISTS hotel_reservations_deposit_due_idx;

ALTER TABLE hotel_reservations
    DROP CONSTRAINT IF EXISTS hotel_reservations_deposit_policy_object_check,
    DROP CONSTRAINT IF EXISTS hotel_reservations_cancellation_policy_object_check,
    DROP CONSTRAINT IF EXISTS hotel_reservations_deposit_amounts_check,
    DROP CONSTRAINT IF EXISTS hotel_reservations_cancellation_fee_nonnegative_check,
    DROP COLUMN IF EXISTS deposit_policy_snapshot_json,
    DROP COLUMN IF EXISTS cancellation_policy_snapshot_json,
    DROP COLUMN IF EXISTS deposit_required_amount,
    DROP COLUMN IF EXISTS deposit_collected_amount,
    DROP COLUMN IF EXISTS deposit_due_date,
    DROP COLUMN IF EXISTS cancellation_fee_amount;

ALTER TABLE hotel_rate_plans
    DROP CONSTRAINT IF EXISTS hotel_rate_plans_deposit_policy_object_check,
    DROP COLUMN IF EXISTS deposit_policy_json;
