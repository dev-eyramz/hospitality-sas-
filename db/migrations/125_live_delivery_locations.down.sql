ALTER TABLE deliveries
    DROP CONSTRAINT ck_deliveries_rider_location,
    DROP COLUMN rider_location_updated_at,
    DROP COLUMN rider_longitude,
    DROP COLUMN rider_latitude;
