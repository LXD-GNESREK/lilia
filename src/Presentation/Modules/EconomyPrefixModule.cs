using Discord;
using Discord.Commands;
using Discord.WebSocket;
using Lilia.Application.DTOs;
using Lilia.Application.Services;
using Lilia.Presentation.Preconditions;
using Lilia.Presentation.Services;
using Lilia.Presentation.Utilities;

namespace Lilia.Presentation.Modules
{
    [RequireContext(ContextType.Guild)]
    public sealed class EconomyPrefixModule : ModuleBase<SocketCommandContext>
    {
        private readonly IEconomyService _economyService;
        private readonly IEconomyConfigService _configService;
        private readonly IGuildPrefixCache _prefixCache;
        private readonly IResponseDispatcher _dispatcher;
        private readonly IEconomyAuditLogger _auditLogger;

        public EconomyPrefixModule(
            IEconomyService economyService,
            IEconomyConfigService configService,
            IGuildPrefixCache prefixCache,
            IResponseDispatcher dispatcher,
            IEconomyAuditLogger auditLogger)
        {
            _economyService = economyService;
            _configService = configService;
            _prefixCache = prefixCache;
            _dispatcher = dispatcher;
            _auditLogger = auditLogger;
        }

        [Command("work")]
        [Alias("w")]
        public async Task WorkAsync()
        {
            var invCtx = CommandInvocationContext.FromPrefix(Context);
            var result = await _economyService.ExecuteWorkAsync(Context.Guild.Id, Context.User.Id);

            if (!result.IsSuccess)
            {
                if (result.ErrorCode == EconomyErrorCodes.WorkCooldown && result.Value is not null)
                {
                    await _dispatcher.SendReplyAsync(
                        invCtx,
                        embed: EconomyEmbedFactory.BuildCooldownEmbed(result.Value.NextWorkAtUtc));
                    return;
                }

                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Work Failed", result.ErrorMessage ?? "Unable to complete work."));
                return;
            }

            var work = result.Value!;
            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildWorkSuccessEmbed(work, Context.User),
                components: EconomyEmbedFactory.BuildWorkReminderComponent(Context.Guild.Id, Context.User.Id, work.NextWorkAtUtc));
        }

