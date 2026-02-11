namespace puresqls.Entities;

public sealed class Role
{
    public short Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class UserRole
{
    public Guid UserId { get; set; }
    public short RoleId { get; set; }
    public DateTimeOffset AssignedAt { get; set; }
    public Guid? AssignedById { get; set; }
}
