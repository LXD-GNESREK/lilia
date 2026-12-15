using System.Globalization;

namespace Lilia.Presentation.Utilities
{
    public static class WorkReminderCustomId
    {
        public const string Prefix = "econ:remind:work";
        public const string InteractionPattern = "econ:remind:work:*:*:*";

        public static string Build(ulong guildId, ulong userId, DateTime nextWorkAtUtc)
        {
            DateTime utc = nextWorkAtUtc.Kind switch
            {
                DateTimeKind.Utc => nextWorkAtUtc,
                DateTimeKind.Local => nextWorkAtUtc.ToUniversalTime(),
                _ => DateTime.SpecifyKind(nextWorkAtUtc, DateTimeKind.Utc)
            };

            long unixReady = new DateTimeOffset(utc).ToUnixTimeSeconds();
            return $"{Prefix}:{guildId}:{userId}:{unixReady}";
        }

        public static bool TryParse(
            string? customId,
            out ulong guildId,
            out ulong userId,
            out long unixReady)
        {
            guildId = 0;
            userId = 0;
            unixReady = 0;

            if (string.IsNullOrWhiteSpace(customId))
            {
                return false;
            }

            string[] parts = customId.Split(':');
            if (parts.Length != 6 ||
                !string.Equals(parts[0], "econ", StringComparison.Ordinal) ||
                !string.Equals(parts[1], "remind", StringComparison.Ordinal) ||
                !string.Equals(parts[2], "work", StringComparison.Ordinal))
            {
                return false;
            }

            if (!ulong.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out guildId) || guildId == 0)
            {
                return false;
            }

            if (!ulong.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out userId) || userId == 0)
            {
                guildId = 0;
                return false;
            }

            if (!long.TryParse(parts[5], NumberStyles.None, CultureInfo.InvariantCulture, out unixReady) || unixReady <= 0)
            {
                guildId = 0;
                userId = 0;
                return false;
            }

            return true;
        }
    }
}
