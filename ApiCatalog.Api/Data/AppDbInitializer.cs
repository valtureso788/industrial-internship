using Microsoft.EntityFrameworkCore;

namespace ApiCatalog.Api.Data;

public static class AppDbInitializer
{
    public static async Task InitializeAsync(AppDbContext db, CancellationToken cancellationToken = default)
    {
        await db.Database.EnsureCreatedAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS product_characteristics (
                product_id uuid NOT NULL,
                characteristic_key character varying(255) NOT NULL,
                value_json jsonb NOT NULL,
                CONSTRAINT pk_product_characteristics PRIMARY KEY (product_id, characteristic_key),
                CONSTRAINT fk_product_characteristics_product
                    FOREIGN KEY (product_id) REFERENCES products ("Id") ON DELETE CASCADE
            )
            """,
            cancellationToken);
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO product_characteristics (product_id, characteristic_key, value_json)
            SELECT product."Id", characteristic.key, characteristic.value
            FROM products AS product
            CROSS JOIN LATERAL jsonb_each(product.characteristics) AS characteristic
            ON CONFLICT (product_id, characteristic_key) DO NOTHING;
            """,
            cancellationToken);
    }
}
