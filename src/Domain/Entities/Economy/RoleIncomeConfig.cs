namespace Lilia.Domain.Entities.Economy
{
    public class RoleIncomeConfig
    {
        public ulong GuildId { get; private set; }
        public ulong RoleId { get; private set; }
        public long Amount { get; private set; }
        public int IntervalSeconds { get; private set; }
        public DateTime UpdatedAtUtc { get; private set; }

        private RoleIncomeConfig()
        {
        }

        public RoleIncomeConfig(
            ulong guildId,
            ulong roleId,
            long amount,
            int intervalSeconds,
            DateTime updatedAtUtc)
        {
            if (amount <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(amount), "Role income amount must be greater than zero.");
            }

            if (intervalSeconds < 60)
            {
                throw new ArgumentOutOfRangeException(nameof(intervalSeconds), "Role income interval must be at least 60 seconds.");
            }

            GuildId = guildId;
            RoleId = roleId;
            Amount = amount;
            IntervalSeconds = intervalSeconds;
            UpdatedAtUtc = updatedAtUtc;
        }

        public void Update(long amount, int intervalSeconds, DateTime updatedAtUtc)
        {
            if (amount <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(amount), "Role income amount must be greater than zero.");
            }

            if (intervalSeconds < 60)
            {
                throw new ArgumentOutOfRangeException(nameof(intervalSeconds), "Role income interval must be at least 60 seconds.");
            }

            Amount = amount;
            IntervalSeconds = intervalSeconds;
            UpdatedAtUtc = updatedAtUtc;
        }
    }
}
