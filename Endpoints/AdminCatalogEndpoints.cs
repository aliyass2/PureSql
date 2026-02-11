using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace puresqls.Endpoints;

internal static class AdminCatalogEndpoints
{
    public static WebApplication MapAdminCatalogEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/admin/catalog")
            .WithTags("Admin Catalog")
            .RequireAuthorization()
            .RequireRateLimiting("general");

        group.MapPost("/categories", CreateCategoryAsync);
        group.MapPatch("/categories/{id:guid}", UpdateCategoryAsync);
        group.MapPost("/products", CreateProductAsync);
        group.MapPatch("/products/{id:guid}", UpdateProductAsync);
        group.MapPost("/products/{id:guid}/variants", CreateVariantAsync);
        group.MapPatch("/variants/{id:guid}", UpdateVariantAsync);
        group.MapPost("/variants/{id:guid}/inventory-adjustments", AdjustInventoryAsync);

        return app;
    }

    private static async Task<IResult> CreateCategoryAsync(
        CreateCategoryRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Slug))
        {
            return Results.BadRequest(new { error = "Name and slug are required." });
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        var (adminId, error) = await EcommerceGuards.EnsureAdminAsync(principal, connection);
        if (error is not null)
        {
            return error;
        }

        try
        {
            var id = Guid.NewGuid();
            await connection.ExecuteAsync(
                """
                INSERT INTO categories
                (id, name, slug, description, parent_id, sort_order, is_active, created_by_id, created_at)
                VALUES
                (@Id, @Name, @Slug, @Description, @ParentId, @SortOrder, @IsActive, @CreatedById, now())
                """,
                new
                {
                    Id = id,
                    Name = request.Name.Trim(),
                    Slug = request.Slug.Trim(),
                    request.Description,
                    request.ParentId,
                    request.SortOrder,
                    request.IsActive,
                    CreatedById = adminId
                });

            return Results.Ok(new { id, message = "Category created." });
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Results.Conflict(new { error = "Category slug already exists." });
        }
    }

    private static async Task<IResult> UpdateCategoryAsync(
        Guid id,
        UpdateCategoryRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        var (adminId, error) = await EcommerceGuards.EnsureAdminAsync(principal, connection);
        if (error is not null)
        {
            return error;
        }

        try
        {
            var updated = await connection.ExecuteAsync(
                """
                UPDATE categories
                SET name = COALESCE(@Name, name),
                    slug = COALESCE(@Slug, slug),
                    description = COALESCE(@Description, description),
                    parent_id = COALESCE(@ParentId, parent_id),
                    sort_order = COALESCE(@SortOrder, sort_order),
                    is_active = COALESCE(@IsActive, is_active),
                    updated_by_id = @UpdatedById,
                    updated_at = now()
                WHERE id = @Id
                  AND deleted_at IS NULL
                """,
                new
                {
                    Id = id,
                    request.Name,
                    request.Slug,
                    request.Description,
                    request.ParentId,
                    request.SortOrder,
                    request.IsActive,
                    UpdatedById = adminId
                });

            return updated == 0
                ? Results.NotFound()
                : Results.Ok(new { message = "Category updated." });
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Results.Conflict(new { error = "Category slug already exists." });
        }
    }

    private static async Task<IResult> CreateProductAsync(
        CreateProductRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Slug))
        {
            return Results.BadRequest(new { error = "Name and slug are required." });
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        var (adminId, error) = await EcommerceGuards.EnsureAdminAsync(principal, connection);
        if (error is not null)
        {
            return error;
        }

        try
        {
            var id = Guid.NewGuid();
            await connection.ExecuteAsync(
                """
                INSERT INTO products
                (id, slug, name, short_description, description, brand, is_published, created_by_id, created_at)
                VALUES
                (@Id, @Slug, @Name, @ShortDescription, @Description, @Brand, @IsPublished, @CreatedById, now())
                """,
                new
                {
                    Id = id,
                    Slug = request.Slug.Trim(),
                    Name = request.Name.Trim(),
                    request.ShortDescription,
                    request.Description,
                    request.Brand,
                    request.IsPublished,
                    CreatedById = adminId
                });

            return Results.Ok(new { id, message = "Product created." });
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Results.Conflict(new { error = "Product slug already exists." });
        }
    }

    private static async Task<IResult> UpdateProductAsync(
        Guid id,
        UpdateProductRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        var (adminId, error) = await EcommerceGuards.EnsureAdminAsync(principal, connection);
        if (error is not null)
        {
            return error;
        }

        try
        {
            var updated = await connection.ExecuteAsync(
                """
                UPDATE products
                SET slug = COALESCE(@Slug, slug),
                    name = COALESCE(@Name, name),
                    short_description = COALESCE(@ShortDescription, short_description),
                    description = COALESCE(@Description, description),
                    brand = COALESCE(@Brand, brand),
                    is_published = COALESCE(@IsPublished, is_published),
                    updated_by_id = @UpdatedById,
                    updated_at = now()
                WHERE id = @Id
                  AND deleted_at IS NULL
                """,
                new
                {
                    Id = id,
                    request.Slug,
                    request.Name,
                    request.ShortDescription,
                    request.Description,
                    request.Brand,
                    request.IsPublished,
                    UpdatedById = adminId
                });

            return updated == 0
                ? Results.NotFound()
                : Results.Ok(new { message = "Product updated." });
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Results.Conflict(new { error = "Product slug already exists." });
        }
    }

    private static async Task<IResult> CreateVariantAsync(
        Guid id,
        CreateVariantRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        if (string.IsNullOrWhiteSpace(request.Sku))
        {
            return Results.BadRequest(new { error = "Sku is required." });
        }

        if (request.Price < 0m)
        {
            return Results.BadRequest(new { error = "Price must be non-negative." });
        }

        if (request.CompareAtPrice is not null && request.CompareAtPrice < request.Price)
        {
            return Results.BadRequest(new { error = "CompareAtPrice must be greater than or equal to Price." });
        }

        if (request.InitialStock < 0)
        {
            return Results.BadRequest(new { error = "InitialStock must be non-negative." });
        }

        var normalizedCurrency = NormalizeCurrency(request.Currency);
        if (normalizedCurrency is null)
        {
            return Results.BadRequest(new { error = "Currency must be a 3-letter code." });
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        var (adminId, error) = await EcommerceGuards.EnsureAdminAsync(principal, connection);
        if (error is not null)
        {
            return error;
        }

        var productExists = await connection.ExecuteScalarAsync<int>(
            """
            SELECT 1
            FROM products
            WHERE id = @Id
              AND deleted_at IS NULL
            LIMIT 1
            """,
            new { Id = id });

        if (productExists != 1)
        {
            return Results.NotFound(new { error = "Product not found." });
        }

        var optionValues = JsonSerializer.Serialize(request.OptionValues ?? new Dictionary<string, string>());
        var variantId = Guid.NewGuid();

        try
        {
            await using var tx = await connection.BeginTransactionAsync();

            await connection.ExecuteAsync(
                """
                INSERT INTO product_variants
                (id, product_id, sku, option_values, price, compare_at_price, currency, weight_grams, is_active, created_by_id, created_at)
                VALUES
                (@Id, @ProductId, @Sku, @OptionValues::jsonb, @Price, @CompareAtPrice, @Currency, @WeightGrams, @IsActive, @CreatedById, now())
                """,
                new
                {
                    Id = variantId,
                    ProductId = id,
                    Sku = request.Sku.Trim(),
                    OptionValues = optionValues,
                    request.Price,
                    request.CompareAtPrice,
                    Currency = normalizedCurrency,
                    request.WeightGrams,
                    request.IsActive,
                    CreatedById = adminId
                },
                tx);

            await connection.ExecuteAsync(
                """
                INSERT INTO inventory_levels
                (variant_id, available_quantity, reserved_quantity, updated_at)
                VALUES
                (@VariantId, @AvailableQuantity, 0, now())
                """,
                new
                {
                    VariantId = variantId,
                    AvailableQuantity = request.InitialStock
                },
                tx);

            if (request.InitialStock > 0)
            {
                await connection.ExecuteAsync(
                    """
                    INSERT INTO inventory_transactions
                    (id, variant_id, transaction_type, quantity_delta, quantity_before, quantity_after, reason, reference_type, reference_id, created_by_id, created_at)
                    VALUES
                    (@Id, @VariantId, 'adjustment', @QuantityDelta, 0, @QuantityAfter, @Reason, 'manual', NULL, @CreatedById, now())
                    """,
                    new
                    {
                        Id = Guid.NewGuid(),
                        VariantId = variantId,
                        QuantityDelta = request.InitialStock,
                        QuantityAfter = request.InitialStock,
                        Reason = "Initial stock",
                        CreatedById = adminId
                    },
                    tx);
            }

            await tx.CommitAsync();
            return Results.Ok(new { id = variantId, message = "Variant created." });
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Results.Conflict(new { error = "Variant SKU already exists." });
        }
    }

    private static async Task<IResult> UpdateVariantAsync(
        Guid id,
        UpdateVariantRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        if (request.Price is < 0m)
        {
            return Results.BadRequest(new { error = "Price must be non-negative." });
        }

        if (request.WeightGrams is < 0)
        {
            return Results.BadRequest(new { error = "WeightGrams must be non-negative." });
        }

        if (request.Price is not null && request.CompareAtPrice is not null && request.CompareAtPrice < request.Price)
        {
            return Results.BadRequest(new { error = "CompareAtPrice must be greater than or equal to Price." });
        }

        string? normalizedCurrency = null;
        if (request.Currency is not null)
        {
            normalizedCurrency = NormalizeCurrency(request.Currency);
            if (normalizedCurrency is null)
            {
                return Results.BadRequest(new { error = "Currency must be a 3-letter code." });
            }
        }

        var optionValues = request.OptionValues is null
            ? null
            : JsonSerializer.Serialize(request.OptionValues);

        await using var connection = await dataSource.OpenConnectionAsync();
        var (adminId, error) = await EcommerceGuards.EnsureAdminAsync(principal, connection);
        if (error is not null)
        {
            return error;
        }

        try
        {
            var updated = await connection.ExecuteAsync(
                """
                UPDATE product_variants
                SET sku = COALESCE(@Sku, sku),
                    option_values = CASE WHEN @OptionValues IS NULL THEN option_values ELSE @OptionValues::jsonb END,
                    price = COALESCE(@Price, price),
                    compare_at_price = COALESCE(@CompareAtPrice, compare_at_price),
                    currency = COALESCE(@Currency, currency),
                    weight_grams = COALESCE(@WeightGrams, weight_grams),
                    is_active = COALESCE(@IsActive, is_active),
                    updated_by_id = @UpdatedById,
                    updated_at = now()
                WHERE id = @Id
                  AND deleted_at IS NULL
                """,
                new
                {
                    Id = id,
                    request.Sku,
                    OptionValues = optionValues,
                    request.Price,
                    request.CompareAtPrice,
                    Currency = normalizedCurrency,
                    request.WeightGrams,
                    request.IsActive,
                    UpdatedById = adminId
                });

            return updated == 0
                ? Results.NotFound()
                : Results.Ok(new { message = "Variant updated." });
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Results.Conflict(new { error = "Variant SKU already exists." });
        }
    }

    private static async Task<IResult> AdjustInventoryAsync(
        Guid id,
        InventoryAdjustmentRequest request,
        ClaimsPrincipal principal,
        NpgsqlDataSource dataSource)
    {
        if (request.QuantityDelta == 0)
        {
            return Results.BadRequest(new { error = "QuantityDelta cannot be zero." });
        }

        await using var connection = await dataSource.OpenConnectionAsync();
        var (adminId, error) = await EcommerceGuards.EnsureAdminAsync(principal, connection);
        if (error is not null)
        {
            return error;
        }

        await using var tx = await connection.BeginTransactionAsync();
        var inventory = await connection.QuerySingleOrDefaultAsync<InventoryLockRow>(
            """
            SELECT il.available_quantity AS AvailableQuantity,
                   il.reserved_quantity AS ReservedQuantity
            FROM inventory_levels il
            INNER JOIN product_variants pv ON pv.id = il.variant_id
            WHERE il.variant_id = @VariantId
              AND pv.deleted_at IS NULL
            FOR UPDATE
            """,
            new { VariantId = id },
            tx);

        if (inventory is null)
        {
            return Results.NotFound(new { error = "Variant inventory not found." });
        }

        var newAvailable = inventory.AvailableQuantity + request.QuantityDelta;
        if (newAvailable < 0)
        {
            return Results.Conflict(new
            {
                error = "Adjustment would result in negative stock.",
                availableQuantity = inventory.AvailableQuantity
            });
        }

        await connection.ExecuteAsync(
            """
            UPDATE inventory_levels
            SET available_quantity = @AvailableQuantity,
                updated_at = now()
            WHERE variant_id = @VariantId
            """,
            new { AvailableQuantity = newAvailable, VariantId = id },
            tx);

        await connection.ExecuteAsync(
            """
            INSERT INTO inventory_transactions
            (id, variant_id, transaction_type, quantity_delta, quantity_before, quantity_after, reason, reference_type, reference_id, created_by_id, created_at)
            VALUES
            (@Id, @VariantId, 'adjustment', @QuantityDelta, @QuantityBefore, @QuantityAfter, @Reason, 'manual', NULL, @CreatedById, now())
            """,
            new
            {
                Id = Guid.NewGuid(),
                VariantId = id,
                request.QuantityDelta,
                QuantityBefore = inventory.AvailableQuantity,
                QuantityAfter = newAvailable,
                Reason = string.IsNullOrWhiteSpace(request.Reason) ? "Manual adjustment" : request.Reason.Trim(),
                CreatedById = adminId
            },
            tx);

        await tx.CommitAsync();
        return Results.Ok(new
        {
            message = "Inventory adjusted.",
            availableQuantity = newAvailable,
            reservedQuantity = inventory.ReservedQuantity
        });
    }

    private static string? NormalizeCurrency(string? currency)
    {
        if (string.IsNullOrWhiteSpace(currency))
        {
            return "USD";
        }

        var normalized = currency.Trim().ToUpperInvariant();
        return normalized.Length == 3 ? normalized : null;
    }
}
