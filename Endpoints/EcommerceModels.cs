namespace puresqls.Endpoints;

internal sealed record CatalogCategoryResponse(
    Guid Id,
    string Name,
    string Slug,
    Guid? ParentId,
    int SortOrder);

internal sealed record CatalogProductSummaryResponse(
    Guid Id,
    string Slug,
    string Name,
    string? Brand,
    decimal MinPrice,
    decimal MaxPrice,
    string Currency,
    bool InStock,
    string? PrimaryImageUrl);

internal sealed record CatalogVariantResponse(
    Guid Id,
    string Sku,
    decimal Price,
    string Currency,
    bool InStock,
    int AvailableQuantity);

internal sealed record CatalogImageResponse(
    Guid Id,
    string Url,
    string? AltText,
    int SortOrder,
    bool IsPrimary,
    Guid? VariantId);

internal sealed record CatalogProductDetailsResponse(
    Guid Id,
    string Slug,
    string Name,
    string? ShortDescription,
    string? Description,
    string? Brand,
    IReadOnlyList<string> Categories,
    IReadOnlyList<CatalogVariantResponse> Variants,
    IReadOnlyList<CatalogImageResponse> Images);

internal sealed record AddCartItemRequest(Guid VariantId, int Quantity);

internal sealed record UpdateCartItemQuantityRequest(int Quantity);

internal sealed record CartItemResponse(
    Guid ItemId,
    Guid VariantId,
    string ProductSlug,
    string ProductName,
    string Sku,
    int Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    string Currency,
    int AvailableQuantity);

internal sealed record CartResponse(
    Guid? CartId,
    string Currency,
    decimal Subtotal,
    IReadOnlyList<CartItemResponse> Items);

internal sealed record AddressResponse(
    Guid Id,
    string? Label,
    string FullName,
    string? Phone,
    string Line1,
    string? Line2,
    string City,
    string? State,
    string PostalCode,
    string CountryCode,
    bool IsDefaultShipping,
    bool IsDefaultBilling);

internal sealed record CreateAddressRequest(
    string? Label,
    string FullName,
    string? Phone,
    string Line1,
    string? Line2,
    string City,
    string? State,
    string PostalCode,
    string CountryCode,
    bool IsDefaultShipping,
    bool IsDefaultBilling);

internal sealed record UpdateAddressRequest(
    string? Label,
    string? FullName,
    string? Phone,
    string? Line1,
    string? Line2,
    string? City,
    string? State,
    string? PostalCode,
    string? CountryCode);

internal sealed record CheckoutPreviewRequest(Guid ShippingAddressId, Guid BillingAddressId);

internal sealed record CheckoutConfirmRequest(
    Guid ShippingAddressId,
    Guid BillingAddressId,
    string PaymentProvider,
    string? Note);

internal sealed record CheckoutItemResponse(
    Guid VariantId,
    string ProductName,
    string Sku,
    int Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    bool InStock,
    int AvailableQuantity);

internal sealed record CheckoutPreviewResponse(
    string Currency,
    decimal Subtotal,
    decimal ShippingFee,
    decimal TaxTotal,
    decimal DiscountTotal,
    decimal GrandTotal,
    IReadOnlyList<CheckoutItemResponse> Items);

internal sealed record CheckoutClientAction(
    string Type,
    string? Url);

internal sealed record CheckoutPaymentResponse(
    string Provider,
    string ProviderPaymentId,
    string Status,
    CheckoutClientAction ClientAction);

internal sealed record CheckoutConfirmResponse(
    Guid OrderId,
    string OrderNumber,
    string Status,
    decimal GrandTotal,
    string Currency,
    CheckoutPaymentResponse Payment);

internal sealed class CatalogProductSummaryRow
{
    public Guid Id { get; set; }
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Brand { get; set; }
    public decimal MinPrice { get; set; }
    public decimal MaxPrice { get; set; }
    public string Currency { get; set; } = "USD";
    public bool InStock { get; set; }
    public string? PrimaryImageUrl { get; set; }
}

