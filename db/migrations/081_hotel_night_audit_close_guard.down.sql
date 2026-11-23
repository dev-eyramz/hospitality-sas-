DROP TRIGGER IF EXISTS hotel_night_audits_prevent_closed_update ON night_audits;
DROP FUNCTION IF EXISTS prevent_closed_hotel_night_audit_update();
