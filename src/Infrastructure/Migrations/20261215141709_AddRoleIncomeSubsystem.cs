using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRoleIncomeSubsystem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RoleIncomeConfigs",
                columns: table => new
                {
                    GuildId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    RoleId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    Amount = table.Column<long>(type: "INTEGER", nullable: false),
                    IntervalSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoleIncomeConfigs", x => new { x.GuildId, x.RoleId });
                    table.CheckConstraint("CK_RoleIncomeConfigs_Amount_Positive", "\"Amount\" > 0");
                    table.CheckConstraint("CK_RoleIncomeConfigs_Interval_Min", "\"IntervalSeconds\" >= 60");
                });

            migrationBuilder.CreateTable(
                name: "UserRoleIncomeClaims",
                columns: table => new
                {
                    GuildId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    UserId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    RoleId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    LastCollectedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserRoleIncomeClaims", x => new { x.GuildId, x.UserId, x.RoleId });
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserRoleIncomeClaims_GuildId_RoleId",
                table: "UserRoleIncomeClaims",
                columns: new[] { "GuildId", "RoleId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RoleIncomeConfigs");

            migrationBuilder.DropTable(
                name: "UserRoleIncomeClaims");
        }
    }
}
