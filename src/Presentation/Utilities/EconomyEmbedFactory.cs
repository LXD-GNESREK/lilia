using System.Globalization;
using System.Text;
using Discord;
using Lilia.Application.DTOs;
using Lilia.Domain.Entities.Economy;

namespace Lilia.Presentation.Utilities
{
    public static class EconomyEmbedFactory
    {
        public static string FormatAmount(long amount, string currencySymbol) =>
            $"{currencySymbol}{amount.ToString("N0", CultureInfo.InvariantCulture)}";

        public static Embed BuildWorkSuccessEmbed(WorkResult result, IUser user)
        {
            long nextUnix = ToUnixSeconds(result.NextWorkAtUtc);

            return new EmbedBuilder()
                .WithAuthor(user.Username, user.GetDisplayAvatarUrl())
                .WithColor(Color.Green)
                .WithTitle("Work Complete")
                .WithDescription(
                    $"You earned **{FormatAmount(result.EarnedAmount, result.CurrencySymbol)}**!\n" +
                    $"New Balance: **{FormatAmount(result.NewBalance, result.CurrencySymbol)}**\n" +
                    $"Next work available <t:{nextUnix}:R>.")
                .WithCurrentTimestamp()
                .Build();
        }

        public static MessageComponent BuildWorkReminderComponent(
            ulong guildId,
            ulong userId,
            DateTime nextWorkAtUtc,
            bool disabled = false,
            string label = "Remind Me")
        {
            string customId = WorkReminderCustomId.Build(guildId, userId, nextWorkAtUtc);

            return new ComponentBuilder()
                .WithButton(
                    label: label,
                    customId: customId,
                    style: disabled ? ButtonStyle.Secondary : ButtonStyle.Primary,
                    disabled: disabled)
                .Build();
        }

        public static Embed BuildCooldownEmbed(DateTime nextWorkAtUtc)
        {
            long nextUnix = ToUnixSeconds(nextWorkAtUtc);

            return new EmbedBuilder()
                .WithColor(Color.Orange)
                .WithTitle("Work Cooldown Active")
                .WithDescription($"You can work again <t:{nextUnix}:R> (at <t:{nextUnix}:T>).")
                .WithCurrentTimestamp()
                .Build();
        }

        public static Embed BuildCollectSuccessEmbed(CollectRoleIncomeResult result, IUser user)
        {
            var collectedLines = result.CollectedRoles.Select(item =>
                $"• <@&{item.RoleId}> — **+{FormatAmount(item.Amount, result.CurrencySymbol)}** (next <t:{ToUnixSeconds(item.NextReadyAtUtc)}:R>)");

            string header =
                $"Total Collected: **{FormatAmount(result.TotalCollected, result.CurrencySymbol)}**\n" +
                $"New Balance: **{FormatAmount(result.NewBalance, result.CurrencySymbol)}**\n\n";

            string description = header + JoinLinesWithinLimit(collectedLines, maxLength: 3800);

            var builder = new EmbedBuilder()
                .WithAuthor(user.Username, user.GetDisplayAvatarUrl())
                .WithColor(Color.Green)
                .WithTitle("Role Income Collected")
                .WithDescription(description)
                .WithCurrentTimestamp();

            if (result.CooldownRoles.Count > 0)
            {
                var cooldownLines = result.CooldownRoles.Select(item =>
                    $"• <@&{item.RoleId}> ({FormatAmount(item.Amount, result.CurrencySymbol)}) — ready <t:{ToUnixSeconds(item.NextReadyAtUtc)}:R>");

                builder.AddField(
                    "Still on Cooldown",
                    JoinLinesWithinLimit(cooldownLines, maxLength: 1000),
                    inline: false);
            }

            return builder.Build();
        }

        public static Embed BuildCollectCooldownEmbed(CollectRoleIncomeResult cooldownInfo)
        {
            var lines = cooldownInfo.CooldownRoles.Select(item =>
                $"• <@&{item.RoleId}> (**{FormatAmount(item.Amount, cooldownInfo.CurrencySymbol)}**) — ready <t:{ToUnixSeconds(item.NextReadyAtUtc)}:R>");

            string body = cooldownInfo.CooldownRoles.Count == 0
                ? "All of your eligible role incomes are currently on cooldown."
                : "All of your eligible role incomes are currently on cooldown:\n\n" +
                  JoinLinesWithinLimit(lines, maxLength: 3800);

            return new EmbedBuilder()
                .WithColor(Color.Orange)
                .WithTitle("Role Income Cooldown Active")
                .WithDescription(body)
                .WithCurrentTimestamp()
                .Build();
        }

