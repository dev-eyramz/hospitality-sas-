ALTER TABLE tenant_finance_settings
    ADD COLUMN verified_payment_posting_mode text NOT NULL DEFAULT 'AutoPost'
        CHECK (verified_payment_posting_mode IN ('AutoPost', 'DraftForReview'));
