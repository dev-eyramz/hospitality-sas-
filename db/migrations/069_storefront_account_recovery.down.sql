DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM customer_auth_tokens) THEN
        RAISE EXCEPTION 'Cannot roll back migration 069: account recovery tokens would be lost.';
    END IF;
    IF EXISTS (SELECT 1 FROM customer_accounts WHERE email_verified_at IS NOT NULL) THEN
        RAISE EXCEPTION 'Cannot roll back migration 069: email verification state would be lost.';
    END IF;
END $$;

DROP TRIGGER IF EXISTS trg_customer_auth_tokens_same_tenant ON customer_auth_tokens;
DROP FUNCTION IF EXISTS assert_customer_auth_token_same_tenant();
DROP TABLE IF EXISTS customer_auth_tokens;
ALTER TABLE customer_accounts DROP COLUMN IF EXISTS email_verified_at;
