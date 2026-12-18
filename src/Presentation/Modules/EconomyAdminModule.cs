using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Lilia.Application.DTOs;
using Lilia.Application.Services;
using Lilia.Presentation.Preconditions;
using Lilia.Presentation.Services;
using Lilia.Presentation.Utilities;

namespace Lilia.Presentation.Modules
{
    [RequireContext(ContextType.Guild)]
    [RequireEconomyAdminInteraction]
    [Group("econ-admin", "Economy administration commands.")]
    public sealed class EconomyAdminModule : InteractionModuleBase<SocketInteractionContext>
    {
        private readonly IEconomyService _economyService;
        private readonly IResponseDispatcher _dispatcher;
        private readonly IEconomyAuditLogger _auditLogger;

        public EconomyAdminModule(
            IEconomyService economyService,
            IResponseDispatcher dispatcher,
            IEconomyAuditLogger auditLogger)
        {
            _economyService = economyService;
            _dispatcher = dispatcher;
            _auditLogger = auditLogger;
        }

        [SlashCommand("wipe-user", "Reset a member's balance and work cooldown to zero.")]
        public async Task WipeUserAsync(
            [Summary("user", "Member whose economy account will be reset.")] SocketGuildUser user,
            [Summary("reason", "Optional reason for the audit log.")] string? reason = null)
        {
            var invCtx = CommandInvocationContext.FromInteraction(Context);
            var result = await _economyService.WipeUserAsync(Context.Guild.Id, Context.User.Id, user.Id, reason);

            if (!result.IsSuccess)
            {
                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Wipe Failed", result.ErrorMessage ?? "Unable to wipe user."),
                    ephemeral: true);
                return;
            }

            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildInfoEmbed(
                    "User Account Wiped",
                    $"<@{user.Id}>'s balance and work cooldown have been reset to zero."));

