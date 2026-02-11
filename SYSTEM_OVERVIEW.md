# PureSql System Overview

## 1) What this system is
`puresqls` is a `.NET 9` minimal API for authentication and basic user management, backed by PostgreSQL.
It uses direct SQL with `Dapper` + `Npgsql` and manages schema changes through `Flyway` migrations.

## 2) Tech stack
- Runtime: `ASP.NET Core` minimal APIs (`net9.0`)
- Data access: `Dapper`, `Npgsql`
- Database: `PostgreSQL`
- Auth: `JWT` access tokens + hashed refresh tokens
- API docs: `Swashbuckle` (Swagger in Development)
- Migrations: `Flyway` (`migrations/` + `scripts/flyway.ps1`)

## 3) High-level architecture
- `Program.cs`
  - Configures logging, health checks, rate limiting, JWT auth, and endpoint registration.
  - Builds shared services (`NpgsqlDataSource`, `JwtOptions`, `SecurityOptions`).
  - Seeds default admin user on startup.
- `Endpoints/AuthEndpoints.cs`
  - Register, login, refresh, logout, password reset, email verification, introspection.
- `Endpoints/UserEndpoints.cs`
  - User profile and admin-facing user operations.
- `Endpoints/HealthEndpoints.cs`
  - Liveness endpoint.
- `Endpoints/AuthHelpers.cs`
  - Password hashing/verification, token generation/hashing, admin checks.
- `Endpoints/Models.cs`
  - Request/response DTOs and security options.
- `Entities/`
  - Base and user entities for domain shape consistency.

## 4) Request pipeline
`HTTPS Redirection` -> `Rate Limiter` -> `Request Trace Scope` -> `Authentication` -> `Authorization` -> `Endpoint`.

Notes:
- JSON console logging is enabled.
- Each request gets a `TraceId` logging scope.
- Swagger UI is enabled only in Development.

## 5) Security design
- Passwords:
  - Stored as `password_hash` + `password_salt`.
  - PBKDF2 (`SHA256`), minimum `100,000` iterations (default config `200,000`).
- Access tokens:
  - JWT signed with symmetric key (`Jwt:Key`).
  - Include `sub` (user id) and `jti`.
- Refresh tokens:
  - Random 64-byte tokens returned to clients.
  - Only `SHA256` hash is stored in DB.
  - Rotation on refresh, revocation on logout and after password reset.
- Account protection:
  - Login lockout after failed attempts (`MaxFailedLoginAttempts`, `LockoutMinutes`).
  - Rate limiting: `auth` 10 req/min/IP, `general` 100 req/min/IP.
- Email/Password recovery:
  - Password reset and email verification use one-time hashed tokens with expiry and used flags.
- Introspection endpoint:
  - Requires `X-Introspection-Key` header (`Security:IntrospectionKey`).

## 6) Database schema (via Flyway)
Main tables:
- `users`
  - Core profile: `email`, `username`, `full_name`, `location`
  - Security: `password_hash`, `password_salt`, `email_verified_at`, `failed_login_count`, `lockout_until`
  - Audit/soft-delete: `created_*`, `updated_*`, `deleted_*`
  - Uniqueness: case-insensitive indexes on email and username
- `refresh_tokens`
  - Per-user refresh token hashes, expiry, revocation, replacement hash
- `password_reset_tokens`
  - Hashed one-time tokens for password reset
- `email_verification_tokens`
  - Hashed one-time tokens for email verification

Migration timeline:
- `V1__init.sql`: initial `users` table + indexes
- `V2__reorder_users_columns.sql`: users table rebuild/reorder
- `V3__password_hash_salt.sql`: move from `password` to hash/salt model
- `V4__refresh_tokens.sql`: refresh token storage
- `V5__user_security_fields.sql`: lockout + email verification fields
- `V6__password_reset_and_email_verification.sql`: reset/verification token tables

## 7) API surface
Auth:
- `POST /auth/register`
- `POST /auth/login`
- `POST /auth/refresh`
- `POST /auth/logout` (authorized)
- `POST /auth/request-password-reset`
- `POST /auth/reset-password`
- `POST /auth/request-email-verification` (authorized)
- `POST /auth/verify-email`
- `POST /auth/introspect` (requires introspection key header)

Users:
- `GET /users` (admin only)
- `GET /users/me` (authorized)
- `GET /users/{id}` (self or admin)
- `PATCH /users/{id}` (self or admin)
- `DELETE /users/{id}` (self or admin, soft delete + refresh token cleanup)

Ops:
- `GET /health`

## 8) Configuration
Required secrets/config:
- `ConnectionStrings:Default` (env var: `ConnectionStrings__Default`)
- `Jwt:Key` (env var: `Jwt__Key`)
- `Security:IntrospectionKey` (env var: `Security__IntrospectionKey`)
- `Security:PaymentWebhookKey` (env var: `Security__PaymentWebhookKey`)

Important defaults (`appsettings.json`):
- `Jwt:Issuer = PureSql`
- `Jwt:Audience = PureSql`
- `Jwt:AccessTokenMinutes = 15`
- `Jwt:RefreshTokenDays = 7`
- `Security:PasswordHashIterations = 200000`
- `Security:MaxFailedLoginAttempts = 5`
- `Security:LockoutMinutes = 15`
- `Security:PasswordResetTokenMinutes = 30`
- `Security:EmailVerificationTokenHours = 24`

## 9) Development and operations
- Launch URLs (Development): `http://localhost:5029` and `https://localhost:7111`
- Run migrations:
  - `./scripts/flyway.ps1 info`
  - `./scripts/flyway.ps1 migrate`
- Run API:
  - `dotnet run`
- API testing assets:
  - `collc.json` Postman collection
  - `ENDPOINTS.md` endpoint quick reference

## 10) Startup seed behavior
On application startup, if username `admin` does not exist, the system creates:
- Username: `admin`
- Email: `admin@local`
- Password: `Admin@123`

For production, replace this credential strategy with environment-specific bootstrap logic.
