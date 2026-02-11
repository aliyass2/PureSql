using System.Security.Claims;
using Dapper;
using Npgsql;

namespace puresqls.Endpoints;

internal static class AddressEndpoints
{
    public static WebApplication MapAddressEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/addresses")
            .WithTags("Addresses")
            .RequireAuthorization()
            .RequireRateLimiting("general");

        group.MapGet("/", GetAllAsync);
        group.MapPost("/", CreateAsync);
        group.MapPatch("/{id:guid}", UpdateAsync);
        group.MapDelete("/{id:guid}", DeleteAsync);
        group.MapPost("/{id:guid}/set-default-shipping", SetDefaultShippingAsync);
        group.MapPost("/{id:guid}/set-default-billing", SetDefaultBillingAsync);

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
        var addresses = await connection.QueryAsync<AddressResponse>(
            """
            SELECT id,
                   label,
                   full_name AS FullName,
                   phone,
                   line1,
                   line2,
                   city,
                   state,
                   postal_code AS PostalCode,
                   country_code AS CountryCode,
                   is_default_shipping AS IsDefaultShipping,
                   is_default_billing AS IsDefaultBilling
            FROM addresses
            WHERE user_id = @UserId
              AND deleted_at IS NULL
            ORDER BY created_at DESC
            """,
            new { UserId = userId });

