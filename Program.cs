using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Dapper;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy());

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("general", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 100,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

var connectionString = builder.Configuration.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("Missing ConnectionStrings:Default. Set via user-secrets or environment variable ConnectionStrings__Default.");
}

builder.Services.AddSingleton(NpgsqlDataSource.Create(connectionString));

var jwtOptions = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
if (string.IsNullOrWhiteSpace(jwtOptions.Key))
{
    throw new InvalidOperationException("Missing Jwt:Key. Set via user-secrets or environment variable Jwt__Key.");
}

var securityOptions = builder.Configuration.GetSection("Security").Get<SecurityOptions>() ?? new SecurityOptions();

builder.Services.AddSingleton(jwtOptions);
builder.Services.AddSingleton(securityOptions);

var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Key));
var tokenValidationParameters = new TokenValidationParameters
{
    ValidateIssuerSigningKey = true,
    IssuerSigningKey = signingKey,
    ValidateIssuer = true,
    ValidIssuer = jwtOptions.Issuer,
    ValidateAudience = true,
    ValidAudience = jwtOptions.Audience,
    ValidateLifetime = true,
    ClockSkew = TimeSpan.FromSeconds(30)
};

builder.Services.AddSingleton(tokenValidationParameters);

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = tokenValidationParameters;
    });

builder.Services.AddAuthorization();
var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseRateLimiter();

app.Use(async (context, next) =>
{
    var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Request");
    using var scope = logger.BeginScope(new Dictionary<string, object>
    {
        ["TraceId"] = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier
    });
    await next();
});

app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health").AllowAnonymous();

await EnsureAdminUserAsync(app.Services);

var authGroup = app.MapGroup("/auth")
    .WithTags("Auth")
    .RequireRateLimiting("auth");

authGroup.MapPost("/register", async (
    RegisterRequest request,
    NpgsqlDataSource dataSource,
    JwtOptions options,
    SecurityOptions security,
    ILogger<Program> logger) =>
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

    var (hash, salt) = HashPassword(request.Password, security.PasswordHashIterations);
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

    logger.LogInformation("User registered {UserId} {Email}", userId, request.Email);

    var user = new UserRecord(userId, request.Email, request.Username, request.FullName, request.Location, null);
    var tokens = await IssueTokensAsync(connection, userId, options);

    return Results.Ok(new AuthResponse(tokens.AccessToken, tokens.RefreshToken, user));
});

authGroup.MapPost("/login", async (
    LoginRequest request,
    NpgsqlDataSource dataSource,
    JwtOptions options,
    SecurityOptions security,
    ILogger<Program> logger) =>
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

    if (!VerifyPassword(request.Password, user.PasswordSalt, user.PasswordHash, security.PasswordHashIterations))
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

    var tokens = await IssueTokensAsync(connection, user.Id, options);
    var userDto = new UserRecord(user.Id, user.Email, user.Username, user.FullName, user.Location, user.EmailVerifiedAt);

    logger.LogInformation("User logged in {UserId}", user.Id);

    return Results.Ok(new AuthResponse(tokens.AccessToken, tokens.RefreshToken, userDto));
});

authGroup.MapPost("/refresh", async (
    RefreshRequest request,
    NpgsqlDataSource dataSource,
    JwtOptions options,
    ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(request.RefreshToken))
    {
        return Results.BadRequest(new { error = "Refresh token is required." });
    }

    await using var connection = await dataSource.OpenConnectionAsync();
    var tokenHash = HashToken(request.RefreshToken);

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

    var newTokens = await IssueTokensAsync(connection, user.Id, options);

    await connection.ExecuteAsync(
        """
        UPDATE refresh_tokens
        SET revoked_at = now(),
            replaced_by_token_hash = @NewTokenHash
        WHERE id = @Id
        """,
        new { stored.Id, NewTokenHash = HashToken(newTokens.RefreshToken) });

    logger.LogInformation("Refresh token rotated for {UserId}", user.Id);

    return Results.Ok(new AuthResponse(newTokens.AccessToken, newTokens.RefreshToken, user));
});

