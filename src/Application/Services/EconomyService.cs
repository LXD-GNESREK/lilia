using Lilia.Application.Concurrency;
using Lilia.Application.DTOs;
using Lilia.Domain.Entities.Economy;
using Lilia.Domain.Enums;
using Lilia.Domain.Interfaces;

namespace Lilia.Application.Services
{
    public sealed class EconomyService : IEconomyService
    {
        private readonly IEconomyRepository _repository;
        private readonly IEconomyUnitOfWork _unitOfWork;
        private readonly IEconomyLockManager _lockManager;
        private readonly TimeProvider _timeProvider;

        public EconomyService(
            IEconomyRepository repository,
            IEconomyUnitOfWork unitOfWork,
            IEconomyLockManager lockManager,
            TimeProvider timeProvider)
        {
            _repository = repository;
            _unitOfWork = unitOfWork;
            _lockManager = lockManager;
            _timeProvider = timeProvider;
        }

        public async Task<Result<WorkResult>> ExecuteWorkAsync(ulong guildId, ulong userId, CancellationToken ct = default)
        {
            using var userLock = await _lockManager.AcquireUserLockAsync(guildId, userId, ct);

            return await _unitOfWork.ExecuteInImmediateTransactionAsync(async token =>
            {
                DateTime utcNow = _timeProvider.GetUtcNow().UtcDateTime;

                var config = await GetOrCreateConfigInTransactionAsync(guildId, utcNow, token);
                var account = await GetOrCreateAccountInTransactionAsync(guildId, userId, utcNow, token);

                if (account.LastWorkAtUtc.HasValue)
                {
                    DateTime nextReadyAtUtc = account.LastWorkAtUtc.Value.AddSeconds(config.WorkCooldownSeconds);
                    if (utcNow < nextReadyAtUtc)
                    {
                        var cooldownResult = new WorkResult(0, account.Balance, nextReadyAtUtc, config.CurrencySymbol);
                        return new Result<WorkResult>(
                            false,
                            cooldownResult,
                            EconomyErrorCodes.WorkCooldown,
                            $"Work is on cooldown until {nextReadyAtUtc:O}.");
                    }
                }

                long earned = ComputeWorkPayout(config.WorkMinPayout, config.WorkMaxPayout);
                long balanceBefore = account.Balance;

                try
                {
                    account.RecordWork(earned, utcNow);
                }
                catch (OverflowException)
                {
                    return Result<WorkResult>.Failure(
                        EconomyErrorCodes.BalanceOverflow,
                        "Balance would exceed the maximum supported amount.");
                }

                long balanceAfter = account.Balance;

                await _repository.AddTransactionAsync(
                    new EconomyTransaction(
                        guildId: guildId,
                        accountUserId: userId,
                        actorUserId: userId,
                        targetUserId: userId,
                        type: EconomyTransactionType.Work,
                        amount: earned,
                        balanceBefore: balanceBefore,
                        balanceAfter: balanceAfter,
                        reason: "Work payout",
                        createdAtUtc: utcNow),
                    token);

                await _unitOfWork.SaveChangesAsync(token);

                DateTime nextWorkAtUtc = utcNow.AddSeconds(config.WorkCooldownSeconds);
                return Result<WorkResult>.Success(
                    new WorkResult(earned, balanceAfter, nextWorkAtUtc, config.CurrencySymbol));
            }, ct);
        }

