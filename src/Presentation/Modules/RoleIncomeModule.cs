using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Lilia.Application.Services;
using Lilia.Presentation.Preconditions;
using Lilia.Presentation.Services;
using Lilia.Presentation.Utilities;

namespace Lilia.Presentation.Modules
{
    [RequireContext(ContextType.Guild)]
    [Group("role-income", "Configure and view role-based income.")]
    public sealed class RoleIncomeModule : InteractionModuleBase<SocketInteractionContext>
    {
        private readonly IEconomyConfigService _configService;
        private readonly IResponseDispatcher _dispatcher;
        private readonly IEconomyAuditLogger _auditLogger;

        public RoleIncomeModule(
            IEconomyConfigService configService,
            IResponseDispatcher dispatcher,
            IEconomyAuditLogger auditLogger)
        {
            _configService = configService;
            _dispatcher = dispatcher;
            _auditLogger = auditLogger;
        }

        [SlashCommand("list", "View all configured role-income rules for this server.")]
        public async Task ListAsync()
        {
            var invCtx = CommandInvocationContext.FromInteraction(Context);
            var config = await _configService.GetOrCreateConfigAsync(Context.Guild.Id);
            var rules = await _configService.GetRoleIncomeRulesAsync(Context.Guild.Id);

            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildRoleIncomeListEmbed(
                    rules,
                    config.CurrencySymbol,
                    roleId => Context.Guild.GetRole(roleId) is not null));
        }

        [RequireEconomyAdminInteraction]
        [SlashCommand("add", "Add or update a role-income payout rule.")]
        public async Task AddAsync(
            [Summary("role", "Discord role eligible for income.")] SocketRole role,
            [Summary("amount", "Payout amount per collection (must be > 0).")] long amount,
            [Summary("interval", "Cooldown interval (e.g. 30m, 1h, 12h, 1d, 7d, or seconds).")] string interval)
        {
            var invCtx = CommandInvocationContext.FromInteraction(Context);

            if (role.IsEveryone)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed(
                        "Invalid Role",
                        "Cannot configure role income for `@everyone`."),
                    ephemeral: true);
                return;
            }

            if (role.IsManaged)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed(
                        "Invalid Role",
                        "Cannot configure role income for a managed bot or integration role."),
                    ephemeral: true);
                return;
            }

            if (amount <= 0)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed(
                        "Invalid Amount",
                        "Role income payout amount must be greater than zero."),
                    ephemeral: true);
                return;
            }

            if (!DurationParser.TryParseSeconds(interval, out int intervalSeconds))
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed(
                        "Invalid Interval",
                        "Interval must be a positive duration like `30m`, `1h`, `12h`, `1d`, `7d`, `1d 12h`, or raw seconds (minimum `60s`)."),
                    ephemeral: true);
                return;
            }

            var result = await _configService.SetRoleIncomeRuleAsync(
                Context.Guild.Id,
                role.Id,
                amount,
                intervalSeconds);

            if (!result.IsSuccess)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed(
                        "Role Income Configuration Failed",
                        result.ErrorMessage ?? "Unable to save role-income rule."),
                    ephemeral: true);
                return;
            }

            var config = await _configService.GetOrCreateConfigAsync(Context.Guild.Id);
            var rule = result.Value!;

            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildInfoEmbed(
                    "Role Income Configured",
                    $"<@&{rule.RoleId}> now pays **{EconomyEmbedFactory.FormatAmount(rule.Amount, config.CurrencySymbol)}** every **{DurationParser.FormatDuration(rule.IntervalSeconds)}**."));

            await _auditLogger.LogRoleIncomeSetAsync(
                Context.Guild.Id,
                Context.User.Id,
                rule.RoleId,
                rule.Amount,
                rule.IntervalSeconds,
                config.CurrencySymbol);
        }

        [RequireEconomyAdminInteraction]
        [SlashCommand("remove", "Remove a configured role-income rule.")]
        public async Task RemoveAsync(
            [Summary("role", "Discord role whose income rule should be removed.")] SocketRole role)
        {
            var invCtx = CommandInvocationContext.FromInteraction(Context);
            var result = await _configService.RemoveRoleIncomeRuleAsync(Context.Guild.Id, role.Id);

            if (!result.IsSuccess)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed(
                        "Role Income Removal Failed",
                        result.ErrorMessage ?? "Unable to remove role-income rule."),
                    ephemeral: true);
                return;
            }

            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildInfoEmbed(
                    "Role Income Removed",
                    $"Removed role-income rule and cleared pending cooldowns for <@&{role.Id}>."));

            await _auditLogger.LogRoleIncomeRemovedAsync(Context.Guild.Id, Context.User.Id, role.Id);
        }
    }
}
