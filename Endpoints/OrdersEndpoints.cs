using System.Security.Claims;
using Dapper;
using Npgsql;

namespace puresqls.Endpoints;

internal static class OrdersEndpoints
{
    public static WebApplication MapOrdersEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/orders")
            .WithTags("Orders")
            .RequireAuthorization()
            .RequireRateLimiting("general");

        group.MapGet("/", ListAsync);
        group.MapGet("/{id:guid}", GetByIdAsync);
        group.MapPost("/{id:guid}/cancel", CancelAsync);
        group.MapPost("/{id:guid}/return-request", ReturnRequestAsync);

        return app;
    }

    private static async Task<IResult> ListAsync(
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource,
        string? status = null,
        int page = 1,
        int pageSize = 20)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        var normalizedPage = Math.Max(page, 1);
        var normalizedPageSize = Math.Clamp(pageSize, 1, 100);
        var offset = (normalizedPage - 1) * normalizedPageSize;

        await using var connection = await dataSource.OpenConnectionAsync();
        var rows = await connection.QueryAsync<OrderSummaryRow>(
            """
            SELECT id,
                   order_number AS OrderNumber,
                   status,
                   grand_total AS GrandTotal,
                   currency,
                   placed_at AS PlacedAt,
                   paid_at AS PaidAt
            FROM orders
            WHERE user_id = @UserId
              AND (@Status IS NULL OR lower(status) = lower(@Status))
            ORDER BY placed_at DESC
            OFFSET @Offset
            LIMIT @Limit
            """,
            new
            {
                UserId = userId,
                Status = status,
                Offset = offset,
                Limit = normalizedPageSize
            });

        var result = rows.Select(o => new OrderSummaryResponse(
            o.Id,
            o.OrderNumber,
            o.Status,
            o.GrandTotal,
            o.Currency,
            o.PlacedAt,
            o.PaidAt));

        return Results.Ok(result);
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
        var order = await connection.QuerySingleOrDefaultAsync<OrderDetailsRow>(
            """
            SELECT id,
                   order_number AS OrderNumber,
                   status,
                   currency,
                   subtotal,
                   shipping_fee AS ShippingFee,
                   tax_total AS TaxTotal,
                   discount_total AS DiscountTotal,
                   grand_total AS GrandTotal,
                   shipping_address_snapshot::text AS ShippingAddressSnapshot,
                   billing_address_snapshot::text AS BillingAddressSnapshot,
                   note,
                   placed_at AS PlacedAt,
                   paid_at AS PaidAt,
                   cancelled_at AS CancelledAt,
                   completed_at AS CompletedAt
            FROM orders
            WHERE id = @Id
              AND user_id = @UserId
            LIMIT 1
            """,
            new { Id = id, UserId = userId });

        if (order is null)
        {
            return Results.NotFound();
        }

        var items = await connection.QueryAsync<OrderItemDetailsRow>(
            """
            SELECT id,
                   variant_id AS VariantId,
                   sku_snapshot AS Sku,
                   product_name_snapshot AS ProductName,
                   unit_price AS UnitPrice,
                   quantity,
                   line_total AS LineTotal
            FROM order_items
            WHERE order_id = @OrderId
            ORDER BY created_at
            """,
            new { OrderId = id });

        var payments = await connection.QueryAsync<PaymentDetailsRow>(
            """
            SELECT id,
                   provider,
                   provider_payment_id AS ProviderPaymentId,
                   status,
                   amount,
                   currency,
                   created_at AS CreatedAt,
                   paid_at AS PaidAt
            FROM payments
            WHERE order_id = @OrderId
            ORDER BY created_at
            """,
            new { OrderId = id });

        var shipments = await connection.QueryAsync<ShipmentDetailsRow>(
            """
            SELECT id,
                   carrier,
                   service,
                   tracking_number AS TrackingNumber,
                   status,
                   shipped_at AS ShippedAt,
                   delivered_at AS DeliveredAt
            FROM shipments
            WHERE order_id = @OrderId
            ORDER BY created_at
            """,
            new { OrderId = id });

        var history = await connection.QueryAsync<OrderStatusHistoryRow>(
            """
            SELECT id,
                   from_status AS FromStatus,
                   to_status AS ToStatus,
                   reason,
                   created_at AS CreatedAt
            FROM order_status_history
            WHERE order_id = @OrderId
            ORDER BY created_at DESC
            """,
            new { OrderId = id });

        var response = new OrderDetailsResponse(
            order.Id,
            order.OrderNumber,
            order.Status,
            order.Currency,
            order.Subtotal,
            order.ShippingFee,
            order.TaxTotal,
            order.DiscountTotal,
            order.GrandTotal,
            order.ShippingAddressSnapshot,
            order.BillingAddressSnapshot,
            order.Note,
            order.PlacedAt,
            order.PaidAt,
            order.CancelledAt,
            order.CompletedAt,
            items.Select(i => new OrderItemDetailsResponse(
                i.Id,
                i.VariantId,
                i.Sku,
                i.ProductName,
                i.UnitPrice,
                i.Quantity,
                i.LineTotal)).ToArray(),
            payments.Select(p => new PaymentDetailsResponse(
                p.Id,
                p.Provider,
                p.ProviderPaymentId,
                p.Status,
                p.Amount,
                p.Currency,
                p.CreatedAt,
                p.PaidAt)).ToArray(),
            shipments.Select(s => new ShipmentDetailsResponse(
                s.Id,
                s.Carrier,
                s.Service,
                s.TrackingNumber,
                s.Status,
                s.ShippedAt,
                s.DeliveredAt)).ToArray(),
            history.Select(h => new OrderStatusHistoryResponse(
                h.Id,
                h.FromStatus,
                h.ToStatus,
                h.Reason,
                h.CreatedAt)).ToArray());

        return Results.Ok(response);
    }

    private static async Task<IResult> CancelAsync(
        Guid id,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource,
        string? reason = null)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        await using var tx = await connection.BeginTransactionAsync();

        var order = await OrderWorkflowHelpers.LoadOrderForUpdateAsync(connection, id, tx);
        if (order is null || order.UserId != userId.Value)
        {
            return Results.NotFound();
        }

        if (!string.Equals(order.Status, "pending_payment", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Conflict(new
            {
                error = "Order cannot be cancelled in its current status.",
                currentStatus = order.Status
            });
        }

        var release = await OrderWorkflowHelpers.ReleaseReservationsAsync(
            connection,
            tx,
            id,
            userId,
            $"Order cancelled by customer: {order.OrderNumber}");

        if (!release.Success)
        {
            return Results.Conflict(new { error = release.Error });
        }

        await connection.ExecuteAsync(
            """
            UPDATE orders
            SET status = 'cancelled',
                cancelled_at = now(),
                updated_at = now()
            WHERE id = @Id
            """,
            new { Id = id },
            tx);

        await connection.ExecuteAsync(
            """
            UPDATE payments
            SET status = 'canceled',
                updated_at = now()
            WHERE order_id = @OrderId
              AND status IN ('pending', 'requires_action', 'authorized')
            """,
            new { OrderId = id },
            tx);

        await OrderWorkflowHelpers.InsertStatusHistoryAsync(
            connection,
            tx,
            id,
            order.Status,
            "cancelled",
            reason ?? "Cancelled by customer",
            userId);

        await tx.CommitAsync();
        return Results.Ok(new { message = "Order cancelled." });
    }

    private static async Task<IResult> ReturnRequestAsync(
        Guid id,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource,
        string? reason = null)
    {
        var userId = AuthHelpers.TryGetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        await using var tx = await connection.BeginTransactionAsync();

        var order = await OrderWorkflowHelpers.LoadOrderForUpdateAsync(connection, id, tx);
        if (order is null || order.UserId != userId.Value)
        {
            return Results.NotFound();
        }

        var allowed = string.Equals(order.Status, "delivered", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(order.Status, "completed", StringComparison.OrdinalIgnoreCase);
        if (!allowed)
        {
            return Results.Conflict(new
            {
                error = "Return request is only allowed for delivered or completed orders.",
                currentStatus = order.Status
            });
        }

        await connection.ExecuteAsync(
            """
            UPDATE orders
            SET status = 'return_requested',
                updated_at = now()
            WHERE id = @Id
            """,
            new { Id = id },
            tx);

        await OrderWorkflowHelpers.InsertStatusHistoryAsync(
            connection,
            tx,
            id,
            order.Status,
            "return_requested",
            reason ?? "Return requested by customer",
            userId);

        await tx.CommitAsync();
        return Results.Ok(new { message = "Return request submitted." });
    }
}