        public async Task<Result<CollectRoleIncomeResult>> CollectRoleIncomeAsync(
            ulong guildId,
            ulong userId,
            IReadOnlyCollection<ulong> userRoleIds,
            CancellationToken ct = default)
        {
            var distinctRoleIds = (userRoleIds ?? Array.Empty<ulong>())
                .Where(id => id != 0)
                .Distinct()
                .ToHashSet();

            using var userLock = await _lockManager.AcquireUserLockAsync(guildId, userId, ct);

            return await _unitOfWork.ExecuteInImmediateTransactionAsync(async token =>
            {
                DateTime utcNow = _timeProvider.GetUtcNow().UtcDateTime;

                if (distinctRoleIds.Count == 0)
                {
                    return Result<CollectRoleIncomeResult>.Failure(
                        EconomyErrorCodes.NoEligibleRoleIncome,
                        "You do not hold any roles configured for role income.");
                }

                var guildRules = await _repository.GetRoleIncomeConfigsAsync(guildId, token);
                var matchingRules = guildRules
                    .Where(r => distinctRoleIds.Contains(r.RoleId))
                    .OrderByDescending(r => r.Amount)
                    .ThenBy(r => r.RoleId)
                    .ToList();

                if (matchingRules.Count == 0)
                {
                    return Result<CollectRoleIncomeResult>.Failure(
                        EconomyErrorCodes.NoEligibleRoleIncome,
                        "You do not hold any roles configured for role income.");
                }

                var config = await _repository.GetGuildConfigAsync(guildId, token);
                string symbol = config?.CurrencySymbol ?? "₡";

                var matchingRoleIds = matchingRules.Select(r => r.RoleId).ToArray();
                var existingClaims = await _repository.GetUserRoleIncomeClaimsAsync(guildId, userId, matchingRoleIds, token);
                var claimsByRole = existingClaims.ToDictionary(c => c.RoleId);

                var readyRoles = new List<CollectedRoleItem>();
                var cooldownRoles = new List<CooldownRoleItem>();

                foreach (var rule in matchingRules)
                {
                    if (!claimsByRole.TryGetValue(rule.RoleId, out var claim))
                    {
                        readyRoles.Add(new CollectedRoleItem(
                            rule.RoleId,
                            rule.Amount,
                            utcNow.AddSeconds(rule.IntervalSeconds)));
                    }
                    else
                    {
                        DateTime nextReadyAtUtc = NormalizeUtc(claim.LastCollectedAtUtc).AddSeconds(rule.IntervalSeconds);
                        if (utcNow >= nextReadyAtUtc)
                        {
                            readyRoles.Add(new CollectedRoleItem(
                                rule.RoleId,
                                rule.Amount,
                                utcNow.AddSeconds(rule.IntervalSeconds)));
                        }
                        else
                        {
                            cooldownRoles.Add(new CooldownRoleItem(
                                rule.RoleId,
                                rule.Amount,
                                nextReadyAtUtc));
                        }
                    }
                }

                if (readyRoles.Count == 0)
                {
                    var existingAccount = await _repository.GetAccountAsync(guildId, userId, token);
                    long currentBalance = existingAccount?.Balance ?? 0L;

                    return new Result<CollectRoleIncomeResult>(
                        false,
                        new CollectRoleIncomeResult(
                            0L,
                            currentBalance,
                            Array.Empty<CollectedRoleItem>(),
                            cooldownRoles,
                            symbol),
                        EconomyErrorCodes.RoleIncomeOnCooldown,
                        "All of your eligible role incomes are currently on cooldown.");
                }

                long totalCollected = 0L;
                try
                {
                    foreach (var ready in readyRoles)
                    {
                        totalCollected = checked(totalCollected + ready.Amount);
                    }
                }
                catch (OverflowException)
                {
                    return Result<CollectRoleIncomeResult>.Failure(
                        EconomyErrorCodes.BalanceOverflow,
                        "Total role income payout would exceed the maximum supported amount.");
                }

                var account = await GetOrCreateAccountInTransactionAsync(guildId, userId, utcNow, token);
                long balanceBefore = account.Balance;

                try
                {
                    account.Credit(totalCollected, utcNow);
                }
                catch (OverflowException)
                {
                    return Result<CollectRoleIncomeResult>.Failure(
                        EconomyErrorCodes.BalanceOverflow,
                        "Balance would exceed the maximum supported amount.");
                }

                var updatedClaims = readyRoles
                    .Select(r => new UserRoleIncomeClaim(guildId, userId, r.RoleId, utcNow))
                    .ToList();
                await _repository.UpsertUserRoleIncomeClaimsAsync(updatedClaims, token);

                string reason = $"Role income ({readyRoles.Count} role(s)): {string.Join(", ", readyRoles.Select(r => r.RoleId))}";
                await _repository.AddTransactionAsync(
                    new EconomyTransaction(
                        guildId: guildId,
                        accountUserId: userId,
                        actorUserId: userId,
                        targetUserId: userId,
                        type: EconomyTransactionType.RoleIncome,
                        amount: totalCollected,
                        balanceBefore: balanceBefore,
                        balanceAfter: account.Balance,
                        reason: reason,
                        createdAtUtc: utcNow),
                    token);

                await _unitOfWork.SaveChangesAsync(token);

                return Result<CollectRoleIncomeResult>.Success(
                    new CollectRoleIncomeResult(
                        totalCollected,
                        account.Balance,
                        readyRoles,
                        cooldownRoles,
                        symbol));
            }, ct);
        }

