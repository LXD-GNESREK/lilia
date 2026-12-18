using Lilia.Domain.Entities.Economy;

namespace Lilia.Domain.Interfaces
{
    public interface IEconomyRepository
    {
        Task<GuildEconomyConfig?> GetGuildConfigAsync(ulong guildId, CancellationToken ct = default);
        Task AddGuildConfigAsync(GuildEconomyConfig config, CancellationToken ct = default);

        Task<EconomyAccount?> GetAccountAsync(ulong guildId, ulong userId, CancellationToken ct = default);
        Task AddAccountAsync(EconomyAccount account, CancellationToken ct = default);
        Task<IReadOnlyList<EconomyAccount>> GetGuildAccountsAsync(ulong guildId, CancellationToken ct = default);
        Task<long> GetGuildTotalSupplyAsync(ulong guildId, CancellationToken ct = default);
        Task<int> GetGuildAccountCountAsync(ulong guildId, CancellationToken ct = default);
        Task<IReadOnlyList<EconomyAccount>> GetLeaderboardPageAsync(ulong guildId, int page, int pageSize, CancellationToken ct = default);
        Task<int> GetAccountRankAsync(ulong guildId, ulong userId, long balance, CancellationToken ct = default);

        Task AddTransactionAsync(EconomyTransaction transaction, CancellationToken ct = default);
        Task<bool> HasMigrationChecksumAsync(ulong guildId, string checksumSha256, CancellationToken ct = default);

        Task<WorkReminder?> GetWorkReminderAsync(ulong guildId, ulong userId, DateTime triggerAtUtc, CancellationToken ct = default);
        Task AddWorkReminderAsync(WorkReminder reminder, CancellationToken ct = default);
        Task<IReadOnlyList<WorkReminder>> GetDueRemindersAsync(DateTime utcNow, CancellationToken ct = default);
        Task<WorkReminder?> GetWorkReminderByIdAsync(long reminderId, CancellationToken ct = default);

        Task<IReadOnlyList<RoleIncomeConfig>> GetRoleIncomeConfigsAsync(ulong guildId, CancellationToken ct = default);
        Task<RoleIncomeConfig?> GetRoleIncomeConfigAsync(ulong guildId, ulong roleId, CancellationToken ct = default);
        Task UpsertRoleIncomeConfigAsync(RoleIncomeConfig config, CancellationToken ct = default);
        Task<bool> DeleteRoleIncomeConfigAsync(ulong guildId, ulong roleId, CancellationToken ct = default);
        Task<IReadOnlyList<UserRoleIncomeClaim>> GetUserRoleIncomeClaimsAsync(ulong guildId, ulong userId, IReadOnlyCollection<ulong> roleIds, CancellationToken ct = default);
        Task UpsertUserRoleIncomeClaimsAsync(IEnumerable<UserRoleIncomeClaim> claims, CancellationToken ct = default);
        Task DeleteRoleIncomeClaimsForRoleAsync(ulong guildId, ulong roleId, CancellationToken ct = default);
        Task DeleteUserRoleIncomeClaimsAsync(ulong guildId, ulong userId, CancellationToken ct = default);
        Task DeleteGuildRoleIncomeClaimsAsync(ulong guildId, CancellationToken ct = default);
    }
}
