using Discord.Interactions;
using Discord.WebSocket;
using Lilia.Application.Services;
using Lilia.Presentation.Utilities;

namespace Lilia.Presentation.Modules
{
    public sealed class EconomyComponentModule : InteractionModuleBase<SocketInteractionContext>
    {
        private readonly IEconomyService _economyService;
        private readonly TimeProvider _timeProvider;

        public EconomyComponentModule(IEconomyService economyService, TimeProvider timeProvider)
        {
            _economyService = economyService;
            _timeProvider = timeProvider;
        }

        [ComponentInteraction(WorkReminderCustomId.InteractionPattern, ignoreGroupNames: true)]
        public async Task HandleWorkReminderButtonAsync(string guildIdRaw, string userIdRaw, string unixReadyRaw)
        {
            if (Context.Interaction is not SocketMessageComponent component)
            {
                await RespondAsync("Unsupported interaction type.", ephemeral: true);
                return;
            }

            if (!WorkReminderCustomId.TryParse(component.Data.CustomId, out ulong guildId, out ulong userId, out long unixReady))
            {
                await RespondAsync("Invalid reminder payload.", ephemeral: true);
                return;
            }

            if (Context.User.Id != userId)
            {
                await RespondAsync("This cooldown reminder belongs to another user.", ephemeral: true);
                return;
            }

            DateTime triggerAtUtc = DateTimeOffset.FromUnixTimeSeconds(unixReady).UtcDateTime;
            DateTime utcNow = _timeProvider.GetUtcNow().UtcDateTime;

            if (triggerAtUtc <= utcNow)
            {
                await component.UpdateAsync(msg =>
                {
                    msg.Components = EconomyEmbedFactory.BuildWorkReminderComponent(
                        guildId,
                        userId,
                        triggerAtUtc,
                        disabled: true,
                        label: "Cooldown Ready");
                });

                await FollowupAsync("Your `/work` cooldown is already ready!", ephemeral: true);
                return;
            }

            var scheduleResult = await _economyService.ScheduleWorkReminderAsync(
                guildId,
                userId,
                Context.Channel.Id,
                triggerAtUtc);

            if (!scheduleResult.IsSuccess)
            {
                await RespondAsync(scheduleResult.ErrorMessage ?? "Failed to schedule work reminder.", ephemeral: true);
                return;
            }

            await component.UpdateAsync(msg =>
            {
                msg.Components = EconomyEmbedFactory.BuildWorkReminderComponent(
                    guildId,
                    userId,
                    triggerAtUtc,
                    disabled: true,
                    label: "Reminder Set");
            });

            await FollowupAsync($"Reminder set! I'll notify you <t:{unixReady}:R>.", ephemeral: true);
        }
    }
}
