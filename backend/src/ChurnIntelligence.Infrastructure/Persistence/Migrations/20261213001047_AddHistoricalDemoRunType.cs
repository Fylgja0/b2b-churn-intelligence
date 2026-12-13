using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChurnIntelligence.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddHistoricalDemoRunType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_prediction_runs_type",
                table: "prediction_runs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_runs_type",
                table: "prediction_runs",
                sql: "run_type IN ('historical_simulation', 'historical_demo', 'batch_scoring', 'ad_hoc')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_prediction_runs_type",
                table: "prediction_runs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_runs_type",
                table: "prediction_runs",
                sql: "run_type IN ('historical_simulation', 'batch_scoring', 'ad_hoc')");
        }
    }
}
