-- Keep the tenant's collection gateway unchanged while allowing an
-- independent provider credential set for salary and supplier payouts.
-- Existing active credentials are copied so current tenants retain
-- their previous payout route until an admin selects another provider.
ALTER TABLE tenant_payment_gateway_configs
    ADD COLUMN configuration_purpose TEXT NOT NULL DEFAULT 'collection'
        CHECK (configuration_purpose IN ('collection', 'third_party')),
    ADD COLUMN is_third_party_payment_active BOOLEAN NOT NULL DEFAULT FALSE;

DROP INDEX idx_tenant_payment_gateway_configs_tenant_provider_service;

CREATE UNIQUE INDEX uq_tenant_payment_gateway_configs_purpose_service
    ON tenant_payment_gateway_configs (tenant_id, provider, configuration_purpose, service_label);

WITH ranked_collection_configs AS (
    SELECT id,
           ROW_NUMBER() OVER (
               PARTITION BY tenant_id
               ORDER BY CASE WHEN service_label = '' THEN 0 ELSE 1 END, service_label, created_at, id
           ) AS row_number
    FROM tenant_payment_gateway_configs
    WHERE is_active
)
INSERT INTO tenant_payment_gateway_configs (
    id, tenant_id, provider, service_label, api_base_url, api_username, api_password, x_auth, webhook_url,
    payout_api_username, payout_api_password, payout_x_auth, configuration_purpose,
    is_active, is_third_party_payment_active, created_at, updated_at
)
SELECT gen_random_uuid(), config.tenant_id, config.provider, config.service_label, config.api_base_url,
       config.api_username, config.api_password, config.x_auth, config.webhook_url,
       config.payout_api_username, config.payout_api_password, config.payout_x_auth, 'third_party',
       FALSE, TRUE, NOW(), NOW()
FROM tenant_payment_gateway_configs config
JOIN ranked_collection_configs ranked ON ranked.id = config.id
WHERE ranked.row_number = 1
  AND config.configuration_purpose = 'collection';

CREATE UNIQUE INDEX uq_tenant_payment_gateway_configs_third_party_active
    ON tenant_payment_gateway_configs (tenant_id)
    WHERE is_third_party_payment_active;

ALTER TABLE tenant_payment_payouts
    ADD COLUMN gateway_config_id UUID REFERENCES tenant_payment_gateway_configs(id) ON DELETE SET NULL;

UPDATE tenant_payment_payouts payout
SET gateway_config_id = config.id
FROM tenant_payment_gateway_configs config
WHERE config.tenant_id = payout.tenant_id
  AND LOWER(config.provider) = LOWER(payout.provider)
  AND config.configuration_purpose = 'third_party'
  AND config.is_third_party_payment_active;
