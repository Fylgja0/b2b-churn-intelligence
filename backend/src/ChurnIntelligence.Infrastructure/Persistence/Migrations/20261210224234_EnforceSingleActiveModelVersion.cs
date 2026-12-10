using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChurnIntelligence.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EnforceSingleActiveModelVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("LOCK TABLE model_versions IN SHARE MODE;");

            migrationBuilder.Sql("""
                DO $$
                DECLARE
                    active_count integer;
                BEGIN
                    SELECT count(*) INTO active_count
                    FROM model_versions
                    WHERE is_active = true;

                    IF active_count > 1 THEN
                        RAISE EXCEPTION
                            'Cannot apply migration EnforceSingleActiveModelVersion: found % active rows in model_versions (is_active = true). Manual reconciliation is required so that at most one model version is active before creating uq_model_versions_single_active.',
                            active_count;
                    END IF;
                END
                $$;
                """);

            migrationBuilder.DropIndex(
                name: "ix_model_versions_active",
                table: "model_versions");

            migrationBuilder.CreateIndex(
                name: "uq_model_versions_single_active",
                table: "model_versions",
                column: "is_active",
                unique: true,
                filter: "is_active = true");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "uq_model_versions_single_active",
                table: "model_versions");

            migrationBuilder.CreateIndex(
                name: "ix_model_versions_active",
                table: "model_versions",
                column: "is_active",
                filter: "is_active = true");
        }
    }
}