        public async Task<Result<long>> GetBalanceAsync(ulong guildId, ulong userId, CancellationToken ct = default)
        {
            var account = await _repository.GetAccountAsync(guildId, userId, ct);
            return Result<long>.Success(account?.Balance ?? 0L);
        }

        public async Task<Result<AccountSummary>> GetAccountSummaryAsync(ulong guildId, ulong userId, CancellationToken ct = default)
        {
            var config = await _repository.GetGuildConfigAsync(guildId, ct);
            string symbol = config?.CurrencySymbol ?? "₡";

            var account = await _repository.GetAccountAsync(guildId, userId, ct);
            int totalAccounts = await _repository.GetGuildAccountCountAsync(guildId, ct);

            if (account == null)
            {
                return Result<AccountSummary>.Success(
                    new AccountSummary(userId, 0L, 0, totalAccounts, null, symbol));
            }

            int rank = await _repository.GetAccountRankAsync(guildId, userId, account.Balance, ct);
            return Result<AccountSummary>.Success(
                new AccountSummary(userId, account.Balance, rank, totalAccounts, account.LastWorkAtUtc, symbol));
        }

        public async Task<Result<GuildEconomySnapshot>> GetLeaderboardAsync(
            ulong guildId,
            int page = 1,
            int pageSize = 10,
            CancellationToken ct = default)
        {
            if (page < 1 || pageSize < 1 || pageSize > 100)
            {
                return Result<GuildEconomySnapshot>.Failure(
                    EconomyErrorCodes.InvalidPagination,
                    "Page must be >= 1 and pageSize must be between 1 and 100.");
            }

            long totalSupply = await _repository.GetGuildTotalSupplyAsync(guildId, ct);
            int accountCount = await _repository.GetGuildAccountCountAsync(guildId, ct);
            int totalPages = accountCount == 0 ? 1 : (int)Math.Ceiling(accountCount / (double)pageSize);

            var pageAccounts = await _repository.GetLeaderboardPageAsync(guildId, page, pageSize, ct);
            int startRank = (page - 1) * pageSize + 1;
            var entries = new List<LeaderboardEntry>(pageAccounts.Count);

            for (int i = 0; i < pageAccounts.Count; i++)
            {
                var acc = pageAccounts[i];
                entries.Add(new LeaderboardEntry(startRank + i, acc.UserId, acc.Balance));
            }

            return Result<GuildEconomySnapshot>.Success(
                new GuildEconomySnapshot(totalSupply, accountCount, entries, totalPages));
        }

