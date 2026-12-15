using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lilia.Application.Migration;

namespace Lilia.Infrastructure.Migration
{
    public static partial class UnbLeaderboardParser
    {
        public static IReadOnlyList<UnbSnapshotEntry> ParseApiPageJson(string json, out int? totalPages)
        {
            totalPages = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                return Array.Empty<UnbSnapshotEntry>();
            }

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            JsonElement usersElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                usersElement = root;
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                if (TryGetPropertyIgnoreCase(root, "total_pages", out var tpElem) ||
                    TryGetPropertyIgnoreCase(root, "totalPages", out tpElem))
                {
                    if (TryReadInt32(tpElem, out int parsedPages))
                    {
                        totalPages = parsedPages;
                    }
                }

                if (!TryGetPropertyIgnoreCase(root, "users", out usersElement) &&
                    !TryGetPropertyIgnoreCase(root, "data", out usersElement))
                {
                    return Array.Empty<UnbSnapshotEntry>();
                }
            }
            else
            {
                return Array.Empty<UnbSnapshotEntry>();
            }

            if (usersElement.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<UnbSnapshotEntry>();
            }

            var results = new List<UnbSnapshotEntry>();
            foreach (var item in usersElement.EnumerateArray())
            {
                if (TryParseUserJsonObject(item, out var entry))
                {
                    results.Add(entry!);
                }
            }

