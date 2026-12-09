using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChurnIntelligence.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddInterventionEventStatusChangedType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_intervention_events_type",
                table: "intervention_events");

            migrationBuilder.AddCheckConstraint(
                name: "ck_intervention_events_type",
                table: "intervention_events",
                sql: "event_type IN ('created', 'assigned', 'status_changed', 'contacted', 'offer_sent', 'dismissed', 'completed', 'outcome_recorded')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_intervention_events_type",
                table: "intervention_events");

            migrationBuilder.AddCheckConstraint(
                name: "ck_intervention_events_type",
                table: "intervention_events",
                sql: "event_type IN ('created', 'assigned', 'contacted', 'offer_sent', 'dismissed', 'completed', 'outcome_recorded')");
        }
    }
}
