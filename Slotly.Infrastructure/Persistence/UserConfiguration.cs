using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Slotly.Domain.Entities;

namespace Slotly.Infrastructure.Persistence;

/// <summary>Ограничения БД защищают инварианты и при одновременном создании учётных записей.</summary>
public sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    /// <summary>Настраивает уникальный логин, необязательную уникальную связь и запрет каскадного удаления.</summary>
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.HasKey(user => user.Id);
        builder.Property(user => user.Login).HasMaxLength(64).IsRequired();
        builder.Property(user => user.NormalizedLogin).HasMaxLength(64).IsRequired();
        builder.Property(user => user.PasswordHash).IsRequired();
        builder.HasIndex(user => user.NormalizedLogin).IsUnique();
        // PostgreSQL допускает несколько NULL: администраторов может быть несколько, User на Master — один.
        builder.HasIndex(user => user.MasterId).IsUnique();
        builder.HasOne(user => user.Master).WithOne().HasForeignKey<User>(user => user.MasterId).OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(table =>
        {
            table.HasCheckConstraint("CK_Users_RoleMaster", "(\"Role\" = 1 AND \"MasterId\" IS NULL) OR (\"Role\" = 2 AND \"MasterId\" IS NOT NULL)");
            table.HasCheckConstraint("CK_Users_Login", "length(btrim(\"Login\")) BETWEEN 3 AND 64 AND length(\"NormalizedLogin\") BETWEEN 3 AND 64");
        });
    }
}
