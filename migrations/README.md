# Migrations

Flyway SQL migrations for PostgreSQL live in this folder.

## Naming
Use `V{number}__{description}.sql`, for example:
- `V1__init.sql`
- `V7__ecommerce_rbac_catalog_inventory.sql`

## Current timeline
- `V1__init.sql`
- `V2__reorder_users_columns.sql`
- `V3__password_hash_salt.sql`
- `V4__refresh_tokens.sql`
- `V5__user_security_fields.sql`
- `V6__password_reset_and_email_verification.sql`
- `V7__ecommerce_rbac_catalog_inventory.sql`
- `V8__ecommerce_cart_and_orders.sql`
- `V9__ecommerce_payments_shipments_and_audit.sql`

## Run migrations
```powershell
./scripts/flyway.ps1 info
./scripts/flyway.ps1 migrate
```
