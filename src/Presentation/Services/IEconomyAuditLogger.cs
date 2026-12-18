namespace Lilia.Presentation.Services
{
    public interface IEconomyAuditLogger
    {
        Task LogBurnAsync(ulong guildId, ulong userId, long amount, long newBalance, string currencySymbol, string? memo, CancellationToken ct = default);
        Task LogStaffAdjustAsync(ulong guildId, ulong staffUserId, ulong targetUserId, bool isAdd, long amount, long newBalance, string currencySymbol, string? reason, CancellationToken ct = default);
        Task LogWipeUserAsync(ulong guildId, ulong adminUserId, ulong targetUserId, string? reason, CancellationToken ct = default);
        Task LogWipeGuildAsync(ulong guildId, ulong adminUserId, int accountsReset, CancellationToken ct = default);
        Task LogConfigUpdateAsync(ulong guildId, ulong adminUserId, string summary, CancellationToken ct = default);
        Task LogRoleIncomeSetAsync(ulong guildId, ulong adminUserId, ulong roleId, long amount, int intervalSeconds, string currencySymbol, CancellationToken ct = default);
        Task LogRoleIncomeRemovedAsync(ulong guildId, ulong adminUserId, ulong roleId, CancellationToken ct = default);
    }
}
