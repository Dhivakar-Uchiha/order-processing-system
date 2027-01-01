using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OrderProcessing.Platform;

namespace OrderProcessing.Products;

/// <summary>Something that can be ordered. Its name never changes, and it is never deleted (BR-008, A-020).</summary>
public sealed class Product
{
    public static readonly string NameRule = $"{ProductNames.Shortest} to {ProductNames.Longest} characters";

    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required decimal Price { get; set; }
    public required bool IsActive { get; set; }
    public required DateTime CreatedAt { get; init; }

    public static bool IsNameAllowed(string name) =>
        TextRules.Length(name) is >= ProductNames.Shortest and <= ProductNames.Longest && TextRules.CanBeStored(name);
}

/// <summary>The limits of a name. Outside the record, because the description of the interface needs them, and no other module uses the record.</summary>
public static class ProductNames
{
    public const int Shortest = 1;
    public const int Longest = 100;
}

public sealed class ProductTable : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.ToTable("products", table =>
        {
            table.HasCheckConstraint("ck_products_name", "name <> ''");
            table.HasCheckConstraint("ck_products_price", "price BETWEEN 0.01 AND 99999.99");
        });
        builder.HasKey(product => product.Id).HasName("pk_products");
        builder.Property(product => product.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(product => product.Name).HasColumnName("name").HasMaxLength(ProductNames.Longest);
        builder.Property(product => product.Price).HasColumnName("price").HasPrecision(7, 2);
        builder.Property(product => product.IsActive).HasColumnName("is_active");
        builder.Property(product => product.CreatedAt).HasColumnName("created_at");
        builder.HasIndex(product => new { product.Name, product.Id }).HasDatabaseName("ix_products_name_id");
    }
}
