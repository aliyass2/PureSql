using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace puresqls.Endpoints;

internal static class AuthHelpers
{
    public static async Task EnsureAdminUserAsync(IServiceProvider services)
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

    public static (string Hash, string Salt) HashPassword(string password, int iterations)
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

    public static bool VerifyPassword(string password, string saltBase64, string expectedHashBase64, int iterations)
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

    public static async Task<TokenPair> IssueTokensAsync(NpgsqlConnection connection, Guid userId, JwtOptions options)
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

    public static string GenerateAccessToken(Guid userId, JwtOptions options)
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

    public static string GenerateSecureToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(64);
        return Convert.ToBase64String(bytes);
    }

    public static string HashToken(string token)
    {
        var bytes = Encoding.UTF8.GetBytes(token);
        var hash = SHA256.HashData(bytes);
        return Convert.ToBase64String(hash);
    }

    public static Guid? TryGetUserId(ClaimsPrincipal principal)
    {
        var sub = principal.FindFirstValue(JwtRegisteredClaimNames.Sub);
        return Guid.TryParse(sub, out var id) ? id : null;
    }

    public static async Task<bool> IsAdminAsync(NpgsqlConnection connection, Guid userId)
    {
        var username = await connection.ExecuteScalarAsync<string?>(
            "SELECT username FROM users WHERE id = @Id AND deleted_at IS NULL",
            new { Id = userId });

        return string.Equals(username, "admin", StringComparison.OrdinalIgnoreCase);
    }
}
