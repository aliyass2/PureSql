# Security and Ops Hardening Steps

1. Added migrations for auth hardening. The files are `migrations/V5__user_security_fields.sql` and `migrations/V6__password_reset_and_email_verification.sql`.
2. Switched sensitive configuration to secrets and environment variables. Use `ConnectionStrings__Default`, `Jwt__Key`, and `Security__IntrospectionKey`.
3. Added rate limiting and account lockout. Auth endpoints are limited to 10 requests per minute per IP, general endpoints to 100 per minute, and failed logins lock the account after 5 attempts for 15 minutes.
4. Added structured logging and tracing. JSON console logging is enabled and each request is tagged with a `TraceId` scope for correlation.
5. Added health checks. `/health` returns a basic healthy response.
6. Added auth endpoints and token management. Endpoints include `POST /auth/register`, `POST /auth/login`, `POST /auth/refresh`, `POST /auth/logout`, `POST /auth/request-password-reset`, `POST /auth/reset-password`, `POST /auth/request-email-verification`, `POST /auth/verify-email`, and `POST /auth/introspect`.
7. Added user management endpoints. Endpoints include `GET /users`, `GET /users/me`, `GET /users/{id}`, `PATCH /users/{id}`, and `DELETE /users/{id}`.
8. Seeded an admin user on startup if missing. Username is `admin` and password is `Admin@123`.

## How to Run

1. Set secrets for local development.

```powershell
dotnet user-secrets set "ConnectionStrings:Default" "Host=localhost;Port=5432;Database=puresqls;Username=postgres;Password=postgres"
dotnet user-secrets set "Jwt:Key" "YOUR_LONG_RANDOM_SECRET"
dotnet user-secrets set "Security:IntrospectionKey" "YOUR_INTROSPECTION_KEY"
```

2. Run Flyway migrations.

```powershell
./scripts/flyway.ps1 migrate
```

3. Run the API.

```powershell
dotnet run
```
