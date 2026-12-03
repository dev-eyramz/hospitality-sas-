# Product

<!-- impeccable:product-schema 1 -->

## Platform
web

## Users
- Tenant owners and managers configure hospitality operations, billing, and customer-facing services.
- Tenant customers and guests use the tenant storefront.
- Delivery riders use a separate rider portal, not the storefront.
- Group and institution administrators are set up by a tenant for one active contract entity and use a tenant-issued link to access that entity's dashboard.
- Entity members use individual meal-order links shared by their group administrator.

## Product Purpose
Hospitality SaaS for tenants to operate food service and hotel workflows, offer online storefront ordering, and manage group meal contracts.

## Capabilities and Constraints
- Tenant-configurable business values should come from persisted data or explicit tenant/platform configuration rather than fixed code defaults.
- Storefront editing combines reorderable sections with freeform placement and resizing within a section, with responsive preview.
- The tenant sets up a group or institution entity and registers its administrator before issuing the dashboard link. The administrator can create or edit a contract for that entity using plans offered by the tenant, and can manage that entity's members and orders. The administrator cannot access or create contracts for another entity.
- A member ordering link is single-use per ordering period; one submission can contain multiple meal selections. The group administrator can issue another link for a later period.
- Group administrators can top up only their own entity's credit using collection methods enabled for the tenant, including mobile money or card when configured.
- The storefront is for tenant customers and guests. Rider registration and sign-in remain separate from storefront registration and authentication.

## Product Principles
- Tenant and platform configuration is the source of truth for business values.
- Keep tenant, group-administrator, member, guest, and rider capabilities clearly scoped.
- Make customer-facing workflows usable without granting access to unrelated tenant entities.
