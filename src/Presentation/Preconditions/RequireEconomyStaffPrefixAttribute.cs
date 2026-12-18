using Discord.Commands;
using Discord.WebSocket;
using Microsoft.Extensions.DependencyInjection;

namespace Lilia.Presentation.Preconditions
{
    public sealed class RequireEconomyStaffPrefixAttribute : PreconditionAttribute
    {
        public override async Task<PreconditionResult> CheckPermissionsAsync(
            ICommandContext context,
            CommandInfo command,
            IServiceProvider services)
        {
            if (context.User is not SocketGuildUser guildUser)
            {
                return PreconditionResult.FromError("This command can only be used inside a server.");
            }

            var auth = services.GetRequiredService<IEconomyAuthorizationService>();
            bool allowed = await auth.IsEconomyStaffAsync(guildUser);
            return allowed
                ? PreconditionResult.FromSuccess()
                : PreconditionResult.FromError("You lack the required Economy Staff permissions to run this command.");
        }
    }
}
