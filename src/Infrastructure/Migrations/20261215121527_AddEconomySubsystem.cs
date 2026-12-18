using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddEconomySubsystem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EconomyAccounts",
                columns: table => new
                {
                    GuildId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    UserId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    Balance = table.Column<long>(type: "INTEGER", nullable: false),
                    LastWorkAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EconomyAccounts", x => new { x.GuildId, x.UserId });
                    table.CheckConstraint("CK_EconomyAccounts_Balance_NonNegative", "\"Balance\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "EconomyTransactions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    GuildId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    AccountUserId = table.Column<ulong>(type: "INTEGER", nullable: true),
                    ActorUserId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    TargetUserId = table.Column<ulong>(type: "INTEGER", nullable: true),
                    Type = table.Column<int>(type: "INTEGER", nullable: false),
                    Amount = table.Column<long>(type: "INTEGER", nullable: false),
                    BalanceBefore = table.Column<long>(type: "INTEGER", nullable: false),
                    BalanceAfter = table.Column<long>(type: "INTEGER", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EconomyTransactions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GuildEconomyConfigs",
                columns: table => new
                {
                    GuildId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    CommandPrefix = table.Column<string>(type: "TEXT", maxLength: 5, nullable: false),
                    CurrencyName = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    CurrencySymbol = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    WorkMinPayout = table.Column<long>(type: "INTEGER", nullable: false),
                    WorkMaxPayout = table.Column<long>(type: "INTEGER", nullable: false),
                    WorkCooldownSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    EconomyStaffRoleId = table.Column<ulong>(type: "INTEGER", nullable: true),
                    AdminStaffRoleId = table.Column<ulong>(type: "INTEGER", nullable: true),
                    LogChannelId = table.Column<ulong>(type: "INTEGER", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GuildEconomyConfigs", x => x.GuildId);
                });

            migrationBuilder.CreateTable(
                name: "WorkReminders",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    GuildId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    UserId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    ChannelId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    TriggerAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    IsSent = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkReminders", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EconomyAccounts_GuildId_Balance",
                table: "EconomyAccounts",
                columns: new[] { "GuildId", "Balance" });

            migrationBuilder.CreateIndex(
                name: "IX_EconomyTransactions_CreatedAtUtc",
                table: "EconomyTransactions",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_EconomyTransactions_GuildId",
                table: "EconomyTransactions",
                column: "GuildId");

            migrationBuilder.CreateIndex(
                name: "IX_EconomyTransactions_GuildId_AccountUserId",
                table: "EconomyTransactions",
                columns: new[] { "GuildId", "AccountUserId" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkReminders_GuildId_UserId_TriggerAtUtc",
                table: "WorkReminders",
                columns: new[] { "GuildId", "UserId", "TriggerAtUtc" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkReminders_IsSent_TriggerAtUtc",
                table: "WorkReminders",
                columns: new[] { "IsSent", "TriggerAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EconomyAccounts");

            migrationBuilder.DropTable(
                name: "EconomyTransactions");

            migrationBuilder.DropTable(
                name: "GuildEconomyConfigs");

            migrationBuilder.DropTable(
                name: "WorkReminders");
        }
    }
}
