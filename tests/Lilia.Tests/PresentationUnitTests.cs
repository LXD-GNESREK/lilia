using Lilia.Application.DTOs;
using Lilia.Application.Services;
using Lilia.Domain.Entities.Economy;
using Lilia.Presentation.Services;
using Lilia.Presentation.Utilities;
using Lilia.Tests.TestUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lilia.Tests
{
    public sealed class PresentationUnitTests
    {
        private const ulong GuildId = 900_000_000_000_000_001UL;
        private const ulong UserId = 800_000_000_000_000_002UL;

        [Fact]
        public void WorkReminderCustomId_BuildAndParse_RoundTripsValidPayload()
        {
            DateTime readyAtUtc = new DateTime(2026, 6, 1, 13, 30, 0, DateTimeKind.Utc);
            long expectedUnix = new DateTimeOffset(readyAtUtc).ToUnixTimeSeconds();

            string customId = WorkReminderCustomId.Build(GuildId, UserId, readyAtUtc);

            Assert.Equal($"econ:remind:work:{GuildId}:{UserId}:{expectedUnix}", customId);
            Assert.True(WorkReminderCustomId.TryParse(customId, out ulong parsedGuild, out ulong parsedUser, out long parsedUnix));
            Assert.Equal(GuildId, parsedGuild);
            Assert.Equal(UserId, parsedUser);
            Assert.Equal(expectedUnix, parsedUnix);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("econ:remind:work")]
        [InlineData("econ:remind:work:1:2")]
        [InlineData("econ:remind:work:1:2:3:extra")]
        [InlineData("other:remind:work:1:2:1700000000")]
        [InlineData("econ:remind:work:abc:2:1700000000")]
        [InlineData("econ:remind:work:1:xyz:1700000000")]
        [InlineData("econ:remind:work:1:2:notanumber")]
        [InlineData("econ:remind:work:0:2:1700000000")]
        [InlineData("econ:remind:work:1:0:1700000000")]
        [InlineData("econ:remind:work:1:2:0")]
        [InlineData("econ:remind:work:1:2:-100")]
        public void WorkReminderCustomId_TryParse_RejectsMalformedOrInvalidIds(string? rawId)
        {
            bool ok = WorkReminderCustomId.TryParse(rawId, out ulong guildId, out ulong userId, out long unixReady);

            Assert.False(ok);
            Assert.Equal(0UL, guildId);
            Assert.Equal(0UL, userId);
            Assert.Equal(0L, unixReady);
        }

        [Fact]
        public async Task GuildPrefixCache_CachesHits_LoadsFromDb_AndEvictsOnInvalidate()
        {
            var spyConfigService = new CountingEconomyConfigService("#");
            var services = new ServiceCollection();
            services.AddMemoryCache();
            services.AddSingleton<IEconomyConfigService>(spyConfigService);
            services.AddSingleton<IGuildPrefixCache, GuildPrefixCache>();

            await using var provider = services.BuildServiceProvider();
            var cache = provider.GetRequiredService<IGuildPrefixCache>();

            // First call loads from config service
            string first = await cache.GetPrefixAsync(GuildId);
            Assert.Equal("#", first);
            Assert.Equal(1, spyConfigService.GetCallCount);

            // Second call hits cache without calling config service again
            string second = await cache.GetPrefixAsync(GuildId);
            Assert.Equal("#", second);
            Assert.Equal(1, spyConfigService.GetCallCount);

            // Update underlying prefix, still cached until invalidated
            spyConfigService.CurrentPrefix = "!";
            string stillCached = await cache.GetPrefixAsync(GuildId);
            Assert.Equal("#", stillCached);
            Assert.Equal(1, spyConfigService.GetCallCount);

            // Invalidate evicts immediately and triggers fresh load
            cache.Invalidate(GuildId);
            string reloaded = await cache.GetPrefixAsync(GuildId);
            Assert.Equal("!", reloaded);
            Assert.Equal(2, spyConfigService.GetCallCount);
        }

        [Fact]
        public async Task GuildPrefixCache_EndToEndWithSqlite_ReflectsConfigUpdateAfterInvalidate()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();
            using var memoryCache = new MemoryCache(new MemoryCacheOptions());
            var prefixCache = new GuildPrefixCache(memoryCache, fixture.ServiceProvider.GetRequiredService<IServiceScopeFactory>());

            Assert.Equal("#", await prefixCache.GetPrefixAsync(GuildId));

            await using (var scope = fixture.CreateScope())
            {
                var configService = scope.ServiceProvider.GetRequiredService<IEconomyConfigService>();
                var res = await configService.UpdateConfigAsync(GuildId, c => c.CommandPrefix = "$");
                Assert.True(res.IsSuccess);
            }

            prefixCache.Invalidate(GuildId);
            Assert.Equal("$", await prefixCache.GetPrefixAsync(GuildId));
        }

        [Fact]
        public void EconomyConfigKeyParser_ParsesAllSupportedKeysAndMentions()
        {
            var config = new GuildEconomyConfig(GuildId, DateTime.UtcNow);

            Assert.True(EconomyConfigKeyParser.TryParse("prefix", "!", out var prefixUpdate, out _));
            Assert.True(prefixUpdate!.UpdatesPrefix);
            prefixUpdate.Mutator(config);
            Assert.Equal("!", config.CommandPrefix);

            Assert.True(EconomyConfigKeyParser.TryParse("work-min", "250", out var minUpdate, out _));
            Assert.False(minUpdate!.UpdatesPrefix);
            minUpdate.Mutator(config);
            Assert.Equal(250L, config.WorkMinPayout);

            Assert.True(EconomyConfigKeyParser.TryParse("work-max", "750", out var maxUpdate, out _));
            maxUpdate!.Mutator(config);
            Assert.Equal(750L, config.WorkMaxPayout);

            Assert.True(EconomyConfigKeyParser.TryParse("work-cooldown", "1800", out var cdUpdate, out _));
            cdUpdate!.Mutator(config);
            Assert.Equal(1800, config.WorkCooldownSeconds);

            Assert.True(EconomyConfigKeyParser.TryParse("currency-symbol", "₵", out var symUpdate, out _));
            symUpdate!.Mutator(config);
            Assert.Equal("₵", config.CurrencySymbol);

            Assert.True(EconomyConfigKeyParser.TryParse("currency-name", "Imperial Credits", out var nameUpdate, out _));
            nameUpdate!.Mutator(config);
            Assert.Equal("Imperial Credits", config.CurrencyName);

            Assert.True(EconomyConfigKeyParser.TryParse("staff-role", "<@&123456789012345678>", out var staffRoleMention, out _));
            staffRoleMention!.Mutator(config);
            Assert.Equal(123456789012345678UL, config.EconomyStaffRoleId);

            Assert.True(EconomyConfigKeyParser.TryParse("admin-role", "987654321098765432", out var adminRoleRaw, out _));
            adminRoleRaw!.Mutator(config);
            Assert.Equal(987654321098765432UL, config.AdminStaffRoleId);

            Assert.True(EconomyConfigKeyParser.TryParse("log-channel", "<#555666777888999000>", out var logChannelMention, out _));
            logChannelMention!.Mutator(config);
            Assert.Equal(555666777888999000UL, config.LogChannelId);

            // Clearing optional role/channel fields
            Assert.True(EconomyConfigKeyParser.TryParse("staff-role", "none", out var clearStaff, out _));
            clearStaff!.Mutator(config);
            Assert.Null(config.EconomyStaffRoleId);

            Assert.True(EconomyConfigKeyParser.TryParse("log-channel", "clear", out var clearLog, out _));
            clearLog!.Mutator(config);
            Assert.Null(config.LogChannelId);
        }

        [Theory]
        [InlineData("", "value")]
        [InlineData("unknown-key", "value")]
        [InlineData("prefix", "")]
        [InlineData("prefix", "   ")]
        [InlineData("work-min", "not-a-number")]
        [InlineData("work-max", "12.5")]
        [InlineData("work-cooldown", "abc")]
        [InlineData("staff-role", "<#12345>")]
        [InlineData("staff-role", "0")]
        [InlineData("admin-role", "@everyone")]
        [InlineData("log-channel", "<@&12345>")]
        [InlineData("log-channel", "not-a-channel")]
        public void EconomyConfigKeyParser_RejectsUnknownKeysAndInvalidValues(string key, string value)
        {
            bool ok = EconomyConfigKeyParser.TryParse(key, value, out var update, out string? error);

            Assert.False(ok);
            Assert.Null(update);
            Assert.False(string.IsNullOrWhiteSpace(error));
        }

        private sealed class CountingEconomyConfigService : IEconomyConfigService
        {
            public string CurrentPrefix { get; set; }
            public int GetCallCount { get; private set; }

            public CountingEconomyConfigService(string initialPrefix)
            {
                CurrentPrefix = initialPrefix;
            }

            public Task<GuildEconomyConfig> GetOrCreateConfigAsync(ulong guildId, CancellationToken ct = default)
            {
                GetCallCount++;
                var config = new GuildEconomyConfig(guildId, DateTime.UtcNow)
                {
                    CommandPrefix = CurrentPrefix
                };
                return Task.FromResult(config);
            }

            public Task<Result<GuildEconomyConfig>> UpdateConfigAsync(
                ulong guildId,
                Action<GuildEconomyConfig> mutator,
                CancellationToken ct = default)
            {
                throw new NotSupportedException();
            }

            public Task<IReadOnlyList<RoleIncomeRuleDto>> GetRoleIncomeRulesAsync(ulong guildId, CancellationToken ct = default)
            {
                throw new NotSupportedException();
            }

            public Task<Result<RoleIncomeRuleDto>> SetRoleIncomeRuleAsync(
                ulong guildId,
                ulong roleId,
                long amount,
                int intervalSeconds,
                CancellationToken ct = default)
            {
                throw new NotSupportedException();
            }

            public Task<Result<bool>> RemoveRoleIncomeRuleAsync(ulong guildId, ulong roleId, CancellationToken ct = default)
            {
                throw new NotSupportedException();
            }
        }
    }
}
