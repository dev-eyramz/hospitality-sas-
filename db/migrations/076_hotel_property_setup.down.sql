DROP TRIGGER IF EXISTS trg_audit_folio_payments ON folio_payments;
DROP TRIGGER IF EXISTS trg_audit_hotel_charge_rules ON hotel_charge_rules;
DROP TRIGGER IF EXISTS trg_audit_hotel_charge_codes ON hotel_charge_codes;
DROP TRIGGER IF EXISTS trg_audit_hotel_seasonal_rates ON hotel_seasonal_rates;
DROP TRIGGER IF EXISTS trg_audit_hotel_rate_plans ON hotel_rate_plans;

DROP TRIGGER IF EXISTS folio_payments_tenant_refs ON folio_payments;
DROP TRIGGER IF EXISTS hotel_charge_rules_tenant_refs ON hotel_charge_rules;
DROP TRIGGER IF EXISTS hotel_charge_codes_tenant_refs ON hotel_charge_codes;
DROP TRIGGER IF EXISTS hotel_seasonal_rates_tenant_refs ON hotel_seasonal_rates;
DROP TRIGGER IF EXISTS hotel_rate_plans_tenant_refs ON hotel_rate_plans;
DROP TRIGGER IF EXISTS hotel_reservations_rate_plan_ref ON hotel_reservations;
DROP FUNCTION IF EXISTS assert_hotel_property_setup_refs();
DROP FUNCTION IF EXISTS assert_hotel_reservation_rate_plan();

ALTER TABLE hotel_reservations
    DROP COLUMN IF EXISTS rate_snapshot_json,
    DROP COLUMN IF EXISTS rate_plan_id;
DROP TABLE IF EXISTS folio_payments;
DROP TABLE IF EXISTS hotel_charge_rules;
DROP TABLE IF EXISTS hotel_charge_codes;
DROP TABLE IF EXISTS hotel_seasonal_rates;
DROP TABLE IF EXISTS hotel_rate_plans;

ALTER TABLE night_audits
    DROP COLUMN IF EXISTS closed_by_user_id,
    DROP COLUMN IF EXISTS report_snapshot_json;
ALTER TABLE rooms
    DROP CONSTRAINT IF EXISTS ck_rooms_features_array,
    DROP COLUMN IF EXISTS features_json;
ALTER TABLE room_types
    DROP CONSTRAINT IF EXISTS ck_room_types_amenities_array,
    DROP COLUMN IF EXISTS amenities_json;
