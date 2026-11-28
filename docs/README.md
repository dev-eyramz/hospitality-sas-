# Hospitality SaaS engineering documentation

This is the system documentation set, organized by concern:

- [System overview, technology inventory, setup, and operator guide](system-overview.md)
- [API surface, code/module map, and class architecture](api-and-modules.md)
- [Database model, tenant isolation, and schema inventory](data-model.md)
- [Workflow diagrams, transaction integrity, and recovery behavior](transactions-and-reliability.md)
- [Finance, hotel PMS, payroll, and storefront implementation notes](../HOSPITALITY_MODULE_WORKFLOWS.md)

## Source-of-truth map

| Concern | Primary source |
|---|---|
| API composition and middleware | [`Program.cs`](../src/HospitalitySaaS.Api/Program.cs) |
| HTTP endpoints | [`src/HospitalitySaaS.Api/Controllers/`](../src/HospitalitySaaS.Api/Controllers/) |
| Business workflows | [`src/HospitalitySaaS.Application/`](../src/HospitalitySaaS.Application/) |
| Domain entities and state enums | [`src/HospitalitySaaS.Domain/Entities/`](../src/HospitalitySaaS.Domain/Entities/) |
| EF Core mappings, RLS, and interceptors | [`src/HospitalitySaaS.Infrastructure/Persistence/`](../src/HospitalitySaaS.Infrastructure/Persistence/) |
| Database schema and migration runner | [`db/migrations/`](../db/migrations/) and [`db/migrate.sh`](../db/migrate.sh) |
| Management SPA | [`ui/`](../ui/) |
| Public customer storefront | [`storefront/`](../storefront/) |
| Local container stack | [`docker-compose.yml`](../docker-compose.yml), [`Dockerfile`](../Dockerfile) |

This documentation describes the checked-in source. Deployment-specific secrets and live customer data are intentionally excluded. SQL migrations are authoritative for exact constraints and column definitions; the ERDs here are navigational views of the main relationships, not replacements for the DDL.

