using Lilia.Application.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace Lilia.Presentation.Services
{
    public sealed class GuildPrefixCache : IGuildPrefixCache
    {
        private static readonly TimeSpan SlidingExpiration = TimeSpan.FromMinutes(10);

        private readonly IMemoryCache _cache;
        private readonly IServiceScopeFactory _scopeFactory;

        public GuildPrefixCache(IMemoryCache cache, IServiceScopeFactory scopeFactory)
        {
            _cache = cache;
            _scopeFactory = scopeFactory;
        }

        public async Task<string> GetPrefixAsync(ulong guildId, CancellationToken ct = default)
        {
            string cacheKey = BuildKey(guildId);
            if (_cache.TryGetValue(cacheKey, out string? cachedPrefix) && !string.IsNullOrEmpty(cachedPrefix))
            {
                return cachedPrefix;
            }

            await using var scope = _scopeFactory.CreateAsyncScope();
            var configService = scope.ServiceProvider.GetRequiredService<IEconomyConfigService>();
            var config = await configService.GetOrCreateConfigAsync(guildId, ct);

            string prefix = string.IsNullOrWhiteSpace(config.CommandPrefix) ? "#" : config.CommandPrefix;
            _cache.Set(cacheKey, prefix, new MemoryCacheEntryOptions
            {
                SlidingExpiration = SlidingExpiration
            });

            return prefix;
        }

        public void Invalidate(ulong guildId)
        {
            _cache.Remove(BuildKey(guildId));
        }

        private static string BuildKey(ulong guildId) => $"guild_prefix:{guildId}";
    }
}
