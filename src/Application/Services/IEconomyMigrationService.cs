using Lilia.Application.DTOs;

namespace Lilia.Application.Services
{
    public sealed record MigrationPreview(
        int MatchedUsers,
        int UnresolvedUsers,
        long SnapshotGrandTotal,
        long CurrentDbTotal,
        IReadOnlyList<string> Warnings);

    public sealed record MigrationCommitResult(
        int AccountsUpdated,
        long ImportedTotalSupply,
        string ChecksumSha256,
        bool AlreadyApplied = false);

    public interface IEconomyMigrationService
    {
        Task<Result<MigrationPreview>> PreviewUnbImportAsync(
            ulong guildId,
            string snapshotFilePath,
            CancellationToken ct = default);

        Task<Result<MigrationCommitResult>> CommitUnbImportAsync(
            ulong guildId,
            ulong adminUserId,
            string snapshotFilePath,
            bool overwriteExisting,
            bool clampNegativeBalances = false,
            CancellationToken ct = default);
    }
}
