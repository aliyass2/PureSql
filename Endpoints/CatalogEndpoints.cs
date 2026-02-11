using Dapper;
using Npgsql;

namespace puresqls.Endpoints;

internal static class CatalogEndpoints
{
    public static WebApplication MapCatalogEndpoints(this WebApplication app)
    {
        var catalogGroup = app.MapGroup("/catalog")
            .WithTags("Catalog")
            .AllowAnonymous()
            .RequireRateLimiting("general");

        catalogGroup.MapGet("/categories", GetCategoriesAsync);
        catalogGroup.MapGet("/products", GetProductsAsync);
        catalogGroup.MapGet("/products/{slug}", GetProductBySlugAsync);
        catalogGroup.MapGet("/categories/{slug}/products", GetProductsByCategoryAsync);

        return app;
    }

    private static async Task<IResult> GetCategoriesAsync(NpgsqlDataSource dataSource)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        var categories = await connection.QueryAsync<CatalogCategoryResponse>(
            """
            SELECT id,
                   name,
                   slug,
                   parent_id AS ParentId,
                   sort_order AS SortOrder
            FROM categories
            WHERE deleted_at IS NULL
              AND is_active = true
            ORDER BY sort_order, name
            """);

        return Results.Ok(categories);
    }

    private static async Task<IResult> GetProductsAsync(
        NpgsqlDataSource dataSource,
        string? q = null,
        string? category = null,
        int page = 1,
        int pageSize = 20)
    {
        var normalizedPage = Math.Max(page, 1);
        var normalizedPageSize = Math.Clamp(pageSize, 1, 100);
        var offset = (normalizedPage - 1) * normalizedPageSize;
        var likeQuery = string.IsNullOrWhiteSpace(q) ? null : $"%{q.Trim()}%";

        await using var connection = await dataSource.OpenConnectionAsync();

        var products = await connection.QueryAsync<CatalogProductSummaryRow>(
            """
            SELECT p.id,
                   p.slug,
                   p.name,
                   p.brand,
                   MIN(pv.price) AS MinPrice,
                   MAX(pv.price) AS MaxPrice,
                   MIN(pv.currency) AS Currency,
                   BOOL_OR(COALESCE(il.available_quantity, 0) > 0) AS InStock,
                   (
                     SELECT img.url
                     FROM product_images img
                     WHERE img.product_id = p.id
                     ORDER BY img.is_primary DESC, img.sort_order ASC, img.created_at ASC
                     LIMIT 1
                   ) AS PrimaryImageUrl
            FROM products p
            INNER JOIN product_variants pv
                ON pv.product_id = p.id
               AND pv.deleted_at IS NULL
               AND pv.is_active = true
            LEFT JOIN inventory_levels il
                ON il.variant_id = pv.id
            WHERE p.deleted_at IS NULL
              AND p.is_published = true
              AND (@LikeQuery IS NULL OR p.name ILIKE @LikeQuery OR p.brand ILIKE @LikeQuery OR p.slug ILIKE @LikeQuery)
              AND (@CategorySlug IS NULL OR EXISTS (
                    SELECT 1
                    FROM product_categories pc
                    INNER JOIN categories c ON c.id = pc.category_id
                    WHERE pc.product_id = p.id
                      AND c.deleted_at IS NULL
                      AND c.is_active = true
                      AND lower(c.slug) = lower(@CategorySlug)
                  ))
            GROUP BY p.id, p.slug, p.name, p.brand, p.created_at
            ORDER BY p.created_at DESC
            OFFSET @Offset
            LIMIT @Limit
            """,
            new
            {
                LikeQuery = likeQuery,
                CategorySlug = category,
                Offset = offset,
                Limit = normalizedPageSize
            });

        var result = products.Select(p => new CatalogProductSummaryResponse(
            p.Id,
            p.Slug,
            p.Name,
            p.Brand,
            p.MinPrice,
            p.MaxPrice,
            p.Currency,
            p.InStock,
            p.PrimaryImageUrl));

        return Results.Ok(result);
    }

    private static Task<IResult> GetProductsByCategoryAsync(
        string slug,
        NpgsqlDataSource dataSource,
        string? q = null,
        int page = 1,
        int pageSize = 20)
    {
        return GetProductsAsync(dataSource, q, slug, page, pageSize);
    }

    private static async Task<IResult> GetProductBySlugAsync(
        string slug,
        NpgsqlDataSource dataSource)
    {
        await using var connection = await dataSource.OpenConnectionAsync();

        var product = await connection.QuerySingleOrDefaultAsync<CatalogProductRow>(
            """
            SELECT id,
                   slug,
                   name,
                   short_description AS ShortDescription,
                   description,
                   brand
            FROM products
            WHERE deleted_at IS NULL
              AND is_published = true
              AND lower(slug) = lower(@Slug)
            LIMIT 1
            """,
            new { Slug = slug });

        if (product is null)
        {
            return Results.NotFound();
        }

        var categories = await connection.QueryAsync<string>(
            """
            SELECT c.name
            FROM product_categories pc
            INNER JOIN categories c ON c.id = pc.category_id
            WHERE pc.product_id = @ProductId
              AND c.deleted_at IS NULL
              AND c.is_active = true
            ORDER BY c.name
            """,
            new { ProductId = product.Id });

        var variantsRows = await connection.QueryAsync<CatalogVariantRow>(
            """
            SELECT pv.id,
                   pv.sku,
                   pv.price,
                   pv.currency,
                   COALESCE(il.available_quantity, 0) AS AvailableQuantity
            FROM product_variants pv
            LEFT JOIN inventory_levels il ON il.variant_id = pv.id
            WHERE pv.product_id = @ProductId
              AND pv.deleted_at IS NULL
              AND pv.is_active = true
            ORDER BY pv.created_at
            """,
            new { ProductId = product.Id });

        var images = await connection.QueryAsync<CatalogImageResponse>(
            """
            SELECT id,
                   url,
                   alt_text AS AltText,
                   sort_order AS SortOrder,
                   is_primary AS IsPrimary,
                   variant_id AS VariantId
            FROM product_images
            WHERE product_id = @ProductId
            ORDER BY is_primary DESC, sort_order, created_at
            """,
            new { ProductId = product.Id });

        var variants = variantsRows.Select(v => new CatalogVariantResponse(
            v.Id,
            v.Sku,
            v.Price,
            v.Currency,
            v.AvailableQuantity > 0,
            v.AvailableQuantity)).ToArray();

        var response = new CatalogProductDetailsResponse(
            product.Id,
            product.Slug,
            product.Name,
            product.ShortDescription,
            product.Description,
            product.Brand,
            categories.ToArray(),
            variants,
            images.ToArray());

        return Results.Ok(response);
    }
}
