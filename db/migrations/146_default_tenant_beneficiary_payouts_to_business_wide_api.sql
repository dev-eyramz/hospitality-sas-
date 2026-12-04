-- Tenant beneficiary payouts use the tenant's business-wide payment API by
-- default. Keep dedicated third-party credentials intact so platform admins
-- can explicitly enable them per tenant when needed.
UPDATE tenant_payment_gateway_configs
SET is_third_party_payment_active = FALSE,
    updated_at = NOW()
WHERE configuration_purpose = 'third_party'
  AND is_third_party_payment_active;
