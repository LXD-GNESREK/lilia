using Discord;
using Discord.Commands;
using Discord.Interactions;

namespace Lilia.Presentation.Services
{
    public sealed class CommandInvocationContext
    {
        public ulong GuildId { get; }
        public ulong ChannelId { get; }
        public ulong UserId { get; }
        public IUser User { get; }
        public bool IsInteraction => InteractionContext is not null;

        internal SocketInteractionContext? InteractionContext { get; }
        internal SocketCommandContext? CommandContext { get; }

        private CommandInvocationContext(
            ulong guildId,
            ulong channelId,
            ulong userId,
            IUser user,
            SocketInteractionContext? interactionContext,
            SocketCommandContext? commandContext)
        {
            GuildId = guildId;
            ChannelId = channelId;
            UserId = userId;
            User = user;
            InteractionContext = interactionContext;
            CommandContext = commandContext;
        }

        public static CommandInvocationContext FromInteraction(SocketInteractionContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return new CommandInvocationContext(
                guildId: context.Guild?.Id ?? 0UL,
                channelId: context.Channel.Id,
                userId: context.User.Id,
                user: context.User,
                interactionContext: context,
                commandContext: null);
        }

        public static CommandInvocationContext FromPrefix(SocketCommandContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return new CommandInvocationContext(
                guildId: context.Guild?.Id ?? 0UL,
                channelId: context.Channel.Id,
                userId: context.User.Id,
                user: context.User,
                interactionContext: null,
                commandContext: context);
        }
    }
}