internal sealed class CatalogProductRow
{
    public Guid Id { get; set; }
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? ShortDescription { get; set; }
    public string? Description { get; set; }
    public string? Brand { get; set; }
}

internal sealed class CatalogVariantRow
{
    public Guid Id { get; set; }
    public string Sku { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public string Currency { get; set; } = "USD";
    public int AvailableQuantity { get; set; }
}

internal sealed class CartRow
{
    public Guid Id { get; set; }
    public string Currency { get; set; } = "USD";
}

internal sealed class CartItemRow
{
    public Guid ItemId { get; set; }
    public Guid VariantId { get; set; }
    public string ProductSlug { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public string Currency { get; set; } = "USD";
    public int AvailableQuantity { get; set; }
}

internal sealed class VariantAvailabilityRow
{
    public Guid Id { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string ProductSlug { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public string Currency { get; set; } = "USD";
    public bool IsActive { get; set; }
    public bool IsPublished { get; set; }
    public int AvailableQuantity { get; set; }
}

internal sealed class CheckoutCartRow
{
    public Guid CartId { get; set; }
    public Guid CartItemId { get; set; }
    public Guid VariantId { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public string Currency { get; set; } = "USD";
    public string ProductName { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public bool IsPublished { get; set; }
    public int AvailableQuantity { get; set; }
}

internal sealed class AddressRow
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string? Label { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string Line1 { get; set; } = string.Empty;
    public string? Line2 { get; set; }
    public string City { get; set; } = string.Empty;
    public string? State { get; set; }
    public string PostalCode { get; set; } = string.Empty;
    public string CountryCode { get; set; } = string.Empty;
    public bool IsDefaultShipping { get; set; }
    public bool IsDefaultBilling { get; set; }
}

internal sealed class ExistingOrderRow
{
    public Guid OrderId { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public decimal GrandTotal { get; set; }
    public string Currency { get; set; } = "USD";
}

internal sealed class ExistingPaymentRow
{
    public string Provider { get; set; } = "mock";
    public string ProviderPaymentId { get; set; } = string.Empty;
    public string Status { get; set; } = "pending";
}

internal sealed class InventoryLockRow
{
    public int AvailableQuantity { get; set; }
    public int ReservedQuantity { get; set; }
}

internal sealed record OrderStatusNoteRequest(string? Reason);

internal sealed record OrderSummaryResponse(
    Guid Id,
    string OrderNumber,
    string Status,
    decimal GrandTotal,
    string Currency,
    DateTime PlacedAt,
    DateTime? PaidAt);

internal sealed record OrderItemDetailsResponse(
    Guid Id,
    Guid? VariantId,
    string Sku,
    string ProductName,
    decimal UnitPrice,
    int Quantity,
    decimal LineTotal);

internal sealed record PaymentDetailsResponse(
    Guid Id,
    string Provider,
    string ProviderPaymentId,
    string Status,
    decimal Amount,
    string Currency,
    DateTime CreatedAt,
    DateTime? PaidAt);

internal sealed record ShipmentDetailsResponse(
    Guid Id,
    string Carrier,
    string? Service,
    string? TrackingNumber,
    string Status,
    DateTime? ShippedAt,
    DateTime? DeliveredAt);

internal sealed record OrderStatusHistoryResponse(
    Guid Id,
    string? FromStatus,
    string ToStatus,
    string? Reason,
    DateTime CreatedAt);

internal sealed record OrderDetailsResponse(
    Guid Id,
    string OrderNumber,
    string Status,
    string Currency,
    decimal Subtotal,
    decimal ShippingFee,
    decimal TaxTotal,
    decimal DiscountTotal,
    decimal GrandTotal,
    string ShippingAddressSnapshot,
    string BillingAddressSnapshot,
    string? Note,
    DateTime PlacedAt,
    DateTime? PaidAt,
    DateTime? CancelledAt,
    DateTime? CompletedAt,
    IReadOnlyList<OrderItemDetailsResponse> Items,
    IReadOnlyList<PaymentDetailsResponse> Payments,
    IReadOnlyList<ShipmentDetailsResponse> Shipments,
    IReadOnlyList<OrderStatusHistoryResponse> History);

internal sealed record CreateCategoryRequest(
    string Name,
    string Slug,
    string? Description,
    Guid? ParentId,
    int SortOrder,
    bool IsActive = true);

internal sealed record UpdateCategoryRequest(
    string? Name,
    string? Slug,
    string? Description,
    Guid? ParentId,
    int? SortOrder,
    bool? IsActive);

internal sealed record CreateProductRequest(
    string Slug,
    string Name,
    string? ShortDescription,
    string? Description,
    string? Brand,
    bool IsPublished);

internal sealed record UpdateProductRequest(
    string? Slug,
    string? Name,
    string? ShortDescription,
    string? Description,
    string? Brand,
    bool? IsPublished);

internal sealed record CreateVariantRequest(
    string Sku,
    Dictionary<string, string>? OptionValues,
    decimal Price,
    decimal? CompareAtPrice,
    string Currency,
    int? WeightGrams,
    bool IsActive = true,
    int InitialStock = 0);

internal sealed record UpdateVariantRequest(
    string? Sku,
    Dictionary<string, string>? OptionValues,
    decimal? Price,
    decimal? CompareAtPrice,
    string? Currency,
    int? WeightGrams,
    bool? IsActive);

internal sealed record InventoryAdjustmentRequest(int QuantityDelta, string? Reason);

internal sealed record AdminChangeOrderStatusRequest(string ToStatus, string? Reason);

internal sealed record AdminCreateShipmentRequest(
    string Carrier,
    string? Service,
    string? TrackingNumber,
    bool MarkAsShipped = true);

internal sealed class OrderSummaryRow
{
    public Guid Id { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public decimal GrandTotal { get; set; }
    public string Currency { get; set; } = "USD";
    public DateTime PlacedAt { get; set; }
    public DateTime? PaidAt { get; set; }
}

internal sealed class OrderDetailsRow
{
    public Guid Id { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Currency { get; set; } = "USD";
    public decimal Subtotal { get; set; }
    public decimal ShippingFee { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal DiscountTotal { get; set; }
    public decimal GrandTotal { get; set; }
    public string ShippingAddressSnapshot { get; set; } = "{}";
    public string BillingAddressSnapshot { get; set; } = "{}";
    public string? Note { get; set; }
    public DateTime PlacedAt { get; set; }
    public DateTime? PaidAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

internal sealed class OrderItemDetailsRow
{
    public Guid Id { get; set; }
    public Guid? VariantId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }
    public decimal LineTotal { get; set; }
}

internal sealed class PaymentDetailsRow
{
    public Guid Id { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string ProviderPaymentId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "USD";
    public DateTime CreatedAt { get; set; }
    public DateTime? PaidAt { get; set; }
}

internal sealed class ShipmentDetailsRow
{
    public Guid Id { get; set; }
    public string Carrier { get; set; } = string.Empty;
    public string? Service { get; set; }
    public string? TrackingNumber { get; set; }
    public string Status { get; set; } = "pending";
    public DateTime? ShippedAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
}

internal sealed class OrderStatusHistoryRow
{
    public Guid Id { get; set; }
    public string? FromStatus { get; set; }
    public string ToStatus { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public DateTime CreatedAt { get; set; }
}

internal sealed class OrderStatusLockRow
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
}

internal sealed class OrderVariantQuantityRow
{
    public Guid VariantId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public int Quantity { get; set; }
}

internal sealed record PaymentWebhookRequest(
    string EventId,
    string EventType,
    string? ProviderPaymentId,
    Guid? OrderId,
    string? Status,
    decimal? Amount,
    string? Currency,
    object? Payload);

internal sealed class PaymentLookupRow
{
    public Guid PaymentId { get; set; }
    public Guid OrderId { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string ProviderPaymentId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
}
