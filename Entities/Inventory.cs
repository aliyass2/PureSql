namespace puresqls.Entities;

public sealed class InventoryLevel
{
    public Guid VariantId { get; set; }
    public int AvailableQuantity { get; set; }
    public int ReservedQuantity { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class InventoryTransaction
{
    public Guid Id { get; set; }
    public Guid VariantId { get; set; }
    public string TransactionType { get; set; } = string.Empty;
    public int QuantityDelta { get; set; }
    public int? QuantityBefore { get; set; }
    public int? QuantityAfter { get; set; }
    public string? Reason { get; set; }
    public string? ReferenceType { get; set; }
    public Guid? ReferenceId { get; set; }
    public Guid? CreatedById { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
