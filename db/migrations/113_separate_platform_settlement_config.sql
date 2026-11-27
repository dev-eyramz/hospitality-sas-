CREATE TABLE platform_settlement_config (
    config_key TEXT PRIMARY KEY DEFAULT 'default',
    payout_partner_code TEXT NULL,
    payout_partner_name TEXT NULL,
    payout_account_type TEXT NULL,
    payout_account_name TEXT NULL,
    payout_account_number_protected TEXT NULL,
    settlement_mode TEXT NOT NULL DEFAULT 'accumulate',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT ck_platform_settlement_config_key CHECK (config_key = 'default'),
    CONSTRAINT ck_platform_settlement_account_type CHECK (
        payout_account_type IS NULL OR payout_account_type IN ('bank', 'momo')
    ),
    CONSTRAINT ck_platform_settlement_mode CHECK (settlement_mode IN ('immediate', 'accumulate'))
);

INSERT INTO platform_settlement_config (
    config_key,
    payout_partner_code,
    payout_account_type,
    payout_account_name,
    payout_account_number_protected,
    settlement_mode,
    created_at,
    updated_at
)
SELECT
    'default',
    payout_partner_code,
    payout_account_type,
    payout_account_name,
    payout_account_number_protected,
    settlement_mode,
    created_at,
    updated_at
FROM platform_billing_config
WHERE payout_partner_code IS NOT NULL
   OR payout_account_name IS NOT NULL
   OR payout_account_number_protected IS NOT NULL
ORDER BY is_active DESC, updated_at DESC
LIMIT 1
ON CONFLICT (config_key) DO NOTHING;
