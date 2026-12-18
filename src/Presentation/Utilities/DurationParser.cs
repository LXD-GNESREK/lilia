using System.Globalization;
using System.Text;

namespace Lilia.Presentation.Utilities
{
    public static class DurationParser
    {
        private const long SecondsPerMinute = 60L;
        private const long SecondsPerHour = 3_600L;
        private const long SecondsPerDay = 86_400L;
        private const long SecondsPerWeek = 604_800L;

        public static bool TryParseSeconds(string? input, out int seconds)
        {
            seconds = 0;

            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }

            ReadOnlySpan<char> span = input.AsSpan().Trim();
            if (span.IsEmpty)
            {
                return false;
            }

            // Plain positive integer seconds (e.g. "3600")
            if (IsAllAsciiDigits(span))
            {
                if (int.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out int plainSeconds) &&
                    plainSeconds > 0)
                {
                    seconds = plainSeconds;
                    return true;
                }

                return false;
            }

            // Tokenized duration format: e.g. "30m", "1h", "12h", "1d", "7d", "1d 12h", "1h30m", "2w 3d"
            int index = 0;
            long totalSeconds = 0L;
            int tokenCount = 0;

            while (index < span.Length)
            {
                while (index < span.Length && char.IsWhiteSpace(span[index]))
                {
                    index++;
                }

                if (index >= span.Length)
                {
                    break;
                }

                int digitsStart = index;
                while (index < span.Length && span[index] >= '0' && span[index] <= '9')
                {
                    index++;
                }

                if (index == digitsStart || index >= span.Length)
                {
                    // Missing numeric value or trailing bare number without a unit
                    return false;
                }

                ReadOnlySpan<char> numberSlice = span[digitsStart..index];
                if (!long.TryParse(numberSlice, NumberStyles.None, CultureInfo.InvariantCulture, out long magnitude) ||
                    magnitude <= 0)
                {
                    return false;
                }

                char unit = char.ToLowerInvariant(span[index]);
                index++;

                // Reject multi-character unit suffixes like "1hr" or "1day" (next char must be end, whitespace, or digit)
                if (index < span.Length && !char.IsWhiteSpace(span[index]) && (span[index] < '0' || span[index] > '9'))
                {
                    return false;
                }

                long multiplier = unit switch
                {
                    'w' => SecondsPerWeek,
                    'd' => SecondsPerDay,
                    'h' => SecondsPerHour,
                    'm' => SecondsPerMinute,
                    's' => 1L,
                    _ => 0L
                };

                if (multiplier == 0L)
                {
                    return false;
                }

                try
                {
                    long contribution = checked(magnitude * multiplier);
                    totalSeconds = checked(totalSeconds + contribution);
                }
                catch (OverflowException)
                {
                    return false;
                }

                if (totalSeconds > int.MaxValue)
                {
                    return false;
                }

                tokenCount++;
            }

            if (tokenCount == 0 || totalSeconds <= 0 || totalSeconds > int.MaxValue)
            {
                return false;
            }

            seconds = (int)totalSeconds;
            return true;
        }

        public static string FormatDuration(int totalSeconds)
        {
            if (totalSeconds <= 0)
            {
                return "0s";
            }

            int remaining = totalSeconds;
            int days = remaining / (int)SecondsPerDay;
            remaining %= (int)SecondsPerDay;

            int hours = remaining / (int)SecondsPerHour;
            remaining %= (int)SecondsPerHour;

            int minutes = remaining / (int)SecondsPerMinute;
            int secs = remaining % (int)SecondsPerMinute;

            var sb = new StringBuilder();

            if (days > 0)
            {
                sb.Append(days.ToString(CultureInfo.InvariantCulture)).Append('d');
            }

            if (hours > 0)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(hours.ToString(CultureInfo.InvariantCulture)).Append('h');
            }

            if (minutes > 0)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(minutes.ToString(CultureInfo.InvariantCulture)).Append('m');
            }

            if (secs > 0)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(secs.ToString(CultureInfo.InvariantCulture)).Append('s');
            }

            return sb.ToString();
        }

        private static bool IsAllAsciiDigits(ReadOnlySpan<char> span)
        {
            for (int i = 0; i < span.Length; i++)
            {
                if (span[i] < '0' || span[i] > '9')
                {
                    return false;
                }
            }

            return span.Length > 0;
        }
    }
}
