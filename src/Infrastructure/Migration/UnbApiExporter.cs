using System.Net;
using System.Net.Http.Headers;
using Lilia.Application.DTOs;
using Lilia.Application.Migration;

namespace Lilia.Infrastructure.Migration
{
    public sealed class UnbApiExporter : IUnbExporter
    {
        private const string BaseUrl = "https://unbelievaboat.com/api/v1";
        private const int PageLimit = 1000;
        private const int MaxRetriesPerPage = 5;
        private const int MaxPagesSafetyCap = 500;

        private readonly HttpClient _httpClient;
        private readonly TimeProvider _timeProvider;
        private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;

        public string Mode => "api";

        public UnbApiExporter(
            HttpClient httpClient,
            TimeProvider timeProvider,
            Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
        {
            _httpClient = httpClient;
            _timeProvider = timeProvider;
            _delayAsync = delayAsync ?? Task.Delay;
        }

        public async Task<Result<UnbExportResult>> ExportAsync(UnbExportOptions options, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(options);

            string? token = !string.IsNullOrWhiteSpace(options.ApiToken)
                ? options.ApiToken.Trim()
                : Environment.GetEnvironmentVariable("UNB_API_TOKEN")?.Trim();

            if (string.IsNullOrWhiteSpace(token))
            {
                return Result<UnbExportResult>.Failure(
                    "MISSING_UNB_TOKEN",
                    "UnbelievaBoat API token is required. Provide --token or set the UNB_API_TOKEN environment variable.");
            }

            if (options.GuildId == 0)
            {
                return Result<UnbExportResult>.Failure("INVALID_GUILD_ID", "GuildId must be a valid non-zero Discord snowflake.");
            }

            var entries = new List<UnbSnapshotEntry>();
            var seenUserIds = new HashSet<ulong>();
            var warnings = new List<string>();

            for (int page = 1; page <= MaxPagesSafetyCap; page++)
            {
                string url = $"{BaseUrl}/guilds/{options.GuildId}/users?sort=total&limit={PageLimit}&page={page}";
                var responseResult = await FetchPageWithRateLimitRetryAsync(url, token, ct);

                if (!responseResult.IsSuccess)
                {
                    return Result<UnbExportResult>.Failure(responseResult.ErrorCode!, responseResult.ErrorMessage!);
                }

                string json = responseResult.Value!;
                var pageEntries = UnbLeaderboardParser.ParseApiPageJson(json, out int? totalPages);

                if (pageEntries.Count == 0)
                {
                    break;
                }

                foreach (var entry in pageEntries)
                {
                    if (entry.UserId.HasValue)
                    {
                        if (!seenUserIds.Add(entry.UserId.Value))
                        {
                            warnings.Add($"Skipped duplicate user {entry.UserId.Value} encountered across pagination boundaries.");
                            continue;
                        }
                    }

                    entries.Add(entry with { ResolutionStatus = entry.UserId.HasValue ? "Resolved" : "Unresolved" });
                }

                if (totalPages.HasValue && page >= totalPages.Value)
                {
                    break;
                }

                if (!totalPages.HasValue && pageEntries.Count < PageLimit)
                {
                    break;
                }
            }

            var snapshot = UnbSnapshotSerializer.Seal(new UnbSnapshot(
                GuildId: options.GuildId,
                ExportedAtUtc: _timeProvider.GetUtcNow().UtcDateTime,
                SourceMode: "api",
                ReportedServerTotal: null,
                GrandTotal: 0L,
                Entries: entries,
                ChecksumSha256: string.Empty));

            await UnbSnapshotSerializer.SerializeAsync(options.OutputPath, snapshot, ct);

            int resolvedCount = snapshot.Entries.Count(e => e.UserId.HasValue && e.ResolutionStatus == "Resolved");
            int unresolvedCount = snapshot.Entries.Count - resolvedCount;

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

        private async Task<Result<string>> FetchPageWithRateLimitRetryAsync(
            string url,
            string token,
            CancellationToken ct)
        {
            for (int attempt = 0; attempt <= MaxRetriesPerPage; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("Authorization", token);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                using var response = await _httpClient.SendAsync(request, ct);

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    if (attempt == MaxRetriesPerPage)
                    {
                        return Result<string>.Failure(
                            "UNB_RATE_LIMITED",
                            $"UnbelievaBoat API rate limit exceeded after {MaxRetriesPerPage} retries.");
                    }

                    TimeSpan retryDelay = ResolveRetryAfterDelay(response, attempt);
                    await _delayAsync(retryDelay, ct);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    string body = await response.Content.ReadAsStringAsync(ct);
                    string snippet = body.Length > 200 ? body[..200] : body;
                    return Result<string>.Failure(
                        "UNB_API_ERROR",
                        $"UnbelievaBoat API returned HTTP {(int)response.StatusCode} ({response.StatusCode}): {snippet}");
                }

                string payload = await response.Content.ReadAsStringAsync(ct);
                return Result<string>.Success(payload);
            }

            return Result<string>.Failure("UNB_RATE_LIMITED", "UnbelievaBoat API request failed after retries.");
        }

        private TimeSpan ResolveRetryAfterDelay(HttpResponseMessage response, int attempt)
        {
            if (response.Headers.RetryAfter is { } retryAfter)
            {
                if (retryAfter.Delta.HasValue && retryAfter.Delta.Value > TimeSpan.Zero)
                {
                    return retryAfter.Delta.Value;
                }

                if (retryAfter.Date.HasValue)
                {
                    TimeSpan delta = retryAfter.Date.Value - _timeProvider.GetUtcNow();
                    if (delta > TimeSpan.Zero)
                    {
                        return delta;
                    }
                }
            }

            double backoffSeconds = Math.Pow(2, attempt + 1);
            return TimeSpan.FromSeconds(backoffSeconds);
        }
    }
}
