CREATE FUNCTION prevent_closed_hotel_night_audit_update()
RETURNS TRIGGER AS $$
BEGIN
    IF OLD.status = 'Closed' THEN
        RAISE EXCEPTION 'Closed hotel night audits are immutable.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER hotel_night_audits_prevent_closed_update
    BEFORE UPDATE ON night_audits
    FOR EACH ROW EXECUTE FUNCTION prevent_closed_hotel_night_audit_update();
