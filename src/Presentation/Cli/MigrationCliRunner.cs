using System.Globalization;
using Lilia.Application.Concurrency;
using Lilia.Application.Migration;
using Lilia.Application.Services;
using Lilia.Domain.Interfaces;
using Lilia.Infrastructure.Data;
using Lilia.Infrastructure.Migration;
using Lilia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Lilia.Presentation.Cli
{
    public static class MigrationCliRunner
    {
        public static bool IsCliSubcommand(string[] args)
        {
            if (args.Length == 0)
            {
                return false;
            }

            return args[0].ToLowerInvariant() is "unb-export" or "unb-import" or "unb-seal";
        }

        public static async Task<int> RunAsync(string[] args, CancellationToken ct = default)
        {
            string subcommand = args[0].ToLowerInvariant();
            var parsed = ParseArguments(args[1..]);

            var configuration = new ConfigurationBuilder()
                .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
                .AddEnvironmentVariables()
                .Build();

            return subcommand switch
            {
                "unb-export" => await RunExportAsync(parsed, configuration, ct),
                "unb-import" => await RunImportAsync(parsed, configuration, ct),
                "unb-seal" => await RunSealAsync(parsed, ct),
                _ => 1
            };
        }

        private static async Task<int> RunExportAsync(
            ParsedCliArgs args,
            IConfiguration configuration,
            CancellationToken ct)
        {
            if (!args.TryGetOption("mode", out string? mode) ||
                mode!.ToLowerInvariant() is not ("api" or "scrape"))
            {
                Console.Error.WriteLine("Error: --mode <api|scrape> is required.");
                PrintExportUsage();
                return 1;
            }

            if (!args.TryGetUInt64("guild", out ulong guildId) || guildId == 0)
            {
                Console.Error.WriteLine("Error: --guild <guildId> must be a valid Discord guild ID.");
                PrintExportUsage();
                return 1;
            }

            if (!args.TryGetOption("out", out string? outPath) || string.IsNullOrWhiteSpace(outPath))
            {
                Console.Error.WriteLine("Error: --out <path> is required.");
                PrintExportUsage();
                return 1;
            }

            args.TryGetOption("token", out string? token);
            bool resolveDiscord = args.HasFlag("resolve-discord");

            var options = new UnbExportOptions(
                Mode: mode.ToLowerInvariant(),
                GuildId: guildId,
                OutputPath: outPath,
                ApiToken: token,
                ResolveDiscord: resolveDiscord);

            IUnbExporter exporter;
            HttpClient? httpClient = null;
            try
            {
                if (options.Mode == "api")
                {
                    httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                    exporter = new UnbApiExporter(httpClient, TimeProvider.System);
                }
                else
                {
                    IDiscordGuildMemberResolver? resolver = resolveDiscord
                        ? new DiscordRestMemberResolver(configuration)
                        : null;
                    exporter = new UnbWebScraper(TimeProvider.System, resolver);
                }

                var result = await exporter.ExportAsync(options, ct);
                if (!result.IsSuccess)
                {
                    Console.Error.WriteLine($"Export failed [{result.ErrorCode}]: {result.ErrorMessage}");
                    return 1;
                }

                var summary = result.Value!;
                Console.WriteLine("=== UnbelievaBoat Export Summary ===");
                Console.WriteLine($"Mode                 : {options.Mode}");
                Console.WriteLine($"Guild ID             : {options.GuildId}");
                Console.WriteLine($"Output File          : {summary.OutputPath}");
                Console.WriteLine($"Total Entries        : {summary.EntryCount}");
                Console.WriteLine($"Resolved Users       : {summary.ResolvedCount}");
                Console.WriteLine($"Unresolved Users     : {summary.UnresolvedCount}");
                Console.WriteLine($"Computed Grand Total : {summary.GrandTotal:N0}");
                if (summary.ReportedServerTotal.HasValue)
                {
                    Console.WriteLine($"Reported Server Total: {summary.ReportedServerTotal.Value:N0}");
                }
                Console.WriteLine($"SHA-256 Checksum     : {summary.ChecksumSha256}");

                if (summary.Warnings.Count > 0)
                {
                    Console.WriteLine("Warnings:");
                    foreach (string warning in summary.Warnings)
                    {
                        Console.WriteLine($"  - {warning}");
                    }
                }

                return 0;
            }
            finally
            {
                httpClient?.Dispose();
            }
        }

        private static async Task<int> RunImportAsync(
            ParsedCliArgs args,
            IConfiguration configuration,
            CancellationToken ct)
        {
            if (!args.TryGetUInt64("guild", out ulong guildId) || guildId == 0)
            {
                Console.Error.WriteLine("Error: --guild <guildId> must be a valid Discord guild ID.");
                PrintImportUsage();
                return 1;
            }

            if (!args.TryGetOption("file", out string? filePath) || string.IsNullOrWhiteSpace(filePath))
            {
                Console.Error.WriteLine("Error: --file <path> is required.");
                PrintImportUsage();
                return 1;
            }

            bool dryRun = args.HasFlag("dry-run");
            bool overwrite = args.HasFlag("overwrite");
            bool clampNegative = args.HasFlag("clamp-negative");

            if (!args.TryGetUInt64("admin", out ulong adminUserId) || (!dryRun && adminUserId == 0))
            {
                Console.Error.WriteLine("Error: --admin <adminUserId> must be a valid Discord user ID.");
                PrintImportUsage();
                return 1;
            }

            string? connectionString = configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                Console.Error.WriteLine("Error: ConnectionStrings:DefaultConnection is not configured.");
                return 1;
            }

            var services = new ServiceCollection();
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<SqlitePragmaConnectionInterceptor>();
            services.AddDbContext<LiliaDBContext>((sp, options) =>
                options.UseSqlite(connectionString)
                       .AddInterceptors(sp.GetRequiredService<SqlitePragmaConnectionInterceptor>()));
            services.AddSingleton<IEconomyLockManager, EconomyLockManager>();
            services.AddScoped<IEconomyRepository, EconomyRepository>();
            services.AddScoped<IEconomyUnitOfWork, EconomyUnitOfWork>();
            services.AddScoped<IEconomyMigrationService, EconomyMigrationService>();

            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();

            var db = scope.ServiceProvider.GetRequiredService<LiliaDBContext>();
            await db.Database.MigrateAsync(ct);

            var migrationService = scope.ServiceProvider.GetRequiredService<IEconomyMigrationService>();

            var previewResult = await migrationService.PreviewUnbImportAsync(guildId, filePath, ct);
            if (!previewResult.IsSuccess)
            {
                Console.Error.WriteLine($"Preview failed [{previewResult.ErrorCode}]: {previewResult.ErrorMessage}");
                return 1;
            }

            var preview = previewResult.Value!;
            Console.WriteLine("=== UnbelievaBoat Import Reconciliation Preview ===");
            Console.WriteLine($"Guild ID             : {guildId}");
            Console.WriteLine($"Snapshot File        : {filePath}");
            Console.WriteLine($"Matched Users        : {preview.MatchedUsers}");
            Console.WriteLine($"Unresolved Users     : {preview.UnresolvedUsers}");
            Console.WriteLine($"Snapshot Grand Total : {preview.SnapshotGrandTotal:N0}");
            Console.WriteLine($"Current DB Supply    : {preview.CurrentDbTotal:N0}");

            if (preview.Warnings.Count > 0)
            {
                Console.WriteLine("Warnings:");
                foreach (string warning in preview.Warnings)
                {
                    Console.WriteLine($"  - {warning}");
                }
            }

            if (dryRun)
            {
                Console.WriteLine("Dry-run complete. No database changes were made.");
                return 0;
            }

            var commitResult = await migrationService.CommitUnbImportAsync(
                guildId,
                adminUserId,
                filePath,
                overwriteExisting: overwrite,
                clampNegativeBalances: clampNegative,
                ct: ct);

            if (!commitResult.IsSuccess)
            {
                Console.Error.WriteLine($"Import commit failed [{commitResult.ErrorCode}]: {commitResult.ErrorMessage}");
                return 1;
            }

            var committed = commitResult.Value!;
            Console.WriteLine("=== UnbelievaBoat Import Commit Result ===");
            Console.WriteLine($"Already Applied      : {committed.AlreadyApplied}");
            Console.WriteLine($"Accounts Updated     : {committed.AccountsUpdated}");
            Console.WriteLine($"Imported Total Supply: {committed.ImportedTotalSupply:N0}");
            Console.WriteLine($"SHA-256 Checksum     : {committed.ChecksumSha256}");
            return 0;
        }

        private static async Task<int> RunSealAsync(ParsedCliArgs args, CancellationToken ct)
        {
            if (!args.TryGetOption("file", out string? filePath) || string.IsNullOrWhiteSpace(filePath))
            {
                Console.Error.WriteLine("Error: --file <path> is required.");
                Console.Error.WriteLine("Usage: unb-seal --file <path>");
                return 1;
            }

            if (!File.Exists(filePath))
            {
                Console.Error.WriteLine($"Error: Snapshot file not found: '{filePath}'.");
                return 1;
            }

            UnbSnapshot? snapshot;
            try
            {
                snapshot = await UnbSnapshotSerializer.DeserializeAsync(filePath, ct);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: Failed to parse snapshot JSON: {ex.Message}");
                return 1;
            }

            if (snapshot is null || snapshot.Entries is null)
            {
                Console.Error.WriteLine("Error: Snapshot file is empty or missing entries.");
                return 1;
            }

            if (snapshot.GuildId == 0)
            {
                Console.Error.WriteLine("Error: Snapshot GuildId must be non-zero.");
                return 1;
            }

            bool isScrapeMode = string.Equals(snapshot.SourceMode, "scrape", StringComparison.OrdinalIgnoreCase);
            var seenUserIds = new HashSet<ulong>();
            var normalizedEntries = new List<UnbSnapshotEntry>(snapshot.Entries.Count);
            int unresolvedCount = 0;

            foreach (var entry in snapshot.Entries)
            {
                bool totalsValid = checked(entry.Cash + entry.Bank) == entry.Total ||
                                   (isScrapeMode && entry.Cash == entry.Total && entry.Bank == 0);
                if (!totalsValid)
                {
                    Console.Error.WriteLine(
                        $"Error: Entry '{entry.UserId?.ToString() ?? entry.Username ?? "unknown"}' has invalid totals (cash={entry.Cash}, bank={entry.Bank}, total={entry.Total}).");
                    return 1;
                }

                if (entry.UserId.HasValue && entry.UserId.Value != 0)
                {
                    if (!seenUserIds.Add(entry.UserId.Value))
                    {
                        Console.Error.WriteLine($"Error: Duplicate UserId {entry.UserId.Value} found in snapshot.");
                        return 1;
                    }

                    normalizedEntries.Add(entry with { ResolutionStatus = "Resolved" });
                }
                else
                {
                    unresolvedCount++;
                    normalizedEntries.Add(entry with { ResolutionStatus = "Unresolved" });
                }
            }

            var sealedSnapshot = UnbSnapshotSerializer.Seal(snapshot with { Entries = normalizedEntries });
            await UnbSnapshotSerializer.SerializeAsync(filePath, sealedSnapshot, ct);

            Console.WriteLine("=== UnbelievaBoat Snapshot Sealed ===");
            Console.WriteLine($"File                 : {filePath}");
            Console.WriteLine($"Guild ID             : {sealedSnapshot.GuildId}");
            Console.WriteLine($"Total Entries        : {sealedSnapshot.Entries.Count}");
            Console.WriteLine($"Unresolved Entries   : {unresolvedCount}");
            Console.WriteLine($"Recomputed GrandTotal: {sealedSnapshot.GrandTotal:N0}");
            Console.WriteLine($"New SHA-256 Checksum : {sealedSnapshot.ChecksumSha256}");

            if (unresolvedCount > 0)
            {
                Console.Error.WriteLine(
                    $"Warning: {unresolvedCount} entry/entries remain unresolved. Resolve them before running 'unb-import'.");
            }

            return 0;
        }

        private static void PrintExportUsage()
        {
            Console.Error.WriteLine(
                "Usage: unb-export --mode <api|scrape> --guild <guildId> --out <path> [--token <unbToken>] [--resolve-discord]");
        }

        private static void PrintImportUsage()
        {
            Console.Error.WriteLine(
                "Usage: unb-import --guild <guildId> --file <path> --admin <adminUserId> [--dry-run] [--overwrite] [--clamp-negative]");
        }

        private static ParsedCliArgs ParseArguments(string[] args)
        {
            var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < args.Length; i++)
            {
                string current = args[i];
                if (!current.StartsWith("--", StringComparison.Ordinal))
                {
                    continue;
                }

                string key = current[2..];
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    options[key] = args[++i];
                }
                else
                {
                    flags.Add(key);
                }
            }

            return new ParsedCliArgs(options, flags);
        }

        private sealed class ParsedCliArgs
        {
            private readonly Dictionary<string, string> _options;
            private readonly HashSet<string> _flags;

            public ParsedCliArgs(Dictionary<string, string> options, HashSet<string> flags)
            {
                _options = options;
                _flags = flags;
            }

            public bool HasFlag(string name) => _flags.Contains(name);

            public bool TryGetOption(string name, out string? value) =>
                _options.TryGetValue(name, out value);

            public bool TryGetUInt64(string name, out ulong value)
            {
                value = 0;
                return _options.TryGetValue(name, out string? raw) &&
                       ulong.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value);
            }
        }
    }
}
