using Lilia.Application.DTOs;
using Lilia.Domain.Entities.Economy;

namespace Lilia.Application.Services
{
    public interface IEconomyService
    {
        Task<Result<WorkResult>> ExecuteWorkAsync(ulong guildId, ulong userId, CancellationToken ct = default);
        Task<Result<CollectRoleIncomeResult>> CollectRoleIncomeAsync(
            ulong guildId,
            ulong userId,
            IReadOnlyCollection<ulong> userRoleIds,
            CancellationToken ct = default);
        Task<Result<long>> GetBalanceAsync(ulong guildId, ulong userId, CancellationToken ct = default);
        Task<Result<AccountSummary>> GetAccountSummaryAsync(ulong guildId, ulong userId, CancellationToken ct = default);
        Task<Result<GuildEconomySnapshot>> GetLeaderboardAsync(ulong guildId, int page = 1, int pageSize = 10, CancellationToken ct = default);
        Task<Result<TransferResult>> TransferAsync(ulong guildId, ulong senderId, ulong recipientId, long amount, CancellationToken ct = default);
        Task<Result<BurnResult>> BurnAsync(ulong guildId, ulong userId, long amount, string? memo, CancellationToken ct = default);

        // Economy Staff
        Task<Result<long>> StaffAdjustBalanceAsync(ulong guildId, ulong staffUserId, ulong targetUserId, long signedDelta, string? reason, CancellationToken ct = default);

        // Administrative Staff
        Task<Result<bool>> WipeUserAsync(ulong guildId, ulong adminUserId, ulong targetUserId, string? reason, CancellationToken ct = default);
        Task<Result<int>> WipeGuildEconomyAsync(ulong guildId, ulong adminUserId, string confirmationToken, CancellationToken ct = default);

        // Reminders
        Task<Result<DateTime>> ScheduleWorkReminderAsync(ulong guildId, ulong userId, ulong channelId, DateTime triggerAtUtc, CancellationToken ct = default);
        Task<IReadOnlyList<WorkReminder>> GetDueRemindersAsync(CancellationToken ct = default);
        Task<Result<bool>> MarkReminderSentAsync(long reminderId, CancellationToken ct = default);
    }
}
