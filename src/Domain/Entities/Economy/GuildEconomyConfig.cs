namespace Lilia.Domain.Entities.Economy
{
    public class GuildEconomyConfig
    {
        public ulong GuildId { get; private set; }
        public string CommandPrefix { get; set; } = "#";
        public string CurrencyName { get; set; } = "Credits";
        public string CurrencySymbol { get; set; } = "₡";
        public long WorkMinPayout { get; set; } = 100;
        public long WorkMaxPayout { get; set; } = 500;
        public int WorkCooldownSeconds { get; set; } = 3600;
        public ulong? EconomyStaffRoleId { get; set; }
        public ulong? AdminStaffRoleId { get; set; }
        public ulong? LogChannelId { get; set; }
        public DateTime UpdatedAtUtc { get; set; }

        private GuildEconomyConfig()
        {
        }

        public GuildEconomyConfig(ulong guildId, DateTime updatedAtUtc)
        {
            GuildId = guildId;
            UpdatedAtUtc = updatedAtUtc;
        }

        public GuildEconomyConfig Clone()
        {
            return new GuildEconomyConfig(GuildId, UpdatedAtUtc)
            {
                CommandPrefix = CommandPrefix,
                CurrencyName = CurrencyName,
                CurrencySymbol = CurrencySymbol,
                WorkMinPayout = WorkMinPayout,
                WorkMaxPayout = WorkMaxPayout,
                WorkCooldownSeconds = WorkCooldownSeconds,
                EconomyStaffRoleId = EconomyStaffRoleId,
                AdminStaffRoleId = AdminStaffRoleId,
                LogChannelId = LogChannelId
            };
        }

        public void CopyFrom(GuildEconomyConfig source, DateTime updatedAtUtc)
        {
            CommandPrefix = source.CommandPrefix;
            CurrencyName = source.CurrencyName;
            CurrencySymbol = source.CurrencySymbol;
            WorkMinPayout = source.WorkMinPayout;
            WorkMaxPayout = source.WorkMaxPayout;
            WorkCooldownSeconds = source.WorkCooldownSeconds;
            EconomyStaffRoleId = source.EconomyStaffRoleId;
            AdminStaffRoleId = source.AdminStaffRoleId;
            LogChannelId = source.LogChannelId;
            UpdatedAtUtc = updatedAtUtc;
        }
    }
}