            return results;
        }

        public static IReadOnlyList<UnbSnapshotEntry> ParseXhrLeaderboardJson(string json, out long? reportedServerTotal)
        {
            reportedServerTotal = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                return Array.Empty<UnbSnapshotEntry>();
            }

            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (root.ValueKind == JsonValueKind.Object)
                {
                    if ((TryGetPropertyIgnoreCase(root, "total_balance", out var totalElem) ||
                         TryGetPropertyIgnoreCase(root, "server_total", out totalElem) ||
                         TryGetPropertyIgnoreCase(root, "total_economy", out totalElem) ||
                         TryGetPropertyIgnoreCase(root, "grand_total", out totalElem)) &&
                        TryReadInt64(totalElem, out long parsedTotal))
                    {
                        reportedServerTotal = parsedTotal;
                    }
                }

                return ParseApiPageJson(json, out _);
            }
            catch (JsonException)
            {
                return Array.Empty<UnbSnapshotEntry>();
            }
        }

        public static IReadOnlyList<UnbSnapshotEntry> ParseLeaderboardHtml(string html, out long? reportedServerTotal)
        {
            reportedServerTotal = null;
            if (string.IsNullOrWhiteSpace(html))
            {
                return Array.Empty<UnbSnapshotEntry>();
            }

            // Extract reported server total if present in header/banner.
            var totalMatch = ServerTotalRegex().Match(html);
            if (totalMatch.Success && TryParseBalanceString(totalMatch.Groups["amount"].Value, out long parsedServerTotal))
            {
                reportedServerTotal = parsedServerTotal;
            }

            var entries = new List<UnbSnapshotEntry>();

            // Match structured leaderboard rows (table <tr> or div leaderboard-row with data-user-id / username / balance).
            foreach (Match rowMatch in LeaderboardRowRegex().Matches(html))
            {
                string rowHtml = rowMatch.Value;

                ulong? userId = null;
                var idMatch = DataUserIdRegex().Match(rowHtml);
                if (idMatch.Success &&
                    ulong.TryParse(idMatch.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsedId) &&
                    parsedId != 0)
                {
                    userId = parsedId;
                }

                var userMatch = UsernameElementRegex().Match(rowHtml);
                var balanceMatch = BalanceElementRegex().Match(rowHtml);

                if (!balanceMatch.Success)
                {
                    continue;
                }

                string? username = userMatch.Success
                    ? WebUtility.HtmlDecode(StripTags(userMatch.Groups["name"].Value)).Trim()
                    : null;

                if (string.IsNullOrWhiteSpace(username))
                {
                    username = null;
                }

                string rawBalance = WebUtility.HtmlDecode(StripTags(balanceMatch.Groups["balance"].Value)).Trim();
                if (!TryParseBalanceString(rawBalance, out long total))
                {
                    continue;
                }

                // Try optional separate cash & bank elements if present.
                long cash = total;
                long bank = 0;

                var cashMatch = CashElementRegex().Match(rowHtml);
                var bankMatch = BankElementRegex().Match(rowHtml);
                if (cashMatch.Success &&
                    bankMatch.Success &&
                    TryParseBalanceString(WebUtility.HtmlDecode(StripTags(cashMatch.Groups["cash"].Value)), out long parsedCash) &&
                    TryParseBalanceString(WebUtility.HtmlDecode(StripTags(bankMatch.Groups["bank"].Value)), out long parsedBank) &&
                    parsedCash + parsedBank == total)
                {
                    cash = parsedCash;
                    bank = parsedBank;
                }

                string status = userId.HasValue ? "Resolved" : "Unresolved";
                entries.Add(new UnbSnapshotEntry(userId, username, cash, bank, total, status));
            }

            return entries;
        }

        public static bool TryParseBalanceString(string? raw, out long value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string trimmed = raw.Trim();
            bool isNegative = false;
            var digits = new System.Text.StringBuilder(trimmed.Length);

            foreach (char ch in trimmed)
            {
                if (ch == '-' && digits.Length == 0)
                {
                    isNegative = true;
                }
                else if (char.IsAsciiDigit(ch))
                {
                    digits.Append(ch);
                }
            }

            if (digits.Length == 0)
            {
                return false;
            }

            string numberStr = isNegative ? "-" + digits : digits.ToString();
            return long.TryParse(numberStr, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryParseUserJsonObject(JsonElement item, out UnbSnapshotEntry? entry)
        {
            entry = null;
            if (item.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            ulong? userId = null;
            if ((TryGetPropertyIgnoreCase(item, "user_id", out var idElem) ||
                 TryGetPropertyIgnoreCase(item, "userId", out idElem) ||
                 TryGetPropertyIgnoreCase(item, "id", out idElem)) &&
                TryReadUInt64(idElem, out ulong parsedId) &&
                parsedId != 0)
            {
                userId = parsedId;
            }

            string? username = null;
            if (TryGetPropertyIgnoreCase(item, "username", out var nameElem) ||
                TryGetPropertyIgnoreCase(item, "name", out nameElem) ||
                TryGetPropertyIgnoreCase(item, "tag", out nameElem))
            {
                if (nameElem.ValueKind == JsonValueKind.String)
                {
                    username = nameElem.GetString()?.Trim();
                    if (string.IsNullOrWhiteSpace(username))
                    {
                        username = null;
                    }
                }
            }

            bool hasCash = TryGetPropertyIgnoreCase(item, "cash", out var cashElem) && TryReadInt64(cashElem, out long cashVal);
            bool hasBank = TryGetPropertyIgnoreCase(item, "bank", out var bankElem) && TryReadInt64(bankElem, out long bankVal);
            bool hasTotal = (TryGetPropertyIgnoreCase(item, "total", out var totalElem) ||
                             TryGetPropertyIgnoreCase(item, "balance", out totalElem)) &&
                            TryReadInt64(totalElem, out long totalVal);

            long cash = hasCash ? ReadInt64Unchecked(cashElem) : 0L;
            long bank = hasBank ? ReadInt64Unchecked(bankElem) : 0L;
            long total;

            if (hasTotal)
            {
                total = ReadInt64Unchecked(totalElem);
                if (!hasCash && !hasBank)
                {
                    cash = total;
                    bank = 0L;
                }
            }
            else if (hasCash || hasBank)
            {
                total = checked(cash + bank);
            }
            else
            {
                return false;
            }

            if (!userId.HasValue && username is null)
            {
                return false;
            }

            string resolutionStatus = userId.HasValue ? "Resolved" : "Unresolved";
            entry = new UnbSnapshotEntry(userId, username, cash, bank, total, resolutionStatus);
            return true;
        }

        private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
        {
            if (obj.TryGetProperty(name, out value))
            {
                return true;
            }

            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }

            value = default;
            return false;
        }

        private static bool TryReadUInt64(JsonElement elem, out ulong value)
        {
            value = 0;
            return elem.ValueKind switch
            {
                JsonValueKind.Number => elem.TryGetUInt64(out value),
                JsonValueKind.String => ulong.TryParse(elem.GetString()?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value),
                _ => false
            };
        }

        private static bool TryReadInt32(JsonElement elem, out int value)
        {
            value = 0;
            return elem.ValueKind switch
            {
                JsonValueKind.Number => elem.TryGetInt32(out value),
                JsonValueKind.String => int.TryParse(elem.GetString()?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value),
                _ => false
            };
        }

        private static bool TryReadInt64(JsonElement elem, out long value)
        {
            value = 0;
            return elem.ValueKind switch
            {
                JsonValueKind.Number => elem.TryGetInt64(out value),
                JsonValueKind.String => TryParseBalanceString(elem.GetString(), out value),
                _ => false
            };
        }

        private static long ReadInt64Unchecked(JsonElement elem)
        {
            return TryReadInt64(elem, out long v) ? v : 0L;
        }

        private static string StripTags(string input) => HtmlTagRegex().Replace(input, string.Empty);

        [GeneratedRegex(@"<[^>]+>", RegexOptions.Compiled)]
        private static partial Regex HtmlTagRegex();

        [GeneratedRegex(@"(?:Total\s+(?:Economy|Balance|Server\s+Balance)|Server\s+Total)[^0-9\-]*?(?<amount>-?[0-9][0-9,]*)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
        private static partial Regex ServerTotalRegex();

        [GeneratedRegex(@"<(?:tr|div)\b[^>]*class=""[^""]*leaderboard-row[^""]*""[^>]*>.*?</(?:tr|div)>|<tr\b[^>]*data-user-id=""[^""]*""[^>]*>.*?</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)]
        private static partial Regex LeaderboardRowRegex();

        [GeneratedRegex(@"data-user-id=""(?<id>\d+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
        private static partial Regex DataUserIdRegex();

        [GeneratedRegex(@"class=""[^""]*(?:username|user-name|member-name)[^""]*""[^>]*>(?<name>.*?)</(?:span|div|td|a|p)>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)]
        private static partial Regex UsernameElementRegex();

        [GeneratedRegex(@"class=""[^""]*(?:total-balance|leaderboard-balance|balance-total|balance)[^""]*""[^>]*>(?<balance>.*?)</(?:span|div|td|p)>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)]
        private static partial Regex BalanceElementRegex();

        [GeneratedRegex(@"class=""[^""]*\bcash\b[^""]*""[^>]*>(?<cash>.*?)</(?:span|div|td|p)>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)]
        private static partial Regex CashElementRegex();

        [GeneratedRegex(@"class=""[^""]*\bbank\b[^""]*""[^>]*>(?<bank>.*?)</(?:span|div|td|p)>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)]
        private static partial Regex BankElementRegex();
    }
}