        [Command("balance")]
        [Alias("bal")]
        public async Task BalanceAsync(SocketGuildUser? user = null)
        {
            var invCtx = CommandInvocationContext.FromPrefix(Context);
            IUser target = user ?? Context.User;

            var result = await _economyService.GetAccountSummaryAsync(Context.Guild.Id, target.Id);
            if (!result.IsSuccess)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Balance Error", result.ErrorMessage ?? "Unable to load balance."));
                return;
            }

            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildBalanceEmbed(result.Value!, target));
        }

        [Command("leaderboard")]
        [Alias("lb")]
        public async Task LeaderboardAsync(int page = 1)
        {
            var invCtx = CommandInvocationContext.FromPrefix(Context);
            if (page < 1)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Invalid Page", "Page number must be 1 or greater."));
                return;
            }

            var config = await _configService.GetOrCreateConfigAsync(Context.Guild.Id);
            var result = await _economyService.GetLeaderboardAsync(Context.Guild.Id, page, pageSize: 10);

            if (!result.IsSuccess)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Leaderboard Error", result.ErrorMessage ?? "Unable to load leaderboard."));
                return;
            }

            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildLeaderboardEmbed(
                    result.Value!,
                    page,
                    config.CurrencySymbol,
                    id => Context.Guild.GetUser(id) is { } member ? $"{member.DisplayName} (<@{id}>)" : $"<@{id}>"));
        }

        [Command("pay")]
        [Alias("give")]
        public async Task PayAsync(SocketGuildUser user, long amount)
        {
            var invCtx = CommandInvocationContext.FromPrefix(Context);

            if (user.IsBot)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed(
                        "Invalid Recipient",
                        "You cannot pay a bot account. Use `/burn` or `#burn` to pay the server store."));
                return;
            }

            if (amount <= 0)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Invalid Amount", "Transfer amount must be greater than zero."));
                return;
            }

            var result = await _economyService.TransferAsync(Context.Guild.Id, Context.User.Id, user.Id, amount);
            if (!result.IsSuccess)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Transfer Failed", result.ErrorMessage ?? "Unable to complete transfer."));
                return;
            }

            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildTransferEmbed(result.Value!, Context.User, user));
        }

        [Command("burn")]
        [Alias("spend", "paystore")]
        public async Task BurnAsync(long amount, [Remainder] string? memo = null)
        {
            var invCtx = CommandInvocationContext.FromPrefix(Context);

            if (amount <= 0)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Invalid Amount", "Burn amount must be greater than zero."));
                return;
            }

            var result = await _economyService.BurnAsync(Context.Guild.Id, Context.User.Id, amount, memo);
            if (!result.IsSuccess)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Burn Failed", result.ErrorMessage ?? "Unable to burn currency."));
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

        [RequireEconomyStaffPrefix]
        [Command("add-money")]
        public async Task AddMoneyAsync(SocketGuildUser user, long amount, [Remainder] string? reason = null)
        {
            var invCtx = CommandInvocationContext.FromPrefix(Context);

            if (amount <= 0)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Invalid Amount", "Amount to add must be greater than zero."));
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
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Adjustment Failed", result.ErrorMessage ?? "Unable to adjust balance."));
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

        [RequireEconomyStaffPrefix]
        [Command("remove-money")]
        public async Task RemoveMoneyAsync(SocketGuildUser user, long amount, [Remainder] string? reason = null)
        {
            var invCtx = CommandInvocationContext.FromPrefix(Context);

            if (amount <= 0)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Invalid Amount", "Amount to remove must be greater than zero."));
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
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Adjustment Failed", result.ErrorMessage ?? "Unable to adjust balance."));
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

        [RequireEconomyAdminPrefix]
        [Command("econ-config")]
        public async Task EconConfigAsync(string keyOrView = "view", [Remainder] string? value = null)
        {
            var invCtx = CommandInvocationContext.FromPrefix(Context);

            if (string.Equals(keyOrView, "view", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(value))
            {
                var config = await _configService.GetOrCreateConfigAsync(Context.Guild.Id);
                await _dispatcher.SendReplyAsync(invCtx, embed: EconomyEmbedFactory.BuildConfigEmbed(config));
                return;
            }

            if (!EconomyConfigKeyParser.TryParse(keyOrView, value, out var parsedUpdate, out string? parseError))
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Invalid Config Argument", parseError ?? "Invalid configuration option."));
                return;
            }

            var result = await _configService.UpdateConfigAsync(Context.Guild.Id, parsedUpdate!.Mutator);
            if (!result.IsSuccess)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Config Update Failed", result.ErrorMessage ?? "Unable to update config."));
                return;
            }

            if (parsedUpdate.UpdatesPrefix)
            {
                _prefixCache.Invalidate(Context.Guild.Id);
            }

            await _dispatcher.SendReplyAsync(invCtx, embed: EconomyEmbedFactory.BuildConfigEmbed(result.Value!));
            await _auditLogger.LogConfigUpdateAsync(Context.Guild.Id, Context.User.Id, parsedUpdate.AuditSummary);
        }

        [RequireEconomyAdminPrefix]
        [Command("wipe-user")]
        public async Task WipeUserAsync(SocketGuildUser user, [Remainder] string? reason = null)
        {
            var invCtx = CommandInvocationContext.FromPrefix(Context);
            var result = await _economyService.WipeUserAsync(Context.Guild.Id, Context.User.Id, user.Id, reason);

            if (!result.IsSuccess)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Wipe Failed", result.ErrorMessage ?? "Unable to wipe user."));
                return;
            }

            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildInfoEmbed(
                    "User Account Wiped",
                    $"<@{user.Id}>'s balance and work cooldown have been reset to zero."));

            await _auditLogger.LogWipeUserAsync(Context.Guild.Id, Context.User.Id, user.Id, reason);
        }

        [RequireEconomyAdminPrefix]
        [Command("wipe-economy")]
        public async Task WipeEconomyAsync(string confirmCode)
        {
            var invCtx = CommandInvocationContext.FromPrefix(Context);
            var result = await _economyService.WipeGuildEconomyAsync(Context.Guild.Id, Context.User.Id, confirmCode);

            if (!result.IsSuccess)
            {
                string message = result.ErrorCode == EconomyErrorCodes.InvalidConfirmationToken
                    ? $"Confirmation code mismatch. Pass exact token: `CONFIRM-WIPE-{Context.Guild.Id}`."
                    : result.ErrorMessage ?? "Unable to wipe server economy.";

                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Wipe Economy Rejected", message));
                return;
            }

            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildInfoEmbed(
                    "Server Economy Wiped",
                    $"Reset **{result.Value}** account(s) in this server to zero. Backups were not modified."));

            await _auditLogger.LogWipeGuildAsync(Context.Guild.Id, Context.User.Id, result.Value);
        }
    }
}