        public async Task<Result<TransferResult>> TransferAsync(
            ulong guildId,
            ulong senderId,
            ulong recipientId,
            long amount,
            CancellationToken ct = default)
        {
            if (amount <= 0)
            {
                return Result<TransferResult>.Failure(
                    EconomyErrorCodes.InvalidAmount,
                    "Transfer amount must be greater than zero.");
            }

            if (senderId == recipientId)
            {
                return Result<TransferResult>.Failure(
                    EconomyErrorCodes.SelfTransfer,
                    "You cannot transfer currency to yourself.");
            }

            using var usersLock = await _lockManager.AcquireTwoUserLocksAsync(guildId, senderId, recipientId, ct);

            return await _unitOfWork.ExecuteInImmediateTransactionAsync(async token =>
            {
                DateTime utcNow = _timeProvider.GetUtcNow().UtcDateTime;
                var config = await _repository.GetGuildConfigAsync(guildId, token);
                string symbol = config?.CurrencySymbol ?? "₡";

                var sender = await _repository.GetAccountAsync(guildId, senderId, token);
                if (sender == null || sender.Balance < amount)
                {
                    return Result<TransferResult>.Failure(
                        EconomyErrorCodes.InsufficientFunds,
                        "Insufficient balance to complete this transfer.");
                }

                var recipient = await GetOrCreateAccountInTransactionAsync(guildId, recipientId, utcNow, token);

                long senderBefore = sender.Balance;
                long recipientBefore = recipient.Balance;

                if (recipientBefore > long.MaxValue - amount)
                {
                    return Result<TransferResult>.Failure(
                        EconomyErrorCodes.BalanceOverflow,
                        "Recipient balance would exceed the maximum supported amount.");
                }

                sender.Debit(amount, utcNow);
                recipient.Credit(amount, utcNow);

                await _repository.AddTransactionAsync(
                    new EconomyTransaction(
                        guildId: guildId,
                        accountUserId: senderId,
                        actorUserId: senderId,
                        targetUserId: recipientId,
                        type: EconomyTransactionType.Pay,
                        amount: amount,
                        balanceBefore: senderBefore,
                        balanceAfter: sender.Balance,
                        reason: $"Transfer to {recipientId}",
                        createdAtUtc: utcNow),
                    token);

                await _repository.AddTransactionAsync(
                    new EconomyTransaction(
                        guildId: guildId,
                        accountUserId: recipientId,
                        actorUserId: senderId,
                        targetUserId: recipientId,
                        type: EconomyTransactionType.Pay,
                        amount: amount,
                        balanceBefore: recipientBefore,
                        balanceAfter: recipient.Balance,
                        reason: $"Transfer from {senderId}",
                        createdAtUtc: utcNow),
                    token);

                await _unitOfWork.SaveChangesAsync(token);

                return Result<TransferResult>.Success(
                    new TransferResult(amount, sender.Balance, recipient.Balance, symbol));
            }, ct);
        }

        public async Task<Result<BurnResult>> BurnAsync(
            ulong guildId,
            ulong userId,
            long amount,
            string? memo,
            CancellationToken ct = default)
        {
            if (amount <= 0)
            {
                return Result<BurnResult>.Failure(
                    EconomyErrorCodes.InvalidAmount,
                    "Burn amount must be greater than zero.");
            }

            string? normalizedMemo = NormalizeOptionalText(memo);

            using var userLock = await _lockManager.AcquireUserLockAsync(guildId, userId, ct);

            return await _unitOfWork.ExecuteInImmediateTransactionAsync(async token =>
            {
                DateTime utcNow = _timeProvider.GetUtcNow().UtcDateTime;
                var config = await _repository.GetGuildConfigAsync(guildId, token);
                string symbol = config?.CurrencySymbol ?? "₡";

                var account = await _repository.GetAccountAsync(guildId, userId, token);
                if (account == null || account.Balance < amount)
                {
                    return Result<BurnResult>.Failure(
                        EconomyErrorCodes.InsufficientFunds,
                        "Insufficient balance to burn this amount.");
                }

                long balanceBefore = account.Balance;
                account.Debit(amount, utcNow);

                await _repository.AddTransactionAsync(
                    new EconomyTransaction(
                        guildId: guildId,
                        accountUserId: userId,
                        actorUserId: userId,
                        targetUserId: userId,
                        type: EconomyTransactionType.Burn,
                        amount: amount,
                        balanceBefore: balanceBefore,
                        balanceAfter: account.Balance,
                        reason: normalizedMemo,
                        createdAtUtc: utcNow),
                    token);

                await _unitOfWork.SaveChangesAsync(token);

                return Result<BurnResult>.Success(
                    new BurnResult(amount, account.Balance, normalizedMemo, symbol));
            }, ct);
        }

