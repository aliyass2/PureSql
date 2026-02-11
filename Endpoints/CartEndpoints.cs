using System.Security.Claims;
using Dapper;
using Npgsql;

namespace puresqls.Endpoints;

internal static class CartEndpoints
{
    public static WebApplication MapCartEndpoints(this WebApplication app)
    {
        var cartGroup = app.MapGroup("/cart")
            .WithTags("Cart")
            .RequireAuthorization()
            .RequireRateLimiting("general");

        cartGroup.MapGet("/", GetCartAsync);
        cartGroup.MapPost("/items", AddItemAsync);
        cartGroup.MapPatch("/items/{itemId:guid}", UpdateItemAsync);
        cartGroup.MapDelete("/items/{itemId:guid}", RemoveItemAsync);
        cartGroup.MapDelete("/", ClearAsync);

        return app;
    }

    private static async Task<IResult> GetCartAsync(
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        return await BuildCartResponseAsync(connection, userId.Value);
    }

    private static async Task<IResult> AddItemAsync(
        AddCartItemRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        if (request.Quantity <= 0)
        {
            return Results.BadRequest(new { error = "Quantity must be greater than zero." });
        }

        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        var variant = await LoadVariantAvailabilityAsync(connection, request.VariantId);
        if (variant is null || !variant.IsActive || !variant.IsPublished)
        {
            return Results.NotFound();
        }

        var cart = await GetOrCreateActiveCartAsync(connection, userId.Value, variant.Currency);
        var currentQty = await connection.ExecuteScalarAsync<int?>(
            """
            SELECT quantity
            FROM cart_items
            WHERE cart_id = @CartId
              AND variant_id = @VariantId
            LIMIT 1
            """,
            new { CartId = cart.Id, VariantId = request.VariantId }) ?? 0;

        var newQuantity = currentQty + request.Quantity;
        if (newQuantity > variant.AvailableQuantity)
        {
            return Results.Conflict(new
            {
                error = "Requested quantity exceeds available stock.",
                availableQuantity = variant.AvailableQuantity
            });
        }

        if (currentQty == 0)
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO cart_items
                (id, cart_id, variant_id, quantity, unit_price_snapshot, currency, created_at)
                VALUES
                (@Id, @CartId, @VariantId, @Quantity, @UnitPrice, @Currency, now())
                """,
                new
                {
                    Id = Guid.NewGuid(),
                    CartId = cart.Id,
                    VariantId = request.VariantId,
                    Quantity = newQuantity,
                    UnitPrice = variant.Price,
                    variant.Currency
                });
        }
        else
        {
            await connection.ExecuteAsync(
                """
                UPDATE cart_items
                SET quantity = @Quantity,
                    unit_price_snapshot = @UnitPrice,
                    currency = @Currency,
                    updated_at = now()
                WHERE cart_id = @CartId
                  AND variant_id = @VariantId
                """,
                new
                {
                    Quantity = newQuantity,
                    UnitPrice = variant.Price,
                    variant.Currency,
                    CartId = cart.Id,
                    VariantId = request.VariantId
                });
        }

        await connection.ExecuteAsync(
            "UPDATE carts SET updated_at = now() WHERE id = @Id",
            new { Id = cart.Id });

        return await BuildCartResponseAsync(connection, userId.Value);
    }

    private static async Task<IResult> UpdateItemAsync(
        Guid itemId,
        UpdateCartItemQuantityRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        if (request.Quantity <= 0)
        {
            return Results.BadRequest(new { error = "Quantity must be greater than zero." });
        }

        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        var item = await connection.QuerySingleOrDefaultAsync<CartItemRow>(
            """
            SELECT ci.id AS ItemId,
                   ci.variant_id AS VariantId,
                   p.slug AS ProductSlug,
                   p.name AS ProductName,
                   pv.sku,
                   ci.quantity,
                   ci.unit_price_snapshot AS UnitPrice,
                   ci.currency,
                   COALESCE(il.available_quantity, 0) AS AvailableQuantity
            FROM cart_items ci
            INNER JOIN carts c ON c.id = ci.cart_id
            INNER JOIN product_variants pv ON pv.id = ci.variant_id
            INNER JOIN products p ON p.id = pv.product_id
            LEFT JOIN inventory_levels il ON il.variant_id = pv.id
            WHERE ci.id = @ItemId
              AND c.user_id = @UserId
              AND c.status = 'active'
            LIMIT 1
            """,
            new { ItemId = itemId, UserId = userId });

        if (item is null)
        {
            return Results.NotFound();
        }

        if (request.Quantity > item.AvailableQuantity)
        {
            return Results.Conflict(new
            {
                error = "Requested quantity exceeds available stock.",
                availableQuantity = item.AvailableQuantity
            });
        }

        var variant = await LoadVariantAvailabilityAsync(connection, item.VariantId);
        if (variant is null || !variant.IsActive || !variant.IsPublished)
        {
            return Results.Conflict(new { error = "Variant is no longer available." });
        }

        await connection.ExecuteAsync(
            """
            UPDATE cart_items
            SET quantity = @Quantity,
                unit_price_snapshot = @UnitPrice,
                currency = @Currency,
                updated_at = now()
            WHERE id = @ItemId
            """,
            new
            {
                Quantity = request.Quantity,
                UnitPrice = variant.Price,
                variant.Currency,
                ItemId = itemId
            });

        return await BuildCartResponseAsync(connection, userId.Value);
    }

    private static async Task<IResult> RemoveItemAsync(
        Guid itemId,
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
            DELETE FROM cart_items ci
            USING carts c
            WHERE ci.id = @ItemId
              AND ci.cart_id = c.id
              AND c.user_id = @UserId
              AND c.status = 'active'
            """,
            new { ItemId = itemId, UserId = userId });

