namespace Lilia.Domain.Entities.Economy
{
    public class EconomyAccount
    {
        public ulong GuildId { get; private set; }
        public ulong UserId { get; private set; }
        public long Balance { get; private set; }
        public DateTime? LastWorkAtUtc { get; private set; }
        public DateTime UpdatedAtUtc { get; private set; }

        private EconomyAccount()
        {
        }

        public EconomyAccount(ulong guildId, ulong userId, DateTime updatedAtUtc)
        {
            GuildId = guildId;
            UserId = userId;
            Balance = 0;
            LastWorkAtUtc = null;
            UpdatedAtUtc = updatedAtUtc;
        }

        public void Credit(long amount, DateTime utcNow)
        {
            if (amount <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(amount), "Credit amount must be positive.");
            }

            Balance = checked(Balance + amount);
            UpdatedAtUtc = utcNow;
        }

        public void Debit(long amount, DateTime utcNow)
        {
            if (amount <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(amount), "Debit amount must be positive.");
            }

            if (Balance < amount)
            {
                throw new InvalidOperationException("Insufficient balance.");
            }

            Balance -= amount;
            UpdatedAtUtc = utcNow;
        }

        public void RecordWork(long earnedAmount, DateTime utcNow)
        {
            if (earnedAmount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(earnedAmount), "Work payout cannot be negative.");
            }

            Balance = checked(Balance + earnedAmount);
            LastWorkAtUtc = utcNow;
            UpdatedAtUtc = utcNow;
        }

        public void Wipe(DateTime utcNow)
        {
            Balance = 0;
            LastWorkAtUtc = null;
            UpdatedAtUtc = utcNow;
        }

        public void SetBalanceForMigration(long balance, DateTime utcNow)
        {
            if (balance < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(balance), "Migration balance cannot be negative.");
            }

            Balance = balance;
            UpdatedAtUtc = utcNow;
        }
    }
}
