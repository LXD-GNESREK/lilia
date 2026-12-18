using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lilia.Application.Migration
{
    public sealed record UnbSnapshot(
        ulong GuildId,
        DateTime ExportedAtUtc,
        string SourceMode, // "api" or "scrape"
        long? ReportedServerTotal, // Total reported by leaderboard UI (if available)
        long GrandTotal, // Computed sum of Entries.Sum(e => e.Total)
        IReadOnlyList<UnbSnapshotEntry> Entries,
        string ChecksumSha256);

    public sealed record UnbSnapshotEntry(
        ulong? UserId,
        string? Username,
        long Cash,
        long Bank,
        long Total,
        string ResolutionStatus); // "Resolved" or "Unresolved"

    public sealed record UnbExportOptions(
        string Mode,
        ulong GuildId,
        string OutputPath,
        string? ApiToken = null,
        bool ResolveDiscord = false);

    public sealed record UnbExportResult(
        string OutputPath,
        int EntryCount,
        int ResolvedCount,
        int UnresolvedCount,
        long GrandTotal,
        long? ReportedServerTotal,
        string ChecksumSha256,
        IReadOnlyList<string> Warnings);

    public static class UnbSnapshotSerializer
    {
        private static readonly JsonSerializerOptions CanonicalHashOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        private static readonly JsonSerializerOptions PrettyJsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        public static string ComputeChecksum(UnbSnapshot snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot);

            var normalized = snapshot with
            {
                ExportedAtUtc = NormalizeUtc(snapshot.ExportedAtUtc),
                ChecksumSha256 = string.Empty
            };

            byte[] canonicalUtf8 = JsonSerializer.SerializeToUtf8Bytes(normalized, CanonicalHashOptions);
            byte[] hash = SHA256.HashData(canonicalUtf8);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        public static UnbSnapshot Seal(UnbSnapshot snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot);

            long grandTotal = 0L;
            foreach (var entry in snapshot.Entries)
            {
                grandTotal = checked(grandTotal + entry.Total);
            }

            var updated = snapshot with
            {
                ExportedAtUtc = NormalizeUtc(snapshot.ExportedAtUtc),
                GrandTotal = grandTotal,
                ChecksumSha256 = string.Empty
            };

            string checksum = ComputeChecksum(updated);
            return updated with { ChecksumSha256 = checksum };
        }

        public static bool VerifyChecksum(UnbSnapshot snapshot)
        {
            if (snapshot is null || string.IsNullOrWhiteSpace(snapshot.ChecksumSha256))
            {
                return false;
            }

            string expected = ComputeChecksum(snapshot);
            byte[] actualBytes = Encoding.UTF8.GetBytes(snapshot.ChecksumSha256.Trim().ToLowerInvariant());
            byte[] expectedBytes = Encoding.UTF8.GetBytes(expected);

            return actualBytes.Length == expectedBytes.Length &&
                   CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
        }

        public static async Task SerializeAsync(
            string filePath,
            UnbSnapshot snapshot,
            CancellationToken ct = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            ArgumentNullException.ThrowIfNull(snapshot);

            string? directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string json = JsonSerializer.Serialize(snapshot, PrettyJsonOptions);
            await File.WriteAllTextAsync(filePath, json, Encoding.UTF8, ct);
        }

        public static async Task<UnbSnapshot?> DeserializeAsync(
            string filePath,
            CancellationToken ct = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

            string json = await File.ReadAllTextAsync(filePath, Encoding.UTF8, ct);
            return JsonSerializer.Deserialize<UnbSnapshot>(json, PrettyJsonOptions);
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
