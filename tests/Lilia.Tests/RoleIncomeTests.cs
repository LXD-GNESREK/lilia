using Discord.Commands;
using Discord.Interactions;
using Discord.WebSocket;
using Lilia.Application.DTOs;
using Lilia.Application.Services;
using Lilia.Domain.Enums;
using Lilia.Infrastructure.Data;
using Lilia.Presentation.Modules;
using Lilia.Presentation.Services;
using Lilia.Presentation.Utilities;
using Lilia.Tests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lilia.Tests
{
    public sealed class RoleIncomeTests
    {
        private const ulong GuildId = 600_000_000_000_000_001UL;
        private const ulong UserA = 600_000_000_000_000_101UL;
        private const ulong UserB = 600_000_000_000_000_102UL;
        private const ulong AdminUser = 600_000_000_000_000_901UL;
        private const ulong RoleA = 600_000_000_000_001_001UL;
        private const ulong RoleB = 600_000_000_000_001_002UL;
        private const ulong UnconfiguredRole = 600_000_000_000_001_999UL;

        [Theory]
        [InlineData("3600", 3600)]
        [InlineData("30m", 1800)]
        [InlineData("1h", 3600)]
        [InlineData("12h", 43200)]
        [InlineData("1d", 86400)]
        [InlineData("7d", 604800)]
        [InlineData("1w", 604800)]
        [InlineData("1d 12h", 129600)]
        [InlineData("1h30m", 5400)]
        [InlineData("2H 15M 10S", 8110)]
        public void DurationParser_TryParseSeconds_ParsesValidInputsAccurately(string input, int expectedSeconds)
        {
            bool ok = DurationParser.TryParseSeconds(input, out int parsed);

            Assert.True(ok);
            Assert.Equal(expectedSeconds, parsed);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("0")]
        [InlineData("-5h")]
        [InlineData("-60")]
        [InlineData("abc")]
        [InlineData("0h")]
        [InlineData("1h 0m")]
        [InlineData("1hr")]
        [InlineData("1d 30")]
        [InlineData("99999999999999d")]
        public void DurationParser_TryParseSeconds_RejectsInvalidInputs(string? input)
        {
            bool ok = DurationParser.TryParseSeconds(input, out int parsed);

            Assert.False(ok);
            Assert.Equal(0, parsed);
        }

        [Theory]
        [InlineData(86400, "1d")]
        [InlineData(5400, "1h 30m")]
        [InlineData(3600, "1h")]
        [InlineData(1800, "30m")]
        [InlineData(129600, "1d 12h")]
        [InlineData(604800, "7d")]
        [InlineData(90, "1m 30s")]
        public void DurationParser_FormatDuration_FormatsAndRoundTrips(int seconds, string expectedFormatted)
        {
            string formatted = DurationParser.FormatDuration(seconds);

            Assert.Equal(expectedFormatted, formatted);
            Assert.True(DurationParser.TryParseSeconds(formatted, out int roundTripped));
            Assert.Equal(seconds, roundTripped);
        }

        [Fact]
        public void EconomyEmbedFactory_RoleIncomeEmbeds_RenderExpectedMentionsTimestampsAndDeletedFlag()
        {
            var rules = new List<RoleIncomeRuleDto>
            {
                new(RoleB, 1000, 86400),
                new(RoleA, 200, 3600)
            };

            var listEmbed = EconomyEmbedFactory.BuildRoleIncomeListEmbed(
                rules,
                "₡",
                roleId => roleId == RoleB);

            Assert.Contains($"<@&{RoleB}>", listEmbed.Description);
            Assert.Contains("1d", listEmbed.Description);
            Assert.Contains($"<@&{RoleA}>", listEmbed.Description);
            Assert.Contains("[Deleted Role]", listEmbed.Description);

            DateTime readyAt = new DateTime(2026, 6, 1, 14, 0, 0, DateTimeKind.Utc);
            long expectedUnix = new DateTimeOffset(readyAt).ToUnixTimeSeconds();
            var cooldownInfo = new CollectRoleIncomeResult(
                0,
                500,
                Array.Empty<CollectedRoleItem>(),
                [new CooldownRoleItem(RoleA, 200, readyAt)],
                "₡");

            var cooldownEmbed = EconomyEmbedFactory.BuildCollectCooldownEmbed(cooldownInfo);
            Assert.Contains($"<@&{RoleA}>", cooldownEmbed.Description);
            Assert.Contains($"<t:{expectedUnix}:R>", cooldownEmbed.Description);
        }

        [Fact]
        public async Task DiscordModules_RegisterCollectAndRoleIncomeSlashAndPrefixCommands()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();
            await using var scope = fixture.CreateScope();

            var services = new ServiceCollection();
            services.AddMemoryCache();
            services.AddSingleton(scope.ServiceProvider.GetRequiredService<IEconomyService>());
            services.AddSingleton(scope.ServiceProvider.GetRequiredService<IEconomyConfigService>());
            services.AddSingleton<IGuildPrefixCache, GuildPrefixCache>();
            services.AddSingleton<IResponseDispatcher, DefaultResponseDispatcher>();
            services.AddSingleton<IEconomyAuditLogger, NoOpAuditLogger>();
            await using var provider = services.BuildServiceProvider();

            // Verify Prefix module registration
            using var commandService = new CommandService(new CommandServiceConfig
            {
                CaseSensitiveCommands = false
            });

            var prefixModule = await commandService.AddModuleAsync<EconomyPrefixModule>(provider);
            var allAliases = prefixModule.Commands.SelectMany(c => c.Aliases).ToHashSet(StringComparer.OrdinalIgnoreCase);

            Assert.Contains("collect", allAliases);
            Assert.Contains("col", allAliases);
            Assert.Contains("role-income", allAliases);
            Assert.Contains("role-incomes", allAliases);
            Assert.Contains("ri", allAliases);
            Assert.Contains("role-income add", allAliases);
            Assert.Contains("ri add", allAliases);
            Assert.Contains("set-role-income", allAliases);
            Assert.Contains("role-income remove", allAliases);
            Assert.Contains("ri remove", allAliases);
            Assert.Contains("remove-role-income", allAliases);

            // Verify Slash modules registration
            using var client = new DiscordSocketClient();
            using var interactionService = new InteractionService(client);
            var econSlash = await interactionService.AddModuleAsync<EconomyModule>(provider);
            var roleIncomeSlash = await interactionService.AddModuleAsync<RoleIncomeModule>(provider);

            Assert.Contains(econSlash.SlashCommands, c => c.Name == "collect");
            Assert.Equal("role-income", roleIncomeSlash.SlashGroupName);
            Assert.Contains(roleIncomeSlash.SlashCommands, c => c.Name == "list");
            Assert.Contains(roleIncomeSlash.SlashCommands, c => c.Name == "add");
            Assert.Contains(roleIncomeSlash.SlashCommands, c => c.Name == "remove");
        }

        [Fact]
        public async Task RoleIncomeConfig_CreateUpdateValidateAndRemove_CleansUpClaimRows()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();

            await using (var scope = fixture.CreateScope())
            {
                var configService = scope.ServiceProvider.GetRequiredService<IEconomyConfigService>();
                var economyService = scope.ServiceProvider.GetRequiredService<IEconomyService>();

                // Reject invalid configs
                var zeroAmt = await configService.SetRoleIncomeRuleAsync(GuildId, RoleA, 0, 3600);
                Assert.False(zeroAmt.IsSuccess);
                Assert.Equal(EconomyErrorCodes.InvalidRoleIncomeConfig, zeroAmt.ErrorCode);

                var negAmt = await configService.SetRoleIncomeRuleAsync(GuildId, RoleA, -100, 3600);
                Assert.False(negAmt.IsSuccess);
                Assert.Equal(EconomyErrorCodes.InvalidRoleIncomeConfig, negAmt.ErrorCode);

                var tooShort = await configService.SetRoleIncomeRuleAsync(GuildId, RoleA, 100, 59);
                Assert.False(tooShort.IsSuccess);
                Assert.Equal(EconomyErrorCodes.InvalidRoleIncomeConfig, tooShort.ErrorCode);

                var tooLong = await configService.SetRoleIncomeRuleAsync(GuildId, RoleA, 100, 31_536_001);
                Assert.False(tooLong.IsSuccess);
                Assert.Equal(EconomyErrorCodes.InvalidRoleIncomeConfig, tooLong.ErrorCode);

                // Create rule
                var created = await configService.SetRoleIncomeRuleAsync(GuildId, RoleA, 250, 3600);
                Assert.True(created.IsSuccess);
                Assert.Equal(250L, created.Value!.Amount);
                Assert.Equal(3600, created.Value!.IntervalSeconds);

                // Update existing rule
                var updated = await configService.SetRoleIncomeRuleAsync(GuildId, RoleA, 500, 7200);
                Assert.True(updated.IsSuccess);
                Assert.Equal(500L, updated.Value!.Amount);
                Assert.Equal(7200, updated.Value!.IntervalSeconds);

                var rules = await configService.GetRoleIncomeRulesAsync(GuildId);
                Assert.Single(rules);
                Assert.Equal(500L, rules[0].Amount);
                Assert.Equal(7200, rules[0].IntervalSeconds);

                // User collects so a UserRoleIncomeClaim row is created
                var collect = await economyService.CollectRoleIncomeAsync(GuildId, UserA, [RoleA]);
                Assert.True(collect.IsSuccess);
            }

            // Confirm claim row exists before removal
            await using (var preCheckScope = fixture.CreateScope())
            {
                var db = preCheckScope.ServiceProvider.GetRequiredService<LiliaDBContext>();
                Assert.Equal(1, await db.UserRoleIncomeClaims.CountAsync(c => c.GuildId == GuildId && c.RoleId == RoleA));
            }

            // Remove rule -> rule and associated claim rows deleted
            await using (var removeScope = fixture.CreateScope())
            {
                var configService = removeScope.ServiceProvider.GetRequiredService<IEconomyConfigService>();
                var removed = await configService.RemoveRoleIncomeRuleAsync(GuildId, RoleA);
                Assert.True(removed.IsSuccess);

                // Removing again returns RoleIncomeNotFound
                var missing = await configService.RemoveRoleIncomeRuleAsync(GuildId, RoleA);
                Assert.False(missing.IsSuccess);
                Assert.Equal(EconomyErrorCodes.RoleIncomeNotFound, missing.ErrorCode);
            }

            await using (var verifyScope = fixture.CreateScope())
            {
                var db = verifyScope.ServiceProvider.GetRequiredService<LiliaDBContext>();
                Assert.Equal(0, await db.RoleIncomeConfigs.CountAsync(r => r.GuildId == GuildId));
                Assert.Equal(0, await db.UserRoleIncomeClaims.CountAsync(c => c.GuildId == GuildId));
            }
        }

        [Fact]
        public async Task CollectRoleIncome_NoEligibleRoles_ReturnsNoEligibleRoleIncome()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();

            await using var scope = fixture.CreateScope();
            var configService = scope.ServiceProvider.GetRequiredService<IEconomyConfigService>();
            var economyService = scope.ServiceProvider.GetRequiredService<IEconomyService>();

            await configService.SetRoleIncomeRuleAsync(GuildId, RoleA, 200, 3600);

            var emptyRolesResult = await economyService.CollectRoleIncomeAsync(GuildId, UserA, Array.Empty<ulong>());
            Assert.False(emptyRolesResult.IsSuccess);
            Assert.Equal(EconomyErrorCodes.NoEligibleRoleIncome, emptyRolesResult.ErrorCode);

            var unmatchedResult = await economyService.CollectRoleIncomeAsync(GuildId, UserA, [UnconfiguredRole]);
            Assert.False(unmatchedResult.IsSuccess);
            Assert.Equal(EconomyErrorCodes.NoEligibleRoleIncome, unmatchedResult.ErrorCode);
        }

        [Fact]
        public async Task CollectRoleIncome_MultiRoleIndependentCooldowns_PaysReadyRolesAndReportsCooldowns()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();
            DateTime t0 = fixture.TimeProvider.GetUtcNow().UtcDateTime;

            await using (var setupScope = fixture.CreateScope())
            {
                var configService = setupScope.ServiceProvider.GetRequiredService<IEconomyConfigService>();
                Assert.True((await configService.SetRoleIncomeRuleAsync(GuildId, RoleA, 200, 3600)).IsSuccess);   // 1h
                Assert.True((await configService.SetRoleIncomeRuleAsync(GuildId, RoleB, 1000, 86400)).IsSuccess); // 24h
            }

            // 1. First collect: both roles pay out (200 + 1000 = 1200)
            await using (var firstScope = fixture.CreateScope())
            {
                var economyService = firstScope.ServiceProvider.GetRequiredService<IEconomyService>();
                var res1 = await economyService.CollectRoleIncomeAsync(GuildId, UserA, [RoleA, RoleB, UnconfiguredRole]);

                Assert.True(res1.IsSuccess, res1.ErrorMessage);
                Assert.Equal(1200L, res1.Value!.TotalCollected);
                Assert.Equal(1200L, res1.Value!.NewBalance);
                Assert.Equal(2, res1.Value!.CollectedRoles.Count);
                Assert.Empty(res1.Value!.CooldownRoles);
                // Ordered by Amount descending -> RoleB first, then RoleA
                Assert.Equal(RoleB, res1.Value!.CollectedRoles[0].RoleId);
                Assert.Equal(RoleA, res1.Value!.CollectedRoles[1].RoleId);
                Assert.Equal(t0.AddSeconds(86400), res1.Value!.CollectedRoles[0].NextReadyAtUtc);
                Assert.Equal(t0.AddSeconds(3600), res1.Value!.CollectedRoles[1].NextReadyAtUtc);
            }

            // 2. Advance 2 hours -> RoleA is ready (200), RoleB still on cooldown (22h remaining)
            fixture.TimeProvider.Advance(TimeSpan.FromHours(2));
            DateTime t1 = fixture.TimeProvider.GetUtcNow().UtcDateTime;

            await using (var secondScope = fixture.CreateScope())
            {
                var economyService = secondScope.ServiceProvider.GetRequiredService<IEconomyService>();
                var res2 = await economyService.CollectRoleIncomeAsync(GuildId, UserA, [RoleA, RoleB]);

                Assert.True(res2.IsSuccess, res2.ErrorMessage);
                Assert.Equal(200L, res2.Value!.TotalCollected);
                Assert.Equal(1400L, res2.Value!.NewBalance);
                Assert.Single(res2.Value!.CollectedRoles);
                Assert.Equal(RoleA, res2.Value!.CollectedRoles[0].RoleId);
                Assert.Equal(t1.AddSeconds(3600), res2.Value!.CollectedRoles[0].NextReadyAtUtc);

                Assert.Single(res2.Value!.CooldownRoles);
                Assert.Equal(RoleB, res2.Value!.CooldownRoles[0].RoleId);
                Assert.Equal(t0.AddSeconds(86400), res2.Value!.CooldownRoles[0].NextReadyAtUtc);
            }

            // 3. Immediately after -> both roles on cooldown; no balance mutation
            await using (var thirdScope = fixture.CreateScope())
            {
                var economyService = thirdScope.ServiceProvider.GetRequiredService<IEconomyService>();
                var res3 = await economyService.CollectRoleIncomeAsync(GuildId, UserA, [RoleA, RoleB]);

                Assert.False(res3.IsSuccess);
                Assert.Equal(EconomyErrorCodes.RoleIncomeOnCooldown, res3.ErrorCode);
                Assert.NotNull(res3.Value);
                Assert.Equal(0L, res3.Value!.TotalCollected);
                Assert.Equal(1400L, res3.Value!.NewBalance);
                Assert.Empty(res3.Value!.CollectedRoles);
                Assert.Equal(2, res3.Value!.CooldownRoles.Count);
                Assert.Contains(res3.Value!.CooldownRoles, c => c.RoleId == RoleB && c.NextReadyAtUtc == t0.AddSeconds(86400));
                Assert.Contains(res3.Value!.CooldownRoles, c => c.RoleId == RoleA && c.NextReadyAtUtc == t1.AddSeconds(3600));
            }

            // Verify ledger entries
            await using (var ledgerScope = fixture.CreateScope())
            {
                var db = ledgerScope.ServiceProvider.GetRequiredService<LiliaDBContext>();
                var txs = await db.EconomyTransactions
                    .Where(t => t.GuildId == GuildId && t.Type == EconomyTransactionType.RoleIncome)
                    .OrderBy(t => t.Id)
                    .ToListAsync();

                Assert.Equal(2, txs.Count);
                Assert.Equal(1200L, txs[0].Amount);
                Assert.Equal(0L, txs[0].BalanceBefore);
                Assert.Equal(1200L, txs[0].BalanceAfter);
                Assert.Equal(200L, txs[1].Amount);
                Assert.Equal(1200L, txs[1].BalanceBefore);
                Assert.Equal(1400L, txs[1].BalanceAfter);
            }
        }

        [Fact]
        public async Task CollectRoleIncome_ConcurrentCalls_ExactlyOneSucceedsAndNineFailWithCooldown()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();

            await using (var setupScope = fixture.CreateScope())
            {
                var configService = setupScope.ServiceProvider.GetRequiredService<IEconomyConfigService>();
                Assert.True((await configService.SetRoleIncomeRuleAsync(GuildId, RoleA, 300, 3600)).IsSuccess);
                Assert.True((await configService.SetRoleIncomeRuleAsync(GuildId, RoleB, 700, 86400)).IsSuccess);
            }

            var tasks = Enumerable.Range(0, 10).Select(async _ =>
            {
                await using var scope = fixture.CreateScope();
                var economyService = scope.ServiceProvider.GetRequiredService<IEconomyService>();
                return await economyService.CollectRoleIncomeAsync(GuildId, UserA, [RoleA, RoleB]);
            });

            var results = await Task.WhenAll(tasks);

            var successes = results.Where(r => r.IsSuccess).ToList();
            var failures = results.Where(r => !r.IsSuccess).ToList();

            Assert.Single(successes);
            Assert.Equal(9, failures.Count);
            Assert.Equal(1000L, successes[0].Value!.TotalCollected);
            Assert.Equal(1000L, successes[0].Value!.NewBalance);

            Assert.All(failures, f =>
            {
                Assert.Equal(EconomyErrorCodes.RoleIncomeOnCooldown, f.ErrorCode);
                Assert.NotNull(f.Value);
                Assert.Equal(2, f.Value!.CooldownRoles.Count);
            });

            await using var verifyScope = fixture.CreateScope();
            var db = verifyScope.ServiceProvider.GetRequiredService<LiliaDBContext>();

            var account = await db.EconomyAccounts.SingleAsync(a => a.GuildId == GuildId && a.UserId == UserA);
            Assert.Equal(1000L, account.Balance);

            var txs = await db.EconomyTransactions
                .Where(t => t.GuildId == GuildId && t.Type == EconomyTransactionType.RoleIncome)
                .ToListAsync();
            Assert.Single(txs);
            Assert.Equal(1000L, txs[0].Amount);
        }

        [Fact]
        public async Task Wipes_ResetUserRoleIncomeClaims_WhilePreservingRoleIncomeConfigs()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();

            await using (var setupScope = fixture.CreateScope())
            {
                var configService = setupScope.ServiceProvider.GetRequiredService<IEconomyConfigService>();
                var economyService = setupScope.ServiceProvider.GetRequiredService<IEconomyService>();

                Assert.True((await configService.SetRoleIncomeRuleAsync(GuildId, RoleA, 400, 3600)).IsSuccess);

                // Both UserA and UserB collect RoleA -> both on cooldown
                Assert.True((await economyService.CollectRoleIncomeAsync(GuildId, UserA, [RoleA])).IsSuccess);
                Assert.True((await economyService.CollectRoleIncomeAsync(GuildId, UserB, [RoleA])).IsSuccess);

                Assert.Equal(
                    EconomyErrorCodes.RoleIncomeOnCooldown,
                    (await economyService.CollectRoleIncomeAsync(GuildId, UserA, [RoleA])).ErrorCode);
                Assert.Equal(
                    EconomyErrorCodes.RoleIncomeOnCooldown,
                    (await economyService.CollectRoleIncomeAsync(GuildId, UserB, [RoleA])).ErrorCode);

                // 1. WipeUserAsync on UserA resets UserA's claim without affecting UserB or RoleIncomeConfigs
                var wipeUser = await economyService.WipeUserAsync(GuildId, AdminUser, UserA, "Reset test");
                Assert.True(wipeUser.IsSuccess);

                var userAReCollect = await economyService.CollectRoleIncomeAsync(GuildId, UserA, [RoleA]);
                Assert.True(userAReCollect.IsSuccess);
                Assert.Equal(400L, userAReCollect.Value!.NewBalance);

                // UserB is still on cooldown
                Assert.Equal(
                    EconomyErrorCodes.RoleIncomeOnCooldown,
                    (await economyService.CollectRoleIncomeAsync(GuildId, UserB, [RoleA])).ErrorCode);

                // 2. WipeGuildEconomyAsync resets all users' claims while keeping RoleIncomeConfigs intact
                var wipeGuild = await economyService.WipeGuildEconomyAsync(GuildId, AdminUser, $"CONFIRM-WIPE-{GuildId}");
                Assert.True(wipeGuild.IsSuccess);

                // Configs remain intact
                var rulesAfterWipe = await configService.GetRoleIncomeRulesAsync(GuildId);
                Assert.Single(rulesAfterWipe);
                Assert.Equal(RoleA, rulesAfterWipe[0].RoleId);

                // Both users can immediately collect again without advancing the clock
                var userAAfterGuildWipe = await economyService.CollectRoleIncomeAsync(GuildId, UserA, [RoleA]);
                var userBAfterGuildWipe = await economyService.CollectRoleIncomeAsync(GuildId, UserB, [RoleA]);
                Assert.True(userAAfterGuildWipe.IsSuccess);
                Assert.True(userBAfterGuildWipe.IsSuccess);
                Assert.Equal(400L, userAAfterGuildWipe.Value!.NewBalance);
                Assert.Equal(400L, userBAfterGuildWipe.Value!.NewBalance);
            }
        }

        private sealed class NoOpAuditLogger : IEconomyAuditLogger
        {
            public Task LogBurnAsync(ulong guildId, ulong userId, long amount, long newBalance, string currencySymbol, string? memo, CancellationToken ct = default) => Task.CompletedTask;
            public Task LogStaffAdjustAsync(ulong guildId, ulong staffUserId, ulong targetUserId, bool isAdd, long amount, long newBalance, string currencySymbol, string? reason, CancellationToken ct = default) => Task.CompletedTask;
            public Task LogWipeUserAsync(ulong guildId, ulong adminUserId, ulong targetUserId, string? reason, CancellationToken ct = default) => Task.CompletedTask;
            public Task LogWipeGuildAsync(ulong guildId, ulong adminUserId, int accountsReset, CancellationToken ct = default) => Task.CompletedTask;
            public Task LogConfigUpdateAsync(ulong guildId, ulong adminUserId, string summary, CancellationToken ct = default) => Task.CompletedTask;
            public Task LogRoleIncomeSetAsync(ulong guildId, ulong adminUserId, ulong roleId, long amount, int intervalSeconds, string currencySymbol, CancellationToken ct = default) => Task.CompletedTask;
            public Task LogRoleIncomeRemovedAsync(ulong guildId, ulong adminUserId, ulong roleId, CancellationToken ct = default) => Task.CompletedTask;
        }
    }
}