        if (deleted == 0)
        {
            return Results.NotFound();
        }

        return await BuildCartResponseAsync(connection, userId.Value);
    }

    private static async Task<IResult> ClearAsync(
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            DELETE FROM cart_items ci
            USING carts c
            WHERE ci.cart_id = c.id
              AND c.user_id = @UserId
              AND c.status = 'active'
            """,
            new { UserId = userId });

        return await BuildCartResponseAsync(connection, userId.Value);
    }

    private static async Task<IResult> BuildCartResponseAsync(NpgsqlConnection connection, Guid userId)
    {
        var cart = await connection.QuerySingleOrDefaultAsync<CartRow>(
            """
            SELECT id,
                   currency
            FROM carts
            WHERE user_id = @UserId
              AND status = 'active'
            LIMIT 1
            """,
            new { UserId = userId });

        if (cart is null)
        {
            return Results.Ok(new CartResponse(null, "USD", 0m, Array.Empty<CartItemResponse>()));
        }

        var rows = (await connection.QueryAsync<CartItemRow>(
            """
            SELECT ci.id AS ItemId,
                   ci.variant_id AS VariantId,
                   p.slug AS ProductSlug,
                   p.name AS ProductName,
                   pv.sku,
                   ci.quantity,
                   ci.unit_price_snapshot AS UnitPrice,
                   ci.currency,
                   COALESCE(il.available_quantity, 0) AS AvailableQuantity
            FROM cart_items ci
            INNER JOIN product_variants pv ON pv.id = ci.variant_id
            INNER JOIN products p ON p.id = pv.product_id
            LEFT JOIN inventory_levels il ON il.variant_id = pv.id
            WHERE ci.cart_id = @CartId
            ORDER BY ci.created_at
            """,
            new { CartId = cart.Id }))
            .ToArray();

        var items = rows.Select(r => new CartItemResponse(
            r.ItemId,
            r.VariantId,
            r.ProductSlug,
            r.ProductName,
            r.Sku,
            r.Quantity,
            r.UnitPrice,
            r.UnitPrice * r.Quantity,
            r.Currency,
            r.AvailableQuantity)).ToArray();

        var subtotal = items.Sum(i => i.LineTotal);
        return Results.Ok(new CartResponse(cart.Id, cart.Currency, subtotal, items));
    }

    private static async Task<CartRow> GetOrCreateActiveCartAsync(NpgsqlConnection connection, Guid userId, string currency)
    {
        var existing = await connection.QuerySingleOrDefaultAsync<CartRow>(
            """
            SELECT id,
                   currency
            FROM carts
            WHERE user_id = @UserId
              AND status = 'active'
            LIMIT 1
            """,
            new { UserId = userId });

        if (existing is not null)
        {
            return existing;
        }

        var cart = new CartRow
        {
            Id = Guid.NewGuid(),
            Currency = currency
        };

        await connection.ExecuteAsync(
            """
            INSERT INTO carts
            (id, user_id, status, currency, created_at)
            VALUES
            (@Id, @UserId, 'active', @Currency, now())
            """,
            new { cart.Id, UserId = userId, cart.Currency });

        return cart;
    }

    private static async Task<VariantAvailabilityRow?> LoadVariantAvailabilityAsync(NpgsqlConnection connection, Guid variantId)
    {
        return await connection.QuerySingleOrDefaultAsync<VariantAvailabilityRow>(
            """
            SELECT pv.id,
                   p.name AS ProductName,
                   p.slug AS ProductSlug,
                   pv.sku,
                   pv.price,
                   pv.currency,
                   pv.is_active AS IsActive,
                   p.is_published AS IsPublished,
                   COALESCE(il.available_quantity, 0) AS AvailableQuantity
            FROM product_variants pv
            INNER JOIN products p ON p.id = pv.product_id
            LEFT JOIN inventory_levels il ON il.variant_id = pv.id
            WHERE pv.id = @VariantId
              AND pv.deleted_at IS NULL
              AND p.deleted_at IS NULL
            LIMIT 1
            """,
            new { VariantId = variantId });
    }
}
