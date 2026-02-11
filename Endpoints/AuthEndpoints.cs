using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Dapper;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace puresqls.Endpoints;

internal static class AuthEndpoints
{
    public static WebApplication MapAuthEndpoints(this WebApplication app)
    {
        var authGroup = app.MapGroup("/auth")
            .WithTags("Auth")
            .RequireRateLimiting("auth");

        authGroup.MapPost("/register", RegisterAsync);
        authGroup.MapPost("/login", LoginAsync);
        authGroup.MapPost("/refresh", RefreshAsync);
        authGroup.MapPost("/logout", LogoutAsync).RequireAuthorization();
        authGroup.MapPost("/request-password-reset", RequestPasswordResetAsync);
        authGroup.MapPost("/reset-password", ResetPasswordAsync);
        authGroup.MapPost("/request-email-verification", RequestEmailVerificationAsync).RequireAuthorization();
        authGroup.MapPost("/verify-email", VerifyEmailAsync);
        authGroup.MapPost("/introspect", IntrospectAsync);

        return app;
    }

    private static async Task<IResult> RegisterAsync(
        RegisterRequest request,
        NpgsqlDataSource dataSource,
        JwtOptions options,
        SecurityOptions security,
        ILogger<Program> logger)
    {
        if (string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.Password) ||
            string.IsNullOrWhiteSpace(request.Username) ||
            string.IsNullOrWhiteSpace(request.FullName))
        {
            return Results.BadRequest(new { error = "Email, password, username, and fullName are required." });
        }

        if (request.Password.Length < 8)
        {
            return Results.BadRequest(new { error = "Password must be at least 8 characters." });
        }

        await using var connection = await dataSource.OpenConnectionAsync();

        var exists = await connection.ExecuteScalarAsync<int>(
            """
            SELECT 1
            FROM users
            WHERE deleted_at IS NULL
              AND (lower(email) = lower(@Email) OR lower(username) = lower(@Username))
            LIMIT 1
            """,
            new { request.Email, request.Username });

        if (exists == 1)
        {
            return Results.Conflict(new { error = "Email or username already exists." });
        }

        var (hash, salt) = AuthHelpers.HashPassword(request.Password, security.PasswordHashIterations);
        var userId = Guid.NewGuid();

        await connection.ExecuteAsync(
            """
            INSERT INTO users
            (email, password_hash, password_salt, username, full_name, location, id, created_by_id, created_at)
            VALUES
            (@Email, @PasswordHash, @PasswordSalt, @Username, @FullName, @Location, @Id, @CreatedById, now())
            """,
            new
            {
                request.Email,
                PasswordHash = hash,
                PasswordSalt = salt,
                request.Username,
                request.FullName,
                request.Location,
                Id = userId,
                CreatedById = userId
            });

        await AuthHelpers.EnsureRoleAsync(connection, userId, "customer", userId);

        logger.LogInformation("User registered {UserId} {Email}", userId, request.Email);

        var user = new UserRecord(userId, request.Email, request.Username, request.FullName, request.Location, null);
        var tokens = await AuthHelpers.IssueTokensAsync(connection, userId, options);

