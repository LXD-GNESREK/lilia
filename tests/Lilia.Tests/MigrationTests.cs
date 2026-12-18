using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Lilia.Application.DTOs;
using Lilia.Application.Migration;
using Lilia.Application.Services;
using Lilia.Domain.Enums;
using Lilia.Infrastructure.Data;
using Lilia.Infrastructure.Migration;
using Lilia.Presentation.Cli;
using Lilia.Tests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lilia.Tests
{
    public sealed class MigrationTests
    {
        private const ulong GuildId = 700_000_000_000_000_001UL;
        private const ulong OtherGuildId = 700_000_000_000_000_999UL;
        private const ulong AdminUser = 400_000_000_000_000_001UL;
        private const ulong User1 = 200_000_000_000_000_001UL;
        private const ulong User2 = 200_000_000_000_000_002UL;
        private const ulong User3 = 200_000_000_000_000_003UL;

        [Fact]
        public async Task SnapshotSerializer_RoundTripAndTamperDetection_Works()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"unb-snap-{Guid.NewGuid():N}.json");
            try
            {
                var sealedSnap = UnbSnapshotSerializer.Seal(new UnbSnapshot(
                    GuildId: GuildId,
                    ExportedAtUtc: new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc),
                    SourceMode: "api",
                    ReportedServerTotal: 1500,
                    GrandTotal: 0,
                    Entries:
                    [
                        new UnbSnapshotEntry(User1, "alice", 200, 800, 1000, "Resolved"),
                        new UnbSnapshotEntry(User2, "bob", 500, 0, 500, "Resolved")
                    ],
                    ChecksumSha256: string.Empty));

                Assert.Equal(1500L, sealedSnap.GrandTotal);
                Assert.True(UnbSnapshotSerializer.VerifyChecksum(sealedSnap));

                await UnbSnapshotSerializer.SerializeAsync(tempFile, sealedSnap);
                var reloaded = await UnbSnapshotSerializer.DeserializeAsync(tempFile);
                Assert.NotNull(reloaded);
                Assert.True(UnbSnapshotSerializer.VerifyChecksum(reloaded!));

                // Tamper with an entry balance -> checksum must fail
                var tamperedEntry = reloaded! with
                {
                    Entries =
                    [
                        reloaded.Entries[0] with { Cash = 201, Total = 1001 },
                        reloaded.Entries[1]
                    ]
                };
                Assert.False(UnbSnapshotSerializer.VerifyChecksum(tamperedEntry));

                // Tamper with GrandTotal -> checksum must fail
                var tamperedTotal = reloaded with { GrandTotal = 9999 };
                Assert.False(UnbSnapshotSerializer.VerifyChecksum(tamperedTotal));
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        [Fact]
        public async Task UnbApiExporter_HandlesEnvelopePagination_And429RetryAfter()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"unb-api-envelope-{Guid.NewGuid():N}.json");
            var recordedDelays = new List<TimeSpan>();
            int callCount = 0;

            var handler = new StubHttpMessageHandler((req, _) =>
            {
                callCount++;
                Assert.Equal("test-secret-token", req.Headers.GetValues("Authorization").Single());

                if (callCount == 1)
                {
                    // Page 1 returns 429 with Retry-After: 3 seconds
                    var rateLimit = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    rateLimit.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(3));
                    return Task.FromResult(rateLimit);
                }

                if (req.RequestUri!.Query.Contains("page=1", StringComparison.Ordinal))
                {
                    const string page1 = """
                    {
                      "users": [
                        { "user_id": "200000000000000001", "cash": 100, "bank": 400, "total": 500 }
                      ],
                      "total_pages": 2
                    }
                    """;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(page1, Encoding.UTF8, "application/json")
                    });
                }

                const string page2 = """
                {
                  "users": [
                    { "user_id": "200000000000000002", "cash": 250, "bank": 750, "total": 1000 }
                  ],
                  "total_pages": 2
                }
                """;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(page2, Encoding.UTF8, "application/json")
                });
            });

            try
            {
                using var httpClient = new HttpClient(handler);
                var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
                var exporter = new UnbApiExporter(
                    httpClient,
                    fakeTime,
                    delayAsync: (delay, _) =>
                    {
                        recordedDelays.Add(delay);
                        return Task.CompletedTask;
                    });

                var result = await exporter.ExportAsync(new UnbExportOptions(
                    Mode: "api",
                    GuildId: GuildId,
                    OutputPath: tempFile,
                    ApiToken: "test-secret-token"));

                Assert.True(result.IsSuccess, result.ErrorMessage);
                Assert.Single(recordedDelays);
                Assert.Equal(TimeSpan.FromSeconds(3), recordedDelays[0]);
                Assert.Equal(2, result.Value!.EntryCount);
                Assert.Equal(2, result.Value!.ResolvedCount);
                Assert.Equal(0, result.Value!.UnresolvedCount);
                Assert.Equal(1500L, result.Value!.GrandTotal);

                var snapshot = await UnbSnapshotSerializer.DeserializeAsync(tempFile);
                Assert.NotNull(snapshot);
                Assert.True(UnbSnapshotSerializer.VerifyChecksum(snapshot!));
                Assert.Equal(1500L, snapshot!.GrandTotal);
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        [Fact]
        public async Task UnbApiExporter_HandlesRawArrayPagination()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"unb-api-array-{Guid.NewGuid():N}.json");

            var handler = new StubHttpMessageHandler((req, _) =>
            {
                const string arrayPayload = """
                [
                  { "user_id": "200000000000000001", "cash": 300, "bank": 200, "total": 500 },
                  { "user_id": "200000000000000002", "cash": 0, "bank": 1200, "total": 1200 }
                ]
                """;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(arrayPayload, Encoding.UTF8, "application/json")
                });
            });

            try
            {
                using var httpClient = new HttpClient(handler);
                var exporter = new UnbApiExporter(httpClient, new FakeTimeProvider(DateTimeOffset.UtcNow));

                var result = await exporter.ExportAsync(new UnbExportOptions("api", GuildId, tempFile, "tok"));
                Assert.True(result.IsSuccess, result.ErrorMessage);
                Assert.Equal(2, result.Value!.EntryCount);
                Assert.Equal(1700L, result.Value!.GrandTotal);
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        [Fact]
        public void UnbLeaderboardParser_ParsesXhrJson_AndHtmlFallbackWithUnresolvedUsers()
        {
            const string xhrJson = """
            {
              "total_balance": 2500,
              "users": [
                { "user_id": "200000000000000001", "username": "vader", "cash": 500, "bank": 1500, "total": 2000 },
                { "username": "tarkin", "total": 500 }
              ]
            }
            """;

            var xhrEntries = UnbLeaderboardParser.ParseXhrLeaderboardJson(xhrJson, out long? xhrTotal);
            Assert.Equal(2500L, xhrTotal);
            Assert.Equal(2, xhrEntries.Count);
            Assert.Equal(User1, xhrEntries[0].UserId);
            Assert.Equal("Resolved", xhrEntries[0].ResolutionStatus);
            Assert.Null(xhrEntries[1].UserId);
            Assert.Equal("tarkin", xhrEntries[1].Username);
            Assert.Equal("Unresolved", xhrEntries[1].ResolutionStatus);
            Assert.Equal(500L, xhrEntries[1].Cash);
            Assert.Equal(0L, xhrEntries[1].Bank);

            const string html = """
            <html>
              <body>
                <div class="summary">Total Economy: ₡12,450</div>
                <table>
                  <tr class="leaderboard-row" data-user-id="200000000000000001">
                    <td class="username">Admiral Piett</td>
                    <td class="total-balance">₡10,000</td>
                  </tr>
                  <tr class="leaderboard-row">
                    <td class="username">Captain Needa</td>
                    <td class="total-balance">₡2,450</td>
                  </tr>
                </table>
              </body>
            </html>
            """;

            var htmlEntries = UnbLeaderboardParser.ParseLeaderboardHtml(html, out long? htmlTotal);
            Assert.Equal(12450L, htmlTotal);
            Assert.Equal(2, htmlEntries.Count);
            Assert.Equal(User1, htmlEntries[0].UserId);
            Assert.Equal("Resolved", htmlEntries[0].ResolutionStatus);
            Assert.Equal(10000L, htmlEntries[0].Total);
            Assert.Null(htmlEntries[1].UserId);
            Assert.Equal("Captain Needa", htmlEntries[1].Username);
            Assert.Equal("Unresolved", htmlEntries[1].ResolutionStatus);
            Assert.Equal(2450L, htmlEntries[1].Total);
        }

        [Fact]
        public async Task MigrationService_PreviewAndFailClosedValidation_RejectsInvalidSnapshotsAtomically()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();
            string tempDir = Path.Combine(Path.GetTempPath(), $"unb-mig-tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            try
            {
                // 1. Preview with unresolved user + negative balance reports warnings without mutating DB
                string mixedFile = Path.Combine(tempDir, "mixed.json");
                var mixedSnap = UnbSnapshotSerializer.Seal(new UnbSnapshot(
                    GuildId,
                    DateTime.UtcNow,
                    "scrape",
                    ReportedServerTotal: 900,
                    GrandTotal: 0,
                    Entries:
                    [
                        new UnbSnapshotEntry(User1, "alice", 1000, 0, 1000, "Resolved"),
                        new UnbSnapshotEntry(null, "ghost", -100, 0, -100, "Unresolved")
                    ],
                    ChecksumSha256: string.Empty));
                await UnbSnapshotSerializer.SerializeAsync(mixedFile, mixedSnap);

                await using (var scope = fixture.CreateScope())
                {
                    var mig = scope.ServiceProvider.GetRequiredService<IEconomyMigrationService>();
                    var preview = await mig.PreviewUnbImportAsync(GuildId, mixedFile);

                    Assert.True(preview.IsSuccess, preview.ErrorMessage);
                    Assert.Equal(1, preview.Value!.MatchedUsers);
                    Assert.Equal(1, preview.Value!.UnresolvedUsers);
                    Assert.Equal(900L, preview.Value!.SnapshotGrandTotal);
                    Assert.Equal(0L, preview.Value!.CurrentDbTotal);
                    Assert.Contains(preview.Value!.Warnings, w => w.Contains("Negative balance", StringComparison.OrdinalIgnoreCase));
                    Assert.Contains(preview.Value!.Warnings, w => w.Contains("unresolved", StringComparison.OrdinalIgnoreCase));

                    // Commit must fail closed due to unresolved user
                    var unresolvedCommit = await mig.CommitUnbImportAsync(GuildId, AdminUser, mixedFile, overwriteExisting: false);
                    Assert.False(unresolvedCommit.IsSuccess);
                    Assert.Equal(EconomyErrorCodes.UnresolvedUsersPresent, unresolvedCommit.ErrorCode);
                }

                // 2. Corrupted checksum rejected
                string corruptedFile = Path.Combine(tempDir, "corrupted.json");
                var corruptedSnap = mixedSnap with { ChecksumSha256 = new string('a', 64) };
                await UnbSnapshotSerializer.SerializeAsync(corruptedFile, corruptedSnap);

                // 3. Guild ID mismatch rejected
                string wrongGuildFile = Path.Combine(tempDir, "wrong-guild.json");
                var wrongGuildSnap = UnbSnapshotSerializer.Seal(new UnbSnapshot(
                    OtherGuildId, DateTime.UtcNow, "api", null, 0,
                    [new UnbSnapshotEntry(User1, null, 100, 0, 100, "Resolved")], string.Empty));
                await UnbSnapshotSerializer.SerializeAsync(wrongGuildFile, wrongGuildSnap);

                // 4. GrandTotal mismatch (even with matching checksum computed directly on bad GrandTotal)
                string badTotalFile = Path.Combine(tempDir, "bad-total.json");
                var rawBadTotal = new UnbSnapshot(
                    GuildId, DateTime.UtcNow, "api", null, GrandTotal: 9999,
                    [new UnbSnapshotEntry(User1, null, 100, 0, 100, "Resolved")], string.Empty);
                var signedBadTotal = rawBadTotal with { ChecksumSha256 = UnbSnapshotSerializer.ComputeChecksum(rawBadTotal) };
                await UnbSnapshotSerializer.SerializeAsync(badTotalFile, signedBadTotal);

                // 5. Negative balance rejected when clampNegativeBalances == false
                string negFile = Path.Combine(tempDir, "negative.json");
                var negSnap = UnbSnapshotSerializer.Seal(new UnbSnapshot(
                    GuildId, DateTime.UtcNow, "api", null, 0,
                    [
                        new UnbSnapshotEntry(User1, "alice", 500, 0, 500, "Resolved"),
                        new UnbSnapshotEntry(User2, "debtor", -200, 0, -200, "Resolved")
                    ], string.Empty));
                await UnbSnapshotSerializer.SerializeAsync(negFile, negSnap);

                await using (var scope = fixture.CreateScope())
                {
                    var mig = scope.ServiceProvider.GetRequiredService<IEconomyMigrationService>();

                    Assert.Equal(EconomyErrorCodes.ChecksumMismatch,
                        (await mig.CommitUnbImportAsync(GuildId, AdminUser, corruptedFile, false)).ErrorCode);
                    Assert.Equal(EconomyErrorCodes.GuildIdMismatch,
                        (await mig.CommitUnbImportAsync(GuildId, AdminUser, wrongGuildFile, false)).ErrorCode);
                    Assert.Equal(EconomyErrorCodes.GrandTotalMismatch,
                        (await mig.CommitUnbImportAsync(GuildId, AdminUser, badTotalFile, false)).ErrorCode);
                    Assert.Equal(EconomyErrorCodes.NegativeBalancesPresent,
                        (await mig.CommitUnbImportAsync(GuildId, AdminUser, negFile, false, clampNegativeBalances: false)).ErrorCode);

                    // DB must remain completely empty after all rejections
                    var db = scope.ServiceProvider.GetRequiredService<LiliaDBContext>();
                    Assert.Equal(0, await db.EconomyAccounts.CountAsync());
                    Assert.Equal(0, await db.EconomyTransactions.CountAsync());
                }
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public async Task MigrationService_Commit_ConservesGrandTotal_IsIdempotent_AndSupportsOverwriteAndClamping()
        {
            await using var fixture = await EconomyTestFixture.CreateAsync();
            string tempDir = Path.Combine(Path.GetTempPath(), $"unb-commit-tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            try
            {
                // 1. Clean multi-user import + exact supply conservation
                string snap1Path = Path.Combine(tempDir, "snap1.json");
                var snap1 = UnbSnapshotSerializer.Seal(new UnbSnapshot(
                    GuildId,
                    DateTime.UtcNow,
                    "api",
                    ReportedServerTotal: 3500,
                    GrandTotal: 0,
                    Entries:
                    [
                        new UnbSnapshotEntry(User1, "alice", 500, 1000, 1500, "Resolved"),
                        new UnbSnapshotEntry(User2, "bob", 2000, 0, 2000, "Resolved")
                    ],
                    ChecksumSha256: string.Empty));
                await UnbSnapshotSerializer.SerializeAsync(snap1Path, snap1);

                await using (var scope = fixture.CreateScope())
                {
                    var mig = scope.ServiceProvider.GetRequiredService<IEconomyMigrationService>();
                    var commit1 = await mig.CommitUnbImportAsync(GuildId, AdminUser, snap1Path, overwriteExisting: false);

                    Assert.True(commit1.IsSuccess, commit1.ErrorMessage);
                    Assert.False(commit1.Value!.AlreadyApplied);
                    Assert.Equal(2, commit1.Value!.AccountsUpdated);
                    Assert.Equal(snap1.GrandTotal, commit1.Value!.ImportedTotalSupply);
                    Assert.Equal(snap1.ChecksumSha256, commit1.Value!.ChecksumSha256);

                    var db = scope.ServiceProvider.GetRequiredService<LiliaDBContext>();
                    long dbSum = await db.EconomyAccounts.Where(a => a.GuildId == GuildId).SumAsync(a => a.Balance);
                    Assert.Equal(snap1.GrandTotal, dbSum);

                    var migrationTxs = await db.EconomyTransactions
                        .Where(t => t.GuildId == GuildId && t.Type == EconomyTransactionType.MigrationImport)
                        .ToListAsync();
                    Assert.Equal(2, migrationTxs.Count);
                    Assert.All(migrationTxs, t => Assert.Equal($"UNB import sha256:{snap1.ChecksumSha256}", t.Reason));

                    // 2. Idempotency: re-running commit with the same snapshot returns AlreadyApplied = true and adds no duplicate rows
                    var commit1Again = await mig.CommitUnbImportAsync(GuildId, AdminUser, snap1Path, overwriteExisting: false);
                    Assert.True(commit1Again.IsSuccess, commit1Again.ErrorMessage);
                    Assert.True(commit1Again.Value!.AlreadyApplied);
                    Assert.Equal(0, commit1Again.Value!.AccountsUpdated);
                    Assert.Equal(snap1.GrandTotal, commit1Again.Value!.ImportedTotalSupply);
                    Assert.Equal(2, await db.EconomyTransactions.CountAsync(t => t.Type == EconomyTransactionType.MigrationImport));
                }

                // 3. New snapshot with existing accounts + negative entry:
                //    - overwriteExisting = false fails with AccountsAlreadyExist
                //    - overwriteExisting = true + clampNegativeBalances = true succeeds cleanly
                string snap2Path = Path.Combine(tempDir, "snap2.json");
                var snap2 = UnbSnapshotSerializer.Seal(new UnbSnapshot(
                    GuildId,
                    DateTime.UtcNow.AddMinutes(5),
                    "api",
                    ReportedServerTotal: null,
                    GrandTotal: 0,
                    Entries:
                    [
                        new UnbSnapshotEntry(User1, "alice", 3000, 0, 3000, "Resolved"),
                        new UnbSnapshotEntry(User3, "charlie", -450, 0, -450, "Resolved")
                    ],
                    ChecksumSha256: string.Empty));
                await UnbSnapshotSerializer.SerializeAsync(snap2Path, snap2);

                await using (var scope = fixture.CreateScope())
                {
                    var mig = scope.ServiceProvider.GetRequiredService<IEconomyMigrationService>();

                    var noOverwrite = await mig.CommitUnbImportAsync(
                        GuildId, AdminUser, snap2Path, overwriteExisting: false, clampNegativeBalances: true);
                    Assert.False(noOverwrite.IsSuccess);
                    Assert.Equal(EconomyErrorCodes.AccountsAlreadyExist, noOverwrite.ErrorCode);

                    var overwriteAndClamp = await mig.CommitUnbImportAsync(
                        GuildId, AdminUser, snap2Path, overwriteExisting: true, clampNegativeBalances: true);
                    Assert.True(overwriteAndClamp.IsSuccess, overwriteAndClamp.ErrorMessage);
                    Assert.False(overwriteAndClamp.Value!.AlreadyApplied);
                    Assert.Equal(2, overwriteAndClamp.Value!.AccountsUpdated);
                    Assert.Equal(3000L, overwriteAndClamp.Value!.ImportedTotalSupply);

                    var db = scope.ServiceProvider.GetRequiredService<LiliaDBContext>();
                    var user1Acc = await db.EconomyAccounts.SingleAsync(a => a.GuildId == GuildId && a.UserId == User1);
                    var user3Acc = await db.EconomyAccounts.SingleAsync(a => a.GuildId == GuildId && a.UserId == User3);
                    Assert.Equal(3000L, user1Acc.Balance);
                    Assert.Equal(0L, user3Acc.Balance);

                    var user1OverwriteTx = await db.EconomyTransactions
                        .Where(t => t.GuildId == GuildId && t.AccountUserId == User1 && t.Type == EconomyTransactionType.MigrationImport)
                        .OrderByDescending(t => t.Id)
                        .FirstAsync();
                    Assert.Equal(1500L, user1OverwriteTx.BalanceBefore);
                    Assert.Equal(3000L, user1OverwriteTx.BalanceAfter);
                }
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public async Task CliSealCommand_ResealsManuallyResolvedScrapeSnapshot()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"unb-seal-{Guid.NewGuid():N}.json");
            try
            {
                // Simulate an admin manually editing a scraped snapshot to fill in UserId (checksum now stale)
                var editedSnapshot = new UnbSnapshot(
                    GuildId: GuildId,
                    ExportedAtUtc: new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc),
                    SourceMode: "scrape",
                    ReportedServerTotal: 750,
                    GrandTotal: 0,
                    Entries:
                    [
                        new UnbSnapshotEntry(User1, "pilot", 750, 0, 750, "Unresolved")
                    ],
                    ChecksumSha256: "stale-checksum");
                await UnbSnapshotSerializer.SerializeAsync(tempFile, editedSnapshot);

                int exitCode = await MigrationCliRunner.RunAsync(["unb-seal", "--file", tempFile]);
                Assert.Equal(0, exitCode);

                var sealedSnap = await UnbSnapshotSerializer.DeserializeAsync(tempFile);
                Assert.NotNull(sealedSnap);
                Assert.Equal(750L, sealedSnap!.GrandTotal);
                Assert.Equal("Resolved", sealedSnap.Entries[0].ResolutionStatus);
                Assert.True(UnbSnapshotSerializer.VerifyChecksum(sealedSnap));
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        private sealed class StubHttpMessageHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

            public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
            {
                _handler = handler;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return _handler(request, cancellationToken);
            }
        }
    }
}
