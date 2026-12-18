using Discord;
using Discord.Commands;
using Discord.WebSocket;
using Lilia.Presentation.Modules;
using Lilia.Presentation.Utilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lilia.Presentation.Services
{
    public sealed class PrefixCommandHandler
    {
        private readonly DiscordSocketClient _client;
        private readonly CommandService _commandService;
        private readonly IGuildPrefixCache _prefixCache;
        private readonly IServiceProvider _rootServices;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<PrefixCommandHandler> _logger;

        private bool _initialized;

        public PrefixCommandHandler(
            DiscordSocketClient client,
            CommandService commandService,
            IGuildPrefixCache prefixCache,
            IServiceProvider rootServices,
            IServiceScopeFactory scopeFactory,
            ILogger<PrefixCommandHandler> logger)
        {
            _client = client;
            _commandService = commandService;
            _prefixCache = prefixCache;
            _rootServices = rootServices;
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public async Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            if (_initialized)
            {
                return;
            }

            // Explicitly register ONLY the Economy prefix module (never blanket assembly scan).
            await _commandService.AddModuleAsync<EconomyPrefixModule>(_rootServices);

            _client.MessageReceived += OnMessageReceivedAsync;
            _commandService.Log += LogAsync;
            _initialized = true;

            _logger.LogInformation(
                "PrefixCommandHandler initialized with {CommandCount} Economy prefix commands.",
                _commandService.Commands.Count());
        }

        public Task ShutdownAsync(CancellationToken cancellationToken = default)
        {
            if (!_initialized)
            {
                return Task.CompletedTask;
            }

            _client.MessageReceived -= OnMessageReceivedAsync;
            _commandService.Log -= LogAsync;
            _initialized = false;
            return Task.CompletedTask;
        }

        private Task OnMessageReceivedAsync(SocketMessage rawMessage)
        {
            if (rawMessage is not SocketUserMessage message)
            {
                return Task.CompletedTask;
            }

            if (message.Author.IsBot || message.Author.IsWebhook)
            {
                return Task.CompletedTask;
            }

            if (message.Channel is not SocketGuildChannel guildChannel)
            {
                return Task.CompletedTask;
            }

            // Offload to avoid blocking the Discord gateway dispatch thread.
            _ = ProcessPrefixMessageAsync(message, guildChannel.Guild.Id);
            return Task.CompletedTask;
        }

        private async Task ProcessPrefixMessageAsync(SocketUserMessage message, ulong guildId)
        {
            try
            {
                string prefix = await _prefixCache.GetPrefixAsync(guildId);
                int argPos = 0;

                if (!message.HasStringPrefix(prefix, ref argPos))
                {
                    return;
                }

                // Ignore bare prefix or prefix followed by whitespace (e.g. "# heading" or "#1").
                if (argPos >= message.Content.Length || char.IsWhiteSpace(message.Content[argPos]))
                {
                    return;
                }

                await using var scope = _scopeFactory.CreateAsyncScope();
                var context = new SocketCommandContext(_client, message);
                var result = await _commandService.ExecuteAsync(context, argPos, scope.ServiceProvider);

                if (result.IsSuccess)
                {
                    return;
                }

                // Silently ignore unknown commands so normal messages like "#1" or "#general" never trigger error spam.
                if (result.Error == CommandError.UnknownCommand)
                {
                    return;
                }

                string title = result.Error switch
                {
                    CommandError.UnmetPrecondition => "Permission Denied",
                    CommandError.BadArgCount => "Invalid Arguments",
                    CommandError.ParseFailed => "Invalid Input",
                    CommandError.ObjectNotFound => "Not Found",
                    _ => "Command Error"
                };

                _logger.LogWarning(
                    "Prefix command failed in guild {GuildId} for user {UserId}: {Error} - {Reason}",
                    guildId,
                    message.Author.Id,
                    result.Error,
                    result.ErrorReason);

                var dispatcher = scope.ServiceProvider.GetRequiredService<IResponseDispatcher>();
                var invCtx = CommandInvocationContext.FromPrefix(context);
                await dispatcher.SendReplyAsync(
                    invCtx,
                    embed: EconomyEmbedFactory.BuildErrorEmbed(title, result.ErrorReason));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled exception processing prefix message {MessageId} in guild {GuildId}.", message.Id, guildId);
            }
        }

        private Task LogAsync(LogMessage message)
        {
            LogLevel severity = message.Severity switch
            {
                LogSeverity.Critical => LogLevel.Critical,
                LogSeverity.Error => LogLevel.Error,
                LogSeverity.Warning => LogLevel.Warning,
                LogSeverity.Info => LogLevel.Information,
                LogSeverity.Verbose => LogLevel.Trace,
                LogSeverity.Debug => LogLevel.Debug,
                _ => LogLevel.Information
            };

            _logger.Log(severity, message.Exception, "{Message}", message.Message ?? message.Exception?.Message);
            return Task.CompletedTask;
        }
    }
}