            await _auditLogger.LogWipeUserAsync(Context.Guild.Id, Context.User.Id, user.Id, reason);
        }

        [SlashCommand("wipe-economy", "Reset all balances in this server's economy.")]
        public async Task WipeEconomyAsync(
            [Summary("confirm-code", "Exact confirmation code: CONFIRM-WIPE-<GuildId>.")] string confirmCode)
        {
            var invCtx = CommandInvocationContext.FromInteraction(Context);
            var result = await _economyService.WipeGuildEconomyAsync(Context.Guild.Id, Context.User.Id, confirmCode);

            if (!result.IsSuccess)
            {
                string message = result.ErrorCode == EconomyErrorCodes.InvalidConfirmationToken
                    ? $"Confirmation code mismatch. Pass exact token: `CONFIRM-WIPE-{Context.Guild.Id}`."
                    : result.ErrorMessage ?? "Unable to wipe server economy.";

                await _dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed("Wipe Economy Rejected", message),
                    ephemeral: true);
                return;
            }

            await _dispatcher.SendReplyAsync(
                invCtx,
                embed: EconomyEmbedFactory.BuildInfoEmbed(
                    "Server Economy Wiped",
                    $"Reset **{result.Value}** account(s) in this server to zero. Backups were not modified."));

            await _auditLogger.LogWipeGuildAsync(Context.Guild.Id, Context.User.Id, result.Value);
        }

        [Group("config", "View or modify guild economy configuration.")]
        public sealed class ConfigSubModule : InteractionModuleBase<SocketInteractionContext>
        {
            private readonly IEconomyConfigService _configService;
            private readonly IGuildPrefixCache _prefixCache;
            private readonly IResponseDispatcher _dispatcher;
            private readonly IEconomyAuditLogger _auditLogger;

            public ConfigSubModule(
                IEconomyConfigService configService,
                IGuildPrefixCache prefixCache,
                IResponseDispatcher dispatcher,
                IEconomyAuditLogger auditLogger)
            {
                _configService = configService;
                _prefixCache = prefixCache;
                _dispatcher = dispatcher;
                _auditLogger = auditLogger;
            }

            [SlashCommand("view", "View the current guild economy configuration.")]
            public async Task ViewAsync()
            {
                var invCtx = CommandInvocationContext.FromInteraction(Context);
                var config = await _configService.GetOrCreateConfigAsync(Context.Guild.Id);
                await _dispatcher.SendReplyAsync(invCtx, embed: EconomyEmbedFactory.BuildConfigEmbed(config));
            }

            [SlashCommand("prefix", "Set the command prefix for text economy commands.")]
            public async Task SetPrefixAsync(
                [Summary("value", "Prefix (1 to 5 non-whitespace characters, e.g. # or !).")] string value)
            {
                var invCtx = CommandInvocationContext.FromInteraction(Context);
                var result = await _configService.UpdateConfigAsync(Context.Guild.Id, c => c.CommandPrefix = value);

                if (!result.IsSuccess)
                {
                    await _dispatcher.SendReplyAsync(
                        invCtx,
                        embed: EconomyEmbedFactory.BuildErrorEmbed("Invalid Prefix", result.ErrorMessage ?? "Prefix update failed."),
                        ephemeral: true);
                    return;
                }

                _prefixCache.Invalidate(Context.Guild.Id);

                await _dispatcher.SendReplyAsync(invCtx, embed: EconomyEmbedFactory.BuildConfigEmbed(result.Value!));
                await _auditLogger.LogConfigUpdateAsync(Context.Guild.Id, Context.User.Id, $"Set `prefix` to `{result.Value!.CommandPrefix}`");
            }

            [SlashCommand("work-payout", "Set minimum and maximum work payout.")]
            public async Task SetWorkPayoutAsync(
                [Summary("min", "Minimum work payout (>= 0).")] long min,
                [Summary("max", "Maximum work payout (>= min).")] long max)
            {
                var invCtx = CommandInvocationContext.FromInteraction(Context);
                var result = await _configService.UpdateConfigAsync(Context.Guild.Id, c =>
                {
                    c.WorkMinPayout = min;
                    c.WorkMaxPayout = max;
                });

                if (!result.IsSuccess)
                {
                    await _dispatcher.SendReplyAsync(
                        invCtx,
                        embed: EconomyEmbedFactory.BuildErrorEmbed("Invalid Work Payout", result.ErrorMessage ?? "Work payout update failed."),
                        ephemeral: true);
                    return;
                }

                await _dispatcher.SendReplyAsync(invCtx, embed: EconomyEmbedFactory.BuildConfigEmbed(result.Value!));
                await _auditLogger.LogConfigUpdateAsync(Context.Guild.Id, Context.User.Id, $"Set `work-payout` to `{min}` – `{max}`");
            }

            [SlashCommand("work-cooldown", "Set work cooldown duration in seconds.")]
            public async Task SetWorkCooldownAsync(
                [Summary("seconds", "Cooldown in seconds (>= 0).")] int seconds)
            {
                var invCtx = CommandInvocationContext.FromInteraction(Context);
                var result = await _configService.UpdateConfigAsync(Context.Guild.Id, c => c.WorkCooldownSeconds = seconds);

                if (!result.IsSuccess)
                {
                    await _dispatcher.SendReplyAsync(
                        invCtx,
                        embed: EconomyEmbedFactory.BuildErrorEmbed("Invalid Cooldown", result.ErrorMessage ?? "Cooldown update failed."),
                        ephemeral: true);
                    return;
                }

                await _dispatcher.SendReplyAsync(invCtx, embed: EconomyEmbedFactory.BuildConfigEmbed(result.Value!));
                await _auditLogger.LogConfigUpdateAsync(Context.Guild.Id, Context.User.Id, $"Set `work-cooldown` to `{seconds}s`");
            }

            [SlashCommand("currency", "Set the currency symbol and optional name.")]
            public async Task SetCurrencyAsync(
                [Summary("symbol", "Currency symbol (e.g. ₡).")] string symbol,
                [Summary("name", "Optional currency name (e.g. Credits).")] string? name = null)
            {
                var invCtx = CommandInvocationContext.FromInteraction(Context);
                var result = await _configService.UpdateConfigAsync(Context.Guild.Id, c =>
                {
                    c.CurrencySymbol = symbol;
                    if (name is not null)
                    {
                        c.CurrencyName = name;
                    }
                });

                if (!result.IsSuccess)
                {
                    await _dispatcher.SendReplyAsync(
                        invCtx,
                        embed: EconomyEmbedFactory.BuildErrorEmbed("Invalid Currency", result.ErrorMessage ?? "Currency update failed."),
                        ephemeral: true);
                    return;
                }

                var updated = result.Value!;
                await _dispatcher.SendReplyAsync(invCtx, embed: EconomyEmbedFactory.BuildConfigEmbed(updated));
                await _auditLogger.LogConfigUpdateAsync(
                    Context.Guild.Id,
                    Context.User.Id,
                    $"Set currency to `{updated.CurrencyName}` (`{updated.CurrencySymbol}`)");
            }

            [SlashCommand("staff-role", "Set or clear the Economy Staff role.")]
            public async Task SetStaffRoleAsync(
                [Summary("role", "Role to assign as Economy Staff (omit to clear).")] IRole? role = null)
            {
                var invCtx = CommandInvocationContext.FromInteraction(Context);
                var result = await _configService.UpdateConfigAsync(Context.Guild.Id, c => c.EconomyStaffRoleId = role?.Id);

                if (!result.IsSuccess)
                {
                    await _dispatcher.SendReplyAsync(
                        invCtx,
                        embed: EconomyEmbedFactory.BuildErrorEmbed("Config Update Failed", result.ErrorMessage ?? "Update failed."),
                        ephemeral: true);
                    return;
                }

                await _dispatcher.SendReplyAsync(invCtx, embed: EconomyEmbedFactory.BuildConfigEmbed(result.Value!));
                await _auditLogger.LogConfigUpdateAsync(
                    Context.Guild.Id,
                    Context.User.Id,
                    role is not null ? $"Set `staff-role` to <@&{role.Id}>" : "Cleared `staff-role`");
            }

            [SlashCommand("admin-role", "Set or clear the Economy Admin role.")]
            public async Task SetAdminRoleAsync(
                [Summary("role", "Role to assign as Economy Admin (omit to clear).")] IRole? role = null)
            {
                var invCtx = CommandInvocationContext.FromInteraction(Context);
                var result = await _configService.UpdateConfigAsync(Context.Guild.Id, c => c.AdminStaffRoleId = role?.Id);

                if (!result.IsSuccess)
                {
                    await _dispatcher.SendReplyAsync(
                        invCtx,
                        embed: EconomyEmbedFactory.BuildErrorEmbed("Config Update Failed", result.ErrorMessage ?? "Update failed."),
                        ephemeral: true);
                    return;
                }

                await _dispatcher.SendReplyAsync(invCtx, embed: EconomyEmbedFactory.BuildConfigEmbed(result.Value!));
                await _auditLogger.LogConfigUpdateAsync(
                    Context.Guild.Id,
                    Context.User.Id,
                    role is not null ? $"Set `admin-role` to <@&{role.Id}>" : "Cleared `admin-role`");
            }

            [SlashCommand("log-channel", "Set or clear the economy audit log channel.")]
            public async Task SetLogChannelAsync(
                [Summary("channel", "Text channel for economy audit logs (omit to clear).")] ITextChannel? channel = null)
            {
                var invCtx = CommandInvocationContext.FromInteraction(Context);
                var result = await _configService.UpdateConfigAsync(Context.Guild.Id, c => c.LogChannelId = channel?.Id);

                if (!result.IsSuccess)
                {
                    await _dispatcher.SendReplyAsync(
                        invCtx,
                        embed: EconomyEmbedFactory.BuildErrorEmbed("Config Update Failed", result.ErrorMessage ?? "Update failed."),
                        ephemeral: true);
                    return;
                }

                await _dispatcher.SendReplyAsync(invCtx, embed: EconomyEmbedFactory.BuildConfigEmbed(result.Value!));
                await _auditLogger.LogConfigUpdateAsync(
                    Context.Guild.Id,
                    Context.User.Id,
                    channel is not null ? $"Set `log-channel` to <#{channel.Id}>" : "Cleared `log-channel`");
            }
        }
    }
}
