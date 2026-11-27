ALTER TABLE tenant_payment_payouts
    DROP COLUMN gateway_config_id;

DROP INDEX uq_tenant_payment_gateway_configs_third_party_active;

DELETE FROM tenant_payment_gateway_configs
WHERE configuration_purpose = 'third_party';

DROP INDEX uq_tenant_payment_gateway_configs_purpose_service;

ALTER TABLE tenant_payment_gateway_configs
    DROP COLUMN is_third_party_payment_active,
    DROP COLUMN configuration_purpose;

CREATE UNIQUE INDEX idx_tenant_payment_gateway_configs_tenant_provider_service
    ON tenant_payment_gateway_configs (tenant_id, provider, service_label);
