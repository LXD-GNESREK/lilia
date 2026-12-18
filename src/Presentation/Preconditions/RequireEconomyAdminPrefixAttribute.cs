using Discord.Commands;
using Discord.WebSocket;
using Microsoft.Extensions.DependencyInjection;

namespace Lilia.Presentation.Preconditions
{
    public sealed class RequireEconomyAdminPrefixAttribute : PreconditionAttribute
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
            bool allowed = await auth.IsAdminStaffAsync(guildUser);
            return allowed
                ? PreconditionResult.FromSuccess()
                : PreconditionResult.FromError("You lack the required Economy Admin permissions to run this command.");
        }
    }
}
