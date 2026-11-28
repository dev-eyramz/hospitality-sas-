ALTER TABLE deliveries
    ADD COLUMN rider_latitude NUMERIC(9,6),
    ADD COLUMN rider_longitude NUMERIC(9,6),
    ADD COLUMN rider_location_updated_at TIMESTAMPTZ,
    ADD CONSTRAINT ck_deliveries_rider_location
        CHECK (
            (rider_latitude IS NULL AND rider_longitude IS NULL AND rider_location_updated_at IS NULL)
            OR (
                rider_latitude IS NOT NULL
                AND rider_longitude IS NOT NULL
                AND rider_location_updated_at IS NOT NULL
                AND rider_latitude BETWEEN -90 AND 90
                AND rider_longitude BETWEEN -180 AND 180
            )
        );
