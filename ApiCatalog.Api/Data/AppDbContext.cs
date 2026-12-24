using ApiCatalog.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ApiCatalog.Api.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductCharacteristic> ProductCharacteristics => Set<ProductCharacteristic>();
    public DbSet<AccessBinding> AccessBindings => Set<AccessBinding>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<ImportJob> ImportJobs => Set<ImportJob>();
    public DbSet<ImportRowError> ImportRowErrors => Set<ImportRowError>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>(entity =>
        {
            entity.ToTable("products", table =>
            {
                table.HasCheckConstraint("ck_products_price_positive", "price > 0");
                table.HasCheckConstraint("ck_products_stock_nonnegative", "stock >= 0");
                table.HasCheckConstraint("ck_products_rating_range", "rating >= 1 AND rating <= 5");
            });
            entity.HasKey(product => product.Id);
            entity.HasIndex(product => product.Sku).IsUnique();
            entity.Property(product => product.Sku).HasColumnName("sku").HasMaxLength(32).IsRequired();
            entity.Property(product => product.Name).HasColumnName("name").HasMaxLength(300).IsRequired();
            entity.Property(product => product.Category).HasColumnName("category").HasMaxLength(120).IsRequired();
            entity.Property(product => product.Brand).HasColumnName("brand").HasMaxLength(120).IsRequired();
            entity.Property(product => product.Price).HasColumnName("price").HasPrecision(12, 2);
            entity.Property(product => product.Stock).HasColumnName("stock");
            entity.Property(product => product.Rating).HasColumnName("rating").HasPrecision(3, 1);
            entity.Property(product => product.CharacteristicsJson).HasColumnName("characteristics").HasColumnType("jsonb");
            entity.Property(product => product.UpdatedAt).HasColumnName("updated_at");
        });

        modelBuilder.Entity<ProductCharacteristic>(entity =>
        {
            entity.ToTable("product_characteristics");
            entity.HasKey(characteristic => new { characteristic.ProductId, characteristic.Key });
            entity.Property(characteristic => characteristic.ProductId).HasColumnName("product_id");
            entity.Property(characteristic => characteristic.Key).HasColumnName("characteristic_key").HasMaxLength(255).IsRequired();
            entity.Property(characteristic => characteristic.ValueJson).HasColumnName("value_json").HasColumnType("jsonb").IsRequired();
            entity.HasOne<Product>()
                .WithMany()
                .HasForeignKey(characteristic => characteristic.ProductId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("fk_product_characteristics_product");
        });

        modelBuilder.Entity<AccessBinding>(entity =>
        {
            entity.ToTable("access_bindings");
            entity.HasKey(binding => binding.Id);
            entity.HasIndex(binding => binding.IpAddress).IsUnique();
            entity.Property(binding => binding.IpAddress).HasColumnName("ip_address").HasMaxLength(45).IsRequired();
            entity.Property(binding => binding.Role).HasColumnName("role").HasMaxLength(20).IsRequired();
            entity.Property(binding => binding.Device).HasColumnName("device").HasMaxLength(200);
            entity.Property(binding => binding.Comment).HasColumnName("comment").HasMaxLength(500);
            entity.Property(binding => binding.ExpiresAt).HasColumnName("expires_at");
            entity.Property(binding => binding.CreatedAt).HasColumnName("created_at");
        });

        modelBuilder.Entity<AuditEntry>(entity =>
        {
            entity.ToTable("audit_entries");
            entity.HasKey(entry => entry.Id);
            entity.HasIndex(entry => entry.OccurredAt);
            entity.HasIndex(entry => entry.IpAddress);
            entity.Property(entry => entry.IpAddress).HasColumnName("ip_address").HasMaxLength(45).IsRequired();
            entity.Property(entry => entry.Action).HasColumnName("action").HasMaxLength(500).IsRequired();
            entity.Property(entry => entry.Result).HasColumnName("result").HasMaxLength(20).IsRequired();
            entity.Property(entry => entry.StatusCode).HasColumnName("status_code");
            entity.Property(entry => entry.OccurredAt).HasColumnName("occurred_at");
        });

        modelBuilder.Entity<ImportJob>(entity =>
        {
            entity.ToTable("import_jobs");
            entity.HasKey(job => job.Id);
            entity.HasIndex(job => job.CreatedAt);
            entity.Property(job => job.FileName).HasColumnName("file_name").HasMaxLength(255).IsRequired();
            entity.Property(job => job.Status).HasColumnName("status").HasMaxLength(30).IsRequired();
            entity.Property(job => job.FailureMessage).HasColumnName("failure_message").HasMaxLength(1000);
            entity.Property(job => job.CreatedAt).HasColumnName("created_at");
            entity.Property(job => job.CompletedAt).HasColumnName("completed_at");
            entity.Ignore(job => job.Errors);
        });

        modelBuilder.Entity<ImportRowError>(entity =>
        {
            entity.ToTable("import_row_errors");
            entity.HasKey(error => error.Id);
            entity.HasIndex(error => error.ImportJobId);
            entity.Property(error => error.ImportJobId).HasColumnName("import_job_id");
            entity.Property(error => error.Sheet).HasColumnName("sheet").HasMaxLength(100).IsRequired();
            entity.Property(error => error.RowNumber).HasColumnName("row_number");
            entity.Property(error => error.Field).HasColumnName("field").HasMaxLength(100).IsRequired();
            entity.Property(error => error.Message).HasColumnName("message").HasMaxLength(1000).IsRequired();
        });
    }
}
