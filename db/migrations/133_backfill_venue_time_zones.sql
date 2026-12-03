UPDATE venues AS venue
SET timezone = tenant.timezone
FROM tenants AS tenant
WHERE venue.tenant_id = tenant.id
  AND venue.timezone IS NULL;
