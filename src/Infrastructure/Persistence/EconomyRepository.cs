using Lilia.Domain.Entities.Economy;
using Lilia.Domain.Enums;
using Lilia.Domain.Interfaces;
using Lilia.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Lilia.Infrastructure.Persistence
{
    public sealed class EconomyRepository : IEconomyRepository
    {
        private readonly LiliaDBContext _dbContext;

        public EconomyRepository(LiliaDBContext dbContext)
        {
            _dbContext = dbContext;
        }

        public Task<GuildEconomyConfig?> GetGuildConfigAsync(ulong guildId, CancellationToken ct = default)
        {
            return _dbContext.GuildEconomyConfigs.FirstOrDefaultAsync(c => c.GuildId == guildId, ct);
        }

        public async Task AddGuildConfigAsync(GuildEconomyConfig config, CancellationToken ct = default)
        {
            await _dbContext.GuildEconomyConfigs.AddAsync(config, ct);
        }

        public Task<EconomyAccount?> GetAccountAsync(ulong guildId, ulong userId, CancellationToken ct = default)
        {
            return _dbContext.EconomyAccounts.FirstOrDefaultAsync(
                a => a.GuildId == guildId && a.UserId == userId,
                ct);
        }

        public async Task AddAccountAsync(EconomyAccount account, CancellationToken ct = default)
        {
            await _dbContext.EconomyAccounts.AddAsync(account, ct);
        }

        public async Task<IReadOnlyList<EconomyAccount>> GetGuildAccountsAsync(ulong guildId, CancellationToken ct = default)
        {
            return await _dbContext.EconomyAccounts
                .Where(a => a.GuildId == guildId)
                .ToListAsync(ct);
        }

        public async Task<long> GetGuildTotalSupplyAsync(ulong guildId, CancellationToken ct = default)
        {
            return await _dbContext.EconomyAccounts
                .AsNoTracking()
                .Where(a => a.GuildId == guildId)
                .SumAsync(a => (long?)a.Balance, ct) ?? 0L;
        }

        public Task<int> GetGuildAccountCountAsync(ulong guildId, CancellationToken ct = default)
        {
            return _dbContext.EconomyAccounts
                .AsNoTracking()
                .CountAsync(a => a.GuildId == guildId, ct);
        }

        public async Task<IReadOnlyList<EconomyAccount>> GetLeaderboardPageAsync(
            ulong guildId,
            int page,
            int pageSize,
            CancellationToken ct = default)
        {
            int skip = (page - 1) * pageSize;

            // EF Core SQLite cannot translate ORDER BY on ulong columns directly.
            // Query ordered by Balance DESC via IX_EconomyAccounts_GuildId_Balance, then break ties deterministically by UserId.
            var guildAccounts = await _dbContext.EconomyAccounts
                .AsNoTracking()
                .Where(a => a.GuildId == guildId)
                .OrderByDescending(a => a.Balance)
                .ToListAsync(ct);

            return guildAccounts
                .OrderByDescending(a => a.Balance)
                .ThenBy(a => a.UserId)
                .Skip(skip)
                .Take(pageSize)
                .ToList();
        }

        public async Task<int> GetAccountRankAsync(
            ulong guildId,
            ulong userId,
            long balance,
            CancellationToken ct = default)
        {
            int strictlyAhead = await _dbContext.EconomyAccounts
                .AsNoTracking()
                .CountAsync(a => a.GuildId == guildId && a.Balance > balance, ct);

            // EF Core SQLite cannot translate '<' on ulong columns directly; resolve exact balance ties in memory.
            var tiedUserIds = await _dbContext.EconomyAccounts
                .AsNoTracking()
                .Where(a => a.GuildId == guildId && a.Balance == balance)
                .Select(a => a.UserId)
                .ToListAsync(ct);

            int tiedAhead = tiedUserIds.Count(id => id < userId);
            return strictlyAhead + tiedAhead + 1;
        }

        public async Task AddTransactionAsync(EconomyTransaction transaction, CancellationToken ct = default)
        {
            await _dbContext.EconomyTransactions.AddAsync(transaction, ct);
        }

        public Task<bool> HasMigrationChecksumAsync(ulong guildId, string checksumSha256, CancellationToken ct = default)
        {
            string expectedReason = $"UNB import sha256:{checksumSha256}";
            return _dbContext.EconomyTransactions
                .AsNoTracking()
                .AnyAsync(
                    t => t.GuildId == guildId &&
                         t.Type == EconomyTransactionType.MigrationImport &&
                         t.Reason == expectedReason,
                    ct);
        }

        public Task<WorkReminder?> GetWorkReminderAsync(
            ulong guildId,
            ulong userId,
            DateTime triggerAtUtc,
            CancellationToken ct = default)
        {
            return _dbContext.WorkReminders.FirstOrDefaultAsync(
                r => r.GuildId == guildId && r.UserId == userId && r.TriggerAtUtc == triggerAtUtc,
                ct);
        }

        public async Task AddWorkReminderAsync(WorkReminder reminder, CancellationToken ct = default)
        {
            await _dbContext.WorkReminders.AddAsync(reminder, ct);
        }

        public async Task<IReadOnlyList<WorkReminder>> GetDueRemindersAsync(DateTime utcNow, CancellationToken ct = default)
        {
            return await _dbContext.WorkReminders
                .AsNoTracking()
                .Where(r => !r.IsSent && r.TriggerAtUtc <= utcNow)
                .OrderBy(r => r.TriggerAtUtc)
                .ThenBy(r => r.Id)
                .ToListAsync(ct);
        }

        public Task<WorkReminder?> GetWorkReminderByIdAsync(long reminderId, CancellationToken ct = default)
        {
            return _dbContext.WorkReminders.FirstOrDefaultAsync(r => r.Id == reminderId, ct);
        }

        public async Task<IReadOnlyList<RoleIncomeConfig>> GetRoleIncomeConfigsAsync(
            ulong guildId,
            CancellationToken ct = default)
        {
            var configs = await _dbContext.RoleIncomeConfigs
                .Where(r => r.GuildId == guildId)
                .ToListAsync(ct);

            return configs
                .OrderByDescending(r => r.Amount)
                .ThenBy(r => r.RoleId)
                .ToList();
        }

        public Task<RoleIncomeConfig?> GetRoleIncomeConfigAsync(
            ulong guildId,
            ulong roleId,
            CancellationToken ct = default)
        {
            return _dbContext.RoleIncomeConfigs.FirstOrDefaultAsync(
                r => r.GuildId == guildId && r.RoleId == roleId,
                ct);
        }

        public async Task UpsertRoleIncomeConfigAsync(RoleIncomeConfig config, CancellationToken ct = default)
        {
            var existing = await _dbContext.RoleIncomeConfigs.FirstOrDefaultAsync(
                r => r.GuildId == config.GuildId && r.RoleId == config.RoleId,
                ct);

            if (existing is not null)
            {
                existing.Update(config.Amount, config.IntervalSeconds, config.UpdatedAtUtc);
            }
            else
            {
                await _dbContext.RoleIncomeConfigs.AddAsync(config, ct);
            }
        }

        public async Task<bool> DeleteRoleIncomeConfigAsync(
            ulong guildId,
            ulong roleId,
            CancellationToken ct = default)
        {
            var existing = await _dbContext.RoleIncomeConfigs.FirstOrDefaultAsync(
                r => r.GuildId == guildId && r.RoleId == roleId,
                ct);

            if (existing is null)
            {
                return false;
            }

            _dbContext.RoleIncomeConfigs.Remove(existing);
            return true;
        }

        public async Task<IReadOnlyList<UserRoleIncomeClaim>> GetUserRoleIncomeClaimsAsync(
            ulong guildId,
            ulong userId,
            IReadOnlyCollection<ulong> roleIds,
            CancellationToken ct = default)
        {
            if (roleIds.Count == 0)
            {
                return Array.Empty<UserRoleIncomeClaim>();
            }

            var roleSet = roleIds as HashSet<ulong> ?? new HashSet<ulong>(roleIds);
            var userClaims = await _dbContext.UserRoleIncomeClaims
                .Where(c => c.GuildId == guildId && c.UserId == userId)
                .ToListAsync(ct);

            return userClaims.Where(c => roleSet.Contains(c.RoleId)).ToList();
        }

        public async Task UpsertUserRoleIncomeClaimsAsync(
            IEnumerable<UserRoleIncomeClaim> claims,
            CancellationToken ct = default)
        {
            var claimList = claims.ToList();
            if (claimList.Count == 0)
            {
                return;
            }

            foreach (var group in claimList.GroupBy(c => (c.GuildId, c.UserId)))
            {
                var existingClaims = await _dbContext.UserRoleIncomeClaims
                    .Where(c => c.GuildId == group.Key.GuildId && c.UserId == group.Key.UserId)
                    .ToDictionaryAsync(c => c.RoleId, ct);

                foreach (var claim in group)
                {
                    if (existingClaims.TryGetValue(claim.RoleId, out var existing))
                    {
                        existing.RecordCollection(claim.LastCollectedAtUtc);
                    }
                    else
                    {
                        await _dbContext.UserRoleIncomeClaims.AddAsync(claim, ct);
                        existingClaims[claim.RoleId] = claim;
                    }
                }
            }
        }

        public async Task DeleteRoleIncomeClaimsForRoleAsync(
            ulong guildId,
            ulong roleId,
            CancellationToken ct = default)
        {
            var claims = await _dbContext.UserRoleIncomeClaims
                .Where(c => c.GuildId == guildId && c.RoleId == roleId)
                .ToListAsync(ct);

            if (claims.Count > 0)
            {
                _dbContext.UserRoleIncomeClaims.RemoveRange(claims);
            }
        }

        public async Task DeleteUserRoleIncomeClaimsAsync(
            ulong guildId,
            ulong userId,
            CancellationToken ct = default)
        {
            var claims = await _dbContext.UserRoleIncomeClaims
                .Where(c => c.GuildId == guildId && c.UserId == userId)
                .ToListAsync(ct);

            if (claims.Count > 0)
            {
                _dbContext.UserRoleIncomeClaims.RemoveRange(claims);
            }
        }

        public async Task DeleteGuildRoleIncomeClaimsAsync(
            ulong guildId,
            CancellationToken ct = default)
        {
            var claims = await _dbContext.UserRoleIncomeClaims
                .Where(c => c.GuildId == guildId)
                .ToListAsync(ct);

            if (claims.Count > 0)
            {
                _dbContext.UserRoleIncomeClaims.RemoveRange(claims);
            }
        }
    }
}
