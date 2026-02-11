using System.Data;
using Dapper;
using Npgsql;

namespace puresqls.Endpoints;

internal static class OrderWorkflowHelpers
{
    public static async Task<OrderStatusLockRow?> LoadOrderForUpdateAsync(
        NpgsqlConnection connection,
        Guid orderId,
        IDbTransaction tx)
    {
        return await connection.QuerySingleOrDefaultAsync<OrderStatusLockRow>(
            """
            SELECT id,
                   user_id AS UserId,
                   order_number AS OrderNumber,
                   status
            FROM orders
            WHERE id = @Id
            FOR UPDATE
            """,
            new { Id = orderId },
            tx);
    }

    public static async Task InsertStatusHistoryAsync(
        NpgsqlConnection connection,
        IDbTransaction tx,
        Guid orderId,
        string? fromStatus,
        string toStatus,
        string? reason,
        Guid? changedById)
    {
        await connection.ExecuteAsync(
            """
            INSERT INTO order_status_history
            (id, order_id, from_status, to_status, reason, changed_by_id, created_at)
            VALUES
            (@Id, @OrderId, @FromStatus, @ToStatus, @Reason, @ChangedById, now())
            """,
            new
            {
                Id = Guid.NewGuid(),
                OrderId = orderId,
                FromStatus = fromStatus,
                ToStatus = toStatus,
                Reason = reason,
                ChangedById = changedById
            },
            tx);
    }

    public static async Task<(bool Success, string? Error)> ReleaseReservationsAsync(
        NpgsqlConnection connection,
        IDbTransaction tx,
        Guid orderId,
        Guid? changedById,
        string reason)
    {
        var items = await LoadVariantQuantitiesAsync(connection, tx, orderId);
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

            if (inventory is null)
            {
                return (false, $"Inventory level row not found for sku {item.Sku}.");
            }

            if (inventory.ReservedQuantity < item.Quantity)
            {
                return (false, $"Reserved quantity is insufficient for sku {item.Sku}.");
            }

            var newAvailable = inventory.AvailableQuantity + item.Quantity;
            var newReserved = inventory.ReservedQuantity - item.Quantity;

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
                (@Id, @VariantId, 'release', @QuantityDelta, @QuantityBefore, @QuantityAfter, @Reason, 'order', @ReferenceId, @CreatedById, now())
                """,
                new
                {
                    Id = Guid.NewGuid(),
                    item.VariantId,
                    QuantityDelta = item.Quantity,
                    QuantityBefore = inventory.AvailableQuantity,
                    QuantityAfter = newAvailable,
                    Reason = reason,
                    ReferenceId = orderId,
                    CreatedById = changedById
                },
                tx);
        }

        return (true, null);
    }

    public static async Task<(bool Success, string? Error)> FinalizeReservationsAsync(
        NpgsqlConnection connection,
        IDbTransaction tx,
        Guid orderId,
        Guid? changedById,
        string reason)
    {
        var items = await LoadVariantQuantitiesAsync(connection, tx, orderId);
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

            if (inventory is null)
            {
                return (false, $"Inventory level row not found for sku {item.Sku}.");
            }

            if (inventory.ReservedQuantity < item.Quantity)
            {
                return (false, $"Reserved quantity is insufficient for sku {item.Sku}.");
            }

            var newReserved = inventory.ReservedQuantity - item.Quantity;

            await connection.ExecuteAsync(
                """
                UPDATE inventory_levels
                SET reserved_quantity = @ReservedQuantity,
                    updated_at = now()
                WHERE variant_id = @VariantId
                """,
                new
                {
                    ReservedQuantity = newReserved,
                    item.VariantId
                },
                tx);

            await connection.ExecuteAsync(
                """
                INSERT INTO inventory_transactions
                (id, variant_id, transaction_type, quantity_delta, quantity_before, quantity_after, reason, reference_type, reference_id, created_by_id, created_at)
                VALUES
                (@Id, @VariantId, 'deduction', 0, @QuantityBefore, @QuantityAfter, @Reason, 'order', @ReferenceId, @CreatedById, now())
                """,
                new
                {
                    Id = Guid.NewGuid(),
                    item.VariantId,
                    QuantityBefore = inventory.AvailableQuantity,
                    QuantityAfter = inventory.AvailableQuantity,
                    Reason = reason,
                    ReferenceId = orderId,
                    CreatedById = changedById
                },
                tx);
        }

        return (true, null);
    }

    public static async Task<(bool Success, string? Error)> RestockOrderItemsAsync(
        NpgsqlConnection connection,
        IDbTransaction tx,
        Guid orderId,
        Guid? changedById,
        string reason)
    {
        var items = await LoadVariantQuantitiesAsync(connection, tx, orderId);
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

            if (inventory is null)
            {
                return (false, $"Inventory level row not found for sku {item.Sku}.");
            }

            var newAvailable = inventory.AvailableQuantity + item.Quantity;

            await connection.ExecuteAsync(
                """
                UPDATE inventory_levels
                SET available_quantity = @AvailableQuantity,
                    updated_at = now()
                WHERE variant_id = @VariantId
                """,
                new
                {
                    AvailableQuantity = newAvailable,
                    item.VariantId
                },
                tx);

            await connection.ExecuteAsync(
                """
                INSERT INTO inventory_transactions
                (id, variant_id, transaction_type, quantity_delta, quantity_before, quantity_after, reason, reference_type, reference_id, created_by_id, created_at)
                VALUES
                (@Id, @VariantId, 'restock', @QuantityDelta, @QuantityBefore, @QuantityAfter, @Reason, 'order', @ReferenceId, @CreatedById, now())
                """,
                new
                {
                    Id = Guid.NewGuid(),
                    item.VariantId,
                    QuantityDelta = item.Quantity,
                    QuantityBefore = inventory.AvailableQuantity,
                    QuantityAfter = newAvailable,
                    Reason = reason,
                    ReferenceId = orderId,
                    CreatedById = changedById
                },
                tx);
        }

        return (true, null);
    }

    private static async Task<OrderVariantQuantityRow[]> LoadVariantQuantitiesAsync(
        NpgsqlConnection connection,
        IDbTransaction tx,
        Guid orderId)
    {
        var rows = await connection.QueryAsync<OrderVariantQuantityRow>(
            """
            SELECT variant_id AS VariantId,
                   MAX(sku_snapshot) AS Sku,
                   SUM(quantity)::int AS Quantity
            FROM order_items
            WHERE order_id = @OrderId
              AND variant_id IS NOT NULL
            GROUP BY variant_id
            """,
            new { OrderId = orderId },
            tx);

        return rows.ToArray();
    }

    public static bool IsAllowedTransition(string fromStatus, string toStatus)
    {
        return fromStatus switch
        {
            "pending_payment" => toStatus is "paid" or "cancelled",
            "paid" => toStatus is "processing" or "shipped" or "cancelled" or "refunded",
            "processing" => toStatus is "shipped" or "cancelled",
            "shipped" => toStatus is "delivered",
            "delivered" => toStatus is "completed" or "return_requested",
            "completed" => toStatus is "return_requested",
            "return_requested" => toStatus is "returned",
            "returned" => toStatus is "refunded",
            _ => false
        };
    }
}
