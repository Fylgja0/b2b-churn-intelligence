using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ChurnIntelligence.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "asp_net_roles",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    normalized_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    concurrency_stamp = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_asp_net_roles", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "asp_net_users",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    user_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    normalized_user_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    normalized_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    email_confirmed = table.Column<bool>(type: "boolean", nullable: false),
                    password_hash = table.Column<string>(type: "text", nullable: true),
                    security_stamp = table.Column<string>(type: "text", nullable: true),
                    concurrency_stamp = table.Column<string>(type: "text", nullable: true),
                    phone_number = table.Column<string>(type: "text", nullable: true),
                    phone_number_confirmed = table.Column<bool>(type: "boolean", nullable: false),
                    two_factor_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    lockout_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    lockout_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    access_failed_count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_asp_net_users", x => x.id);
                    table.CheckConstraint("ck_asp_net_users_access_failed_nonneg", "access_failed_count >= 0");
                });

            migrationBuilder.CreateTable(
                name: "model_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_version = table.Column<string>(type: "text", nullable: false),
                    model_name = table.Column<string>(type: "text", nullable: false),
                    configuration_key = table.Column<string>(type: "text", nullable: false),
                    target_name = table.Column<string>(type: "text", nullable: false),
                    calibration_method = table.Column<string>(type: "text", nullable: false),
                    scenario = table.Column<string>(type: "text", nullable: false),
                    artifact_location = table.Column<string>(type: "text", nullable: false),
                    artifact_sha256 = table.Column<string>(type: "text", nullable: false),
                    observation_date = table.Column<DateOnly>(type: "date", nullable: false),
                    dataset_cutoff_date = table.Column<DateOnly>(type: "date", nullable: false),
                    validation_status = table.Column<string>(type: "text", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    feature_schema = table.Column<string>(type: "jsonb", nullable: false),
                    model_parameters = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_model_versions", x => x.id);
                    table.CheckConstraint("ck_model_versions_cutoff_after_obs", "dataset_cutoff_date >= observation_date");
                    table.CheckConstraint("ck_model_versions_sha256_format", "artifact_sha256 ~ '^[0-9a-f]{64}$'");
                });

            migrationBuilder.CreateTable(
                name: "tenants",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    slug = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tenants", x => x.id);
                    table.CheckConstraint("ck_tenants_name_nonempty", "char_length(btrim(name)) > 0");
                    table.CheckConstraint("ck_tenants_status", "status IN ('active', 'suspended', 'archived')");
                });

            migrationBuilder.CreateTable(
                name: "asp_net_role_claims",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    role_id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_type = table.Column<string>(type: "text", nullable: true),
                    claim_value = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_asp_net_role_claims", x => x.id);
                    table.ForeignKey(
                        name: "fk_asp_net_role_claims_asp_net_roles_role_id",
                        column: x => x.role_id,
                        principalTable: "asp_net_roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "asp_net_user_claims",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_type = table.Column<string>(type: "text", nullable: true),
                    claim_value = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_asp_net_user_claims", x => x.id);
                    table.ForeignKey(
                        name: "fk_asp_net_user_claims_asp_net_users_user_id",
                        column: x => x.user_id,
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "asp_net_user_logins",
                columns: table => new
                {
                    login_provider = table.Column<string>(type: "text", nullable: false),
                    provider_key = table.Column<string>(type: "text", nullable: false),
                    provider_display_name = table.Column<string>(type: "text", nullable: true),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_asp_net_user_logins", x => new { x.login_provider, x.provider_key });
                    table.ForeignKey(
                        name: "fk_asp_net_user_logins_asp_net_users_user_id",
                        column: x => x.user_id,
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "asp_net_user_roles",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_asp_net_user_roles", x => new { x.user_id, x.role_id });
                    table.ForeignKey(
                        name: "fk_asp_net_user_roles_asp_net_roles_role_id",
                        column: x => x.role_id,
                        principalTable: "asp_net_roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_asp_net_user_roles_asp_net_users_user_id",
                        column: x => x.user_id,
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "asp_net_user_tokens",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    login_provider = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    value = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_asp_net_user_tokens", x => new { x.user_id, x.login_provider, x.name });
                    table.ForeignKey(
                        name: "fk_asp_net_user_tokens_asp_net_users_user_id",
                        column: x => x.user_id,
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "accounts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_account_id = table.Column<string>(type: "text", nullable: false),
                    account_name = table.Column<string>(type: "text", nullable: true),
                    segment = table.Column<string>(type: "text", nullable: false),
                    acquisition_channel = table.Column<string>(type: "text", nullable: false),
                    region = table.Column<string>(type: "text", nullable: true),
                    account_created_date = table.Column<DateOnly>(type: "date", nullable: false),
                    metadata = table.Column<string>(type: "jsonb", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_accounts", x => x.id);
                    table.UniqueConstraint("uq_accounts_tenant_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_accounts_channel_nonempty", "char_length(btrim(acquisition_channel)) > 0");
                    table.CheckConstraint("ck_accounts_external_id_nonempty", "char_length(btrim(external_account_id)) > 0");
                    table.CheckConstraint("ck_accounts_segment_nonempty", "char_length(btrim(segment)) > 0");
                    table.ForeignKey(
                        name: "fk_accounts_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tenant_members",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    joined_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tenant_members", x => new { x.tenant_id, x.user_id });
                    table.CheckConstraint("ck_tenant_members_role", "role IN ('owner', 'admin', 'analyst', 'viewer')");
                    table.CheckConstraint("ck_tenant_members_status", "status IN ('active', 'invited', 'disabled')");
                    table.ForeignKey(
                        name: "fk_tenant_members_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_tenant_members_user",
                        column: x => x.user_id,
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "subscriptions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_subscription_id = table.Column<string>(type: "text", nullable: false),
                    plan_name = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    mrr_amount = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    seats = table.Column<int>(type: "integer", nullable: true),
                    subscription_start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    subscription_end_date = table.Column<DateOnly>(type: "date", nullable: true),
                    metadata = table.Column<string>(type: "jsonb", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_subscriptions", x => x.id);
                    table.UniqueConstraint("uq_subscriptions_tenant_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_subscriptions_dates_order", "subscription_end_date IS NULL OR subscription_end_date >= subscription_start_date");
                    table.CheckConstraint("ck_subscriptions_mrr_nonneg", "mrr_amount >= 0");
                    table.CheckConstraint("ck_subscriptions_seats_positive", "seats IS NULL OR seats > 0");
                    table.CheckConstraint("ck_subscriptions_status", "status IN ('active', 'cancelled', 'paused', 'trial')");
                    table.ForeignKey(
                        name: "fk_subscriptions_account",
                        columns: x => new { x.tenant_id, x.account_id },
                        principalTable: "accounts",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_subscriptions_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "prediction_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    initiated_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    run_type = table.Column<string>(type: "text", nullable: false),
                    observation_date = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    total_scored = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    run_config = table.Column<string>(type: "jsonb", nullable: true),
                    error_message = table.Column<string>(type: "text", nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_prediction_runs", x => x.id);
                    table.UniqueConstraint("uq_prediction_runs_tenant_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_prediction_runs_status", "status IN ('pending', 'running', 'completed', 'failed')");
                    table.CheckConstraint("ck_prediction_runs_times_order", "completed_at IS NULL OR started_at IS NULL OR completed_at >= started_at");
                    table.CheckConstraint("ck_prediction_runs_total_scored_nonneg", "total_scored >= 0");
                    table.CheckConstraint("ck_prediction_runs_type", "run_type IN ('historical_simulation', 'batch_scoring', 'ad_hoc')");
                    table.ForeignKey(
                        name: "fk_prediction_runs_initiator",
                        columns: x => new { x.tenant_id, x.initiated_by_user_id },
                        principalTable: "tenant_members",
                        principalColumns: new[] { "tenant_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_prediction_runs_model_version",
                        column: x => x.model_version_id,
                        principalTable: "model_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_prediction_runs_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "churn_predictions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    prediction_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: false),
                    churn_probability = table.Column<decimal>(type: "numeric(9,6)", nullable: false),
                    rank_position = table.Column<int>(type: "integer", nullable: false),
                    input_features = table.Column<string>(type: "jsonb", nullable: false),
                    scored_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_churn_predictions", x => x.id);
                    table.UniqueConstraint("uq_churn_predictions_tenant_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_churn_predictions_features_object", "jsonb_typeof(input_features) = 'object'");
                    table.CheckConstraint("ck_churn_predictions_prob_range", "churn_probability >= 0 AND churn_probability <= 1");
                    table.CheckConstraint("ck_churn_predictions_rank_positive", "rank_position >= 1");
                    table.CheckConstraint("ck_churn_predictions_required_features", "input_features ?& array['segment', 'acquisition_channel', 'account_age_days_at_t0', 'subscription_tenure_days_at_t0', 'subscription_start_month', 'plan_name']");
                    table.ForeignKey(
                        name: "fk_churn_predictions_run",
                        columns: x => new { x.tenant_id, x.prediction_run_id },
                        principalTable: "prediction_runs",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_churn_predictions_subscription",
                        columns: x => new { x.tenant_id, x.subscription_id },
                        principalTable: "subscriptions",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_churn_predictions_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "intervention_recommendations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    churn_prediction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    assigned_to_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    recommendation_type = table.Column<string>(type: "text", nullable: false),
                    rule_code = table.Column<string>(type: "text", nullable: false),
                    priority_rank = table.Column<int>(type: "integer", nullable: false),
                    top_k_cutoff_pct = table.Column<decimal>(type: "numeric(5,2)", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    rule_context = table.Column<string>(type: "jsonb", nullable: true),
                    recommended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_intervention_recommendations", x => x.id);
                    table.UniqueConstraint("uq_recommendations_tenant_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_recommendations_priority_positive", "priority_rank >= 1");
                    table.CheckConstraint("ck_recommendations_status", "status IN ('pending', 'in_progress', 'completed', 'dismissed')");
                    table.CheckConstraint("ck_recommendations_topk_range", "top_k_cutoff_pct IS NULL OR (top_k_cutoff_pct > 0 AND top_k_cutoff_pct <= 100)");
                    table.ForeignKey(
                        name: "fk_recommendations_assignee",
                        columns: x => new { x.tenant_id, x.assigned_to_user_id },
                        principalTable: "tenant_members",
                        principalColumns: new[] { "tenant_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_recommendations_prediction",
                        columns: x => new { x.tenant_id, x.churn_prediction_id },
                        principalTable: "churn_predictions",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_recommendations_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "prediction_outcomes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    churn_prediction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    observed_churn = table.Column<bool>(type: "boolean", nullable: false),
                    outcome_date = table.Column<DateOnly>(type: "date", nullable: true),
                    observed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    outcome_source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_prediction_outcomes", x => x.id);
                    table.CheckConstraint("ck_prediction_outcomes_date_consistency", "(observed_churn = true AND outcome_date IS NOT NULL) OR (observed_churn = false AND outcome_date IS NULL)");
                    table.CheckConstraint("ck_prediction_outcomes_source_nonempty", "char_length(btrim(outcome_source)) > 0");
                    table.ForeignKey(
                        name: "fk_prediction_outcomes_prediction",
                        columns: x => new { x.tenant_id, x.churn_prediction_id },
                        principalTable: "churn_predictions",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_prediction_outcomes_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "intervention_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recommendation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: true),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    event_type = table.Column<string>(type: "text", nullable: false),
                    channel = table.Column<string>(type: "text", nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true),
                    event_payload = table.Column<string>(type: "jsonb", nullable: true),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_intervention_events", x => x.id);
                    table.CheckConstraint("ck_intervention_events_channel", "channel IS NULL OR channel IN ('email', 'call', 'meeting', 'in_app', 'system')");
                    table.CheckConstraint("ck_intervention_events_target_consistency", "(recommendation_id IS NOT NULL AND subscription_id IS NULL) OR (recommendation_id IS NULL AND subscription_id IS NOT NULL)");
                    table.CheckConstraint("ck_intervention_events_type", "event_type IN ('created', 'assigned', 'contacted', 'offer_sent', 'dismissed', 'completed', 'outcome_recorded')");
                    table.ForeignKey(
                        name: "fk_intervention_events_actor",
                        columns: x => new { x.tenant_id, x.actor_user_id },
                        principalTable: "tenant_members",
                        principalColumns: new[] { "tenant_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_intervention_events_recommendation",
                        columns: x => new { x.tenant_id, x.recommendation_id },
                        principalTable: "intervention_recommendations",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_intervention_events_subscription",
                        columns: x => new { x.tenant_id, x.subscription_id },
                        principalTable: "subscriptions",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_intervention_events_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_accounts_tenant_channel",
                table: "accounts",
                columns: new[] { "tenant_id", "acquisition_channel" });

            migrationBuilder.CreateIndex(
                name: "ix_accounts_tenant_segment",
                table: "accounts",
                columns: new[] { "tenant_id", "segment" });

            migrationBuilder.CreateIndex(
                name: "uq_accounts_tenant_external",
                table: "accounts",
                columns: new[] { "tenant_id", "external_account_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_asp_net_role_claims_role_id",
                table: "asp_net_role_claims",
                column: "role_id");

            migrationBuilder.CreateIndex(
                name: "ix_asp_net_roles_normalized_name",
                table: "asp_net_roles",
                column: "normalized_name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_asp_net_user_claims_user_id",
                table: "asp_net_user_claims",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_asp_net_user_logins_user_id",
                table: "asp_net_user_logins",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_asp_net_user_roles_role_id",
                table: "asp_net_user_roles",
                column: "role_id");

            migrationBuilder.CreateIndex(
                name: "ix_asp_net_users_normalized_email",
                table: "asp_net_users",
                column: "normalized_email");

            migrationBuilder.CreateIndex(
                name: "ix_asp_net_users_normalized_user_name",
                table: "asp_net_users",
                column: "normalized_user_name",
                unique: true,
                filter: "normalized_user_name IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_churn_predictions_run_prob",
                table: "churn_predictions",
                columns: new[] { "tenant_id", "prediction_run_id", "churn_probability" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ix_churn_predictions_sub_scored",
                table: "churn_predictions",
                columns: new[] { "tenant_id", "subscription_id", "scored_at" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "uq_churn_predictions_run_rank",
                table: "churn_predictions",
                columns: new[] { "tenant_id", "prediction_run_id", "rank_position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_churn_predictions_run_sub",
                table: "churn_predictions",
                columns: new[] { "tenant_id", "prediction_run_id", "subscription_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_intervention_events_tenant_actor",
                table: "intervention_events",
                columns: new[] { "tenant_id", "actor_user_id", "occurred_at" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ix_intervention_events_tenant_rec_occurred",
                table: "intervention_events",
                columns: new[] { "tenant_id", "recommendation_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_intervention_events_tenant_sub_occurred",
                table: "intervention_events",
                columns: new[] { "tenant_id", "subscription_id", "occurred_at" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ix_recommendations_tenant_assigned",
                table: "intervention_recommendations",
                columns: new[] { "tenant_id", "assigned_to_user_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_recommendations_tenant_status_priority",
                table: "intervention_recommendations",
                columns: new[] { "tenant_id", "status", "priority_rank" });

            migrationBuilder.CreateIndex(
                name: "uq_recommendations_pred_rule",
                table: "intervention_recommendations",
                columns: new[] { "tenant_id", "churn_prediction_id", "rule_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_model_versions_active",
                table: "model_versions",
                column: "is_active",
                filter: "is_active = true");

            migrationBuilder.CreateIndex(
                name: "uq_model_versions_version",
                table: "model_versions",
                column: "model_version",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_prediction_outcomes_tenant_observed",
                table: "prediction_outcomes",
                columns: new[] { "tenant_id", "observed_churn", "outcome_date" });

            migrationBuilder.CreateIndex(
                name: "uq_prediction_outcomes_tenant_prediction",
                table: "prediction_outcomes",
                columns: new[] { "tenant_id", "churn_prediction_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_prediction_runs_model_version_id",
                table: "prediction_runs",
                column: "model_version_id");

            migrationBuilder.CreateIndex(
                name: "ix_prediction_runs_tenant_created",
                table: "prediction_runs",
                columns: new[] { "tenant_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_prediction_runs_tenant_id_initiated_by_user_id",
                table: "prediction_runs",
                columns: new[] { "tenant_id", "initiated_by_user_id" });

            migrationBuilder.CreateIndex(
                name: "ix_prediction_runs_tenant_status",
                table: "prediction_runs",
                columns: new[] { "tenant_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_subscriptions_tenant_account",
                table: "subscriptions",
                columns: new[] { "tenant_id", "account_id" });

            migrationBuilder.CreateIndex(
                name: "ix_subscriptions_tenant_start_date",
                table: "subscriptions",
                columns: new[] { "tenant_id", "subscription_start_date" });

            migrationBuilder.CreateIndex(
                name: "ix_subscriptions_tenant_status",
                table: "subscriptions",
                columns: new[] { "tenant_id", "status" });

            migrationBuilder.CreateIndex(
                name: "uq_subscriptions_tenant_external",
                table: "subscriptions",
                columns: new[] { "tenant_id", "external_subscription_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tenant_members_tenant_status",
                table: "tenant_members",
                columns: new[] { "tenant_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_tenant_members_user_id",
                table: "tenant_members",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_tenants_status",
                table: "tenants",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "uq_tenants_slug",
                table: "tenants",
                column: "slug",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "asp_net_role_claims");

            migrationBuilder.DropTable(
                name: "asp_net_user_claims");

            migrationBuilder.DropTable(
                name: "asp_net_user_logins");

            migrationBuilder.DropTable(
                name: "asp_net_user_roles");

            migrationBuilder.DropTable(
                name: "asp_net_user_tokens");

            migrationBuilder.DropTable(
                name: "intervention_events");

            migrationBuilder.DropTable(
                name: "prediction_outcomes");

            migrationBuilder.DropTable(
                name: "asp_net_roles");

            migrationBuilder.DropTable(
                name: "intervention_recommendations");

            migrationBuilder.DropTable(
                name: "churn_predictions");

            migrationBuilder.DropTable(
                name: "prediction_runs");

            migrationBuilder.DropTable(
                name: "subscriptions");

            migrationBuilder.DropTable(
                name: "tenant_members");

            migrationBuilder.DropTable(
                name: "model_versions");

            migrationBuilder.DropTable(
                name: "accounts");

            migrationBuilder.DropTable(
                name: "asp_net_users");

            migrationBuilder.DropTable(
                name: "tenants");
        }
    }
}
