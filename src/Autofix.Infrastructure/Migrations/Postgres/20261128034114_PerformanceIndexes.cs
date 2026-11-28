using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Autofix.Infrastructure.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class PerformanceIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Runs_TaskId",
                table: "Runs");

            migrationBuilder.DropIndex(
                name: "IX_AgentEvents_RunId",
                table: "AgentEvents");

            migrationBuilder.CreateIndex(
                name: "IX_Runs_Status_StartedAt",
                table: "Runs",
                columns: new[] { "Status", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Runs_TaskId_StartedAt",
                table: "Runs",
                columns: new[] { "TaskId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PullRequests_Provider_Number",
                table: "PullRequests",
                columns: new[] { "Provider", "Number" });

            migrationBuilder.CreateIndex(
                name: "IX_AgentEvents_RunId_Seq",
                table: "AgentEvents",
                columns: new[] { "RunId", "Seq" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Runs_Status_StartedAt",
                table: "Runs");

            migrationBuilder.DropIndex(
                name: "IX_Runs_TaskId_StartedAt",
                table: "Runs");

            migrationBuilder.DropIndex(
                name: "IX_PullRequests_Provider_Number",
                table: "PullRequests");

            migrationBuilder.DropIndex(
                name: "IX_AgentEvents_RunId_Seq",
                table: "AgentEvents");

            migrationBuilder.CreateIndex(
                name: "IX_Runs_TaskId",
                table: "Runs",
                column: "TaskId");

            migrationBuilder.CreateIndex(
                name: "IX_AgentEvents_RunId",
                table: "AgentEvents",
                column: "RunId");
        }
    }
}
