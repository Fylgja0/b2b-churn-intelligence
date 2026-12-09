using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChurnIntelligence.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddInterventionRecommendationConcurrencyVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "concurrency_version",
                table: "intervention_recommendations",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "concurrency_version",
                table: "intervention_recommendations");
        }
    }
}
