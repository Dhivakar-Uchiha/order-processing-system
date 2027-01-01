using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OrderProcessing.Orders.Job;

/// <summary>When the last run of the job started, for the whole system and not for each instance (BR-012).</summary>
public sealed class JobState
{
    public const string PendingOrders = "pending-orders";

    public required string Name { get; init; }
    public DateTime? LastStartedAt { get; init; }
}

public sealed class JobStateTable : IEntityTypeConfiguration<JobState>
{
    public void Configure(EntityTypeBuilder<JobState> builder)
    {
        builder.ToTable("job_state");
        builder.HasKey(state => state.Name).HasName("pk_job_state");
        builder.Property(state => state.Name).HasColumnName("name").HasMaxLength(40);
        builder.Property(state => state.LastStartedAt).HasColumnName("last_started_at");
        builder.HasData(new JobState { Name = JobState.PendingOrders });
    }
}