        public static Embed BuildRoleIncomeListEmbed(
            IReadOnlyList<RoleIncomeRuleDto> rules,
            string currencySymbol,
            Func<ulong, bool> roleExistsCheck)
        {
            string description;
            if (rules.Count == 0)
            {
                description = "*No role-income rules are configured in this server.*";
            }
            else
            {
                var lines = rules.Select(rule =>
                {
                    string roleDisplay = roleExistsCheck(rule.RoleId)
                        ? $"<@&{rule.RoleId}>"
                        : $"<@&{rule.RoleId}> `[Deleted Role]` (`{rule.RoleId}`)";
                    string interval = DurationParser.FormatDuration(rule.IntervalSeconds);
                    return $"• {roleDisplay} — **{FormatAmount(rule.Amount, currencySymbol)}** every **{interval}**";
                });

                description = JoinLinesWithinLimit(lines, maxLength: 3900);
            }

            return new EmbedBuilder()
                .WithColor(Color.Gold)
                .WithTitle("Configured Role Incomes")
                .WithDescription(description)
                .WithFooter($"{rules.Count.ToString("N0", CultureInfo.InvariantCulture)} rule(s) configured")
                .WithCurrentTimestamp()
                .Build();
        }

        public static Embed BuildBalanceEmbed(AccountSummary summary, IUser targetUser)
        {
            string rankDisplay = summary.Rank > 0
                ? $"#{summary.Rank} / {summary.TotalAccounts.ToString("N0", CultureInfo.InvariantCulture)}"
                : "Unranked";

            var builder = new EmbedBuilder()
                .WithAuthor(targetUser.Username, targetUser.GetDisplayAvatarUrl())
                .WithColor(Color.Blue)
                .WithTitle("Account Balance")
                .AddField("Balance", $"**{FormatAmount(summary.Balance, summary.CurrencySymbol)}**", inline: true)
                .AddField("Server Rank", rankDisplay, inline: true)
                .WithCurrentTimestamp();

            if (summary.LastWorkAtUtc.HasValue)
            {
                long lastWorkUnix = ToUnixSeconds(summary.LastWorkAtUtc.Value);
                builder.AddField("Last Work", $"<t:{lastWorkUnix}:R>", inline: true);
            }

            return builder.Build();
        }

        public static Embed BuildLeaderboardEmbed(
            GuildEconomySnapshot snapshot,
            int page,
            string currencySymbol,
            Func<ulong, string> userDisplayResolver)
        {
            var sb = new StringBuilder();
            if (snapshot.PageEntries.Count == 0)
            {
                sb.AppendLine("*No accounts found on this page.*");
            }
            else
            {
                foreach (var entry in snapshot.PageEntries)
                {
                    string display = userDisplayResolver(entry.UserId);
                    sb.AppendLine($"**#{entry.Rank}** {display} — **{FormatAmount(entry.Balance, currencySymbol)}**");
                }
            }

            return new EmbedBuilder()
                .WithColor(Color.Gold)
                .WithTitle("Server Economy Leaderboard")
                .AddField(
                    "Total Server Economy Supply",
                    $"**{FormatAmount(snapshot.TotalMoneySupply, currencySymbol)}**",
                    inline: false)
                .WithDescription(sb.ToString())
                .WithFooter($"Page {page} / {snapshot.TotalPages} • {snapshot.AccountCount.ToString("N0", CultureInfo.InvariantCulture)} accounts")
                .WithCurrentTimestamp()
                .Build();
        }

        public static Embed BuildTransferEmbed(TransferResult result, IUser sender, IUser recipient)
        {
            return new EmbedBuilder()
                .WithColor(Color.Green)
                .WithTitle("Transfer Complete")
                .WithDescription(
                    $"<@{sender.Id}> transferred **{FormatAmount(result.Amount, result.CurrencySymbol)}** to <@{recipient.Id}>.")
                .AddField("Sender Balance", FormatAmount(result.SenderNewBalance, result.CurrencySymbol), inline: true)
                .AddField("Recipient Balance", FormatAmount(result.RecipientNewBalance, result.CurrencySymbol), inline: true)
                .WithCurrentTimestamp()
                .Build();
        }

