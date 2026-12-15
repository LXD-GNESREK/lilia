using Lilia.Application.DTOs;
using Lilia.Domain.Entities.Economy;

namespace Lilia.Application.Services
{
    public interface IEconomyConfigService
    {
        Task<GuildEconomyConfig> GetOrCreateConfigAsync(ulong guildId, CancellationToken ct = default);
        Task<Result<GuildEconomyConfig>> UpdateConfigAsync(
            ulong guildId,
            Action<GuildEconomyConfig> mutator,
            CancellationToken ct = default);
    }
}
