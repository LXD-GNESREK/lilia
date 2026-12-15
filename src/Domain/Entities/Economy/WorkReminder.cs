namespace Lilia.Domain.Entities.Economy
{
    public class WorkReminder
    {
        public long Id { get; private set; }
        public ulong GuildId { get; private set; }
        public ulong UserId { get; private set; }
        public ulong ChannelId { get; private set; }
        public DateTime TriggerAtUtc { get; private set; }
        public bool IsSent { get; private set; }
        public DateTime CreatedAtUtc { get; private set; }

        private WorkReminder()
        {
        }

        public WorkReminder(ulong guildId, ulong userId, ulong channelId, DateTime triggerAtUtc, DateTime createdAtUtc)
        {
            GuildId = guildId;
            UserId = userId;
            ChannelId = channelId;
            TriggerAtUtc = triggerAtUtc;
            IsSent = false;
            CreatedAtUtc = createdAtUtc;
        }

        public void MarkSent()
        {
            IsSent = true;
        }
    }
}
