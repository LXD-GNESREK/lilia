using System.Text.Json;
using Lilia.Application.Concurrency;
using Lilia.Application.DTOs;
using Lilia.Application.Migration;
using Lilia.Domain.Entities.Economy;
using Lilia.Domain.Enums;
using Lilia.Domain.Interfaces;

namespace Lilia.Application.Services
{
    public sealed class EconomyMigrationService : IEconomyMigrationService
    {
        private readonly IEconomyRepository _repository;
        private readonly IEconomyUnitOfWork _unitOfWork;
        private readonly IEconomyLockManager _lockManager;
        private readonly TimeProvider _timeProvider;

        public EconomyMigrationService(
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

        public async Task<Result<MigrationPreview>> PreviewUnbImportAsync(
            ulong guildId,
            string snapshotFilePath,
            CancellationToken ct = default)
        {
            var validation = await LoadAndValidateSnapshotAsync(guildId, snapshotFilePath, ct);
            if (!validation.IsSuccess)
            {
                return Result<MigrationPreview>.Failure(validation.ErrorCode!, validation.ErrorMessage!);
            }

            var validated = validation.Value!;
            long currentDbTotal = await _repository.GetGuildTotalSupplyAsync(guildId, ct);

            return Result<MigrationPreview>.Success(new MigrationPreview(
                MatchedUsers: validated.MatchedUsers,
                UnresolvedUsers: validated.UnresolvedUsers,
                SnapshotGrandTotal: validated.Snapshot.GrandTotal,
                CurrentDbTotal: currentDbTotal,
                Warnings: validated.Warnings));
        }

        public async Task<Result<MigrationCommitResult>> CommitUnbImportAsync(
            ulong guildId,
            ulong adminUserId,
            string snapshotFilePath,
            bool overwriteExisting,
            bool clampNegativeBalances = false,
            CancellationToken ct = default)
        {
            var validation = await LoadAndValidateSnapshotAsync(guildId, snapshotFilePath, ct);
            if (!validation.IsSuccess)
            {
                return Result<MigrationCommitResult>.Failure(validation.ErrorCode!, validation.ErrorMessage!);
            }

            var validated = validation.Value!;
            var snapshot = validated.Snapshot;

            if (snapshot.ReportedServerTotal.HasValue &&
                snapshot.ReportedServerTotal.Value != snapshot.GrandTotal)
            {
                return Result<MigrationCommitResult>.Failure(
                    EconomyErrorCodes.ReportedTotalMismatch,
                    $"Snapshot GrandTotal ({snapshot.GrandTotal:N0}) does not match ReportedServerTotal ({snapshot.ReportedServerTotal.Value:N0}). Verify all leaderboard pages were exported before committing.");
            }

            if (validated.UnresolvedUsers > 0)
            {
                return Result<MigrationCommitResult>.Failure(
                    EconomyErrorCodes.UnresolvedUsersPresent,
                    $"Cannot commit import: {validated.UnresolvedUsers} snapshot entry/entries are unresolved. Resolve all UserId values and re-seal with 'unb-seal' first.");
            }

            if (validated.NegativeEntries.Count > 0 && !clampNegativeBalances)
            {
                return Result<MigrationCommitResult>.Failure(
                    EconomyErrorCodes.NegativeBalancesPresent,
                    $"Cannot commit import: {validated.NegativeEntries.Count} account(s) have negative balances. Review the preview warnings or re-run with --clamp-negative to clamp negative balances to 0.");
            }

            using var guildLock = await _lockManager.AcquireGuildExclusiveLockAsync(guildId, ct);

            return await _unitOfWork.ExecuteInImmediateTransactionAsync(async token =>
            {
                if (await _repository.HasMigrationChecksumAsync(guildId, snapshot.ChecksumSha256, token))
                {
                    long existingSupply = await _repository.GetGuildTotalSupplyAsync(guildId, token);
                    return Result<MigrationCommitResult>.Success(new MigrationCommitResult(
                        AccountsUpdated: 0,
                        ImportedTotalSupply: existingSupply,
                        ChecksumSha256: snapshot.ChecksumSha256,
                        AlreadyApplied: true));
                }

                var existingAccountsList = await _repository.GetGuildAccountsAsync(guildId, token);
                var existingByUser = existingAccountsList.ToDictionary(a => a.UserId);

                if (!overwriteExisting)
                {
                    var conflicting = snapshot.Entries
                        .Where(e => e.UserId.HasValue && existingByUser.ContainsKey(e.UserId.Value))
                        .Select(e => e.UserId!.Value)
                        .ToList();

                    if (conflicting.Count > 0)
                    {
                        return Result<MigrationCommitResult>.Failure(
                            EconomyErrorCodes.AccountsAlreadyExist,
                            $"Cannot commit import without --overwrite: {conflicting.Count} account(s) already exist in guild {guildId}.");
                    }
                }

                DateTime utcNow = _timeProvider.GetUtcNow().UtcDateTime;
                string auditReason = $"UNB import sha256:{snapshot.ChecksumSha256}";
                long expectedImportedSum = 0L;
                int accountsUpdated = 0;
                var importedUserIds = new HashSet<ulong>();

                foreach (var entry in snapshot.Entries)
                {
                    ulong userId = entry.UserId!.Value;
                    long effectiveBalance = clampNegativeBalances && entry.Total < 0 ? 0L : entry.Total;
                    expectedImportedSum = checked(expectedImportedSum + effectiveBalance);
                    importedUserIds.Add(userId);

                    long balanceBefore;
                    if (existingByUser.TryGetValue(userId, out var account))
                    {
                        balanceBefore = account.Balance;
                        account.SetBalanceForMigration(effectiveBalance, utcNow);
                    }
                    else
                    {
                        balanceBefore = 0L;
                        account = new EconomyAccount(guildId, userId, utcNow);
                        account.SetBalanceForMigration(effectiveBalance, utcNow);
                        await _repository.AddAccountAsync(account, token);
                    }

                    await _repository.AddTransactionAsync(
                        new EconomyTransaction(
                            guildId: guildId,
                            accountUserId: userId,
                            actorUserId: adminUserId,
                            targetUserId: userId,
                            type: EconomyTransactionType.MigrationImport,
                            amount: effectiveBalance,
                            balanceBefore: balanceBefore,
                            balanceAfter: account.Balance,
                            reason: auditReason,
                            createdAtUtc: utcNow),
                        token);

                    accountsUpdated++;
                }

                await _unitOfWork.SaveChangesAsync(token);

                // Re-query inside the transaction to verify post-import balances exactly match expectedImportedSum.
                var postImportAccounts = await _repository.GetGuildAccountsAsync(guildId, token);
                long verifiedImportedSum = 0L;
                foreach (var acc in postImportAccounts)
                {
                    if (importedUserIds.Contains(acc.UserId))
                    {
                        verifiedImportedSum = checked(verifiedImportedSum + acc.Balance);
                    }
                }

                if (verifiedImportedSum != expectedImportedSum)
                {
                    throw new InvalidOperationException(
                        $"Post-import verification failed: expected imported sum {expectedImportedSum}, observed {verifiedImportedSum}.");
                }

                return Result<MigrationCommitResult>.Success(new MigrationCommitResult(
                    AccountsUpdated: accountsUpdated,
                    ImportedTotalSupply: verifiedImportedSum,
                    ChecksumSha256: snapshot.ChecksumSha256,
                    AlreadyApplied: false));
            }, ct);
        }

        private static async Task<Result<ValidatedSnapshot>> LoadAndValidateSnapshotAsync(
            ulong guildId,
            string snapshotFilePath,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(snapshotFilePath) || !File.Exists(snapshotFilePath))
            {
                return Result<ValidatedSnapshot>.Failure(
                    EconomyErrorCodes.SnapshotNotFound,
                    $"Snapshot file not found: '{snapshotFilePath}'.");
            }

            UnbSnapshot? snapshot;
            try
            {
                snapshot = await UnbSnapshotSerializer.DeserializeAsync(snapshotFilePath, ct);
            }
            catch (JsonException ex)
            {
                return Result<ValidatedSnapshot>.Failure(
                    EconomyErrorCodes.InvalidSnapshot,
                    $"Snapshot JSON is malformed: {ex.Message}");
            }
            catch (IOException ex)
            {
                return Result<ValidatedSnapshot>.Failure(
                    EconomyErrorCodes.InvalidSnapshot,
                    $"Failed to read snapshot file: {ex.Message}");
            }

            if (snapshot is null || snapshot.Entries is null)
            {
                return Result<ValidatedSnapshot>.Failure(
                    EconomyErrorCodes.InvalidSnapshot,
                    "Snapshot file is empty or missing required fields.");
            }

            if (snapshot.GuildId != guildId)
            {
                return Result<ValidatedSnapshot>.Failure(
                    EconomyErrorCodes.GuildIdMismatch,
                    $"Snapshot GuildId ({snapshot.GuildId}) does not match target guild ({guildId}).");
            }

            if (!UnbSnapshotSerializer.VerifyChecksum(snapshot))
            {
                return Result<ValidatedSnapshot>.Failure(
                    EconomyErrorCodes.ChecksumMismatch,
                    "Snapshot SHA-256 checksum verification failed. File may be tampered or corrupted.");
            }

            bool isScrapeMode = string.Equals(snapshot.SourceMode, "scrape", StringComparison.OrdinalIgnoreCase);
            var seenUserIds = new HashSet<ulong>();
            var warnings = new List<string>();
            var negativeEntries = new List<UnbSnapshotEntry>();

            int matchedUsers = 0;
            int unresolvedUsers = 0;
            long computedGrandTotal = 0L;

            foreach (var entry in snapshot.Entries)
            {
                bool totalsValid;
                try
                {
                    totalsValid = checked(entry.Cash + entry.Bank) == entry.Total ||
                                  (isScrapeMode && entry.Cash == entry.Total && entry.Bank == 0);
                }
                catch (OverflowException)
                {
                    totalsValid = false;
                }

                if (!totalsValid)
                {
                    return Result<ValidatedSnapshot>.Failure(
                        EconomyErrorCodes.InvalidEntryTotals,
                        $"Entry for user '{entry.UserId?.ToString() ?? entry.Username ?? "unknown"}' has inconsistent totals (cash={entry.Cash}, bank={entry.Bank}, total={entry.Total}).");
                }

                try
                {
                    computedGrandTotal = checked(computedGrandTotal + entry.Total);
                }
                catch (OverflowException)
                {
                    return Result<ValidatedSnapshot>.Failure(
                        EconomyErrorCodes.InvalidEntryTotals,
                        "Sum of snapshot balances overflows Int64.");
                }

                if (entry.UserId.HasValue && entry.UserId.Value != 0)
                {
                    if (!seenUserIds.Add(entry.UserId.Value))
                    {
                        return Result<ValidatedSnapshot>.Failure(
                            EconomyErrorCodes.DuplicateUserIds,
                            $"Snapshot contains duplicate UserId {entry.UserId.Value}.");
                    }
                }

                if (!entry.UserId.HasValue ||
                    entry.UserId.Value == 0 ||
                    !string.Equals(entry.ResolutionStatus, "Resolved", StringComparison.Ordinal))
                {
                    unresolvedUsers++;
                }
                else
                {
                    matchedUsers++;
                }

                if (entry.Total < 0)
                {
                    negativeEntries.Add(entry);
                    string label = entry.UserId.HasValue
                        ? $"User {entry.UserId.Value}" + (string.IsNullOrWhiteSpace(entry.Username) ? string.Empty : $" ({entry.Username})")
                        : $"Unresolved user '{entry.Username ?? "unknown"}'";
                    warnings.Add($"Negative balance detected: {label} has total {entry.Total:N0}.");
                }
            }

            if (computedGrandTotal != snapshot.GrandTotal)
            {
                return Result<ValidatedSnapshot>.Failure(
                    EconomyErrorCodes.GrandTotalMismatch,
                    $"Snapshot GrandTotal ({snapshot.GrandTotal:N0}) does not equal computed sum of entries ({computedGrandTotal:N0}).");
            }

            if (snapshot.ReportedServerTotal.HasValue && snapshot.ReportedServerTotal.Value != snapshot.GrandTotal)
            {
                warnings.Add(
                    $"Discrepancy detected: ReportedServerTotal ({snapshot.ReportedServerTotal.Value:N0}) != Computed GrandTotal ({snapshot.GrandTotal:N0}).");
            }

            if (unresolvedUsers > 0)
            {
                warnings.Add(
                    $"{unresolvedUsers} entry/entries have unresolved UserId values and must be resolved before commit.");
            }

            return Result<ValidatedSnapshot>.Success(new ValidatedSnapshot(
                snapshot,
                matchedUsers,
                unresolvedUsers,
                negativeEntries,
                warnings));
        }

        private sealed record ValidatedSnapshot(
            UnbSnapshot Snapshot,
            int MatchedUsers,
            int UnresolvedUsers,
            IReadOnlyList<UnbSnapshotEntry> NegativeEntries,
            IReadOnlyList<string> Warnings);
    }
}
