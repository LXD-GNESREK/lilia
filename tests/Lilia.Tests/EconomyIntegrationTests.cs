using Lilia.Application.DTOs;
using Lilia.Application.Services;
using Lilia.Domain.Enums;
using Lilia.Infrastructure.Data;
using Lilia.Tests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lilia.Tests
{
    public sealed class EconomyIntegrationTests
    {
        private const ulong GuildId = 100_000_000_000_000_001UL;
        private const ulong UserA = 200_000_000_000_000_001UL;
        private const ulong UserB = 200_000_000_000_000_002UL;
        private const ulong StaffUser = 300_000_000_000_000_001UL;
        private const ulong AdminUser = 400_000_000_000_000_001UL;
        private const ulong ChannelId = 500_000_000_000_000_001UL;

        [Fact]
        public async Task MigrationIntegrity_FreshDatabase_AppliesAllMigrations_AndEnablesWal()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();
            await using var scope = fixture.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LiliaDBContext>();

            var appliedMigrations = (await db.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Equal(4, appliedMigrations.Count);
            Assert.Contains(appliedMigrations, m => m.EndsWith("InitialCreate"));
            Assert.Contains(appliedMigrations, m => m.EndsWith("AddRegistryAndShops"));
            Assert.Contains(appliedMigrations, m => m.EndsWith("AddEconomySubsystem"));
            Assert.Contains(appliedMigrations, m => m.EndsWith("AddRoleIncomeSubsystem"));

            await db.Database.OpenConnectionAsync();
            var conn = db.Database.GetDbConnection();

            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    tables.Add(reader.GetString(0));
                }
            }

            // Existing tables remain intact
            Assert.Contains("Players", tables);
            Assert.Contains("Organisations", tables);
            Assert.Contains("Units", tables);
            Assert.Contains("RegistryUnits", tables);
            Assert.Contains("Shops", tables);
            Assert.Contains("ShopRegistryUnits", tables);

            // New Economy tables exist
            Assert.Contains("GuildEconomyConfigs", tables);
            Assert.Contains("EconomyAccounts", tables);
            Assert.Contains("EconomyTransactions", tables);
            Assert.Contains("WorkReminders", tables);
            Assert.Contains("RoleIncomeConfigs", tables);
            Assert.Contains("UserRoleIncomeClaims", tables);

            // WAL mode active via SqlitePragmaConnectionInterceptor
            await using var pragmaCmd = conn.CreateCommand();
            pragmaCmd.CommandText = "PRAGMA journal_mode;";
            string? journalMode = (await pragmaCmd.ExecuteScalarAsync())?.ToString();
            Assert.Equal("wal", journalMode, ignoreCase: true);
        }

        [Fact]
        public async Task ExecuteWork_ConcurrentCalls_ExactlyOneSucceeds_AndCooldownResetsAfterAdvance()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();

            var tasks = Enumerable.Range(0, 10).Select(async _ =>
            {
                await using var scope = fixture.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<IEconomyService>();
                return await service.ExecuteWorkAsync(GuildId, UserA);
            });

            var results = await Task.WhenAll(tasks);

            var successes = results.Where(r => r.IsSuccess).ToList();
            var failures = results.Where(r => !r.IsSuccess).ToList();

            Assert.Single(successes);
            Assert.Equal(9, failures.Count);
            Assert.All(failures, f =>
            {
                Assert.Equal(EconomyErrorCodes.WorkCooldown, f.ErrorCode);
                Assert.NotNull(f.Value);
            });

            long firstPayout = successes[0].Value!.EarnedAmount;
            Assert.InRange(firstPayout, 100L, 500L);
            Assert.Equal(firstPayout, successes[0].Value!.NewBalance);

            await using (var verifyScope = fixture.CreateScope())
            {
                var db = verifyScope.ServiceProvider.GetRequiredService<LiliaDBContext>();
                var account = await db.EconomyAccounts.SingleAsync(a => a.GuildId == GuildId && a.UserId == UserA);
                Assert.Equal(firstPayout, account.Balance);

                var workTx = await db.EconomyTransactions
                    .Where(t => t.GuildId == GuildId && t.Type == EconomyTransactionType.Work)
                    .ToListAsync();
                Assert.Single(workTx);
                Assert.Equal(firstPayout, workTx[0].Amount);
                Assert.Equal(0L, workTx[0].BalanceBefore);
                Assert.Equal(firstPayout, workTx[0].BalanceAfter);
            }

            // Advance past default 3600s cooldown
            fixture.TimeProvider.Advance(TimeSpan.FromSeconds(3601));

            await using (var secondScope = fixture.CreateScope())
            {
                var service = secondScope.ServiceProvider.GetRequiredService<IEconomyService>();
                var secondResult = await service.ExecuteWorkAsync(GuildId, UserA);
                Assert.True(secondResult.IsSuccess);
                Assert.Equal(firstPayout + secondResult.Value!.EarnedAmount, secondResult.Value!.NewBalance);
            }
        }

        [Fact]
        public async Task Transfer_ValidAndInvalidCases_ConservesSupplyAndRejectsInvalidInputs()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();

            await using (var seedScope = fixture.CreateScope())
            {
                var service = seedScope.ServiceProvider.GetRequiredService<IEconomyService>();
                var seed = await service.StaffAdjustBalanceAsync(GuildId, StaffUser, UserA, 1000, "Initial seed");
                Assert.True(seed.IsSuccess);
            }

            // Invalid cases: zero, negative, self-transfer, insufficient funds
            await using (var invalidScope = fixture.CreateScope())
            {
                var service = invalidScope.ServiceProvider.GetRequiredService<IEconomyService>();

                var zeroRes = await service.TransferAsync(GuildId, UserA, UserB, 0);
                Assert.False(zeroRes.IsSuccess);
                Assert.Equal(EconomyErrorCodes.InvalidAmount, zeroRes.ErrorCode);

                var negRes = await service.TransferAsync(GuildId, UserA, UserB, -50);
                Assert.False(negRes.IsSuccess);
                Assert.Equal(EconomyErrorCodes.InvalidAmount, negRes.ErrorCode);

                var selfRes = await service.TransferAsync(GuildId, UserA, UserA, 100);
                Assert.False(selfRes.IsSuccess);
                Assert.Equal(EconomyErrorCodes.SelfTransfer, selfRes.ErrorCode);

                var insuffRes = await service.TransferAsync(GuildId, UserA, UserB, 1001);
                Assert.False(insuffRes.IsSuccess);
                Assert.Equal(EconomyErrorCodes.InsufficientFunds, insuffRes.ErrorCode);
            }

            // Verify DB untouched by invalid transfers
            await using (var checkScope = fixture.CreateScope())
            {
                var service = checkScope.ServiceProvider.GetRequiredService<IEconomyService>();
                Assert.Equal(1000L, (await service.GetBalanceAsync(GuildId, UserA)).Value);
                Assert.Equal(0L, (await service.GetBalanceAsync(GuildId, UserB)).Value);
            }

            // Valid transfer
            await using (var payScope = fixture.CreateScope())
            {
                var service = payScope.ServiceProvider.GetRequiredService<IEconomyService>();
                var res = await service.TransferAsync(GuildId, UserA, UserB, 350);

                Assert.True(res.IsSuccess);
                Assert.Equal(350L, res.Value!.Amount);
                Assert.Equal(650L, res.Value!.SenderNewBalance);
                Assert.Equal(350L, res.Value!.RecipientNewBalance);

                long senderDelta = res.Value.SenderNewBalance - 1000L;
                long recipientDelta = res.Value.RecipientNewBalance - 0L;
                Assert.Equal(0L, senderDelta + recipientDelta);
            }

            // Verify two Pay ledger rows exist
            await using (var ledgerScope = fixture.CreateScope())
            {
                var db = ledgerScope.ServiceProvider.GetRequiredService<LiliaDBContext>();
                var payTxs = await db.EconomyTransactions
                    .Where(t => t.GuildId == GuildId && t.Type == EconomyTransactionType.Pay)
                    .ToListAsync();

                Assert.Equal(2, payTxs.Count);
                Assert.Contains(payTxs, t => t.AccountUserId == UserA && t.BalanceBefore == 1000L && t.BalanceAfter == 650L);
                Assert.Contains(payTxs, t => t.AccountUserId == UserB && t.BalanceBefore == 0L && t.BalanceAfter == 350L);
            }
        }

        [Fact]
        public async Task Transfer_ConcurrentBidirectional_NoDeadlockAndExactSupplyConservation()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();

            const long initialPerUser = 10_000L;
            const long expectedTotalSupply = initialPerUser * 2;

            await using (var seedScope = fixture.CreateScope())
            {
                var service = seedScope.ServiceProvider.GetRequiredService<IEconomyService>();
                Assert.True((await service.StaffAdjustBalanceAsync(GuildId, StaffUser, UserA, initialPerUser, "Seed A")).IsSuccess);
                Assert.True((await service.StaffAdjustBalanceAsync(GuildId, StaffUser, UserB, initialPerUser, "Seed B")).IsSuccess);
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var transferTasks = new List<Task<Result<TransferResult>>>();

            for (int i = 0; i < 10; i++)
            {
                transferTasks.Add(Task.Run(async () =>
                {
                    await using var scope = fixture.CreateScope();
                    var service = scope.ServiceProvider.GetRequiredService<IEconomyService>();
                    return await service.TransferAsync(GuildId, UserA, UserB, 100, cts.Token);
                }, cts.Token));

                transferTasks.Add(Task.Run(async () =>
                {
                    await using var scope = fixture.CreateScope();
                    var service = scope.ServiceProvider.GetRequiredService<IEconomyService>();
                    return await service.TransferAsync(GuildId, UserB, UserA, 75, cts.Token);
                }, cts.Token));
            }

            var results = await Task.WhenAll(transferTasks);
            Assert.All(results, r => Assert.True(r.IsSuccess, r.ErrorMessage));

            await using var verifyScope = fixture.CreateScope();
            var verifyService = verifyScope.ServiceProvider.GetRequiredService<IEconomyService>();
            long balA = (await verifyService.GetBalanceAsync(GuildId, UserA)).Value;
            long balB = (await verifyService.GetBalanceAsync(GuildId, UserB)).Value;

            Assert.Equal(initialPerUser - (10 * 100) + (10 * 75), balA);
            Assert.Equal(initialPerUser + (10 * 100) - (10 * 75), balB);
            Assert.Equal(expectedTotalSupply, balA + balB);

            var leaderboard = await verifyService.GetLeaderboardAsync(GuildId);
            Assert.True(leaderboard.IsSuccess);
            Assert.Equal(expectedTotalSupply, leaderboard.Value!.TotalMoneySupply);
        }

        [Fact]
        public async Task Burn_ValidAndInvalidCases_ReducesSupplyAndPersistsMemo()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();

            await using (var seedScope = fixture.CreateScope())
            {
                var service = seedScope.ServiceProvider.GetRequiredService<IEconomyService>();
                await service.StaffAdjustBalanceAsync(GuildId, StaffUser, UserA, 500, "Seed");
            }

            await using (var scope = fixture.CreateScope())
            {
                var service = scope.ServiceProvider.GetRequiredService<IEconomyService>();

                Assert.Equal(EconomyErrorCodes.InvalidAmount, (await service.BurnAsync(GuildId, UserA, 0, "zero")).ErrorCode);
                Assert.Equal(EconomyErrorCodes.InvalidAmount, (await service.BurnAsync(GuildId, UserA, -10, "neg")).ErrorCode);
                Assert.Equal(EconomyErrorCodes.InsufficientFunds, (await service.BurnAsync(GuildId, UserA, 501, "too much")).ErrorCode);

                var burnResult = await service.BurnAsync(GuildId, UserA, 200, "Fleet upkeep tax");
                Assert.True(burnResult.IsSuccess);
                Assert.Equal(200L, burnResult.Value!.BurnedAmount);
                Assert.Equal(300L, burnResult.Value!.NewBalance);
                Assert.Equal("Fleet upkeep tax", burnResult.Value!.Memo);

                var snapshot = await service.GetLeaderboardAsync(GuildId);
                Assert.Equal(300L, snapshot.Value!.TotalMoneySupply);
            }

            await using (var verifyScope = fixture.CreateScope())
            {
                var db = verifyScope.ServiceProvider.GetRequiredService<LiliaDBContext>();
                var burnTx = await db.EconomyTransactions
                    .SingleAsync(t => t.GuildId == GuildId && t.Type == EconomyTransactionType.Burn);
                Assert.Equal(200L, burnTx.Amount);
                Assert.Equal(500L, burnTx.BalanceBefore);
                Assert.Equal(300L, burnTx.BalanceAfter);
                Assert.Equal("Fleet upkeep tax", burnTx.Reason);
            }
        }

        [Fact]
        public async Task StaffAdjustBalance_AddRemoveAndOverDeduct_BehavesAtomically()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();

            await using (var scope = fixture.CreateScope())
            {
                var service = scope.ServiceProvider.GetRequiredService<IEconomyService>();

                var zeroRes = await service.StaffAdjustBalanceAsync(GuildId, StaffUser, UserA, 0, "noop");
                Assert.False(zeroRes.IsSuccess);
                Assert.Equal(EconomyErrorCodes.InvalidAmount, zeroRes.ErrorCode);

                var addRes = await service.StaffAdjustBalanceAsync(GuildId, StaffUser, UserA, 750, "Event prize");
                Assert.True(addRes.IsSuccess);
                Assert.Equal(750L, addRes.Value);

                var removeRes = await service.StaffAdjustBalanceAsync(GuildId, StaffUser, UserA, -250, "Fine");
                Assert.True(removeRes.IsSuccess);
                Assert.Equal(500L, removeRes.Value);

                var overDeductRes = await service.StaffAdjustBalanceAsync(GuildId, StaffUser, UserA, -501, "Too big");
                Assert.False(overDeductRes.IsSuccess);
                Assert.Equal(EconomyErrorCodes.InsufficientFunds, overDeductRes.ErrorCode);

                Assert.Equal(500L, (await service.GetBalanceAsync(GuildId, UserA)).Value);
            }

            await using (var verifyScope = fixture.CreateScope())
            {
                var db = verifyScope.ServiceProvider.GetRequiredService<LiliaDBContext>();
                var txs = await db.EconomyTransactions
                    .Where(t => t.GuildId == GuildId)
                    .OrderBy(t => t.Id)
                    .ToListAsync();

                Assert.Equal(2, txs.Count);
                Assert.Equal(EconomyTransactionType.StaffAdd, txs[0].Type);
                Assert.Equal(StaffUser, txs[0].ActorUserId);
                Assert.Equal(750L, txs[0].Amount);
                Assert.Equal(EconomyTransactionType.StaffRemove, txs[1].Type);
                Assert.Equal(250L, txs[1].Amount);
                Assert.Equal(750L, txs[1].BalanceBefore);
                Assert.Equal(500L, txs[1].BalanceAfter);
            }
        }

        [Fact]
        public async Task AdminWipes_WipeUserAndWipeGuild_LeaveBackupFilesUntouchedAndWriteAuditRecords()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();

            // Create an isolated backup file in a separate temp directory
            string backupDir = Path.Combine(Path.GetTempPath(), $"lilia-backup-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(backupDir);
            string backupFilePath = Path.Combine(backupDir, "lilia-backup.db");
            const string backupSentinelContent = "BACKUP-SENTINEL-DO-NOT-TOUCH-2026";
            await File.WriteAllTextAsync(backupFilePath, backupSentinelContent);

            try
            {
                // UserA works (sets balance and LastWorkAtUtc), UserB gets staff grant
                await using (var setupScope = fixture.CreateScope())
                {
                    var service = setupScope.ServiceProvider.GetRequiredService<IEconomyService>();
                    var workRes = await service.ExecuteWorkAsync(GuildId, UserA);
                    Assert.True(workRes.IsSuccess);

                    // Confirm UserA is currently on cooldown
                    var cooldownRes = await service.ExecuteWorkAsync(GuildId, UserA);
                    Assert.False(cooldownRes.IsSuccess);

                    await service.StaffAdjustBalanceAsync(GuildId, StaffUser, UserB, 1500, "Seed B");
                }

                // WipeUserAsync zeroes balance, clears LastWorkAtUtc, logs AdminWipeUser
                await using (var wipeUserScope = fixture.CreateScope())
                {
                    var service = wipeUserScope.ServiceProvider.GetRequiredService<IEconomyService>();
                    var wipeUserRes = await service.WipeUserAsync(GuildId, AdminUser, UserA, "Rule violation");
                    Assert.True(wipeUserRes.IsSuccess);

                    Assert.Equal(0L, (await service.GetBalanceAsync(GuildId, UserA)).Value);

                    // Immediate work now succeeds without advancing clock
                    var workAfterWipe = await service.ExecuteWorkAsync(GuildId, UserA);
                    Assert.True(workAfterWipe.IsSuccess);
                }

                long preGuildWipeSupply;
                await using (var preWipeScope = fixture.CreateScope())
                {
                    var service = preWipeScope.ServiceProvider.GetRequiredService<IEconomyService>();
                    preGuildWipeSupply = (await service.GetLeaderboardAsync(GuildId)).Value!.TotalMoneySupply;
                    Assert.True(preGuildWipeSupply > 1500L);

                    // Invalid confirmation token rejected
                    var badTokenRes = await service.WipeGuildEconomyAsync(GuildId, AdminUser, "WRONG-TOKEN");
                    Assert.False(badTokenRes.IsSuccess);
                    Assert.Equal(EconomyErrorCodes.InvalidConfirmationToken, badTokenRes.ErrorCode);

                    // Valid confirmation token wipes all guild accounts
                    var wipeGuildRes = await service.WipeGuildEconomyAsync(GuildId, AdminUser, $"CONFIRM-WIPE-{GuildId}");
                    Assert.True(wipeGuildRes.IsSuccess);
                    Assert.Equal(2, wipeGuildRes.Value);

                    Assert.Equal(0L, (await service.GetBalanceAsync(GuildId, UserA)).Value);
                    Assert.Equal(0L, (await service.GetBalanceAsync(GuildId, UserB)).Value);
                    Assert.Equal(0L, (await service.GetLeaderboardAsync(GuildId)).Value!.TotalMoneySupply);
                }

                // Verify audit records exist
                await using (var auditScope = fixture.CreateScope())
                {
                    var db = auditScope.ServiceProvider.GetRequiredService<LiliaDBContext>();
                    var userWipeTx = await db.EconomyTransactions
                        .SingleAsync(t => t.GuildId == GuildId && t.Type == EconomyTransactionType.AdminWipeUser);
                    Assert.Equal(AdminUser, userWipeTx.ActorUserId);
                    Assert.Equal(UserA, userWipeTx.AccountUserId);
                    Assert.Equal(0L, userWipeTx.BalanceAfter);

                    var guildWipeTx = await db.EconomyTransactions
                        .SingleAsync(t => t.GuildId == GuildId && t.Type == EconomyTransactionType.AdminWipeGuild);
                    Assert.Equal(AdminUser, guildWipeTx.ActorUserId);
                    Assert.Null(guildWipeTx.AccountUserId);
                    Assert.Equal(preGuildWipeSupply, guildWipeTx.Amount);
                    Assert.Equal(preGuildWipeSupply, guildWipeTx.BalanceBefore);
                    Assert.Equal(0L, guildWipeTx.BalanceAfter);
                }

                // Backup file must be completely untouched
                Assert.True(File.Exists(backupFilePath));
                Assert.Equal(backupSentinelContent, await File.ReadAllTextAsync(backupFilePath));
            }
            finally
            {
                if (Directory.Exists(backupDir))
                {
                    Directory.Delete(backupDir, recursive: true);
                }
            }
        }

        [Fact]
        public async Task WorkReminders_IdempotentScheduling_DueQuery_AndMarkSent()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();

            DateTime now = fixture.TimeProvider.GetUtcNow().UtcDateTime;
            DateTime triggerSoon = now.AddMinutes(30);
            DateTime triggerLater = now.AddHours(2);

            await using (var scope = fixture.CreateScope())
            {
                var service = scope.ServiceProvider.GetRequiredService<IEconomyService>();

                var first = await service.ScheduleWorkReminderAsync(GuildId, UserA, ChannelId, triggerSoon);
                var duplicate = await service.ScheduleWorkReminderAsync(GuildId, UserA, ChannelId, triggerSoon);
                var future = await service.ScheduleWorkReminderAsync(GuildId, UserB, ChannelId, triggerLater);

                Assert.True(first.IsSuccess);
                Assert.True(duplicate.IsSuccess);
                Assert.Equal(first.Value, duplicate.Value);
                Assert.True(future.IsSuccess);

                // Neither is due yet
                var dueBefore = await service.GetDueRemindersAsync();
                Assert.Empty(dueBefore);
            }

            // Confirm only 1 row exists for the duplicate schedule
            await using (var countScope = fixture.CreateScope())
            {
                var db = countScope.ServiceProvider.GetRequiredService<LiliaDBContext>();
                Assert.Equal(2, await db.WorkReminders.CountAsync());
            }

            // Advance 35 minutes -> only UserA's reminder is due
            fixture.TimeProvider.Advance(TimeSpan.FromMinutes(35));

            await using (var dueScope = fixture.CreateScope())
            {
                var service = dueScope.ServiceProvider.GetRequiredService<IEconomyService>();
                var due = await service.GetDueRemindersAsync();
                Assert.Single(due);
                Assert.Equal(UserA, due[0].UserId);

                var markRes = await service.MarkReminderSentAsync(due[0].Id);
                Assert.True(markRes.IsSuccess);

                // Marked reminder is excluded from subsequent queries
                var dueAfterMark = await service.GetDueRemindersAsync();
                Assert.Empty(dueAfterMark);
            }
        }

        [Fact]
        public async Task EconomyConfig_Validation_RejectsInvalidPrefixAndPayoutRanges()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();

            await using var scope = fixture.CreateScope();
            var configService = scope.ServiceProvider.GetRequiredService<IEconomyConfigService>();

            var initial = await configService.GetOrCreateConfigAsync(GuildId);
            Assert.Equal("#", initial.CommandPrefix);
            Assert.Equal(100L, initial.WorkMinPayout);
            Assert.Equal(500L, initial.WorkMaxPayout);

            // Reject empty, whitespace, internal whitespace, and >5 char prefixes
            Assert.False((await configService.UpdateConfigAsync(GuildId, c => c.CommandPrefix = "")).IsSuccess);
            Assert.False((await configService.UpdateConfigAsync(GuildId, c => c.CommandPrefix = "   ")).IsSuccess);
            Assert.False((await configService.UpdateConfigAsync(GuildId, c => c.CommandPrefix = "# !")).IsSuccess);
            Assert.False((await configService.UpdateConfigAsync(GuildId, c => c.CommandPrefix = "123456")).IsSuccess);

            // Reject min > max, negative min, negative cooldown
            Assert.False((await configService.UpdateConfigAsync(GuildId, c =>
            {
                c.WorkMinPayout = 600;
                c.WorkMaxPayout = 500;
            })).IsSuccess);
            Assert.False((await configService.UpdateConfigAsync(GuildId, c => c.WorkMinPayout = -1)).IsSuccess);
            Assert.False((await configService.UpdateConfigAsync(GuildId, c => c.WorkCooldownSeconds = -10)).IsSuccess);

            // Verify config remained untouched
            var afterInvalid = await configService.GetOrCreateConfigAsync(GuildId);
            Assert.Equal("#", afterInvalid.CommandPrefix);
            Assert.Equal(100L, afterInvalid.WorkMinPayout);
            Assert.Equal(500L, afterInvalid.WorkMaxPayout);

            // Valid update succeeds and trims prefix
            var validUpdate = await configService.UpdateConfigAsync(GuildId, c =>
            {
                c.CommandPrefix = " ! ";
                c.WorkMinPayout = 200;
                c.WorkMaxPayout = 400;
                c.WorkCooldownSeconds = 1800;
                c.CurrencyName = "Galactic Credits";
                c.CurrencySymbol = "₵";
            });

            Assert.True(validUpdate.IsSuccess);
            Assert.Equal("!", validUpdate.Value!.CommandPrefix);
            Assert.Equal(200L, validUpdate.Value!.WorkMinPayout);
            Assert.Equal(400L, validUpdate.Value!.WorkMaxPayout);
            Assert.Equal(1800, validUpdate.Value!.WorkCooldownSeconds);
        }

        [Fact]
        public async Task AccountSummaryAndLeaderboard_ComputesRanksAndPaginationAccurately()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();

            await using var scope = fixture.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IEconomyService>();

            // Unranked user before any account exists
            var emptySummary = await service.GetAccountSummaryAsync(GuildId, UserA);
            Assert.True(emptySummary.IsSuccess);
            Assert.Equal(0L, emptySummary.Value!.Balance);
            Assert.Equal(0, emptySummary.Value!.Rank);

            await service.StaffAdjustBalanceAsync(GuildId, StaffUser, UserA, 500, "Seed A");
            await service.StaffAdjustBalanceAsync(GuildId, StaffUser, UserB, 1000, "Seed B");

            var summaryA = await service.GetAccountSummaryAsync(GuildId, UserA);
            var summaryB = await service.GetAccountSummaryAsync(GuildId, UserB);

            Assert.Equal(2, summaryA.Value!.Rank);
            Assert.Equal(2, summaryA.Value!.TotalAccounts);
            Assert.Equal(1, summaryB.Value!.Rank);

            var page1 = await service.GetLeaderboardAsync(GuildId, page: 1, pageSize: 1);
            Assert.True(page1.IsSuccess);
            Assert.Equal(1500L, page1.Value!.TotalMoneySupply);
            Assert.Equal(2, page1.Value!.AccountCount);
            Assert.Equal(2, page1.Value!.TotalPages);
            Assert.Single(page1.Value!.PageEntries);
            Assert.Equal(UserB, page1.Value!.PageEntries[0].UserId);
            Assert.Equal(1, page1.Value!.PageEntries[0].Rank);

            var page2 = await service.GetLeaderboardAsync(GuildId, page: 2, pageSize: 1);
            Assert.True(page2.IsSuccess);
            Assert.Single(page2.Value!.PageEntries);
            Assert.Equal(UserA, page2.Value!.PageEntries[0].UserId);
            Assert.Equal(2, page2.Value!.PageEntries[0].Rank);
        }
    }
}
