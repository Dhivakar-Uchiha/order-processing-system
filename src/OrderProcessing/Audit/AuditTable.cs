using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OrderProcessing.Audit;

/// <summary>No foreign keys on purpose: an entry must also be possible for a refused request, and must not lock other rows.</summary>
public sealed class AuditTable : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("audit_entries", table =>
        {
            table.HasCheckConstraint("ck_audit_entries_kind", $"kind IN ({Quoted(AuditKinds.All)})");
            table.HasCheckConstraint("ck_audit_entries_actor", $"actor IN ({Quoted(AuditActors.All)})");
            table.HasCheckConstraint("ck_audit_entries_account", "actor <> 'account' OR account_id IS NOT NULL");
        });
        builder.HasKey(entry => entry.Id).HasName("pk_audit_entries");
        builder.Property(entry => entry.Id).HasColumnName("id").UseIdentityAlwaysColumn();
        builder.Property(entry => entry.At).HasColumnName("at");
        builder.Property(entry => entry.Kind).HasColumnName("kind").HasMaxLength(40);
        builder.Property(entry => entry.Actor).HasColumnName("actor").HasMaxLength(10);
        builder.Property(entry => entry.ReferenceNumber).HasColumnName("reference_number").HasColumnType("char(32)");
        builder.Property(entry => entry.AccountId).HasColumnName("account_id");
        builder.Property(entry => entry.OrderId).HasColumnName("order_id");
        builder.Property(entry => entry.ProductId).HasColumnName("product_id");
        builder.Property(entry => entry.OldStatus).HasColumnName("old_status").HasMaxLength(10);
        builder.Property(entry => entry.NewStatus).HasColumnName("new_status").HasMaxLength(10);
        builder.Property(entry => entry.OldPrice).HasColumnName("old_price").HasPrecision(7, 2);
        builder.Property(entry => entry.NewPrice).HasColumnName("new_price").HasPrecision(7, 2);
    }

    private static string Quoted(IEnumerable<string> names) => string.Join(", ", names.Select(name => $"'{name}'"));
}