        return Results.Ok(new AuthResponse(tokens.AccessToken, tokens.RefreshToken, user));
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request,
        NpgsqlDataSource dataSource,
        JwtOptions options,
        SecurityOptions security,
        ILogger<Program> logger)
    {
        if (string.IsNullOrWhiteSpace(request.Identifier) || string.IsNullOrWhiteSpace(request.Password))
        {
            return Results.BadRequest(new { error = "Identifier and password are required." });
        }

        await using var connection = await dataSource.OpenConnectionAsync();

        var user = await connection.QuerySingleOrDefaultAsync<UserWithPassword>(
            """
            SELECT id,
                   email,
                   username,
                   full_name AS FullName,
                   location,
                   password_hash AS PasswordHash,
                   password_salt AS PasswordSalt,
                   failed_login_count AS FailedLoginCount,
                   lockout_until AS LockoutUntil,
                   email_verified_at AS EmailVerifiedAt
            FROM users
            WHERE deleted_at IS NULL
              AND (lower(email) = lower(@Identifier) OR lower(username) = lower(@Identifier))
            LIMIT 1
            """,
            new { request.Identifier });

        if (user is null)
        {
            logger.LogWarning("Invalid login for {Identifier}", request.Identifier);
            return Results.Unauthorized();
        }

        var now = DateTime.UtcNow;
        if (user.LockoutUntil is not null && user.LockoutUntil > now)
        {
            return Results.StatusCode(StatusCodes.Status423Locked);
        }

        if (user.LockoutUntil is not null && user.LockoutUntil <= now)
        {
            await connection.ExecuteAsync(
                "UPDATE users SET failed_login_count = 0, lockout_until = NULL WHERE id = @Id",
                new { user.Id });

            user.FailedLoginCount = 0;
            user.LockoutUntil = null;
        }

        if (!AuthHelpers.VerifyPassword(request.Password, user.PasswordSalt, user.PasswordHash, security.PasswordHashIterations))
        {
            var failedCount = user.FailedLoginCount + 1;
            DateTime? lockoutUntil = null;

            if (failedCount >= security.MaxFailedLoginAttempts)
            {
                lockoutUntil = now.AddMinutes(security.LockoutMinutes);
            }

            await connection.ExecuteAsync(
                """
                UPDATE users
                SET failed_login_count = @FailedCount,
                    lockout_until = @LockoutUntil,
                    updated_at = now(),
                    updated_by_id = @Id
                WHERE id = @Id
                """,
                new { FailedCount = failedCount, LockoutUntil = lockoutUntil, user.Id });

            logger.LogWarning("Invalid login for {Identifier}", request.Identifier);

            if (lockoutUntil is not null)
            {
                return Results.StatusCode(StatusCodes.Status423Locked);
            }

            return Results.Unauthorized();
        }

        await connection.ExecuteAsync(
            """
            UPDATE users
            SET failed_login_count = 0,
                lockout_until = NULL,
                updated_at = now(),
                updated_by_id = @Id
            WHERE id = @Id
            """,
            new { user.Id });

        var tokens = await AuthHelpers.IssueTokensAsync(connection, user.Id, options);
        var userDto = new UserRecord(user.Id, user.Email, user.Username, user.FullName, user.Location, user.EmailVerifiedAt);

        logger.LogInformation("User logged in {UserId}", user.Id);

        return Results.Ok(new AuthResponse(tokens.AccessToken, tokens.RefreshToken, userDto));
    }

    private static async Task<IResult> RefreshAsync(
        RefreshRequest request,
        NpgsqlDataSource dataSource,
        JwtOptions options,
        ILogger<Program> logger)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return Results.BadRequest(new { error = "Refresh token is required." });
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        var tokenHash = AuthHelpers.HashToken(request.RefreshToken);

        var stored = await connection.QuerySingleOrDefaultAsync<RefreshTokenRow>(
            """
            SELECT id,
                   user_id AS UserId,
                   token_hash AS TokenHash,
                   created_at AS CreatedAt,
                   expires_at AS ExpiresAt,
                   revoked_at AS RevokedAt
            FROM refresh_tokens
            WHERE token_hash = @TokenHash
            LIMIT 1
            """,
            new { TokenHash = tokenHash });

        if (stored is null || stored.RevokedAt is not null || stored.ExpiresAt <= DateTime.UtcNow)
        {
            return Results.Unauthorized();
        }

        var user = await connection.QuerySingleOrDefaultAsync<UserRecord>(
            """
            SELECT id,
                   email,
                   username,
                   full_name AS FullName,
                   location,
                   email_verified_at AS EmailVerifiedAt
            FROM users
            WHERE id = @Id AND deleted_at IS NULL
            LIMIT 1
            """,
            new { Id = stored.UserId });

        if (user is null)
        {
            return Results.Unauthorized();
        }

        var newTokens = await AuthHelpers.IssueTokensAsync(connection, user.Id, options);

        await connection.ExecuteAsync(
            """
            UPDATE refresh_tokens
            SET revoked_at = now(),
                replaced_by_token_hash = @NewTokenHash
            WHERE id = @Id
            """,
            new { stored.Id, NewTokenHash = AuthHelpers.HashToken(newTokens.RefreshToken) });

        logger.LogInformation("Refresh token rotated for {UserId}", user.Id);

        return Results.Ok(new AuthResponse(newTokens.AccessToken, newTokens.RefreshToken, user));
    }

    private static async Task<IResult> LogoutAsync(
        LogoutRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource,
        ILogger<Program> logger)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return Results.BadRequest(new { error = "Refresh token is required." });
        }

        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        var tokenHash = AuthHelpers.HashToken(request.RefreshToken);
        await using var connection = await dataSource.OpenConnectionAsync();

        await connection.ExecuteAsync(
            """
            UPDATE refresh_tokens
            SET revoked_at = now()
            WHERE token_hash = @TokenHash
              AND user_id = @UserId
              AND revoked_at IS NULL
            """,
            new { TokenHash = tokenHash, UserId = userId });

        logger.LogInformation("Refresh token revoked for {UserId}", userId);

        return Results.Ok(new { message = "Logged out." });
    }

    private static async Task<IResult> RequestPasswordResetAsync(
        PasswordResetRequest request,
        NpgsqlDataSource dataSource,
        SecurityOptions security,
        IHostEnvironment env,
        ILogger<Program> logger)
    {
        if (string.IsNullOrWhiteSpace(request.Email))
        {
            return Results.BadRequest(new { error = "Email is required." });
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        var userId = await connection.ExecuteScalarAsync<Guid?>(
            """
            SELECT id
            FROM users
            WHERE deleted_at IS NULL AND lower(email) = lower(@Email)
            LIMIT 1
            """,
            new { request.Email });

        if (userId is null)
        {
            return Results.Ok(new { message = "If the account exists, a reset token was issued." });
        }

        await connection.ExecuteAsync(
            "DELETE FROM password_reset_tokens WHERE user_id = @UserId AND used_at IS NULL",
            new { UserId = userId });

        var token = AuthHelpers.GenerateSecureToken();
        var tokenHash = AuthHelpers.HashToken(token);
        var expiresAt = DateTime.UtcNow.AddMinutes(security.PasswordResetTokenMinutes);

        await connection.ExecuteAsync(
            """
            INSERT INTO password_reset_tokens (user_id, token_hash, created_at, expires_at)
            VALUES (@UserId, @TokenHash, now(), @ExpiresAt)
            """,
            new { UserId = userId, TokenHash = tokenHash, ExpiresAt = expiresAt });

        logger.LogInformation("Password reset token issued for {UserId}", userId);

        if (env.IsDevelopment())
        {
            return Results.Ok(new { token });
        }

        return Results.Ok(new { message = "If the account exists, a reset token was issued." });
    }

    private static async Task<IResult> ResetPasswordAsync(
        ResetPasswordRequest request,
        NpgsqlDataSource dataSource,
        SecurityOptions security,
        ILogger<Program> logger)
    {
        if (string.IsNullOrWhiteSpace(request.Token) || string.IsNullOrWhiteSpace(request.NewPassword))
        {
            return Results.BadRequest(new { error = "Token and newPassword are required." });
        }

        if (request.NewPassword.Length < 8)
        {
            return Results.BadRequest(new { error = "Password must be at least 8 characters." });
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        var tokenHash = AuthHelpers.HashToken(request.Token);

        var stored = await connection.QuerySingleOrDefaultAsync<PasswordResetTokenRow>(
            """
            SELECT id,
                   user_id AS UserId,
                   expires_at AS ExpiresAt,
                   used_at AS UsedAt
            FROM password_reset_tokens
            WHERE token_hash = @TokenHash
            LIMIT 1
            """,
            new { TokenHash = tokenHash });

        if (stored is null || stored.UsedAt is not null || stored.ExpiresAt <= DateTime.UtcNow)
        {
            return Results.Unauthorized();
        }

        var (hash, salt) = AuthHelpers.HashPassword(request.NewPassword, security.PasswordHashIterations);

        await connection.ExecuteAsync(
            """
            UPDATE users
            SET password_hash = @PasswordHash,
                password_salt = @PasswordSalt,
                updated_at = now(),
                updated_by_id = @UserId
            WHERE id = @UserId
            """,
            new { PasswordHash = hash, PasswordSalt = salt, stored.UserId });

        await connection.ExecuteAsync(
            "UPDATE password_reset_tokens SET used_at = now() WHERE id = @Id",
            new { stored.Id });

        await connection.ExecuteAsync(
            "DELETE FROM refresh_tokens WHERE user_id = @UserId",
            new { stored.UserId });

        logger.LogInformation("Password reset for {UserId}", stored.UserId);

        return Results.Ok(new { message = "Password updated." });
    }

    private static async Task<IResult> RequestEmailVerificationAsync(
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource,
        SecurityOptions security,
        IHostEnvironment env,
        ILogger<Program> logger)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        var verifiedAt = await connection.ExecuteScalarAsync<DateTime?>(
            "SELECT email_verified_at FROM users WHERE id = @Id AND deleted_at IS NULL",
            new { Id = userId });

        if (verifiedAt is not null)
        {
            return Results.Ok(new { message = "Email already verified." });
        }

        await connection.ExecuteAsync(
            "DELETE FROM email_verification_tokens WHERE user_id = @UserId AND used_at IS NULL",
            new { UserId = userId });

        var token = AuthHelpers.GenerateSecureToken();
        var tokenHash = AuthHelpers.HashToken(token);
        var expiresAt = DateTime.UtcNow.AddHours(security.EmailVerificationTokenHours);

        await connection.ExecuteAsync(
            """
            INSERT INTO email_verification_tokens (user_id, token_hash, created_at, expires_at)
            VALUES (@UserId, @TokenHash, now(), @ExpiresAt)
            """,
            new { UserId = userId, TokenHash = tokenHash, ExpiresAt = expiresAt });

        logger.LogInformation("Email verification token issued for {UserId}", userId);

        if (env.IsDevelopment())
        {
            return Results.Ok(new { token });
        }

        return Results.Ok(new { message = "Verification token issued." });
    }

    private static async Task<IResult> VerifyEmailAsync(
        VerifyEmailRequest request,
        NpgsqlDataSource dataSource,
        ILogger<Program> logger)
    {
        if (string.IsNullOrWhiteSpace(request.Token))
        {
            return Results.BadRequest(new { error = "Token is required." });
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        var tokenHash = AuthHelpers.HashToken(request.Token);

        var stored = await connection.QuerySingleOrDefaultAsync<EmailVerificationTokenRow>(
            """
            SELECT id,
                   user_id AS UserId,
                   expires_at AS ExpiresAt,
                   used_at AS UsedAt
            FROM email_verification_tokens
            WHERE token_hash = @TokenHash
            LIMIT 1
            """,
            new { TokenHash = tokenHash });

        if (stored is null || stored.UsedAt is not null || stored.ExpiresAt <= DateTime.UtcNow)
        {
            return Results.Unauthorized();
        }

        await connection.ExecuteAsync(
            """
            UPDATE users
            SET email_verified_at = now(),
                updated_at = now(),
                updated_by_id = @UserId
            WHERE id = @UserId
            """,
            new { stored.UserId });

        await connection.ExecuteAsync(
            "UPDATE email_verification_tokens SET used_at = now() WHERE id = @Id",
            new { stored.Id });

        logger.LogInformation("Email verified for {UserId}", stored.UserId);

        return Results.Ok(new { message = "Email verified." });
    }

    private static IResult IntrospectAsync(
        IntrospectRequest request,
        HttpRequest httpRequest,
        SecurityOptions security,
        TokenValidationParameters tokenValidationParameters)
    {
        if (string.IsNullOrWhiteSpace(security.IntrospectionKey))
        {
            return Results.Problem("Introspection key is not configured.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (!httpRequest.Headers.TryGetValue("X-Introspection-Key", out var provided) ||
            !string.Equals(provided.ToString(), security.IntrospectionKey, StringComparison.Ordinal))
        {
            return Results.Unauthorized();
        }

        if (string.IsNullOrWhiteSpace(request.Token))
        {
            return Results.BadRequest(new { error = "Token is required." });
        }

        var token = request.Token.Trim();
        if (token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            token = token["Bearer ".Length..];
        }

        var handler = new JwtSecurityTokenHandler
        {
            MapInboundClaims = false
        };

        try
        {
            var principal = handler.ValidateToken(token, tokenValidationParameters, out var validatedToken);
            var jwt = validatedToken as JwtSecurityToken;

            return Results.Ok(new
            {
                active = true,
                sub = principal.FindFirstValue(JwtRegisteredClaimNames.Sub) ??
                      principal.FindFirstValue(ClaimTypes.NameIdentifier),
                exp = jwt?.ValidTo,
                iss = jwt?.Issuer,
                aud = jwt?.Audiences.FirstOrDefault()
            });
        }
        catch
        {
            return Results.Ok(new { active = false });
        }
    }
}
