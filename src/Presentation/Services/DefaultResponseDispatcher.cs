using Discord;

namespace Lilia.Presentation.Services
{
    public sealed class DefaultResponseDispatcher : IResponseDispatcher
    {
        public async Task SendReplyAsync(
            CommandInvocationContext ctx,
            string? text = null,
            Embed? embed = null,
            MessageComponent? components = null,
            bool ephemeral = false)
        {
            ArgumentNullException.ThrowIfNull(ctx);

            if (ctx.InteractionContext is not null)
            {
                if (ctx.InteractionContext.Interaction.HasResponded)
                {
                    await ctx.InteractionContext.Interaction.FollowupAsync(
                        text: text,
                        embed: embed,
                        components: components,
                        ephemeral: ephemeral);
                }
                else
                {
                    await ctx.InteractionContext.Interaction.RespondAsync(
                        text: text,
                        embed: embed,
                        components: components,
                        ephemeral: ephemeral);
                }

                return;
            }

            if (ctx.CommandContext is not null)
            {
                await ctx.CommandContext.Message.ReplyAsync(
                    text: text,
                    embed: embed,
                    components: components,
                    allowedMentions: AllowedMentions.None);
            }
        }
    }
}
