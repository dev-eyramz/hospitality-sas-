ALTER TABLE webhook_delivery_attempts
    DROP COLUMN IF EXISTS duration_ms,
    DROP COLUMN IF EXISTS response_body_snippet,
    DROP COLUMN IF EXISTS request_body_snippet,
    DROP COLUMN IF EXISTS request_headers_json;