        return Results.Ok(addresses);
    }

    private static async Task<IResult> CreateAsync(
        CreateAddressRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        var validationError = ValidateAddressInput(
            request.FullName,
            request.Line1,
            request.City,
            request.PostalCode,
            request.CountryCode);
        if (validationError is not null)
        {
            return Results.BadRequest(new { error = validationError });
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        await using var tx = await connection.BeginTransactionAsync();

        var id = Guid.NewGuid();
        await connection.ExecuteAsync(
            """
            INSERT INTO addresses
            (id, user_id, label, full_name, phone, line1, line2, city, state, postal_code, country_code,
             is_default_shipping, is_default_billing, created_at)
            VALUES
            (@Id, @UserId, @Label, @FullName, @Phone, @Line1, @Line2, @City, @State, @PostalCode, @CountryCode,
             @IsDefaultShipping, @IsDefaultBilling, now())
            """,
            new
            {
                Id = id,
                UserId = userId,
                request.Label,
                request.FullName,
                request.Phone,
                request.Line1,
                request.Line2,
                request.City,
                request.State,
                request.PostalCode,
                CountryCode = request.CountryCode.ToUpperInvariant(),
                IsDefaultShipping = false,
                IsDefaultBilling = false
            },
            tx);

        if (request.IsDefaultShipping)
        {
            await connection.ExecuteAsync(
                """
                UPDATE addresses
                SET is_default_shipping = (id = @AddressId),
                    updated_at = now()
                WHERE user_id = @UserId
                  AND deleted_at IS NULL
                """,
                new { AddressId = id, UserId = userId },
                tx);
        }

        if (request.IsDefaultBilling)
        {
            await connection.ExecuteAsync(
                """
                UPDATE addresses
                SET is_default_billing = (id = @AddressId),
                    updated_at = now()
                WHERE user_id = @UserId
                  AND deleted_at IS NULL
                """,
                new { AddressId = id, UserId = userId },
                tx);
        }

        await tx.CommitAsync();

        var created = await connection.QuerySingleAsync<AddressResponse>(
            """
            SELECT id,
                   label,
                   full_name AS FullName,
                   phone,
                   line1,
                   line2,
                   city,
                   state,
                   postal_code AS PostalCode,
                   country_code AS CountryCode,
                   is_default_shipping AS IsDefaultShipping,
                   is_default_billing AS IsDefaultBilling
            FROM addresses
            WHERE id = @Id
            LIMIT 1
            """,
            new { Id = id });

        return Results.Ok(created);
    }

    private static async Task<IResult> UpdateAsync(
        Guid id,
        UpdateAddressRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        if (request.CountryCode is not null && request.CountryCode.Trim().Length != 2)
        {
            return Results.BadRequest(new { error = "CountryCode must be 2 letters." });
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        var updated = await connection.ExecuteAsync(
            """
            UPDATE addresses
            SET label = COALESCE(@Label, label),
                full_name = COALESCE(@FullName, full_name),
                phone = COALESCE(@Phone, phone),
                line1 = COALESCE(@Line1, line1),
                line2 = COALESCE(@Line2, line2),
                city = COALESCE(@City, city),
                state = COALESCE(@State, state),
                postal_code = COALESCE(@PostalCode, postal_code),
                country_code = COALESCE(@CountryCode, country_code),
                updated_at = now()
            WHERE id = @Id
              AND user_id = @UserId
              AND deleted_at IS NULL
            """,
            new
            {
                Id = id,
                UserId = userId,
                request.Label,
                request.FullName,
                request.Phone,
                request.Line1,
                request.Line2,
                request.City,
                request.State,
                request.PostalCode,
                CountryCode = request.CountryCode?.ToUpperInvariant()
            });

        if (updated == 0)
        {
            return Results.NotFound();
        }

        var address = await connection.QuerySingleAsync<AddressResponse>(
            """
            SELECT id,
                   label,
                   full_name AS FullName,
                   phone,
                   line1,
                   line2,
                   city,
                   state,
                   postal_code AS PostalCode,
                   country_code AS CountryCode,
                   is_default_shipping AS IsDefaultShipping,
                   is_default_billing AS IsDefaultBilling
            FROM addresses
            WHERE id = @Id
            LIMIT 1
            """,
            new { Id = id });

        return Results.Ok(address);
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
        var deleted = await connection.ExecuteAsync(
            """
            UPDATE addresses
            SET deleted_at = now(),
                updated_at = now(),
                is_default_shipping = false,
                is_default_billing = false
            WHERE id = @Id
              AND user_id = @UserId
              AND deleted_at IS NULL
            """,
            new { Id = id, UserId = userId });

        return deleted == 0
            ? Results.NotFound()
            : Results.Ok(new { message = "Address deleted." });
    }

    private static async Task<IResult> SetDefaultShippingAsync(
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
        await using var tx = await connection.BeginTransactionAsync();

        var exists = await connection.ExecuteScalarAsync<int>(
            """
            SELECT 1
            FROM addresses
            WHERE id = @Id
              AND user_id = @UserId
              AND deleted_at IS NULL
            LIMIT 1
            """,
            new { Id = id, UserId = userId },
            tx);

        if (exists != 1)
        {
            return Results.NotFound();
        }

        await connection.ExecuteAsync(
            """
            UPDATE addresses
            SET is_default_shipping = (id = @Id),
                updated_at = now()
            WHERE user_id = @UserId
              AND deleted_at IS NULL
            """,
            new { Id = id, UserId = userId },
            tx);

        await tx.CommitAsync();
        return Results.Ok(new { message = "Default shipping address updated." });
    }

    private static async Task<IResult> SetDefaultBillingAsync(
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
        await using var tx = await connection.BeginTransactionAsync();

        var exists = await connection.ExecuteScalarAsync<int>(
            """
            SELECT 1
            FROM addresses
            WHERE id = @Id
              AND user_id = @UserId
              AND deleted_at IS NULL
            LIMIT 1
            """,
            new { Id = id, UserId = userId },
            tx);

        if (exists != 1)
        {
            return Results.NotFound();
        }

        await connection.ExecuteAsync(
            """
            UPDATE addresses
            SET is_default_billing = (id = @Id),
                updated_at = now()
            WHERE user_id = @UserId
              AND deleted_at IS NULL
            """,
            new { Id = id, UserId = userId },
            tx);

        await tx.CommitAsync();
        return Results.Ok(new { message = "Default billing address updated." });
    }

    private static string? ValidateAddressInput(
        string? fullName,
        string? line1,
        string? city,
        string? postalCode,
        string? countryCode)
    {
        if (string.IsNullOrWhiteSpace(fullName))
        {
            return "FullName is required.";
        }

        if (string.IsNullOrWhiteSpace(line1))
        {
            return "Line1 is required.";
        }

        if (string.IsNullOrWhiteSpace(city))
        {
            return "City is required.";
        }

        if (string.IsNullOrWhiteSpace(postalCode))
        {
            return "PostalCode is required.";
        }

        if (string.IsNullOrWhiteSpace(countryCode) || countryCode.Trim().Length != 2)
        {
            return "CountryCode must be 2 letters.";
        }

        return null;
    }
}
