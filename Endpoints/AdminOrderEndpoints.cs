using System.Security.Claims;
using Dapper;
using Npgsql;

namespace puresqls.Endpoints;

internal static class AdminOrderEndpoints
{
    public static WebApplication MapAdminOrderEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/admin/orders")
            .WithTags("Admin Orders")
            .RequireAuthorization()
            .RequireRateLimiting("general");

        group.MapGet("/", ListAsync);
        group.MapPost("/{id:guid}/status", ChangeStatusAsync);
        group.MapPost("/{id:guid}/shipments", CreateShipmentAsync);

        return app;
    }

    private static async Task<IResult> ListAsync(
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource,
        string? status = null,
        int page = 1,
        int pageSize = 20)
    {
        var normalizedPage = Math.Max(page, 1);
        var normalizedPageSize = Math.Clamp(pageSize, 1, 100);
        var offset = (normalizedPage - 1) * normalizedPageSize;

        await using var connection = await dataSource.OpenConnectionAsync();
        var (_, error) = await EcommerceGuards.EnsureAdminAsync(principal, connection);
        if (error is not null)
        {
            return error;
        }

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
            WHERE (@Status IS NULL OR lower(status) = lower(@Status))
            ORDER BY placed_at DESC
            OFFSET @Offset
            LIMIT @Limit
            """,
            new { Status = status, Offset = offset, Limit = normalizedPageSize });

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

    private static async Task<IResult> ChangeStatusAsync(
        Guid id,
        AdminChangeOrderStatusRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        if (string.IsNullOrWhiteSpace(request.ToStatus))
        {
            return Results.BadRequest(new { error = "ToStatus is required." });
        }

        var toStatus = request.ToStatus.Trim().ToLowerInvariant();
        if (!SupportedStatuses.Contains(toStatus))
        {
            return Results.BadRequest(new { error = "Unsupported target status." });
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        var (adminId, guardError) = await EcommerceGuards.EnsureAdminAsync(principal, connection);
        if (guardError is not null)
        {
            return guardError;
        }

        await using var tx = await connection.BeginTransactionAsync();
        var order = await OrderWorkflowHelpers.LoadOrderForUpdateAsync(connection, id, tx);
        if (order is null)
        {
            return Results.NotFound();
        }

        var fromStatus = order.Status.ToLowerInvariant();
        if (fromStatus == toStatus)
        {
            return Results.Ok(new { message = "Order already in requested status." });
        }

        if (!OrderWorkflowHelpers.IsAllowedTransition(fromStatus, toStatus))
        {
            return Results.Conflict(new
            {
                error = "Invalid status transition.",
                fromStatus,
                toStatus
            });
        }

        if (toStatus == "cancelled")
        {
            var release = await OrderWorkflowHelpers.ReleaseReservationsAsync(
                connection,
                tx,
                id,
                adminId,
                $"Released by admin cancellation: {order.OrderNumber}");
            if (!release.Success)
            {
                return Results.Conflict(new { error = release.Error });
            }
        }
        else if (toStatus == "shipped")
        {
            var finalize = await OrderWorkflowHelpers.FinalizeReservationsAsync(
                connection,
                tx,
                id,
                adminId,
                $"Finalized reservation for shipment: {order.OrderNumber}");
            if (!finalize.Success)
            {
                return Results.Conflict(new { error = finalize.Error });
            }
        }
        else if (toStatus == "returned")
        {
            var restock = await OrderWorkflowHelpers.RestockOrderItemsAsync(
                connection,
                tx,
                id,
                adminId,
                $"Restocked returned items: {order.OrderNumber}");
            if (!restock.Success)
            {
                return Results.Conflict(new { error = restock.Error });
            }
        }

        await connection.ExecuteAsync(
            """
            UPDATE orders
            SET status = @ToStatus,
                paid_at = CASE WHEN @ToStatus = 'paid' AND paid_at IS NULL THEN now() ELSE paid_at END,
                cancelled_at = CASE WHEN @ToStatus = 'cancelled' THEN now() ELSE cancelled_at END,
                completed_at = CASE WHEN @ToStatus = 'completed' THEN now() ELSE completed_at END,
                updated_at = now()
            WHERE id = @Id
            """,
            new { ToStatus = toStatus, Id = id },
            tx);

        if (toStatus == "paid")
        {
            await connection.ExecuteAsync(
                """
                UPDATE payments
                SET status = 'captured',
                    paid_at = COALESCE(paid_at, now()),
                    updated_at = now()
                WHERE order_id = @OrderId
                  AND status IN ('pending', 'requires_action', 'authorized')
                """,
                new { OrderId = id },
                tx);
        }
        else if (toStatus == "cancelled")
        {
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
        }
        else if (toStatus == "refunded")
        {
            await connection.ExecuteAsync(
                """
                UPDATE payments
                SET status = 'refunded',
                    updated_at = now()
                WHERE order_id = @OrderId
                  AND status IN ('captured', 'partially_refunded')
                """,
                new { OrderId = id },
                tx);
        }

        if (toStatus == "shipped")
        {
            await connection.ExecuteAsync(
                """
                UPDATE shipments
                SET status = 'shipped',
                    shipped_at = COALESCE(shipped_at, now()),
                    updated_at = now()
                WHERE order_id = @OrderId
                  AND status = 'pending'
                """,
                new { OrderId = id },
                tx);
        }
        else if (toStatus == "delivered")
        {
            await connection.ExecuteAsync(
                """
                UPDATE shipments
                SET status = 'delivered',
                    delivered_at = COALESCE(delivered_at, now()),
                    updated_at = now()
                WHERE order_id = @OrderId
                  AND status IN ('shipped', 'in_transit')
                """,
                new { OrderId = id },
                tx);
        }

        await OrderWorkflowHelpers.InsertStatusHistoryAsync(
            connection,
            tx,
            id,
            order.Status,
            toStatus,
            request.Reason ?? $"Status changed by admin to {toStatus}",
            adminId);

        await tx.CommitAsync();
        return Results.Ok(new { message = "Order status updated.", fromStatus, toStatus });
    }

    private static async Task<IResult> CreateShipmentAsync(
        Guid id,
        AdminCreateShipmentRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        if (string.IsNullOrWhiteSpace(request.Carrier))
        {
            return Results.BadRequest(new { error = "Carrier is required." });
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        var (adminId, guardError) = await EcommerceGuards.EnsureAdminAsync(principal, connection);
        if (guardError is not null)
        {
            return guardError;
        }

        await using var tx = await connection.BeginTransactionAsync();
        var order = await OrderWorkflowHelpers.LoadOrderForUpdateAsync(connection, id, tx);
        if (order is null)
        {
            return Results.NotFound();
        }

        var markAsShipped = request.MarkAsShipped;
        var shipmentStatus = markAsShipped ? "shipped" : "pending";
        var shipmentId = Guid.NewGuid();
        DateTime? shippedAt = markAsShipped ? DateTime.UtcNow : null;

        await connection.ExecuteAsync(
            """
            INSERT INTO shipments
            (id, order_id, carrier, service, tracking_number, status, shipped_at, created_at)
            VALUES
            (@Id, @OrderId, @Carrier, @Service, @TrackingNumber, @Status, @ShippedAt, now())
            """,
            new
            {
                Id = shipmentId,
                OrderId = id,
                Carrier = request.Carrier.Trim(),
                request.Service,
                request.TrackingNumber,
                Status = shipmentStatus,
                ShippedAt = shippedAt
            },
            tx);

        if (markAsShipped)
        {
            var fromStatus = order.Status.ToLowerInvariant();
            if (fromStatus != "shipped" && fromStatus != "delivered" && fromStatus != "completed")
            {
                if (!OrderWorkflowHelpers.IsAllowedTransition(fromStatus, "shipped"))
                {
                    return Results.Conflict(new
                    {
                        error = "Order cannot be marked as shipped from current status.",
                        fromStatus
                    });
                }

                var finalize = await OrderWorkflowHelpers.FinalizeReservationsAsync(
                    connection,
                    tx,
                    id,
                    adminId,
                    $"Finalized reservation via shipment creation: {order.OrderNumber}");
                if (!finalize.Success)
                {
                    return Results.Conflict(new { error = finalize.Error });
                }

                await connection.ExecuteAsync(
                    """
                    UPDATE orders
                    SET status = 'shipped',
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
                    "shipped",
                    "Shipment created by admin",
                    adminId);
            }
        }

        await tx.CommitAsync();
        return Results.Ok(new { id = shipmentId, message = "Shipment created." });
    }

    private static readonly HashSet<string> SupportedStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "pending_payment",
        "paid",
        "processing",
        "shipped",
        "delivered",
        "completed",
        "cancelled",
        "return_requested",
        "returned",
        "refunded"
    };
}
