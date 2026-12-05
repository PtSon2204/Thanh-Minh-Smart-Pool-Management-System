using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartPool.Infrastructure.Migrations;

public partial class UniqueSwimClassNames : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1
                    FROM smart_pool.swim_classes
                    GROUP BY lower(btrim(name))
                    HAVING count(*) > 1
                ) THEN
                    RAISE EXCEPTION 'Duplicate swim class names exist. Rename duplicates before applying this migration.';
                END IF;
            END $$;

            CREATE UNIQUE INDEX ux_swim_classes_name_normalized
                ON smart_pool.swim_classes (lower(btrim(name)));
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP INDEX smart_pool.ux_swim_classes_name_normalized;
            """);
    }
}
