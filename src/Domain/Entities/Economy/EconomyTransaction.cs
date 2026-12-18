using Lilia.Domain.Enums;

namespace Lilia.Domain.Entities.Economy
{
    public class EconomyTransaction
    {
        public long Id { get; private set; }
        public ulong GuildId { get; private set; }
        public ulong? AccountUserId { get; private set; }
        public ulong ActorUserId { get; private set; }
        public ulong? TargetUserId { get; private set; }
        public EconomyTransactionType Type { get; private set; }
        public long Amount { get; private set; }
        public long BalanceBefore { get; private set; }
        public long BalanceAfter { get; private set; }
        public string? Reason { get; private set; }
        public DateTime CreatedAtUtc { get; private set; }

        private EconomyTransaction()
        {
        }

        public EconomyTransaction(
            ulong guildId,
            ulong? accountUserId,
            ulong actorUserId,
            ulong? targetUserId,
            EconomyTransactionType type,
            long amount,
            long balanceBefore,
            long balanceAfter,
            string? reason,
            DateTime createdAtUtc)
        {
            if (amount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(amount), "Transaction amount magnitude cannot be negative.");
            }

            GuildId = guildId;
            AccountUserId = accountUserId;
            ActorUserId = actorUserId;
            TargetUserId = targetUserId;
            Type = type;
            Amount = amount;
            BalanceBefore = balanceBefore;
            BalanceAfter = balanceAfter;
            Reason = reason is { Length: > 256 } ? reason[..256] : reason;
            CreatedAtUtc = createdAtUtc;
        }
    }
}