        public async Task<Result<long>> StaffAdjustBalanceAsync(
            ulong guildId,
            ulong staffUserId,
            ulong targetUserId,
            long signedDelta,
            string? reason,
            CancellationToken ct = default)
        {
            if (signedDelta == 0)
            {
                return Result<long>.Failure(
                    EconomyErrorCodes.InvalidAmount,
                    "Adjustment amount cannot be zero.");
            }

            string? normalizedReason = NormalizeOptionalText(reason);

            using var userLock = await _lockManager.AcquireUserLockAsync(guildId, targetUserId, ct);

            return await _unitOfWork.ExecuteInImmediateTransactionAsync(async token =>
            {
                DateTime utcNow = _timeProvider.GetUtcNow().UtcDateTime;
                var account = await GetOrCreateAccountInTransactionAsync(guildId, targetUserId, utcNow, token);

                long balanceBefore = account.Balance;
                EconomyTransactionType transactionType;
                long magnitude;

                if (signedDelta > 0)
                {
                    if (balanceBefore > long.MaxValue - signedDelta)
                    {
                        return Result<long>.Failure(
                            EconomyErrorCodes.BalanceOverflow,
                            "Balance would exceed the maximum supported amount.");
                    }

                    account.Credit(signedDelta, utcNow);
                    transactionType = EconomyTransactionType.StaffAdd;
                    magnitude = signedDelta;
                }
                else
                {
                    if (signedDelta == long.MinValue)
                    {
                        return Result<long>.Failure(
                            EconomyErrorCodes.InsufficientFunds,
                            "Adjustment would result in a negative balance.");
                    }

                    magnitude = -signedDelta;
                    if (account.Balance < magnitude)
                    {
                        return Result<long>.Failure(
                            EconomyErrorCodes.InsufficientFunds,
                            "Adjustment would result in a negative balance.");
                    }

                    account.Debit(magnitude, utcNow);
                    transactionType = EconomyTransactionType.StaffRemove;
                }

                await _repository.AddTransactionAsync(
                    new EconomyTransaction(
                        guildId: guildId,
                        accountUserId: targetUserId,
                        actorUserId: staffUserId,
                        targetUserId: targetUserId,
                        type: transactionType,
                        amount: magnitude,
                        balanceBefore: balanceBefore,
                        balanceAfter: account.Balance,
                        reason: normalizedReason,
                        createdAtUtc: utcNow),
                    token);

                await _unitOfWork.SaveChangesAsync(token);

                return Result<long>.Success(account.Balance);
            }, ct);
        }

        public async Task<Result<bool>> WipeUserAsync(
            ulong guildId,
            ulong adminUserId,
            ulong targetUserId,
            string? reason,
            CancellationToken ct = default)
        {
            string? normalizedReason = NormalizeOptionalText(reason) ?? "Admin user wipe";

            using var userLock = await _lockManager.AcquireUserLockAsync(guildId, targetUserId, ct);

            return await _unitOfWork.ExecuteInImmediateTransactionAsync(async token =>
            {
                DateTime utcNow = _timeProvider.GetUtcNow().UtcDateTime;
                var account = await _repository.GetAccountAsync(guildId, targetUserId, token);

                long balanceBefore = account?.Balance ?? 0L;
                account?.Wipe(utcNow);
                await _repository.DeleteUserRoleIncomeClaimsAsync(guildId, targetUserId, token);

                await _repository.AddTransactionAsync(
                    new EconomyTransaction(
                        guildId: guildId,
                        accountUserId: targetUserId,
                        actorUserId: adminUserId,
                        targetUserId: targetUserId,
                        type: EconomyTransactionType.AdminWipeUser,
                        amount: balanceBefore,
                        balanceBefore: balanceBefore,
                        balanceAfter: 0L,
                        reason: normalizedReason,
                        createdAtUtc: utcNow),
                    token);

                await _unitOfWork.SaveChangesAsync(token);
                return Result<bool>.Success(true);
            }, ct);
        }

        public async Task<Result<int>> WipeGuildEconomyAsync(
            ulong guildId,
            ulong adminUserId,
            string confirmationToken,
            CancellationToken ct = default)
        {
            string expectedToken = $"CONFIRM-WIPE-{guildId}";
            if (!string.Equals(confirmationToken, expectedToken, StringComparison.Ordinal))
            {
                return Result<int>.Failure(
                    EconomyErrorCodes.InvalidConfirmationToken,
                    $"Invalid confirmation token. Expected '{expectedToken}'.");
            }

            using var guildLock = await _lockManager.AcquireGuildExclusiveLockAsync(guildId, ct);

            return await _unitOfWork.ExecuteInImmediateTransactionAsync(async token =>
            {
                DateTime utcNow = _timeProvider.GetUtcNow().UtcDateTime;
                var accounts = await _repository.GetGuildAccountsAsync(guildId, token);

                long totalWiped = 0L;
                foreach (var account in accounts)
                {
                    totalWiped = checked(totalWiped + account.Balance);
                    account.Wipe(utcNow);
                }

                await _repository.DeleteGuildRoleIncomeClaimsAsync(guildId, token);

                await _repository.AddTransactionAsync(
                    new EconomyTransaction(
                        guildId: guildId,
                        accountUserId: null,
                        actorUserId: adminUserId,
                        targetUserId: null,
                        type: EconomyTransactionType.AdminWipeGuild,
                        amount: totalWiped,
                        balanceBefore: totalWiped,
                        balanceAfter: 0L,
                        reason: $"Guild economy wipe ({accounts.Count} accounts reset)",
                        createdAtUtc: utcNow),
                    token);

                await _unitOfWork.SaveChangesAsync(token);
                return Result<int>.Success(accounts.Count);
            }, ct);
        }

