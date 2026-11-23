DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM customer_registration_files) THEN
        RAISE EXCEPTION 'Cannot roll back migration 070: uploaded registration documents would be lost.';
    END IF;
END $$;

DROP TRIGGER IF EXISTS trg_customer_registration_files_same_tenant ON customer_registration_files;
DROP FUNCTION IF EXISTS assert_registration_file_same_tenant();
DROP TABLE IF EXISTS customer_registration_files;
