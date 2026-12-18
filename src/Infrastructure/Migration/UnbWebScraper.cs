using System.Collections.Concurrent;
using Lilia.Application.DTOs;
using Lilia.Application.Migration;
using Microsoft.Playwright;

namespace Lilia.Infrastructure.Migration
{
    public sealed class UnbWebScraper : IUnbExporter
    {
        private const int MaxPagesSafetyCap = 200;
        private static readonly TimeSpan PolitePaginationDelay = TimeSpan.FromMilliseconds(750);

        private readonly TimeProvider _timeProvider;
        private readonly IDiscordGuildMemberResolver? _memberResolver;

        public string Mode => "scrape";

        public UnbWebScraper(
            TimeProvider timeProvider,
            IDiscordGuildMemberResolver? memberResolver = null)
        {
            _timeProvider = timeProvider;
            _memberResolver = memberResolver;
        }

        public async Task<Result<UnbExportResult>> ExportAsync(UnbExportOptions options, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(options);

            if (options.GuildId == 0)
            {
                return Result<UnbExportResult>.Failure("INVALID_GUILD_ID", "GuildId must be a valid non-zero Discord snowflake.");
            }

            var xhrPayloads = new ConcurrentQueue<string>();
            var domHtmlPages = new List<string>();
            var warnings = new List<string>();

            try
            {
                using var playwright = await Playwright.CreateAsync();
                await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
                {
                    Headless = true
                });

                var page = await browser.NewPageAsync();

                page.Response += async (_, response) =>
                {
                    try
                    {
                        if (response.Status != 200)
                        {
                            return;
                        }

                        string contentType = response.Headers.TryGetValue("content-type", out string? ctHeader)
                            ? ctHeader
                            : string.Empty;

                        if (!contentType.Contains("application/json", StringComparison.OrdinalIgnoreCase))
                        {
                            return;
                        }

                        if (!response.Url.Contains(options.GuildId.ToString(), StringComparison.Ordinal) &&
                            !response.Url.Contains("leaderboard", StringComparison.OrdinalIgnoreCase))
                        {
                            return;
                        }

                        string body = await response.TextAsync();
                        if (!string.IsNullOrWhiteSpace(body))
                        {
                            xhrPayloads.Enqueue(body);
                        }
                    }
                    catch
                    {
                        // Ignore unreadable responses during background interception.
                    }
                };

                string leaderboardUrl = $"https://unbelievaboat.com/leaderboard/{options.GuildId}";
                await page.GotoAsync(leaderboardUrl, new PageGotoOptions
                {
                    WaitUntil = WaitUntilState.NetworkIdle,
                    Timeout = 30_000
                });

                for (int pageNum = 1; pageNum <= MaxPagesSafetyCap; pageNum++)
                {
                    ct.ThrowIfCancellationRequested();

                    domHtmlPages.Add(await page.ContentAsync());

                    var nextButton = page.Locator(
                        "button[aria-label*='Next' i], a[aria-label*='Next' i], button:has-text('Next'), a:has-text('Next'), .pagination-next:not(.disabled)").First;

                    if (await nextButton.CountAsync() == 0 || !await nextButton.IsVisibleAsync() || !await nextButton.IsEnabledAsync())
                    {
                        break;
                    }

                    string? disabledAttr = await nextButton.GetAttributeAsync("disabled");
                    string? ariaDisabled = await nextButton.GetAttributeAsync("aria-disabled");
                    if (disabledAttr is not null || string.Equals(ariaDisabled, "true", StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }

                    await nextButton.ClickAsync();
                    await Task.Delay(PolitePaginationDelay, ct);
                    await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Result<UnbExportResult>.Failure(
                    "PLAYWRIGHT_SCRAPE_FAILED",
                    $"Playwright scrape failed: {ex.Message}. Ensure Chromium is installed via 'playwright.sh install chromium'.");
            }

            long? reportedServerTotal = null;
            var collectedEntries = new List<UnbSnapshotEntry>();
            var seenIds = new HashSet<ulong>();
            var seenUsernames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Prefer structured XHR JSON payloads captured during navigation.
            while (xhrPayloads.TryDequeue(out string? payload))
            {
                var parsed = UnbLeaderboardParser.ParseXhrLeaderboardJson(payload, out long? xhrTotal);
                if (xhrTotal.HasValue && !reportedServerTotal.HasValue)
                {
                    reportedServerTotal = xhrTotal;
                }

                foreach (var entry in parsed)
                {
                    AddEntryDeduplicated(entry, collectedEntries, seenIds, seenUsernames);
                }
            }

            // 2. Parse DOM HTML pages for server total and fallback entries if XHR did not capture rows.
            foreach (string html in domHtmlPages)
            {
                var domEntries = UnbLeaderboardParser.ParseLeaderboardHtml(html, out long? domTotal);
                if (domTotal.HasValue && !reportedServerTotal.HasValue)
                {
                    reportedServerTotal = domTotal;
                }

                if (collectedEntries.Count == 0)
                {
                    foreach (var entry in domEntries)
                    {
                        AddEntryDeduplicated(entry, collectedEntries, seenIds, seenUsernames);
                    }
                }
            }

            // 3. Optional Discord guild member username resolution (--resolve-discord).
            if (options.ResolveDiscord && _memberResolver is not null && collectedEntries.Any(e => !e.UserId.HasValue))
            {
                var nameToId = await _memberResolver.ResolveUniqueMemberNamesAsync(options.GuildId, ct);
                for (int i = 0; i < collectedEntries.Count; i++)
                {
                    var entry = collectedEntries[i];
                    if (entry.UserId.HasValue || string.IsNullOrWhiteSpace(entry.Username))
                    {
                        continue;
                    }

                    string lookupKey = entry.Username.Trim().ToLowerInvariant();
                    if (nameToId.TryGetValue(lookupKey, out ulong resolvedId) && seenIds.Add(resolvedId))
                    {
                        collectedEntries[i] = entry with
                        {
                            UserId = resolvedId,
                            ResolutionStatus = "Resolved"
                        };
                    }
                }
            }

            var snapshot = UnbSnapshotSerializer.Seal(new UnbSnapshot(
                GuildId: options.GuildId,
                ExportedAtUtc: _timeProvider.GetUtcNow().UtcDateTime,
                SourceMode: "scrape",
                ReportedServerTotal: reportedServerTotal,
                GrandTotal: 0L,
                Entries: collectedEntries,
                ChecksumSha256: string.Empty));

            await UnbSnapshotSerializer.SerializeAsync(options.OutputPath, snapshot, ct);

            int resolvedCount = snapshot.Entries.Count(e => e.UserId.HasValue && e.ResolutionStatus == "Resolved");
            int unresolvedCount = snapshot.Entries.Count - resolvedCount;

            if (unresolvedCount > 0)
            {
                warnings.Add(
                    $"{unresolvedCount} entry/entries could not be resolved to Discord UserIds. Fill in their UserId and set ResolutionStatus to \"Resolved\", then run 'unb-seal --file \"{options.OutputPath}\"' before importing.");
            }

            if (reportedServerTotal.HasValue && reportedServerTotal.Value != snapshot.GrandTotal)
            {
                warnings.Add(
                    $"Discrepancy detected: ReportedServerTotal ({reportedServerTotal.Value:N0}) != Scraped GrandTotal ({snapshot.GrandTotal:N0}).");
            }

            return Result<UnbExportResult>.Success(new UnbExportResult(
                OutputPath: options.OutputPath,
                EntryCount: snapshot.Entries.Count,
                ResolvedCount: resolvedCount,
                UnresolvedCount: unresolvedCount,
                GrandTotal: snapshot.GrandTotal,
                ReportedServerTotal: snapshot.ReportedServerTotal,
                ChecksumSha256: snapshot.ChecksumSha256,
                Warnings: warnings));
        }

        private static void AddEntryDeduplicated(
            UnbSnapshotEntry entry,
            List<UnbSnapshotEntry> target,
            HashSet<ulong> seenIds,
            HashSet<string> seenUsernames)
        {
            if (entry.UserId.HasValue && entry.UserId.Value != 0)
            {
                if (seenIds.Add(entry.UserId.Value))
                {
                    target.Add(entry);
                }
            }
            else if (!string.IsNullOrWhiteSpace(entry.Username))
            {
                if (seenUsernames.Add(entry.Username))
                {
                    target.Add(entry);
                }
            }
        }
    }
}
