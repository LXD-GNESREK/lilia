using Discord.Interactions;
using Discord.WebSocket;
using Lilia.Application.Services;
using Lilia.Presentation.Preconditions;
using Lilia.Presentation.Services;
using Lilia.Presentation.Utilities;

namespace Lilia.Presentation.Modules
{
    [RequireContext(ContextType.Guild)]
    [RequireEconomyStaffInteraction]
    [Group("econ-staff", "Economy staff commands.")]
    public sealed class EconomyStaffModule : InteractionModuleBase<SocketInteractionContext>
    {
        private readonly IEconomyService _economyService;
        private readonly IEconomyConfigService _configService;
        private readonly IResponseDispatcher _dispatcher;
        private readonly IEconomyAuditLogger _auditLogger;

        public EconomyStaffModule(
            IEconomyService economyService,
            IEconomyConfigService configService,
            IResponseDispatcher dispatcher,
            IEconomyAuditLogger auditLogger)
        {
            _economyService = economyService;
            _configService = configService;
            _dispatcher = dispatcher;
            _auditLogger = auditLogger;
        }

        [SlashCommand("add", "Add currency to a member's balance.")]
        public async Task AddAsync(
            [Summary("user", "Target member.")] SocketGuildUser user,
            [Summary("amount", "Amount to add (must be greater than 0).")] long amount,
            [Summary("reason", "Optional reason for the audit log.")] string? reason = null)
        {
            var invCtx = CommandInvocationContext.FromInteraction(Context);

            if (amount <= 0)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Invalid Amount", "Amount to add must be greater than zero."),
                    ephemeral: true);
                return;
            }

            var result = await _economyService.StaffAdjustBalanceAsync(
                Context.Guild.Id,
                Context.User.Id,
                user.Id,
                amount,
                reason);

            if (!result.IsSuccess)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Adjustment Failed", result.ErrorMessage ?? "Unable to adjust balance."),
                    ephemeral: true);
                return;
            }

            var config = await _configService.GetOrCreateConfigAsync(Context.Guild.Id);
            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildStaffAdjustEmbed(
                    isAdd: true,
                    Context.User,
                    user,
                    amount,
                    result.Value,
                    config.CurrencySymbol,
                    reason));

            await _auditLogger.LogStaffAdjustAsync(
                Context.Guild.Id,
                Context.User.Id,
                user.Id,
                isAdd: true,
                amount,
                result.Value,
                config.CurrencySymbol,
                reason);
        }

        [SlashCommand("remove", "Remove currency from a member's balance.")]
        public async Task RemoveAsync(
            [Summary("user", "Target member.")] SocketGuildUser user,
            [Summary("amount", "Amount to remove (must be greater than 0).")] long amount,
            [Summary("reason", "Optional reason for the audit log.")] string? reason = null)
        {
            var invCtx = CommandInvocationContext.FromInteraction(Context);

            if (amount <= 0)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Invalid Amount", "Amount to remove must be greater than zero."),
                    ephemeral: true);
                return;
            }

            var result = await _economyService.StaffAdjustBalanceAsync(
                Context.Guild.Id,
                Context.User.Id,
                user.Id,
                -amount,
                reason);

            if (!result.IsSuccess)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Adjustment Failed", result.ErrorMessage ?? "Unable to adjust balance."),
                    ephemeral: true);
                return;
            }

            var config = await _configService.GetOrCreateConfigAsync(Context.Guild.Id);
            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildStaffAdjustEmbed(
                    isAdd: false,
                    Context.User,
                    user,
                    amount,
                    result.Value,
                    config.CurrencySymbol,
                    reason));

            await _auditLogger.LogStaffAdjustAsync(
                Context.Guild.Id,
                Context.User.Id,
                user.Id,
                isAdd: false,
                amount,
                result.Value,
                config.CurrencySymbol,
                reason);
        }
    }
}
