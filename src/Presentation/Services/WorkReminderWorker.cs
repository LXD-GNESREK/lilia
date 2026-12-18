using System.Net;
using Discord;
using Discord.Net;
using Discord.WebSocket;
using Lilia.Application.Services;
using Lilia.Domain.Entities.Economy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Lilia.Presentation.Services
{
    public sealed class WorkReminderWorker : BackgroundService
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

        private readonly DiscordSocketClient _client;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IGuildPrefixCache _prefixCache;
        private readonly ILogger<WorkReminderWorker> _logger;

        public WorkReminderWorker(
            DiscordSocketClient client,
            IServiceScopeFactory scopeFactory,
            IGuildPrefixCache prefixCache,
            ILogger<WorkReminderWorker> logger)
        {
            _client = client;
            _scopeFactory = scopeFactory;
            _prefixCache = prefixCache;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(PollInterval);

            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (_client.ConnectionState != ConnectionState.Connected)
                {
                    continue;
                }

                try
                {
                    await ProcessDueRemindersAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Unexpected error while polling due work reminders.");
                }
            }
        }

        private async Task ProcessDueRemindersAsync(CancellationToken ct)
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var economyService = scope.ServiceProvider.GetRequiredService<IEconomyService>();
            var dueReminders = await economyService.GetDueRemindersAsync(ct);

            foreach (var reminder in dueReminders)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                try
                {
                    await DeliverReminderAsync(reminder, economyService, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "Failed to process work reminder {ReminderId} for user {UserId} in guild {GuildId}.",
                        reminder.Id,
                        reminder.UserId,
                        reminder.GuildId);
                }
            }
        }

        private async Task DeliverReminderAsync(
            WorkReminder reminder,
            IEconomyService economyService,
            CancellationToken ct)
        {
            string prefix = await _prefixCache.GetPrefixAsync(reminder.GuildId, ct);
            bool delivered = false;
            bool permanentFailure = false;

            // 1. Try DM delivery first.
            try
            {
                IUser? user = (IUser?)_client.GetUser(reminder.UserId)
                    ?? await _client.Rest.GetUserAsync(reminder.UserId);

                if (user is not null)
                {
                    await user.SendMessageAsync(
                        $"Your work cooldown is ready! Run `/work` or `{prefix}work`.");
                    delivered = true;
                }
            }
            catch (HttpException ex) when (ex.DiscordCode == DiscordErrorCode.CannotSendMessageToUser)
            {
                _logger.LogDebug(
                    "Cannot DM user {UserId} for reminder {ReminderId} (50007). Falling back to channel {ChannelId}.",
                    reminder.UserId,
                    reminder.Id,
                    reminder.ChannelId);
            }
            catch (HttpException ex) when (IsPermanentDiscordError(ex))
            {
                _logger.LogDebug(
                    ex,
                    "Permanent DM error for user {UserId} on reminder {ReminderId}. Falling back to channel {ChannelId}.",
                    reminder.UserId,
                    reminder.Id,
                    reminder.ChannelId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "DM delivery failed for user {UserId} on reminder {ReminderId}. Attempting channel fallback {ChannelId}.",
                    reminder.UserId,
                    reminder.Id,
                    reminder.ChannelId);
            }

            // 2. Fallback to guild channel if DM did not succeed.
            if (!delivered)
            {
                try
                {
                    IMessageChannel? channel = _client.GetChannel(reminder.ChannelId) as IMessageChannel;
                    if (channel is null)
                    {
                        channel = await _client.Rest.GetChannelAsync(reminder.ChannelId) as IMessageChannel;
                    }

                    if (channel is not null)
                    {
                        await channel.SendMessageAsync(
                            $"<@{reminder.UserId}> Your work cooldown is ready! Run `/work` or `{prefix}work`.");
                        delivered = true;
                    }
                    else
                    {
                        _logger.LogWarning(
                            "Work reminder {ReminderId} fallback channel {ChannelId} could not be resolved. Marking sent to prevent infinite retries.",
                            reminder.Id,
                            reminder.ChannelId);
                        permanentFailure = true;
                    }
                }
                catch (HttpException ex) when (IsPermanentDiscordError(ex))
                {
                    _logger.LogWarning(
                        ex,
                        "Permanent Discord error delivering reminder {ReminderId} to channel {ChannelId} (HTTP {StatusCode}, Code {DiscordCode}). Marking sent.",
                        reminder.Id,
                        reminder.ChannelId,
                        ex.HttpCode,
                        ex.DiscordCode);
                    permanentFailure = true;
                }
            }

            if (delivered || permanentFailure)
            {
                await economyService.MarkReminderSentAsync(reminder.Id, ct);
            }
        }

        private static bool IsPermanentDiscordError(HttpException ex)
        {
            return ex.HttpCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound ||
                   ex.DiscordCode is DiscordErrorCode.UnknownUser
                       or DiscordErrorCode.UnknownChannel
                       or DiscordErrorCode.InsufficientPermissions
                       or DiscordErrorCode.MissingPermissions
                       or DiscordErrorCode.CannotSendMessageToUser;
        }
    }
}