        public static Embed BuildBurnEmbed(BurnResult result, IUser user)
        {
            var builder = new EmbedBuilder()
                .WithAuthor(user.Username, user.GetDisplayAvatarUrl())
                .WithColor(Color.DarkOrange)
                .WithTitle("Currency Burned")
                .WithDescription(
                    $"Permanently burned **{FormatAmount(result.BurnedAmount, result.CurrencySymbol)}**.\n" +
                    $"New Balance: **{FormatAmount(result.NewBalance, result.CurrencySymbol)}**")
                .WithCurrentTimestamp();

            if (!string.IsNullOrWhiteSpace(result.Memo))
            {
                builder.AddField("Memo", result.Memo, inline: false);
            }

            return builder.Build();
        }

        public static Embed BuildStaffAdjustEmbed(
            bool isAdd,
            IUser staffUser,
            IUser targetUser,
            long amount,
            long newBalance,
            string currencySymbol,
            string? reason)
        {
            string verb = isAdd ? "Added" : "Removed";
            string preposition = isAdd ? "to" : "from";

            var builder = new EmbedBuilder()
                .WithColor(isAdd ? Color.Green : Color.Orange)
                .WithTitle($"Staff Balance Adjustment ({verb})")
                .WithDescription(
                    $"<@{staffUser.Id}> {verb.ToLowerInvariant()} **{FormatAmount(amount, currencySymbol)}** {preposition} <@{targetUser.Id}>.\n" +
                    $"New Balance: **{FormatAmount(newBalance, currencySymbol)}**")
                .WithCurrentTimestamp();

            if (!string.IsNullOrWhiteSpace(reason))
            {
                builder.AddField("Reason", reason, inline: false);
            }

            return builder.Build();
        }

        public static Embed BuildConfigEmbed(GuildEconomyConfig config)
        {
            string staffRole = config.EconomyStaffRoleId.HasValue ? $"<@&{config.EconomyStaffRoleId.Value}>" : "*Not set*";
            string adminRole = config.AdminStaffRoleId.HasValue ? $"<@&{config.AdminStaffRoleId.Value}>" : "*Fallback to global config / Admins*";
            string logChannel = config.LogChannelId.HasValue ? $"<#{config.LogChannelId.Value}>" : "*Not set*";

            return new EmbedBuilder()
                .WithColor(Color.Teal)
                .WithTitle("Guild Economy Configuration")
                .AddField("Prefix", $"`{config.CommandPrefix}`", inline: true)
                .AddField("Currency", $"{config.CurrencyName} (`{config.CurrencySymbol}`)", inline: true)
                .AddField("Work Payout", $"{FormatAmount(config.WorkMinPayout, config.CurrencySymbol)} – {FormatAmount(config.WorkMaxPayout, config.CurrencySymbol)}", inline: true)
                .AddField("Work Cooldown", $"{config.WorkCooldownSeconds.ToString("N0", CultureInfo.InvariantCulture)}s", inline: true)
                .AddField("Economy Staff Role", staffRole, inline: true)
                .AddField("Admin Staff Role", adminRole, inline: true)
                .AddField("Audit Log Channel", logChannel, inline: false)
                .WithCurrentTimestamp()
                .Build();
        }

        public static Embed BuildInfoEmbed(string title, string description)
        {
            return new EmbedBuilder()
                .WithColor(Color.Blue)
                .WithTitle(title)
                .WithDescription(description)
                .WithCurrentTimestamp()
                .Build();
        }

        public static Embed BuildErrorEmbed(string title, string description)
        {
            return new EmbedBuilder()
                .WithColor(Color.Red)
                .WithTitle(title)
                .WithDescription(description)
                .WithCurrentTimestamp()
                .Build();
        }

        private static string JoinLinesWithinLimit(IEnumerable<string> lines, int maxLength)
        {
            var sb = new StringBuilder();
            int remaining = 0;

            foreach (string line in lines)
            {
                if (remaining > 0)
                {
                    remaining++;
                    continue;
                }

                int projectedLength = sb.Length + (sb.Length > 0 ? 1 : 0) + line.Length;
                if (projectedLength > maxLength - 32 && sb.Length > 0)
                {
                    remaining = 1;
                    continue;
                }

                if (sb.Length > 0)
                {
                    sb.Append('\n');
                }

                sb.Append(line);
            }

            if (remaining > 0)
            {
                sb.Append($"\n*...and {remaining} more.*");
            }

            return sb.ToString();
        }

        private static long ToUnixSeconds(DateTime utcDateTime)
        {
            DateTime utc = utcDateTime.Kind switch
            {
                DateTimeKind.Utc => utcDateTime,
                DateTimeKind.Local => utcDateTime.ToUniversalTime(),
                _ => DateTime.SpecifyKind(utcDateTime, DateTimeKind.Utc)
            };

            return new DateTimeOffset(utc).ToUnixTimeSeconds();
        }
    }
}
