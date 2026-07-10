using Microsoft.EntityFrameworkCore;
using System.Collections.Generic;

namespace CoreEmbed.Data
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        public DbSet<BookEntity> Books => Set<BookEntity>();
        public DbSet<UserEntity> Users => Set<UserEntity>();
        public DbSet<ConfigEntity> Configs => Set<ConfigEntity>();
        public DbSet<MappingEntity> Mappings => Set<MappingEntity>();
        public DbSet<HistoryEntity> History => Set<HistoryEntity>();
        public DbSet<ColumnChangeEntity> ColumnChanges => Set<ColumnChangeEntity>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            // Composite key or simple index for mapping lookups
            modelBuilder.Entity<MappingEntity>()
                .HasIndex(m => new { m.Username, m.Key })
                .IsUnique();

            modelBuilder.Entity<ColumnChangeEntity>()
                .HasOne<HistoryEntity>()
                .WithMany(h => h.ChangedColumns)
                .HasForeignKey(c => c.HistoryEntityId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class BookEntity
    {
        public int ID { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public string Genre { get; set; } = string.Empty;
        public double Price { get; set; }
        public string Status { get; set; } = string.Empty;
        public double PageCount { get; set; }
        public string PublishDate { get; set; } = string.Empty;
        public string Excerpt { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }

    public class UserEntity
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
    }

    public class ConfigEntity
    {
        public int Id { get; set; } = 1;
        public string ServerUrl { get; set; } = string.Empty;
        public string SiteName { get; set; } = string.Empty;
        public string BearerToken { get; set; } = string.Empty;
    }

    public class MappingEntity
    {
        public int Id { get; set; }
        public string Username { get; set; } = string.Empty;
        public string Key { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
    }

    public class HistoryEntity
    {
        public string Id { get; set; } = string.Empty;
        public string Timestamp { get; set; } = string.Empty;
        public string UserId { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
        public string ReportPath { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string? ErrorMessage { get; set; }
        public List<ColumnChangeEntity> ChangedColumns { get; set; } = new();
    }

    public class ColumnChangeEntity
    {
        public int Id { get; set; }
        public string HistoryEntityId { get; set; } = string.Empty;
        public string Key { get; set; } = string.Empty;
        public string OldLabel { get; set; } = string.Empty;
        public string NewLabel { get; set; } = string.Empty;
    }
}