        public async Task<Result<DateTime>> ScheduleWorkReminderAsync(
            ulong guildId,
            ulong userId,
            ulong channelId,
            DateTime triggerAtUtc,
            CancellationToken ct = default)
        {
            DateTime normalizedTrigger = NormalizeUtc(triggerAtUtc);

            using var userLock = await _lockManager.AcquireUserLockAsync(guildId, userId, ct);

            return await _unitOfWork.ExecuteInImmediateTransactionAsync(async token =>
            {
                var existing = await _repository.GetWorkReminderAsync(guildId, userId, normalizedTrigger, token);
                if (existing != null)
                {
                    return Result<DateTime>.Success(existing.TriggerAtUtc);
                }

                DateTime utcNow = _timeProvider.GetUtcNow().UtcDateTime;
                var reminder = new WorkReminder(guildId, userId, channelId, normalizedTrigger, utcNow);
                await _repository.AddWorkReminderAsync(reminder, token);
                await _unitOfWork.SaveChangesAsync(token);

                return Result<DateTime>.Success(reminder.TriggerAtUtc);
            }, ct);
        }

        public Task<IReadOnlyList<WorkReminder>> GetDueRemindersAsync(CancellationToken ct = default)
        {
            DateTime utcNow = _timeProvider.GetUtcNow().UtcDateTime;
            return _repository.GetDueRemindersAsync(utcNow, ct);
        }

        public Task<Result<bool>> MarkReminderSentAsync(long reminderId, CancellationToken ct = default)
        {
            return _unitOfWork.ExecuteInImmediateTransactionAsync(async token =>
            {
                var reminder = await _repository.GetWorkReminderByIdAsync(reminderId, token);
                if (reminder == null)
                {
                    return Result<bool>.Failure(
                        EconomyErrorCodes.ReminderNotFound,
                        $"Work reminder {reminderId} was not found.");
                }

                if (!reminder.IsSent)
                {
                    reminder.MarkSent();
                    await _unitOfWork.SaveChangesAsync(token);
                }

                return Result<bool>.Success(true);
            }, ct);
        }

        private async Task<GuildEconomyConfig> GetOrCreateConfigInTransactionAsync(
            ulong guildId,
            DateTime utcNow,
            CancellationToken ct)
        {
            var config = await _repository.GetGuildConfigAsync(guildId, ct);
            if (config != null)
            {
                return config;
            }

            config = new GuildEconomyConfig(guildId, utcNow);
            await _repository.AddGuildConfigAsync(config, ct);
            return config;
        }

        private async Task<EconomyAccount> GetOrCreateAccountInTransactionAsync(
            ulong guildId,
            ulong userId,
            DateTime utcNow,
            CancellationToken ct)
        {
            var account = await _repository.GetAccountAsync(guildId, userId, ct);
            if (account != null)
            {
                return account;
            }

            account = new EconomyAccount(guildId, userId, utcNow);
            await _repository.AddAccountAsync(account, ct);
            return account;
        }

        private static long ComputeWorkPayout(long minPayout, long maxPayout)
        {
            if (minPayout >= maxPayout)
            {
                return minPayout;
            }

            if (maxPayout == long.MaxValue)
            {
                return Random.Shared.NextInt64(minPayout, long.MaxValue);
            }

            return Random.Shared.NextInt64(minPayout, maxPayout + 1);
        }

        private static string? NormalizeOptionalText(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        private static DateTime NormalizeUtc(DateTime value)
        {
            return value.Kind switch
            {
                DateTimeKind.Utc => value,
                DateTimeKind.Local => value.ToUniversalTime(),
                _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
            };
        }
    }
}
