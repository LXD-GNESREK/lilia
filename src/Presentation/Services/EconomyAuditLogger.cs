using Discord;
using Discord.WebSocket;
using Lilia.Application.Services;
using Lilia.Presentation.Utilities;
using Microsoft.Extensions.Logging;

namespace Lilia.Presentation.Services
{
    public sealed class EconomyAuditLogger : IEconomyAuditLogger
    {
        private readonly DiscordSocketClient _client;
        private readonly IEconomyConfigService _configService;
        private readonly ILogger<EconomyAuditLogger> _logger;

        public EconomyAuditLogger(
            DiscordSocketClient client,
            IEconomyConfigService configService,
            ILogger<EconomyAuditLogger> logger)
        {
            _client = client;
            _configService = configService;
            _logger = logger;
        }

        public Task LogBurnAsync(
            ulong guildId,
            ulong userId,
            long amount,
            long newBalance,
            string currencySymbol,
            string? memo,
            CancellationToken ct = default)
        {
            var embed = new EmbedBuilder()
                .WithColor(Color.DarkOrange)
                .WithTitle("Audit: Currency Burn")
                .AddField("User", $"<@{userId}> (`{userId}`)", inline: true)
                .AddField("Amount Burned", EconomyEmbedFactory.FormatAmount(amount, currencySymbol), inline: true)
                .AddField("New Balance", EconomyEmbedFactory.FormatAmount(newBalance, currencySymbol), inline: true)
                .AddField("Memo", string.IsNullOrWhiteSpace(memo) ? "*None*" : memo, inline: false)
                .WithCurrentTimestamp()
                .Build();

            return TrySendAuditEmbedAsync(guildId, embed, ct);
        }

        public Task LogStaffAdjustAsync(
            ulong guildId,
            ulong staffUserId,
            ulong targetUserId,
            bool isAdd,
            long amount,
            long newBalance,
            string currencySymbol,
            string? reason,
            CancellationToken ct = default)
        {
            var embed = new EmbedBuilder()
                .WithColor(isAdd ? Color.Green : Color.Orange)
                .WithTitle(isAdd ? "Audit: StaffAdd" : "Audit: StaffRemove")
                .AddField("Staff", $"<@{staffUserId}> (`{staffUserId}`)", inline: true)
                .AddField("Target", $"<@{targetUserId}> (`{targetUserId}`)", inline: true)
                .AddField("Amount", EconomyEmbedFactory.FormatAmount(amount, currencySymbol), inline: true)
                .AddField("New Balance", EconomyEmbedFactory.FormatAmount(newBalance, currencySymbol), inline: true)
                .AddField("Reason", string.IsNullOrWhiteSpace(reason) ? "*None*" : reason, inline: false)
                .WithCurrentTimestamp()
                .Build();

            return TrySendAuditEmbedAsync(guildId, embed, ct);
        }

        public Task LogWipeUserAsync(
            ulong guildId,
            ulong adminUserId,
            ulong targetUserId,
            string? reason,
            CancellationToken ct = default)
        {
            var embed = new EmbedBuilder()
                .WithColor(Color.Red)
                .WithTitle("Audit: AdminWipeUser")
                .AddField("Admin", $"<@{adminUserId}> (`{adminUserId}`)", inline: true)
                .AddField("Target", $"<@{targetUserId}> (`{targetUserId}`)", inline: true)
                .AddField("Reason", string.IsNullOrWhiteSpace(reason) ? "*None*" : reason, inline: false)
                .WithCurrentTimestamp()
                .Build();

            return TrySendAuditEmbedAsync(guildId, embed, ct);
        }

        public Task LogWipeGuildAsync(
            ulong guildId,
            ulong adminUserId,
            int accountsReset,
            CancellationToken ct = default)
        {
            var embed = new EmbedBuilder()
                .WithColor(Color.DarkRed)
                .WithTitle("Audit: AdminWipeGuild")
                .AddField("Admin", $"<@{adminUserId}> (`{adminUserId}`)", inline: true)
                .AddField("Accounts Reset", accountsReset.ToString(), inline: true)
                .WithCurrentTimestamp()
                .Build();

            return TrySendAuditEmbedAsync(guildId, embed, ct);
        }

        public Task LogConfigUpdateAsync(
            ulong guildId,
            ulong adminUserId,
            string summary,
            CancellationToken ct = default)
        {
            var embed = new EmbedBuilder()
                .WithColor(Color.Teal)
                .WithTitle("Audit: ConfigUpdate")
                .AddField("Admin", $"<@{adminUserId}> (`{adminUserId}`)", inline: true)
                .AddField("Change", summary, inline: false)
                .WithCurrentTimestamp()
                .Build();

            return TrySendAuditEmbedAsync(guildId, embed, ct);
        }

        public Task LogRoleIncomeSetAsync(
            ulong guildId,
            ulong adminUserId,
            ulong roleId,
            long amount,
            int intervalSeconds,
            string currencySymbol,
            CancellationToken ct = default)
        {
            var embed = new EmbedBuilder()
                .WithColor(Color.Teal)
                .WithTitle("Audit: RoleIncomeSet")
                .AddField("Admin", $"<@{adminUserId}> (`{adminUserId}`)", inline: true)
                .AddField("Role", $"<@&{roleId}> (`{roleId}`)", inline: true)
                .AddField("Payout", EconomyEmbedFactory.FormatAmount(amount, currencySymbol), inline: true)
                .AddField("Interval", $"{DurationParser.FormatDuration(intervalSeconds)} (`{intervalSeconds}s`)", inline: true)
                .WithCurrentTimestamp()
                .Build();

            return TrySendAuditEmbedAsync(guildId, embed, ct);
        }

        public Task LogRoleIncomeRemovedAsync(
            ulong guildId,
            ulong adminUserId,
            ulong roleId,
            CancellationToken ct = default)
        {
            var embed = new EmbedBuilder()
                .WithColor(Color.Orange)
                .WithTitle("Audit: RoleIncomeRemoved")
                .AddField("Admin", $"<@{adminUserId}> (`{adminUserId}`)", inline: true)
                .AddField("Role", $"<@&{roleId}> (`{roleId}`)", inline: true)
                .WithCurrentTimestamp()
                .Build();

            return TrySendAuditEmbedAsync(guildId, embed, ct);
        }

        private async Task TrySendAuditEmbedAsync(ulong guildId, Embed embed, CancellationToken ct)
        {
            try
            {
                var config = await _configService.GetOrCreateConfigAsync(guildId, ct);
                if (!config.LogChannelId.HasValue || config.LogChannelId.Value == 0)
                {
                    return;
                }

                ulong channelId = config.LogChannelId.Value;
                IMessageChannel? channel = _client.GetChannel(channelId) as IMessageChannel;
                if (channel is null)
                {
                    channel = await _client.Rest.GetChannelAsync(channelId) as IMessageChannel;
                }

                if (channel is null)
                {
                    _logger.LogWarning(
                        "Audit log channel {ChannelId} for guild {GuildId} could not be resolved to an IMessageChannel.",
                        channelId,
                        guildId);
                    return;
                }

                await channel.SendMessageAsync(embed: embed);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to send economy audit log message for guild {GuildId}. Continuing without failing command.",
                    guildId);
            }
        }
    }
}
