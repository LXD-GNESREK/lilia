namespace Lilia.Domain.Entities.Economy
{
    public class UserRoleIncomeClaim
    {
        public ulong GuildId { get; private set; }
        public ulong UserId { get; private set; }
        public ulong RoleId { get; private set; }
        public DateTime LastCollectedAtUtc { get; private set; }

        private UserRoleIncomeClaim()
        {
        }

        public UserRoleIncomeClaim(ulong guildId, ulong userId, ulong roleId, DateTime lastCollectedAtUtc)
        {
            GuildId = guildId;
            UserId = userId;
            RoleId = roleId;
            LastCollectedAtUtc = lastCollectedAtUtc;
        }

        public void RecordCollection(DateTime collectedAtUtc)
        {
            LastCollectedAtUtc = collectedAtUtc;
        }
    }
}