authGroup.MapPost("/logout", async (
    LogoutRequest request,
    ClaimsPrincipal principal,
    NpgsqlDataSource dataSource,
    ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(request.RefreshToken))
    {
        return Results.BadRequest(new { error = "Refresh token is required." });
    }

    var userId = TryGetUserId(principal);
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    var tokenHash = HashToken(request.RefreshToken);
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
}).RequireAuthorization();

authGroup.MapPost("/request-password-reset", async (
    PasswordResetRequest request,
    NpgsqlDataSource dataSource,
    SecurityOptions security,
    IHostEnvironment env,
    ILogger<Program> logger) =>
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

    var token = GenerateSecureToken();
    var tokenHash = HashToken(token);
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
});

authGroup.MapPost("/reset-password", async (
    ResetPasswordRequest request,
    NpgsqlDataSource dataSource,
    SecurityOptions security,
    ILogger<Program> logger) =>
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
    var tokenHash = HashToken(request.Token);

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

    var (hash, salt) = HashPassword(request.NewPassword, security.PasswordHashIterations);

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
});

authGroup.MapPost("/request-email-verification", async (
    ClaimsPrincipal principal,
    NpgsqlDataSource dataSource,
    SecurityOptions security,
    IHostEnvironment env,
    ILogger<Program> logger) =>
{
    var userId = TryGetUserId(principal);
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

    var token = GenerateSecureToken();
    var tokenHash = HashToken(token);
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
}).RequireAuthorization();

authGroup.MapPost("/verify-email", async (
    VerifyEmailRequest request,
    NpgsqlDataSource dataSource,
    ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(request.Token))
    {
        return Results.BadRequest(new { error = "Token is required." });
    }

    await using var connection = await dataSource.OpenConnectionAsync();
    var tokenHash = HashToken(request.Token);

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
});

authGroup.MapPost("/introspect", (
    IntrospectRequest request,
    HttpRequest httpRequest,
    SecurityOptions security,
    TokenValidationParameters tokenValidationParameters) =>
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

    var handler = new JwtSecurityTokenHandler();

    try
    {
        var principal = handler.ValidateToken(token, tokenValidationParameters, out var validatedToken);
        var jwt = validatedToken as JwtSecurityToken;

        return Results.Ok(new
        {
            active = true,
            sub = principal.FindFirstValue(JwtRegisteredClaimNames.Sub),
            exp = jwt?.ValidTo,
            iss = jwt?.Issuer,
            aud = jwt?.Audiences.FirstOrDefault()
        });
    }
    catch
    {
        return Results.Ok(new { active = false });
    }
});

var usersGroup = app.MapGroup("/users")
    .WithTags("Users")
    .RequireAuthorization()
    .RequireRateLimiting("general");

usersGroup.MapGet("/", async (
    ClaimsPrincipal principal,
    NpgsqlDataSource dataSource) =>
{
    var userId = TryGetUserId(principal);
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    await using var connection = await dataSource.OpenConnectionAsync();
    if (!await IsAdminAsync(connection, userId.Value))
    {
        return Results.Forbid();
    }

    var users = await connection.QueryAsync<UserRecord>(
        """
        SELECT id,
               email,
               username,
               full_name AS FullName,
               location,
               email_verified_at AS EmailVerifiedAt
        FROM users
        WHERE deleted_at IS NULL
        ORDER BY created_at
        """
    );

    return Results.Ok(users);
});

usersGroup.MapGet("/me", async (
    ClaimsPrincipal principal,
    NpgsqlDataSource dataSource) =>
{
    var userId = TryGetUserId(principal);
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    await using var connection = await dataSource.OpenConnectionAsync();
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
        new { Id = userId });

    return user is null ? Results.NotFound() : Results.Ok(user);
});

usersGroup.MapGet("/{id:guid}", async (
    Guid id,
    ClaimsPrincipal principal,
    NpgsqlDataSource dataSource) =>
{
    var userId = TryGetUserId(principal);
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    await using var connection = await dataSource.OpenConnectionAsync();
    if (userId != id && !await IsAdminAsync(connection, userId.Value))
    {
        return Results.Forbid();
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
        new { Id = id });

    return user is null ? Results.NotFound() : Results.Ok(user);
});

