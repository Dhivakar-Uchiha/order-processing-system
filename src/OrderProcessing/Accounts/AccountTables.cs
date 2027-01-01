using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace OrderProcessing.Accounts;

public sealed class AccountTable : IEntityTypeConfiguration<Account>
{
    public const string UniqueUserName = "ux_accounts_user_name_key";

    public void Configure(EntityTypeBuilder<Account> builder)
    {
        builder.ToTable("accounts", table =>
        {
            table.HasCheckConstraint("ck_accounts_user_name_key", "user_name_key = lower(user_name)");
            table.HasCheckConstraint("ck_accounts_user_name", "user_name ~ '^[A-Za-z0-9._-]{3,50}$'");
            table.HasCheckConstraint("ck_accounts_role", $"role IN ('{Account.AdminRole}', '{Account.CustomerRole}')");
        });
        builder.HasKey(account => account.Id).HasName("pk_accounts");
        builder.Property(account => account.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(account => account.UserName).HasColumnName("user_name").HasMaxLength(UserNames.Longest);
        builder.Property(account => account.UserNameKey).HasColumnName("user_name_key").HasMaxLength(UserNames.Longest);
        builder.Property(account => account.PasswordHash).HasColumnName("password_hash").HasMaxLength(200);
        builder.Property(account => account.Role).HasColumnName("role").HasMaxLength(10);
        builder.Property(account => account.CreatedAt).HasColumnName("created_at");
        builder.HasIndex(account => account.UserNameKey).IsUnique().HasDatabaseName(UniqueUserName);
        builder.HasIndex(account => account.Role).IsUnique().HasFilter($"role = '{Account.AdminRole}'")
            .HasDatabaseName("ux_accounts_one_admin");
    }
}

public sealed class SessionTable : IEntityTypeConfiguration<Session>
{
    public void Configure(EntityTypeBuilder<Session> builder)
    {
        builder.ToTable("sessions");
        builder.HasKey(session => session.NumberHash).HasName("pk_sessions");
        builder.Property(session => session.NumberHash).HasColumnName("number_hash").ValueGeneratedNever();
        builder.Property(session => session.AccountId).HasColumnName("account_id");
        builder.Property(session => session.CreatedAt).HasColumnName("created_at");
        builder.Property(session => session.LastRequestAt).HasColumnName("last_request_at");
        builder.HasOne<Account>().WithMany().HasForeignKey(session => session.AccountId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_sessions_accounts");
        builder.HasIndex(session => session.AccountId).HasDatabaseName("ix_sessions_account_id");
    }
}
