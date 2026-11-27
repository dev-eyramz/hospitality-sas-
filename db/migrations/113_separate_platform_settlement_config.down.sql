UPDATE platform_billing_config AS billing
SET payout_partner_code = settlement.payout_partner_code,
    payout_account_type = settlement.payout_account_type,
    payout_account_name = settlement.payout_account_name,
    payout_account_number_protected = settlement.payout_account_number_protected,
    settlement_mode = settlement.settlement_mode,
    updated_at = settlement.updated_at
FROM platform_settlement_config AS settlement
WHERE settlement.config_key = 'default'
  AND billing.is_active;

DROP TABLE IF EXISTS platform_settlement_config;
