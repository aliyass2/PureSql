namespace puresqls.Endpoints;

internal sealed record JwtOptions
{
    public string Issuer { get; init; } = "PureSql";
    public string Audience { get; init; } = "PureSql";
    public string Key { get; init; } = string.Empty;
    public int AccessTokenMinutes { get; init; } = 15;
    public int RefreshTokenDays { get; init; } = 7;
}

internal sealed record SecurityOptions
{
    public int PasswordHashIterations { get; init; } = 200_000;
    public int MaxFailedLoginAttempts { get; init; } = 5;
    public int LockoutMinutes { get; init; } = 15;
    public int PasswordResetTokenMinutes { get; init; } = 30;
    public int EmailVerificationTokenHours { get; init; } = 24;
    public string IntrospectionKey { get; init; } = string.Empty;
    public string PaymentWebhookKey { get; init; } = string.Empty;
}

internal sealed record RegisterRequest(string Email, string Password, string Username, string FullName, string? Location);

internal sealed record LoginRequest(string Identifier, string Password);

internal sealed record RefreshRequest(string RefreshToken);

internal sealed record LogoutRequest(string RefreshToken);

internal sealed record PasswordResetRequest(string Email);

internal sealed record ResetPasswordRequest(string Token, string NewPassword);

internal sealed record VerifyEmailRequest(string Token);

internal sealed record IntrospectRequest(string Token);

internal sealed record UpdateUserRequest(string? FullName, string? Location);

internal sealed record AuthResponse(string AccessToken, string RefreshToken, UserRecord User);

internal sealed record TokenPair(string AccessToken, string RefreshToken);

internal sealed record UserRecord(
    Guid Id,
    string Email,
    string Username,
    string FullName,
    string? Location,
    DateTime? EmailVerifiedAt);

internal sealed class UserWithPassword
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

internal sealed class RefreshTokenRow
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}

internal sealed class PasswordResetTokenRow
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
}

internal sealed class EmailVerificationTokenRow
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
}
