using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Labels.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FinanceManager.Infrastructure.Persistence.Configurations;

internal class RecurringSubscriptionConfiguration : IEntityTypeConfiguration<RecurringSubscription>
{
    public void Configure(EntityTypeBuilder<RecurringSubscription> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.MerchantKey).IsRequired().HasMaxLength(300);
        builder.Property(x => x.Name).IsRequired().HasMaxLength(300);
        builder.Property(x => x.ReferenceAmount).HasPrecision(18, 2);
        // As long as Currency.ShortName.
        builder.Property(x => x.Currency).HasMaxLength(8);
        builder.HasIndex(x => new { x.UserId, x.MerchantKey, x.ReferenceAmount, x.Currency })
            .IsUnique()
            // The default name is longer than PostgreSQL allows, so each provider would shorten it in its own way.
            .HasDatabaseName("IX_RecurringSubscriptions_UserId_Merchant_Amount_Currency");
        // Nulls never equal each other in a unique index on PostgreSQL, and SQL Server leaves them out of EF's one, so the index
        // above does not cover rows without a currency. This one keeps them as unique as they were before the column existed.
        builder.HasIndex(x => new { x.UserId, x.MerchantKey, x.ReferenceAmount })
            .IsUnique()
            .HasFilter("\"Currency\" IS NULL AND \"ReferenceAmount\" IS NOT NULL");
        builder.HasOne<UserDto>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}