usersGroup.MapPatch("/{id:guid}", async (
    Guid id,
    UpdateUserRequest request,
    ClaimsPrincipal principal,
    NpgsqlDataSource dataSource) =>
{
    var userId = TryGetUserId(principal);
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    await using var connection = await dataSource.OpenConnectionAsync();
    if (userId != id && !await IsAdminAsync(connection, userId.Value))
    {
        return Results.Forbid();
    }

    var updated = await connection.ExecuteAsync(
        """
        UPDATE users
        SET full_name = COALESCE(@FullName, full_name),
            location = COALESCE(@Location, location),
            updated_at = now(),
            updated_by_id = @UpdatedById
        WHERE id = @Id AND deleted_at IS NULL
        """,
        new { Id = id, request.FullName, request.Location, UpdatedById = userId });

    return updated == 0 ? Results.NotFound() : Results.Ok(new { message = "User updated." });
});

usersGroup.MapDelete("/{id:guid}", async (
    Guid id,
    ClaimsPrincipal principal,
    NpgsqlDataSource dataSource) =>
{
    var userId = TryGetUserId(principal);
    if (userId is null)
    {
        return Results.Unauthorized();
    }

    await using var connection = await dataSource.OpenConnectionAsync();
    if (userId != id && !await IsAdminAsync(connection, userId.Value))
    {
        return Results.Forbid();
    }

    var updated = await connection.ExecuteAsync(
        """
        UPDATE users
        SET deleted_at = now(),
            deleted_by_id = @DeletedById
        WHERE id = @Id AND deleted_at IS NULL
        """,
        new { Id = id, DeletedById = userId });

    await connection.ExecuteAsync(
        "DELETE FROM refresh_tokens WHERE user_id = @UserId",
        new { UserId = id });

    return updated == 0 ? Results.NotFound() : Results.Ok(new { message = "User deleted." });
});

app.Run();

static async Task EnsureAdminUserAsync(IServiceProvider services)
{
    using var scope = services.CreateScope();
    var dataSource = scope.ServiceProvider.GetRequiredService<NpgsqlDataSource>();
    var security = scope.ServiceProvider.GetRequiredService<SecurityOptions>();

    await using var connection = await dataSource.OpenConnectionAsync();

    var exists = await connection.ExecuteScalarAsync<int>(
        """
        SELECT 1
        FROM users
        WHERE deleted_at IS NULL AND lower(username) = lower(@Username)
        LIMIT 1
        """,
        new { Username = "admin" });

    if (exists == 1)
    {
        return;
    }

    var (hash, salt) = HashPassword("Admin@123", security.PasswordHashIterations);
    var id = Guid.NewGuid();

    await connection.ExecuteAsync(
        """
        INSERT INTO users
        (email, password_hash, password_salt, username, full_name, location, id, created_by_id, created_at, email_verified_at)
        VALUES
        (@Email, @PasswordHash, @PasswordSalt, @Username, @FullName, @Location, @Id, @CreatedById, now(), now())
        """,
        new
        {
            Email = "admin@local",
            PasswordHash = hash,
            PasswordSalt = salt,
            Username = "admin",
            FullName = "Admin",
            Location = "system",
            Id = id,
            CreatedById = id
        });
}

static (string Hash, string Salt) HashPassword(string password, int iterations)
{
    var safeIterations = Math.Max(iterations, 100_000);
    var salt = RandomNumberGenerator.GetBytes(16);
    var hash = Rfc2898DeriveBytes.Pbkdf2(
        password,
        salt,
        safeIterations,
        HashAlgorithmName.SHA256,
        32);

    return (Convert.ToBase64String(hash), Convert.ToBase64String(salt));
}

static bool VerifyPassword(string password, string saltBase64, string expectedHashBase64, int iterations)
{
    var safeIterations = Math.Max(iterations, 100_000);
    var salt = Convert.FromBase64String(saltBase64);
    var hash = Rfc2898DeriveBytes.Pbkdf2(
        password,
        salt,
        safeIterations,
        HashAlgorithmName.SHA256,
        32);

    var expectedHash = Convert.FromBase64String(expectedHashBase64);
    return CryptographicOperations.FixedTimeEquals(hash, expectedHash);
}

