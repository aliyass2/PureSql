using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace puresqls.Endpoints;

internal static class CheckoutEndpoints
{
    public static WebApplication MapCheckoutEndpoints(this WebApplication app)
    {
        var checkoutGroup = app.MapGroup("/checkout")
            .WithTags("Checkout")
            .RequireAuthorization()
            .RequireRateLimiting("general");

        checkoutGroup.MapPost("/preview", PreviewAsync);
        checkoutGroup.MapPost("/confirm", ConfirmAsync);

        return app;
    }

    private static async Task<IResult> PreviewAsync(
        CheckoutPreviewRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        if (request.ShippingAddressId == Guid.Empty || request.BillingAddressId == Guid.Empty)
        {
            return Results.BadRequest(new { error = "ShippingAddressId and BillingAddressId are required." });
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        var items = (await LoadActiveCartItemsAsync(connection, userId.Value)).ToArray();
        if (items.Length == 0)
        {
            return Results.BadRequest(new { error = "Cart is empty." });
        }

        var shippingAddress = await LoadAddressAsync(connection, userId.Value, request.ShippingAddressId);
        var billingAddress = await LoadAddressAsync(connection, userId.Value, request.BillingAddressId);
        if (shippingAddress is null || billingAddress is null)
        {
            return Results.BadRequest(new { error = "Invalid shipping or billing address." });
        }

        var validationError = ValidateCheckoutItems(items);
        if (validationError is not null)
        {
            return Results.Conflict(validationError);
        }

        var currency = items[0].Currency;
        var previewItems = items.Select(i => new CheckoutItemResponse(
            i.VariantId,
            i.ProductName,
            i.Sku,
            i.Quantity,
            i.UnitPrice,
            i.UnitPrice * i.Quantity,
            i.AvailableQuantity >= i.Quantity,
            i.AvailableQuantity)).ToArray();

        var subtotal = previewItems.Sum(i => i.LineTotal);
        var response = new CheckoutPreviewResponse(
            currency,
            subtotal,
            0m,
            0m,
            0m,
            subtotal,
            previewItems);

        return Results.Ok(response);
    }

    private static async Task<IResult> ConfirmAsync(
        CheckoutConfirmRequest request,
        HttpRequest httpRequest,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        if (request.ShippingAddressId == Guid.Empty || request.BillingAddressId == Guid.Empty)
        {
            return Results.BadRequest(new { error = "ShippingAddressId and BillingAddressId are required." });
        }

        if (string.IsNullOrWhiteSpace(request.PaymentProvider))
        {
            return Results.BadRequest(new { error = "PaymentProvider is required." });
        }

        if (!httpRequest.Headers.TryGetValue("Idempotency-Key", out var keyHeader) ||
            string.IsNullOrWhiteSpace(keyHeader.ToString()))
        {
            return Results.BadRequest(new { error = "Idempotency-Key header is required." });
        }

        var idempotencyKey = keyHeader.ToString().Trim();
        await using var connection = await dataSource.OpenConnectionAsync();

        var existing = await LoadExistingOrderAsync(connection, userId.Value, idempotencyKey);
        if (existing is not null)
        {
            return Results.Ok(existing);
        }

        var items = (await LoadActiveCartItemsAsync(connection, userId.Value)).ToArray();
        if (items.Length == 0)
        {
            return Results.BadRequest(new { error = "Cart is empty." });
        }

        var shippingAddress = await LoadAddressAsync(connection, userId.Value, request.ShippingAddressId);
        var billingAddress = await LoadAddressAsync(connection, userId.Value, request.BillingAddressId);
        if (shippingAddress is null || billingAddress is null)
        {
            return Results.BadRequest(new { error = "Invalid shipping or billing address." });
        }

        var validationError = ValidateCheckoutItems(items);
        if (validationError is not null)
        {
            return Results.Conflict(validationError);
        }

        var currency = items[0].Currency;
        var subtotal = items.Sum(i => i.UnitPrice * i.Quantity);
        var grandTotal = subtotal;

        var orderId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var orderNumber = GenerateOrderNumber();
        var providerPaymentId = $"mock_{Guid.NewGuid():N}";
        var shippingSnapshot = JsonSerializer.Serialize(ToAddressSnapshot(shippingAddress));
        var billingSnapshot = JsonSerializer.Serialize(ToAddressSnapshot(billingAddress));
        var paymentProvider = request.PaymentProvider.Trim().ToLowerInvariant();

        try
        {
            await using var tx = await connection.BeginTransactionAsync();

            await connection.ExecuteAsync(
                """
                INSERT INTO orders
                (id, order_number, user_id, status, currency, subtotal, shipping_fee, tax_total, discount_total, grand_total,
                 shipping_address_snapshot, billing_address_snapshot, note, idempotency_key, placed_at, created_at)
                VALUES
                (@Id, @OrderNumber, @UserId, 'pending_payment', @Currency, @Subtotal, 0, 0, 0, @GrandTotal,
                 @ShippingAddressSnapshot::jsonb, @BillingAddressSnapshot::jsonb, @Note, @IdempotencyKey, now(), now())
                """,
                new
                {
                    Id = orderId,
                    OrderNumber = orderNumber,
                    UserId = userId,
                    Currency = currency,
                    Subtotal = subtotal,
                    GrandTotal = grandTotal,
                    ShippingAddressSnapshot = shippingSnapshot,
                    BillingAddressSnapshot = billingSnapshot,
                    request.Note,
                    IdempotencyKey = idempotencyKey
                },
                tx);

            foreach (var item in items)
            {
                await connection.ExecuteAsync(
                    """
                    INSERT INTO order_items
                    (id, order_id, variant_id, sku_snapshot, product_name_snapshot, option_values_snapshot, unit_price, quantity, line_total, created_at)
                    VALUES
                    (@Id, @OrderId, @VariantId, @SkuSnapshot, @ProductNameSnapshot, '{}'::jsonb, @UnitPrice, @Quantity, @LineTotal, now())
                    """,
                    new
                    {
                        Id = Guid.NewGuid(),
                        OrderId = orderId,
                        item.VariantId,
                        SkuSnapshot = item.Sku,
                        ProductNameSnapshot = item.ProductName,
                        item.UnitPrice,
                        item.Quantity,
                        LineTotal = item.UnitPrice * item.Quantity
                    },
                    tx);
            }

            foreach (var item in items)
            {
                var inventory = await connection.QuerySingleOrDefaultAsync<InventoryLockRow>(
                    """
                    SELECT available_quantity AS AvailableQuantity,
                           reserved_quantity AS ReservedQuantity
                    FROM inventory_levels
                    WHERE variant_id = @VariantId
                    FOR UPDATE
                    """,
                    new { item.VariantId },
                    tx);

                if (inventory is null || inventory.AvailableQuantity < item.Quantity)
                {
                    return Results.Conflict(new
                    {
                        error = $"Insufficient stock for sku {item.Sku}.",
                        sku = item.Sku
                    });
                }

                var newAvailable = inventory.AvailableQuantity - item.Quantity;
                var newReserved = inventory.ReservedQuantity + item.Quantity;

                await connection.ExecuteAsync(
                    """
                    UPDATE inventory_levels
                    SET available_quantity = @AvailableQuantity,
                        reserved_quantity = @ReservedQuantity,
                        updated_at = now()
                    WHERE variant_id = @VariantId
                    """,
                    new
                    {
                        AvailableQuantity = newAvailable,
                        ReservedQuantity = newReserved,
                        item.VariantId
                    },
                    tx);

                await connection.ExecuteAsync(
                    """
                    INSERT INTO inventory_transactions
                    (id, variant_id, transaction_type, quantity_delta, quantity_before, quantity_after, reason, reference_type, reference_id, created_by_id, created_at)
                    VALUES
                    (@Id, @VariantId, 'reservation', @QuantityDelta, @QuantityBefore, @QuantityAfter, @Reason, 'order', @ReferenceId, @CreatedById, now())
                    """,
                    new
                    {
                        Id = Guid.NewGuid(),
                        item.VariantId,
                        QuantityDelta = -item.Quantity,
                        QuantityBefore = inventory.AvailableQuantity,
                        QuantityAfter = newAvailable,
                        Reason = $"Reserved for order {orderNumber}",
                        ReferenceId = orderId,
                        CreatedById = userId
                    },
                    tx);
            }

            await connection.ExecuteAsync(
                """
                INSERT INTO payments
                (id, order_id, provider, provider_payment_id, status, amount, currency, created_at)
                VALUES
                (@Id, @OrderId, @Provider, @ProviderPaymentId, 'pending', @Amount, @Currency, now())
                """,
                new
                {
                    Id = paymentId,
                    OrderId = orderId,
                    Provider = paymentProvider,
                    ProviderPaymentId = providerPaymentId,
                    Amount = grandTotal,
                    Currency = currency
                },
                tx);

            await connection.ExecuteAsync(
                """
                INSERT INTO order_status_history
                (id, order_id, from_status, to_status, reason, changed_by_id, created_at)
                VALUES
                (@Id, @OrderId, NULL, 'pending_payment', 'Checkout confirmed', @ChangedById, now())
                """,
                new
                {
                    Id = Guid.NewGuid(),
                    OrderId = orderId,
                    ChangedById = userId
                },
                tx);

            await connection.ExecuteAsync(
                """
                UPDATE carts
                SET status = 'converted',
                    converted_to_order_id = @OrderId,
                    updated_at = now()
                WHERE id = @CartId
                  AND user_id = @UserId
                  AND status = 'active'
                """,
                new
                {
                    OrderId = orderId,
                    CartId = items[0].CartId,
                    UserId = userId
                },
                tx);

            await tx.CommitAsync();
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            var replay = await LoadExistingOrderAsync(connection, userId.Value, idempotencyKey);
            if (replay is not null)
            {
                return Results.Ok(replay);
            }

            throw;
        }

        var response = new CheckoutConfirmResponse(
            orderId,
            orderNumber,
            "pending_payment",
            grandTotal,
            currency,
            new CheckoutPaymentResponse(
                paymentProvider,
                providerPaymentId,
                "pending",
                new CheckoutClientAction(
                    "redirect",
                    $"/payments/mock/{providerPaymentId}")));

        return Results.Ok(response);
    }

    private static async Task<IEnumerable<CheckoutCartRow>> LoadActiveCartItemsAsync(NpgsqlConnection connection, Guid userId)
    {
        return await connection.QueryAsync<CheckoutCartRow>(
            """
            SELECT c.id AS CartId,
                   ci.id AS CartItemId,
                   ci.variant_id AS VariantId,
                   ci.quantity,
                   pv.price AS UnitPrice,
                   pv.currency,
                   p.name AS ProductName,
                   pv.sku,
                   pv.is_active AS IsActive,
                   p.is_published AS IsPublished,
                   COALESCE(il.available_quantity, 0) AS AvailableQuantity
            FROM carts c
            INNER JOIN cart_items ci ON ci.cart_id = c.id
            INNER JOIN product_variants pv ON pv.id = ci.variant_id AND pv.deleted_at IS NULL
            INNER JOIN products p ON p.id = pv.product_id AND p.deleted_at IS NULL
            LEFT JOIN inventory_levels il ON il.variant_id = pv.id
            WHERE c.user_id = @UserId
              AND c.status = 'active'
            ORDER BY ci.created_at
            """,
            new { UserId = userId });
    }

    private static async Task<AddressRow?> LoadAddressAsync(NpgsqlConnection connection, Guid userId, Guid addressId)
    {
        return await connection.QuerySingleOrDefaultAsync<AddressRow>(
            """
            SELECT id,
                   user_id AS UserId,
                   full_name AS FullName,
                   phone,
                   line1,
                   line2,
                   city,
                   state,
                   postal_code AS PostalCode,
                   country_code AS CountryCode
            FROM addresses
            WHERE id = @Id
              AND user_id = @UserId
              AND deleted_at IS NULL
            LIMIT 1
            """,
            new { Id = addressId, UserId = userId });
    }

    private static object? ValidateCheckoutItems(IReadOnlyList<CheckoutCartRow> items)
    {
        if (items.Count == 0)
        {
            return new { error = "Cart is empty." };
        }

        var currencies = items.Select(i => i.Currency).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (currencies.Length != 1)
        {
            return new { error = "Cart contains multiple currencies which is not supported." };
        }

        var unavailable = items
            .Where(i => !i.IsActive || !i.IsPublished || i.AvailableQuantity < i.Quantity)
            .Select(i => new
            {
                i.Sku,
                i.Quantity,
                i.AvailableQuantity,
                i.IsActive,
                i.IsPublished
            })
            .ToArray();

        if (unavailable.Length > 0)
        {
            return new
            {
                error = "Some cart items are unavailable.",
                items = unavailable
            };
        }

        return null;
    }

    private static object ToAddressSnapshot(AddressRow address)
    {
        return new
        {
            address.Id,
            address.FullName,
            address.Phone,
            address.Line1,
            address.Line2,
            address.City,
            address.State,
            address.PostalCode,
            address.CountryCode
        };
    }

    private static string GenerateOrderNumber()
    {
        return $"ORD-{DateTime.UtcNow:yyyyMMddHHmmss}-{Random.Shared.Next(1000, 9999)}";
    }

    private static async Task<CheckoutConfirmResponse?> LoadExistingOrderAsync(
        NpgsqlConnection connection,
        Guid userId,
        string idempotencyKey)
    {
        var order = await connection.QuerySingleOrDefaultAsync<ExistingOrderRow>(
            """
            SELECT id AS OrderId,
                   order_number AS OrderNumber,
                   status,
                   grand_total AS GrandTotal,
                   currency
            FROM orders
            WHERE user_id = @UserId
              AND idempotency_key = @IdempotencyKey
            LIMIT 1
            """,
            new { UserId = userId, IdempotencyKey = idempotencyKey });

        if (order is null)
        {
            return null;
        }

        var payment = await connection.QuerySingleOrDefaultAsync<ExistingPaymentRow>(
            """
            SELECT provider,
                   provider_payment_id AS ProviderPaymentId,
                   status
            FROM payments
            WHERE order_id = @OrderId
            ORDER BY created_at
            LIMIT 1
            """,
            new { OrderId = order.OrderId });

        var paymentProvider = payment?.Provider ?? "mock";
        var providerPaymentId = payment?.ProviderPaymentId ?? string.Empty;
        var paymentStatus = payment?.Status ?? "pending";

        return new CheckoutConfirmResponse(
            order.OrderId,
            order.OrderNumber,
            order.Status,
            order.GrandTotal,
            order.Currency,
            new CheckoutPaymentResponse(
                paymentProvider,
                providerPaymentId,
                paymentStatus,
                new CheckoutClientAction(
                    "redirect",
                    string.IsNullOrWhiteSpace(providerPaymentId) ? null : $"/payments/mock/{providerPaymentId}")));
    }
}
