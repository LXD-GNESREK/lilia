using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Lilia.Application.DTOs;
using Lilia.Application.Services;
using Lilia.Presentation.Services;
using Lilia.Presentation.Utilities;

namespace Lilia.Presentation.Modules
{
    [RequireContext(ContextType.Guild)]
    public sealed class EconomyModule : InteractionModuleBase<SocketInteractionContext>
    {
        private readonly IEconomyService _economyService;
        private readonly IEconomyConfigService _configService;
        private readonly IResponseDispatcher _dispatcher;
        private readonly IEconomyAuditLogger _auditLogger;

        public EconomyModule(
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

        [SlashCommand("work", "Work to earn server currency.")]
        public async Task WorkAsync()
        {
            var invCtx = CommandInvocationContext.FromInteraction(Context);
            var result = await _economyService.ExecuteWorkAsync(Context.Guild.Id, Context.User.Id);

            if (!result.IsSuccess)
            {
                if (result.ErrorCode == EconomyErrorCodes.WorkCooldown && result.Value is not null)
                {
                    await _dispatcher.SendReplyAsync(
                        invCtx,
                        embed: EconomyEmbedFactory.BuildCooldownEmbed(result.Value.NextWorkAtUtc),
                        ephemeral: true);
                    return;
                }

                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Work Failed", result.ErrorMessage ?? "Unable to complete work."),
                    ephemeral: true);
                return;
            }

            var work = result.Value!;
            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildWorkSuccessEmbed(work, Context.User),
                components: EconomyEmbedFactory.BuildWorkReminderComponent(Context.Guild.Id, Context.User.Id, work.NextWorkAtUtc));
        }

        [SlashCommand("collect", "Collect currency payouts from your eligible roles.")]
        public async Task CollectAsync()
        {
            var invCtx = CommandInvocationContext.FromInteraction(Context);
            ulong[] roleIds = Context.User is SocketGuildUser guildUser
                ? guildUser.Roles.Select(r => r.Id).ToArray()
                : Array.Empty<ulong>();

            var result = await _economyService.CollectRoleIncomeAsync(Context.Guild.Id, Context.User.Id, roleIds);

            if (!result.IsSuccess)
            {
                if (result.ErrorCode == EconomyErrorCodes.RoleIncomeOnCooldown && result.Value is not null)
                {
                    await _dispatcher.SendReplyAsync(
                        invCtx,
                        embed: EconomyEmbedFactory.BuildCollectCooldownEmbed(result.Value),
                        ephemeral: true);
                    return;
                }

                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed(
                        "Collect Failed",
                        result.ErrorMessage ?? "Unable to collect role income."),
                    ephemeral: true);
                return;
            }

            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildCollectSuccessEmbed(result.Value!, Context.User));
        }

        [SlashCommand("balance", "Check your or another member's balance.")]
        public async Task BalanceAsync(
            [Summary("user", "Member whose balance you want to view (defaults to yourself).")] SocketGuildUser? user = null)
        {
            var invCtx = CommandInvocationContext.FromInteraction(Context);
            IUser target = user ?? Context.User;

            var result = await _economyService.GetAccountSummaryAsync(Context.Guild.Id, target.Id);
            if (!result.IsSuccess)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Balance Error", result.ErrorMessage ?? "Unable to load balance."),
                    ephemeral: true);
                return;
            }

            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildBalanceEmbed(result.Value!, target));
        }

        [SlashCommand("leaderboard", "View the server economy leaderboard.")]
        public async Task LeaderboardAsync(
            [Summary("page", "Leaderboard page number (defaults to 1).")] int page = 1)
        {
            var invCtx = CommandInvocationContext.FromInteraction(Context);
            if (page < 1)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Invalid Page", "Page number must be 1 or greater."),
                    ephemeral: true);
                return;
            }

            var config = await _configService.GetOrCreateConfigAsync(Context.Guild.Id);
            var result = await _economyService.GetLeaderboardAsync(Context.Guild.Id, page, pageSize: 10);

            if (!result.IsSuccess)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Leaderboard Error", result.ErrorMessage ?? "Unable to load leaderboard."),
                    ephemeral: true);
                return;
            }

            var snapshot = result.Value!;
            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildLeaderboardEmbed(
                    snapshot,
                    page,
                    config.CurrencySymbol,
                    id => Context.Guild.GetUser(id) is { } member ? $"{member.DisplayName} (<@{id}>)" : $"<@{id}>"));
        }

        [SlashCommand("pay", "Transfer currency to another member.")]
        public async Task PayAsync(
            [Summary("user", "Recipient member.")] SocketGuildUser user,
            [Summary("amount", "Amount to transfer (must be greater than 0).")] long amount)
        {
            var invCtx = CommandInvocationContext.FromInteraction(Context);

            if (user.IsBot)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed(
                        "Invalid Recipient",
                        "You cannot pay a bot account. Use `/burn` or `#burn` to pay the server store."),
                    ephemeral: true);
                return;
            }

            if (amount <= 0)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Invalid Amount", "Transfer amount must be greater than zero."),
                    ephemeral: true);
                return;
            }

            var result = await _economyService.TransferAsync(Context.Guild.Id, Context.User.Id, user.Id, amount);
            if (!result.IsSuccess)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Transfer Failed", result.ErrorMessage ?? "Unable to complete transfer."),
                    ephemeral: true);
                return;
            }

            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildTransferEmbed(result.Value!, Context.User, user));
        }

        [SlashCommand("burn", "Permanently burn currency (e.g., to pay the server store).")]
        public async Task BurnAsync(
            [Summary("amount", "Amount to burn (must be greater than 0).")] long amount,
            [Summary("memo", "Optional memo or store order reference.")] string? memo = null)
        {
            var invCtx = CommandInvocationContext.FromInteraction(Context);

            if (amount <= 0)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Invalid Amount", "Burn amount must be greater than zero."),
                    ephemeral: true);
                return;
            }

            var result = await _economyService.BurnAsync(Context.Guild.Id, Context.User.Id, amount, memo);
            if (!result.IsSuccess)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Burn Failed", result.ErrorMessage ?? "Unable to burn currency."),
                    ephemeral: true);
                return;
            }

            var burn = result.Value!;
            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildBurnEmbed(burn, Context.User));

            await _auditLogger.LogBurnAsync(
                Context.Guild.Id,
                Context.User.Id,
                burn.BurnedAmount,
                burn.NewBalance,
                burn.CurrencySymbol,
                burn.Memo);
        }
    }
}
