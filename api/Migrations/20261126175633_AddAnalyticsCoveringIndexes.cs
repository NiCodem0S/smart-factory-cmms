using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartFactoryCMMS.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddAnalyticsCoveringIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TelemetryRead_Timestamp",
                table: "TelemetryRead");

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrders_CreatedAt",
                table: "WorkOrders",
                column: "CreatedAt")
                .Annotation("SqlServer:Include", new[] { "MachineId", "Type", "Status", "ResolvedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_TelemetryRead_Timestamp",
                table: "TelemetryRead",
                column: "Timestamp")
                .Annotation("SqlServer:Include", new[] { "MachineId", "Temperature", "Vibration", "PowerLoadKw", "NetworkLatencyMs" });

            migrationBuilder.CreateIndex(
                name: "IX_ProductionLogs_Timestamp",
                table: "ProductionLogs",
                column: "Timestamp")
                .Annotation("SqlServer:Include", new[] { "MachineId", "ShiftId", "GoodParts", "DefectiveParts", "ActiveOperatingSeconds", "IdealCycleTimeSeconds", "AverageCycleTimeSeconds" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WorkOrders_CreatedAt",
                table: "WorkOrders");

            migrationBuilder.DropIndex(
                name: "IX_TelemetryRead_Timestamp",
                table: "TelemetryRead");

            migrationBuilder.DropIndex(
                name: "IX_ProductionLogs_Timestamp",
                table: "ProductionLogs");

            migrationBuilder.CreateIndex(
                name: "IX_TelemetryRead_Timestamp",
                table: "TelemetryRead",
                column: "Timestamp");
        }
    }
}
