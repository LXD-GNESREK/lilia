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

        Task<IReadOnlyList<RoleIncomeRuleDto>> GetRoleIncomeRulesAsync(ulong guildId, CancellationToken ct = default);
        Task<Result<RoleIncomeRuleDto>> SetRoleIncomeRuleAsync(ulong guildId, ulong roleId, long amount, int intervalSeconds, CancellationToken ct = default);
        Task<Result<bool>> RemoveRoleIncomeRuleAsync(ulong guildId, ulong roleId, CancellationToken ct = default);
    }
}
