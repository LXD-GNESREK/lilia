using Discord;

namespace Lilia.Presentation.Services
{
    public interface IResponseDispatcher
    {
        Task SendReplyAsync(
            CommandInvocationContext ctx,
            string? text = null,
            Embed? embed = null,
            MessageComponent? components = null,
            bool ephemeral = false);
    }
}
