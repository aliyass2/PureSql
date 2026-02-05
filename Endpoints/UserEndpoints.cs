using System.Security.Claims;
using Dapper;
using Npgsql;

namespace puresqls.Endpoints;

internal static class UserEndpoints
{
    public static WebApplication MapUserEndpoints(this WebApplication app)
    {
        var usersGroup = app.MapGroup("/users")
            .WithTags("Users")
            .RequireAuthorization()
            .RequireRateLimiting("general");

        usersGroup.MapGet("/", GetAllAsync);
        usersGroup.MapGet("/me", GetMeAsync);
        usersGroup.MapGet("/{id:guid}", GetByIdAsync);
        usersGroup.MapPatch("/{id:guid}", UpdateAsync);
        usersGroup.MapDelete("/{id:guid}", DeleteAsync);

        return app;
    }

    private static async Task<IResult> GetAllAsync(
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        if (!await AuthHelpers.IsAdminAsync(connection, userId.Value))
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
    }

    private static async Task<IResult> GetMeAsync(
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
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
    }

    private static async Task<IResult> GetByIdAsync(
        Guid id,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        if (userId != id && !await AuthHelpers.IsAdminAsync(connection, userId.Value))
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
    }

    private static async Task<IResult> UpdateAsync(
        Guid id,
        UpdateUserRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        if (userId != id && !await AuthHelpers.IsAdminAsync(connection, userId.Value))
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
    }

    private static async Task<IResult> DeleteAsync(
        Guid id,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        if (userId != id && !await AuthHelpers.IsAdminAsync(connection, userId.Value))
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
    }
}
