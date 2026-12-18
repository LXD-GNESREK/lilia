using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Lilia.Presentation.Configuration;
using Lilia.Presentation.Utilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Lilia.Presentation.Services
{
    public class InteractionHandler
    {
        private readonly DiscordSocketClient _client;
        private readonly InteractionService _handler;
        private readonly IServiceProvider _rootServices;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<InteractionHandler> _logger;
        private readonly IConfiguration _configuration;
        private readonly FeatureFlagsOptions _featureFlags;

        private bool _initialized;

        public InteractionHandler(
            DiscordSocketClient client,
            InteractionService handler,
            IServiceProvider rootServices,
            IServiceScopeFactory scopeFactory,
            ILogger<InteractionHandler> logger,
            IConfiguration configuration,
            IOptions<FeatureFlagsOptions> featureFlags)
        {
            _client = client;
            _handler = handler;
            _rootServices = rootServices;
            _scopeFactory = scopeFactory;
            _logger = logger;
            _configuration = configuration;
            _featureFlags = featureFlags.Value;
        }

        public async Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            if (_initialized)
            {
                return;
            }

            if (_featureFlags.EnableUnitManagement)
            {
                await _handler.AddModuleAsync<Modules.OrganisationModule>(_rootServices);
                await _handler.AddModuleAsync<Modules.UnitModule>(_rootServices);
                await _handler.AddModuleAsync<Modules.RegistryModule>(_rootServices);
                _logger.LogInformation("Unit Management commands are ENABLED (OrganisationModule, UnitModule, RegistryModule registered).");
            }
            else
            {
                _logger.LogInformation("Unit Management commands are DISABLED (OrganisationModule, UnitModule, RegistryModule not registered).");
            }

            // Register Economy Slash & Component modules unconditionally.
            await _handler.AddModuleAsync<Modules.EconomyModule>(_rootServices);
            await _handler.AddModuleAsync<Modules.RoleIncomeModule>(_rootServices);
            await _handler.AddModuleAsync<Modules.EconomyStaffModule>(_rootServices);
            await _handler.AddModuleAsync<Modules.EconomyAdminModule>(_rootServices);
            await _handler.AddModuleAsync<Modules.EconomyComponentModule>(_rootServices);
            _logger.LogInformation("Economy interaction modules registered (EconomyModule, RoleIncomeModule, EconomyStaffModule, EconomyAdminModule, EconomyComponentModule).");

            _client.Ready += ReadyAsync;
            _handler.Log += LogAsync;
            _client.InteractionCreated += OnInteractionCreatedAsync;
            _handler.InteractionExecuted += HandleInteractionExecutedAsync;
            _initialized = true;
        }

        public Task ShutdownAsync(CancellationToken cancellationToken = default)
        {
            if (!_initialized)
            {
                return Task.CompletedTask;
            }

            _client.Ready -= ReadyAsync;
            _handler.Log -= LogAsync;
            _client.InteractionCreated -= OnInteractionCreatedAsync;
            _handler.InteractionExecuted -= HandleInteractionExecutedAsync;
            _initialized = false;
            return Task.CompletedTask;
        }

        private Task OnInteractionCreatedAsync(SocketInteraction interaction)
        {
            // Offload to avoid blocking the Discord gateway thread while keeping DI scope alive across RunMode.Sync execution.
            _ = ExecuteInteractionInScopeAsync(interaction);
            return Task.CompletedTask;
        }

        private async Task ExecuteInteractionInScopeAsync(SocketInteraction interaction)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var context = new SocketInteractionContext(_client, interaction);
                await _handler.ExecuteCommandAsync(context, scope.ServiceProvider);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Exception occurred while handling interaction {InteractionId}.", interaction.Id);

                if (interaction.Type == InteractionType.ApplicationCommand && interaction.HasResponded)
                {
                    try
                    {
                        await interaction.DeleteOriginalResponseAsync();
                    }
                    catch
                    {
                        // Best-effort cleanup.
                    }
                }
            }
        }

        private async Task ReadyAsync()
        {
            ulong? devGuildID = _configuration.GetValue<ulong?>("Discord:DevGuildId");

            if (devGuildID.HasValue && devGuildID.Value != 0)
            {
                _logger.LogInformation("Syncing {ModuleCount} modules and {CommandCount} slash commands to guild {GuildId}.",
                    _handler.Modules.Count, _handler.SlashCommands.Count, devGuildID.Value);
                await _handler.RegisterCommandsToGuildAsync(devGuildID.Value, deleteMissing: true);
                _logger.LogInformation("Commands registered to Server: {GuildId}", devGuildID.Value);
            }
            else
            {
                _logger.LogInformation("Syncing {ModuleCount} modules and {CommandCount} slash commands globally.",
                    _handler.Modules.Count, _handler.SlashCommands.Count);
                await _handler.RegisterCommandsGloballyAsync(deleteMissing: true);
                _logger.LogInformation("Commands registered globally.");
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

        private async Task HandleInteractionExecutedAsync(ICommandInfo command, IInteractionContext context, IResult result)
        {
            if (result.IsSuccess)
            {
                return;
            }

            _logger.LogError("Interaction command {CommandName} failed: {Error} - {ErrorReason}",
                command?.Name, result.Error, result.ErrorReason);

            if (result.Error == InteractionCommandError.UnknownCommand)
            {
                return;
            }

            var errorEmbed = EconomyEmbedFactory.BuildErrorEmbed(
                result.Error == InteractionCommandError.UnmetPrecondition ? "Permission Denied" : "Command Error",
                result.ErrorReason);

            if (context.Interaction.HasResponded)
            {
                await context.Interaction.FollowupAsync(embed: errorEmbed, ephemeral: true);
            }
            else
            {
                await context.Interaction.RespondAsync(embed: errorEmbed, ephemeral: true);
            }
        }
    }
}
