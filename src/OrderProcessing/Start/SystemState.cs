using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OrderProcessing.Platform;

namespace OrderProcessing.Start;

/// <summary>What is fixed at the first start: the currency and the signing key. And the session times of the last start.</summary>
public sealed class SystemState
{
    public const short OnlyId = 1;

    public short Id { get; init; } = OnlyId;
    public required string CurrencyCode { get; init; }
    public required byte[] SigningKey { get; init; }
    public required int SessionIdleSeconds { get; set; }
    public required int SessionMaxSeconds { get; set; }
    public required DateTime CreatedAt { get; init; }
}

public sealed class SystemStateTable : IEntityTypeConfiguration<SystemState>
{
    public void Configure(EntityTypeBuilder<SystemState> builder)
    {
        builder.ToTable("system_state", table =>
        {
            table.HasCheckConstraint("ck_system_state_one_row", "id = 1");
            table.HasCheckConstraint("ck_system_state_signing_key", $"octet_length(signing_key) = {SigningKey.Length}");
        });
        builder.HasKey(state => state.Id).HasName("pk_system_state");
        builder.Property(state => state.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(state => state.CurrencyCode).HasColumnName("currency_code").HasColumnType("char(3)");
        builder.Property(state => state.SigningKey).HasColumnName("signing_key");
        builder.Property(state => state.SessionIdleSeconds).HasColumnName("session_idle_seconds");
        builder.Property(state => state.SessionMaxSeconds).HasColumnName("session_max_seconds");
        builder.Property(state => state.CreatedAt).HasColumnName("created_at");
    }
}
