ALTER TABLE webhook_delivery_attempts
    ADD COLUMN IF NOT EXISTS request_headers_json TEXT NULL,
    ADD COLUMN IF NOT EXISTS request_body_snippet TEXT NULL,
    ADD COLUMN IF NOT EXISTS response_body_snippet TEXT NULL,
    ADD COLUMN IF NOT EXISTS duration_ms INTEGER NULL;

COMMENT ON COLUMN webhook_delivery_attempts.request_headers_json IS 'Redacted/truncated outbound request headers for tenant inspection; secrets are never stored.';
COMMENT ON COLUMN webhook_delivery_attempts.request_body_snippet IS 'Truncated outbound JSON payload snapshot for tenant inspection.';
COMMENT ON COLUMN webhook_delivery_attempts.response_body_snippet IS 'Truncated response body snippet for tenant inspection.';
COMMENT ON COLUMN webhook_delivery_attempts.duration_ms IS 'Delivery attempt duration in milliseconds.';
