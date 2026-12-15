using Discord;
using Discord.Rest;
using Lilia.Application.Migration;
using Microsoft.Extensions.Configuration;

namespace Lilia.Presentation.Cli
{
    public sealed class DiscordRestMemberResolver : IDiscordGuildMemberResolver
    {
        private readonly IConfiguration _configuration;

        public DiscordRestMemberResolver(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        public async Task<IReadOnlyDictionary<string, ulong>> ResolveUniqueMemberNamesAsync(
            ulong guildId,
            CancellationToken ct = default)
        {
            string? token = _configuration["Discord:Token"];
            if (string.IsNullOrWhiteSpace(token))
            {
                throw new InvalidOperationException(
                    "Discord:Token configuration or Discord__Token environment variable is required for --resolve-discord.");
            }

            await using var restClient = new DiscordRestClient();
            await restClient.LoginAsync(TokenType.Bot, token);

            var guild = await restClient.GetGuildAsync(guildId);
            if (guild is null)
            {
                throw new InvalidOperationException($"Discord guild {guildId} could not be resolved via REST API.");
            }

            var candidates = new Dictionary<string, ulong?>(StringComparer.OrdinalIgnoreCase);

            await foreach (var batch in guild.GetUsersAsync())
            {
                ct.ThrowIfCancellationRequested();

                foreach (var member in batch)
                {
                    RegisterKey(candidates, member.Username, member.Id);

                    if (!string.IsNullOrWhiteSpace(member.GlobalName))
                    {
                        RegisterKey(candidates, member.GlobalName, member.Id);
                    }

                    if (!string.IsNullOrWhiteSpace(member.Nickname))
                    {
                        RegisterKey(candidates, member.Nickname, member.Id);
                    }
                }
            }

            var resolved = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in candidates)
            {
                if (value.HasValue)
                {
                    resolved[key] = value.Value;
                }
            }

            return resolved;
        }

        private static void RegisterKey(Dictionary<string, ulong?> map, string? rawKey, ulong userId)
        {
            if (string.IsNullOrWhiteSpace(rawKey))
            {
                return;
            }

            string key = rawKey.Trim().ToLowerInvariant();
            if (!map.TryGetValue(key, out ulong? existing))
            {
                map[key] = userId;
            }
            else if (existing.HasValue && existing.Value != userId)
            {
                // Ambiguous name across multiple users -> mark null so we never misattribute balances.
                map[key] = null;
            }
        }
    }
}
