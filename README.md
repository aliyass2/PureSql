# PureSql

## Flyway
1. Install Flyway CLI and ensure `flyway` is on your PATH.
2. Copy `flyway.conf.example` to `flyway.conf` and update the connection values.
3. Add SQL migrations in `migrations/` using names like `V1__init.sql`.
4. Run migrations:

```powershell
./scripts/flyway.ps1 info
./scripts/flyway.ps1 migrate
```
