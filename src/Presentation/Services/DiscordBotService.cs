using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Lilia.Presentation.Services
{
    public class DiscordBotService : BackgroundService
    {
        private readonly DiscordSocketClient _client;
        private readonly IConfiguration _configuration;
        private readonly ILogger<DiscordBotService> _logger;
        private readonly InteractionHandler _interactionHandler;
        private readonly PrefixCommandHandler _prefixCommandHandler;

        public DiscordBotService(
            DiscordSocketClient client,
            IConfiguration configuration,
            ILogger<DiscordBotService> logger,
            InteractionHandler interactionHandler,
            PrefixCommandHandler prefixCommandHandler)
        {
            _client = client;
            _configuration = configuration;
            _logger = logger;
            _interactionHandler = interactionHandler;
            _prefixCommandHandler = prefixCommandHandler;
        }

        public override async Task StartAsync(CancellationToken cancellationToken)
        {
            await _interactionHandler.InitializeAsync(cancellationToken);
            await _prefixCommandHandler.InitializeAsync(cancellationToken);
            await base.StartAsync(cancellationToken);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _client.Log += LogAsync;

            string token = _configuration["Discord:Token"] ?? throw new InvalidOperationException("Discord token is missing from configuration.");

            await _client.LoginAsync(TokenType.Bot, token);
            await _client.StartAsync();

            await Task.Delay(Timeout.Infinite, stoppingToken);
        }

        private Task LogAsync(LogMessage message)
        {
            LogLevel severity = message.Severity switch
            {
                LogSeverity.Critical => LogLevel.Critical,
                LogSeverity.Error => LogLevel.Error,
                LogSeverity.Warning => LogLevel.Warning,
                LogSeverity.Info => LogLevel.Information,
                LogSeverity.Verbose => LogLevel.Debug,
                _ => LogLevel.Information
            };

            _logger.Log(severity, message.Exception, "{Message}", message.Message ?? message.Exception?.Message);
            return Task.CompletedTask;
        }

        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            await _prefixCommandHandler.ShutdownAsync(cancellationToken);
            await _interactionHandler.ShutdownAsync(cancellationToken);
            _client.Log -= LogAsync;
            await _client.StopAsync();
            await base.StopAsync(cancellationToken);
        }
    }
}
