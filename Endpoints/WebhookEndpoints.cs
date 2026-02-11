using System.Text.Json;
using Dapper;
using Npgsql;

namespace puresqls.Endpoints;

internal static class WebhookEndpoints
{
    public static WebApplication MapWebhookEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/webhooks/payments")
            .WithTags("Payment Webhooks")
            .AllowAnonymous()
            .RequireRateLimiting("general");

        group.MapPost("/{provider}", ReceivePaymentWebhookAsync);
        return app;
    }

    private static async Task<IResult> ReceivePaymentWebhookAsync(
        string provider,
        PaymentWebhookRequest request,
        HttpRequest httpRequest,
        SecurityOptions security,
        NpgsqlDataSource dataSource,
        ILogger<Program> logger)
    {
        if (string.IsNullOrWhiteSpace(provider))
        {
            return Results.BadRequest(new { error = "Provider is required." });
        }

        if (string.IsNullOrWhiteSpace(request.EventId) || string.IsNullOrWhiteSpace(request.EventType))
        {
            return Results.BadRequest(new { error = "EventId and EventType are required." });
        }

        if (string.IsNullOrWhiteSpace(request.ProviderPaymentId) && request.OrderId is null)
        {
            return Results.BadRequest(new { error = "ProviderPaymentId or OrderId is required." });
        }

        var configuredKey = string.IsNullOrWhiteSpace(security.PaymentWebhookKey)
            ? security.IntrospectionKey
            : security.PaymentWebhookKey;
        if (string.IsNullOrWhiteSpace(configuredKey))
        {
            return Results.Problem("Payment webhook key is not configured.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (!httpRequest.Headers.TryGetValue("X-Webhook-Key", out var provided) ||
            !string.Equals(provided.ToString(), configuredKey, StringComparison.Ordinal))
        {
            return Results.Unauthorized();
        }

        var normalizedProvider = provider.Trim().ToLowerInvariant();
        var payloadJson = JsonSerializer.Serialize(new
        {
            request.EventId,
            request.EventType,
            request.ProviderPaymentId,
            request.OrderId,
            request.Status,
            request.Amount,
            request.Currency,
            request.Payload
        });

        await using var connection = await dataSource.OpenConnectionAsync();
        await using var tx = await connection.BeginTransactionAsync();

        var webhookId = Guid.NewGuid();
        try
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO payment_webhook_events
                (id, provider, event_id, event_type, payload, received_at, processing_status)
                VALUES
                (@Id, @Provider, @EventId, @EventType, @Payload::jsonb, now(), 'received')
                """,
                new
                {
                    Id = webhookId,
                    Provider = normalizedProvider,
                    EventId = request.EventId.Trim(),
                    EventType = request.EventType.Trim(),
                    Payload = payloadJson
                },
                tx);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            logger.LogInformation(
                "Duplicate webhook ignored provider={Provider} eventId={EventId}",
                normalizedProvider,
                request.EventId);
            return Results.Ok(new { processed = false, duplicate = true });
        }

        var payment = await ResolvePaymentAsync(connection, tx, normalizedProvider, request);
        if (payment is null)
        {
            await MarkWebhookEventAsync(connection, tx, webhookId, "ignored", "Matching payment not found.");
            await tx.CommitAsync();
            return Results.Ok(new { processed = false, ignored = true, reason = "Matching payment not found." });
        }

        var outcome = ResolveOutcome(request.EventType, request.Status);
        var normalizedCurrency = NormalizeCurrency(request.Currency);

        await connection.ExecuteAsync(
            """
            UPDATE payments
            SET status = @Status,
                amount = COALESCE(@Amount, amount),
                currency = COALESCE(@Currency, currency),
                raw_payload = @RawPayload::jsonb,
                paid_at = CASE WHEN @Status IN ('authorized', 'captured') THEN COALESCE(paid_at, now()) ELSE paid_at END,
                updated_at = now()
            WHERE id = @Id
            """,
            new
            {
                Id = payment.PaymentId,
                Status = outcome.PaymentStatus,
                Amount = request.Amount,
                Currency = normalizedCurrency,
                RawPayload = payloadJson
            },
            tx);

        var order = await OrderWorkflowHelpers.LoadOrderForUpdateAsync(connection, payment.OrderId, tx);
        if (order is null)
        {
            await MarkWebhookEventAsync(connection, tx, webhookId, "ignored", "Order not found for payment.");
            await tx.CommitAsync();
            return Results.Ok(new { processed = false, ignored = true, reason = "Order not found for payment." });
        }

        var currentStatus = order.Status.ToLowerInvariant();
        var effectiveOrderStatus = currentStatus;

        if (!string.IsNullOrWhiteSpace(outcome.OrderStatusTarget))
        {
            var target = outcome.OrderStatusTarget!;
            if (!string.Equals(currentStatus, target, StringComparison.OrdinalIgnoreCase))
            {
                if (OrderWorkflowHelpers.IsAllowedTransition(currentStatus, target))
                {
                    if (target == "cancelled")
                    {
                        var release = await OrderWorkflowHelpers.ReleaseReservationsAsync(
                            connection,
                            tx,
                            order.Id,
                            null,
                            $"Released by payment webhook event {request.EventType}");
                        if (!release.Success)
                        {
                            await MarkWebhookEventAsync(connection, tx, webhookId, "failed", release.Error ?? "Failed to release reservations.");
                            await tx.CommitAsync();
                            return Results.Conflict(new { error = release.Error ?? "Failed to release reservations." });
                        }
                    }

                    await connection.ExecuteAsync(
                        """
                        UPDATE orders
                        SET status = @Status,
                            paid_at = CASE WHEN @Status = 'paid' AND paid_at IS NULL THEN now() ELSE paid_at END,
                            cancelled_at = CASE WHEN @Status = 'cancelled' THEN now() ELSE cancelled_at END,
                            completed_at = CASE WHEN @Status = 'completed' THEN now() ELSE completed_at END,
                            updated_at = now()
                        WHERE id = @Id
                        """,
                        new { Status = target, Id = order.Id },
                        tx);

                    await OrderWorkflowHelpers.InsertStatusHistoryAsync(
                        connection,
                        tx,
                        order.Id,
                        order.Status,
                        target,
                        $"Updated from webhook event {request.EventType}",
                        null);

                    effectiveOrderStatus = target;
                }
                else
                {
                    logger.LogWarning(
                        "Ignored webhook order transition provider={Provider} eventId={EventId} from={From} to={To}",
                        normalizedProvider,
                        request.EventId,
                        currentStatus,
                        target);
                }
            }
        }

        await MarkWebhookEventAsync(connection, tx, webhookId, "processed", null);
        await tx.CommitAsync();

        return Results.Ok(new
        {
            processed = true,
            duplicate = false,
            provider = normalizedProvider,
            eventId = request.EventId,
            paymentId = payment.PaymentId,
            paymentStatus = outcome.PaymentStatus,
            orderId = payment.OrderId,
            orderStatus = effectiveOrderStatus
        });
    }

    private static async Task<PaymentLookupRow?> ResolvePaymentAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction tx,
        string provider,
        PaymentWebhookRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.ProviderPaymentId))
        {
            return await connection.QuerySingleOrDefaultAsync<PaymentLookupRow>(
                """
                SELECT id AS PaymentId,
                       order_id AS OrderId,
                       provider,
                       provider_payment_id AS ProviderPaymentId,
                       status
                FROM payments
                WHERE lower(provider) = lower(@Provider)
                  AND provider_payment_id = @ProviderPaymentId
                LIMIT 1
                FOR UPDATE
                """,
                new
                {
                    Provider = provider,
                    ProviderPaymentId = request.ProviderPaymentId.Trim()
                },
                tx);
        }

        if (request.OrderId is null)
        {
            return null;
        }

        return await connection.QuerySingleOrDefaultAsync<PaymentLookupRow>(
            """
            SELECT id AS PaymentId,
                   order_id AS OrderId,
                   provider,
                   provider_payment_id AS ProviderPaymentId,
                   status
            FROM payments
            WHERE order_id = @OrderId
            ORDER BY created_at
            LIMIT 1
            FOR UPDATE
            """,
            new { OrderId = request.OrderId },
            tx);
    }

    private static async Task MarkWebhookEventAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction tx,
        Guid webhookId,
        string processingStatus,
        string? error)
    {
        await connection.ExecuteAsync(
            """
            UPDATE payment_webhook_events
            SET processed_at = now(),
                processing_status = @ProcessingStatus,
                error = @Error
            WHERE id = @Id
            """,
            new
            {
                Id = webhookId,
                ProcessingStatus = processingStatus,
                Error = error
            },
            tx);
    }

    private static (string PaymentStatus, string? OrderStatusTarget) ResolveOutcome(string eventType, string? status)
    {
        var signal = $"{eventType} {status}".ToLowerInvariant();
        if (signal.Contains("refund"))
        {
            return ("refunded", "refunded");
        }

        if (signal.Contains("fail"))
        {
            return ("failed", "cancelled");
        }

        if (signal.Contains("cancel") || signal.Contains("expire"))
        {
            return ("canceled", "cancelled");
        }

        if (signal.Contains("authorize"))
        {
            return ("authorized", null);
        }

        if (signal.Contains("capture") || signal.Contains("succeed") || signal.Contains("paid"))
        {
            return ("captured", "paid");
        }

        var normalized = NormalizePaymentStatus(status);
        return (normalized, null);
    }

    private static string NormalizePaymentStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return "pending";
        }

        var normalized = status.Trim().ToLowerInvariant();
        return normalized switch
        {
            "pending" => "pending",
            "requires_action" => "requires_action",
            "authorized" => "authorized",
            "captured" => "captured",
            "failed" => "failed",
            "partially_refunded" => "partially_refunded",
            "refunded" => "refunded",
            "canceled" => "canceled",
            _ => "pending"
        };
    }

    private static string? NormalizeCurrency(string? currency)
    {
        if (string.IsNullOrWhiteSpace(currency))
        {
            return null;
        }

        var normalized = currency.Trim().ToUpperInvariant();
        return normalized.Length == 3 ? normalized : null;
    }
}