static async Task<TokenPair> IssueTokensAsync(NpgsqlConnection connection, Guid userId, JwtOptions options)
{
    var accessToken = GenerateAccessToken(userId, options);
    var refreshToken = GenerateSecureToken();
    var refreshTokenHash = HashToken(refreshToken);
    var expiresAt = DateTime.UtcNow.AddDays(options.RefreshTokenDays);

    await connection.ExecuteAsync(
        """
        INSERT INTO refresh_tokens
        (user_id, token_hash, created_at, expires_at)
        VALUES
        (@UserId, @TokenHash, now(), @ExpiresAt)
        """,
        new { UserId = userId, TokenHash = refreshTokenHash, ExpiresAt = expiresAt });

    return new TokenPair(accessToken, refreshToken);
}

static string GenerateAccessToken(Guid userId, JwtOptions options)
{
    var claims = new[]
    {
        new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
        new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
    };

    var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.Key));
    var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

    var token = new JwtSecurityToken(
        issuer: options.Issuer,
        audience: options.Audience,
        claims: claims,
        expires: DateTime.UtcNow.AddMinutes(options.AccessTokenMinutes),
        signingCredentials: credentials);

    return new JwtSecurityTokenHandler().WriteToken(token);
}

static string GenerateSecureToken()
{
    var bytes = RandomNumberGenerator.GetBytes(64);
    return Convert.ToBase64String(bytes);
}

static string HashToken(string token)
{
    var bytes = Encoding.UTF8.GetBytes(token);
    var hash = SHA256.HashData(bytes);
    return Convert.ToBase64String(hash);
}

static Guid? TryGetUserId(ClaimsPrincipal principal)
{
    var sub = principal.FindFirstValue(JwtRegisteredClaimNames.Sub);
    return Guid.TryParse(sub, out var id) ? id : null;
}

static async Task<bool> IsAdminAsync(NpgsqlConnection connection, Guid userId)
{
    var username = await connection.ExecuteScalarAsync<string?>(
        "SELECT username FROM users WHERE id = @Id AND deleted_at IS NULL",
        new { Id = userId });

    return string.Equals(username, "admin", StringComparison.OrdinalIgnoreCase);
}

sealed record JwtOptions
{
    public string Issuer { get; init; } = "PureSql";
    public string Audience { get; init; } = "PureSql";
    public string Key { get; init; } = string.Empty;
    public int AccessTokenMinutes { get; init; } = 15;
    public int RefreshTokenDays { get; init; } = 7;
}

sealed record SecurityOptions
{
    public int PasswordHashIterations { get; init; } = 200_000;
    public int MaxFailedLoginAttempts { get; init; } = 5;
    public int LockoutMinutes { get; init; } = 15;
    public int PasswordResetTokenMinutes { get; init; } = 30;
    public int EmailVerificationTokenHours { get; init; } = 24;
    public string IntrospectionKey { get; init; } = string.Empty;
}

sealed record RegisterRequest(string Email, string Password, string Username, string FullName, string? Location);

sealed record LoginRequest(string Identifier, string Password);

sealed record RefreshRequest(string RefreshToken);

sealed record LogoutRequest(string RefreshToken);

sealed record PasswordResetRequest(string Email);

sealed record ResetPasswordRequest(string Token, string NewPassword);

sealed record VerifyEmailRequest(string Token);

sealed record IntrospectRequest(string Token);

sealed record UpdateUserRequest(string? FullName, string? Location);

sealed record AuthResponse(string AccessToken, string RefreshToken, UserRecord User);

sealed record TokenPair(string AccessToken, string RefreshToken);

sealed record UserRecord(
    Guid Id,
    string Email,
    string Username,
    string FullName,
    string? Location,
    DateTime? EmailVerifiedAt);

sealed class UserWithPassword
{
    public Guid Id { get; set; }
    public string Email { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string? Location { get; set; }
    public string PasswordHash { get; set; } = string.Empty;
    public string PasswordSalt { get; set; } = string.Empty;
    public int FailedLoginCount { get; set; }
    public DateTime? LockoutUntil { get; set; }
    public DateTime? EmailVerifiedAt { get; set; }
}

sealed class RefreshTokenRow
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}

sealed class PasswordResetTokenRow
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
}

sealed class EmailVerificationTokenRow
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
}
