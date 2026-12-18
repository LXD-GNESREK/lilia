using System.Globalization;
using Lilia.Domain.Entities.Economy;

namespace Lilia.Presentation.Utilities
{
    public sealed record ParsedConfigUpdate(
        string NormalizedKey,
        Action<GuildEconomyConfig> Mutator,
        bool UpdatesPrefix,
        string AuditSummary);

    public static class EconomyConfigKeyParser
    {
        public static readonly IReadOnlyList<string> SupportedKeys =
        [
            "prefix",
            "work-min",
            "work-max",
            "work-cooldown",
            "currency-symbol",
            "currency-name",
            "staff-role",
            "admin-role",
            "log-channel"
        ];

        public static bool TryParse(
            string? key,
            string? rawValue,
            out ParsedConfigUpdate? update,
            out string? errorMessage)
        {
            update = null;
            errorMessage = null;

            if (string.IsNullOrWhiteSpace(key))
            {
                errorMessage = "Configuration key is required.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(rawValue))
            {
                errorMessage = $"A value is required for `{key.Trim()}`.";
                return false;
            }

            string normalizedKey = key.Trim().ToLowerInvariant();
            string trimmedValue = rawValue.Trim();

            switch (normalizedKey)
            {
                case "prefix":
                    update = new ParsedConfigUpdate(
                        normalizedKey,
                        c => c.CommandPrefix = trimmedValue,
                        UpdatesPrefix: true,
                        $"Set `prefix` to `{trimmedValue}`");
                    return true;

                case "work-min":
                    if (!long.TryParse(trimmedValue, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long workMin))
                    {
                        errorMessage = "`work-min` must be a valid integer.";
                        return false;
                    }

                    update = new ParsedConfigUpdate(
                        normalizedKey,
                        c => c.WorkMinPayout = workMin,
                        UpdatesPrefix: false,
                        $"Set `work-min` to `{workMin}`");
                    return true;

                case "work-max":
                    if (!long.TryParse(trimmedValue, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long workMax))
                    {
                        errorMessage = "`work-max` must be a valid integer.";
                        return false;
                    }

                    update = new ParsedConfigUpdate(
                        normalizedKey,
                        c => c.WorkMaxPayout = workMax,
                        UpdatesPrefix: false,
                        $"Set `work-max` to `{workMax}`");
                    return true;

                case "work-cooldown":
                    if (!int.TryParse(trimmedValue, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int cooldownSeconds))
                    {
                        errorMessage = "`work-cooldown` must be a valid integer (seconds).";
                        return false;
                    }

                    update = new ParsedConfigUpdate(
                        normalizedKey,
                        c => c.WorkCooldownSeconds = cooldownSeconds,
                        UpdatesPrefix: false,
                        $"Set `work-cooldown` to `{cooldownSeconds}s`");
                    return true;

                case "currency-symbol":
                    update = new ParsedConfigUpdate(
                        normalizedKey,
                        c => c.CurrencySymbol = trimmedValue,
                        UpdatesPrefix: false,
                        $"Set `currency-symbol` to `{trimmedValue}`");
                    return true;

                case "currency-name":
                    update = new ParsedConfigUpdate(
                        normalizedKey,
                        c => c.CurrencyName = trimmedValue,
                        UpdatesPrefix: false,
                        $"Set `currency-name` to `{trimmedValue}`");
                    return true;

                case "staff-role":
                    if (!TryParseOptionalSnowflake(trimmedValue, "<@&", ">", out ulong? staffRoleId))
                    {
                        errorMessage = "`staff-role` must be a role mention (`<@&id>`), numeric role ID, or `none`/`clear`.";
                        return false;
                    }

                    update = new ParsedConfigUpdate(
                        normalizedKey,
                        c => c.EconomyStaffRoleId = staffRoleId,
                        UpdatesPrefix: false,
                        staffRoleId.HasValue
                            ? $"Set `staff-role` to <@&{staffRoleId.Value}>"
                            : "Cleared `staff-role`");
                    return true;

                case "admin-role":
                    if (!TryParseOptionalSnowflake(trimmedValue, "<@&", ">", out ulong? adminRoleId))
                    {
                        errorMessage = "`admin-role` must be a role mention (`<@&id>`), numeric role ID, or `none`/`clear`.";
                        return false;
                    }

                    update = new ParsedConfigUpdate(
                        normalizedKey,
                        c => c.AdminStaffRoleId = adminRoleId,
                        UpdatesPrefix: false,
                        adminRoleId.HasValue
                            ? $"Set `admin-role` to <@&{adminRoleId.Value}>"
                            : "Cleared `admin-role`");
                    return true;

                case "log-channel":
                    if (!TryParseOptionalSnowflake(trimmedValue, "<#", ">", out ulong? logChannelId))
                    {
                        errorMessage = "`log-channel` must be a channel mention (`<#id>`), numeric channel ID, or `none`/`clear`.";
                        return false;
                    }

                    update = new ParsedConfigUpdate(
                        normalizedKey,
                        c => c.LogChannelId = logChannelId,
                        UpdatesPrefix: false,
                        logChannelId.HasValue
                            ? $"Set `log-channel` to <#{logChannelId.Value}>"
                            : "Cleared `log-channel`");
                    return true;

                default:
                    errorMessage = $"Unknown config key `{normalizedKey}`. Valid keys: {string.Join(", ", SupportedKeys.Select(k => $"`{k}`"))}.";
                    return false;
            }
        }

        private static bool TryParseOptionalSnowflake(
            string raw,
            string mentionPrefix,
            string mentionSuffix,
            out ulong? snowflake)
        {
            snowflake = null;

            if (string.Equals(raw, "none", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "clear", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "null", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string candidate = raw;
            if (candidate.StartsWith(mentionPrefix, StringComparison.Ordinal) &&
                candidate.EndsWith(mentionSuffix, StringComparison.Ordinal) &&
                candidate.Length > mentionPrefix.Length + mentionSuffix.Length)
            {
                candidate = candidate[mentionPrefix.Length..^mentionSuffix.Length];
            }

            if (ulong.TryParse(candidate, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsed) &&
                parsed != 0)
            {
                snowflake = parsed;
                return true;
            }

            return false;
        }
    }
}
