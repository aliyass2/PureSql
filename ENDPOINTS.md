# API Endpoints

All endpoints are minimal API routes defined in `Program.cs`. Auth endpoints are rate-limited to 10/min/IP, others to 100/min/IP.

## Auth

1. `POST /auth/register`
   - Creates a new user.
   - Requires: `email`, `password`, `username`, `fullName` (optional `location`).
   - Returns access + refresh tokens and user info.
2. `POST /auth/login`
   - Logs in using `identifier` (email or username) + `password`.
   - Enforces lockout after repeated failures.
   - Returns access + refresh tokens and user info.
3. `POST /auth/refresh`
   - Rotates refresh token and returns a new token pair.
   - Requires `refreshToken`.
4. `POST /auth/logout`
   - Revokes a refresh token (requires auth).
   - Requires `refreshToken`.
5. `POST /auth/request-password-reset`
   - Issues a password reset token.
   - Requires `email`.
   - In Development, returns the token in the response.
6. `POST /auth/reset-password`
   - Resets a password using a token.
   - Requires `token` and `newPassword`.
7. `POST /auth/request-email-verification`
   - Issues an email verification token (requires auth).
   - In Development, returns the token in the response.
8. `POST /auth/verify-email`
   - Verifies email using a token.
   - Requires `token`.
9. `POST /auth/introspect`
   - Validates a JWT and returns `active` status plus basic claims.
   - Requires header `X-Introspection-Key`.

## Users

1. `GET /users`
   - Returns all users (admin only).
2. `GET /users/me`
   - Returns the current user profile.
3. `GET /users/{id}`
   - Returns a specific user (self or admin).
4. `PATCH /users/{id}`
   - Updates `fullName` and/or `location` (self or admin).
5. `DELETE /users/{id}`
   - Soft-deletes a user (self or admin) and clears refresh tokens.

## Ops

1. `GET /health`
   - Basic health check endpoint.
