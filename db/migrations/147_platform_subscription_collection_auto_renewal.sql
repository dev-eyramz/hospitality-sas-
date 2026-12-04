-- Existing auto-renewal consent was tied to tenant-wallet payouts. Require
-- tenants to opt in again before scheduling renewals through the platform API.
UPDATE tenant_subscriptions
SET auto_renew = FALSE,
    next_payment_attempt = NULL
WHERE auto_renew;
