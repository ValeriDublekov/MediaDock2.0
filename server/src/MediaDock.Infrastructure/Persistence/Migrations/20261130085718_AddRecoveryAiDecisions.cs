using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaDock.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRecoveryAiDecisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "recovery_ai_decisions",
                columns: table => new
                {
                    operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stage = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    model = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    contract_version = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    reserved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decision_json = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_recovery_ai_decisions", x => new { x.operation_id, x.stage });
                    table.CheckConstraint("ck_recovery_ai_decisions_completion", "(completed_at IS NULL) = (decision_json IS NULL)");
                    table.CheckConstraint("ck_recovery_ai_decisions_size", "decision_json IS NULL OR length(decision_json) <= 8192");
                    table.CheckConstraint("ck_recovery_ai_decisions_stage", "stage IN ('recommend', 'select', 'final_select')");
                    table.ForeignKey(
                        name: "fk_recovery_ai_decisions_operation",
                        column: x => x.operation_id,
                        principalTable: "recovery_operations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "recovery_ai_decisions");
        }
    }
}
