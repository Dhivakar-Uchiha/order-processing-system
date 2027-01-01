using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OrderProcessing.Accounts;
using OrderProcessing.Products;

namespace OrderProcessing.Orders;

// Only this file names the record types of other modules (Account, Product), and only to declare the foreign keys.

public sealed class OrderTable : IEntityTypeConfiguration<Order>
{
    public const string UniqueRequestKey = "ux_orders_customer_id_request_key";

    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.ToTable("orders", table =>
        {
            table.HasCheckConstraint("ck_orders_status",
                $"status IN ({string.Join(", ", OrderStatuses.AllNames.Select(name => $"'{name}'"))})");
            table.HasCheckConstraint("ck_orders_total", "total > 0");
        });
        builder.HasKey(order => order.Id).HasName("pk_orders");
        builder.Property(order => order.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(order => order.CustomerId).HasColumnName("customer_id");
        builder.Property(order => order.Status).HasColumnName("status").HasMaxLength(10)
            .HasConversion(status => OrderStatuses.NameOf(status), name => OrderStatuses.Parse(name));
        builder.Property(order => order.Total).HasColumnName("total").HasPrecision(16, 2);
        builder.Property(order => order.RequestKey).HasColumnName("request_key").HasMaxLength(NewOrder.LongestRequestKey);
        builder.Property(order => order.CreatedAt).HasColumnName("created_at");
        builder.Property(order => order.UpdatedAt).HasColumnName("updated_at");
        builder.HasOne<Account>().WithMany().HasForeignKey(order => order.CustomerId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_orders_accounts");
        builder.HasIndex(order => new { order.CustomerId, order.RequestKey }).IsUnique()
            .HasFilter("request_key IS NOT NULL").HasDatabaseName(UniqueRequestKey);
        builder.HasIndex(order => new { order.CustomerId, order.CreatedAt, order.Id })
            .IsDescending(false, true, true).HasDatabaseName("ix_orders_customer_id_created_at_id");
        builder.HasIndex(order => new { order.CreatedAt, order.Id })
            .IsDescending(true, true).HasDatabaseName("ix_orders_created_at_id");
        builder.HasIndex(order => new { order.Status, order.CreatedAt, order.Id })
            .HasDatabaseName("ix_orders_status_created_at_id");
    }
}

public sealed class OrderLineTable : IEntityTypeConfiguration<OrderLine>
{
    public void Configure(EntityTypeBuilder<OrderLine> builder)
    {
        builder.ToTable("order_lines", table =>
        {
            table.HasCheckConstraint("ck_order_lines_quantity", "quantity BETWEEN 1 AND 100000");
            table.HasCheckConstraint("ck_order_lines_unit_price", "unit_price >= 0.01");
        });
        builder.HasKey(line => new { line.OrderId, line.ProductId }).HasName("pk_order_lines");
        builder.Property(line => line.OrderId).HasColumnName("order_id");
        builder.Property(line => line.ProductId).HasColumnName("product_id");
        builder.Property(line => line.Position).HasColumnName("position");
        builder.Property(line => line.Quantity).HasColumnName("quantity");
        builder.Property(line => line.UnitPrice).HasColumnName("unit_price").HasPrecision(7, 2);
        builder.Ignore(line => line.LineTotal);
        builder.HasOne<Order>().WithMany(order => order.Lines).HasForeignKey(line => line.OrderId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_order_lines_orders");
        builder.HasOne<Product>().WithMany().HasForeignKey(line => line.ProductId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_order_lines_products");
    }
}
