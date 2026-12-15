using Discord;
using Discord.Commands;
using Discord.Interactions;
using Discord.WebSocket;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Lilia.Application.Concurrency;
using Lilia.Application.Services;
using Lilia.Domain.Interfaces;
using Lilia.Infrastructure.Data;
using Lilia.Infrastructure.Persistence;
using Lilia.Presentation.Cli;
using Lilia.Presentation.Configuration;
using Lilia.Presentation.Preconditions;
using Lilia.Presentation.Services;

namespace Lilia.Presentation
{
    public class Program
    {
        public static async Task<int> Main(string[] args)
        {
            if (MigrationCliRunner.IsCliSubcommand(args))
            {
                return await MigrationCliRunner.RunAsync(args);
            }

            var host = Host.CreateDefaultBuilder(args)
                .ConfigureAppConfiguration(config =>
                {
                    config.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);
                    config.AddEnvironmentVariables();
                })
                .ConfigureServices((context, services) =>
                {
                    services.Configure<FeatureFlagsOptions>(
                        context.Configuration.GetSection(FeatureFlagsOptions.SectionName));

                    services.AddMemoryCache();
                    services.AddSingleton(TimeProvider.System);
                    services.AddSingleton<SqlitePragmaConnectionInterceptor>();

                    string connectionString = context.Configuration.GetConnectionString("DefaultConnection")
                        ?? throw new InvalidOperationException("Database connection string not found.");
                    services.AddDbContext<LiliaDBContext>((sp, options) =>
                        options.UseSqlite(connectionString)
                               .AddInterceptors(sp.GetRequiredService<SqlitePragmaConnectionInterceptor>()));

                    // Economy Application & Infrastructure services
                    services.AddSingleton<IEconomyLockManager, EconomyLockManager>();
                    services.AddScoped<IEconomyRepository, EconomyRepository>();
                    services.AddScoped<IEconomyUnitOfWork, EconomyUnitOfWork>();
                    services.AddScoped<IEconomyService, EconomyService>();
                    services.AddScoped<IEconomyConfigService, EconomyConfigService>();
                    services.AddScoped<IEconomyMigrationService, EconomyMigrationService>();

                    // Discord client & command services
                    var discordConfig = new DiscordSocketConfig
                    {
                        GatewayIntents = GatewayIntents.AllUnprivileged | GatewayIntents.MessageContent | GatewayIntents.GuildMembers,
                        AlwaysDownloadUsers = true
                    };
                    services.AddSingleton(new DiscordSocketClient(discordConfig));
                    services.AddSingleton(sp => new InteractionService(
                        sp.GetRequiredService<DiscordSocketClient>(),
                        new InteractionServiceConfig
                        {
                            DefaultRunMode = Discord.Interactions.RunMode.Sync
                        }));
                    services.AddSingleton(new CommandService(new CommandServiceConfig
                    {
                        DefaultRunMode = Discord.Commands.RunMode.Sync,
                        CaseSensitiveCommands = false
                    }));

                    // Presentation Economy services
                    services.AddSingleton<IGuildPrefixCache, GuildPrefixCache>();
                    services.AddSingleton<IResponseDispatcher, DefaultResponseDispatcher>();
                    services.AddScoped<IEconomyAuthorizationService, EconomyAuthorizationService>();
                    services.AddScoped<IEconomyAuditLogger, EconomyAuditLogger>();
                    services.AddSingleton<InteractionHandler>();
                    services.AddSingleton<PrefixCommandHandler>();

                    services.AddHostedService<DiscordBotService>();
                    services.AddHostedService<WorkReminderWorker>();
                })
                .Build();

            using (var migrationScope = host.Services.CreateScope())
            {
                var db = migrationScope.ServiceProvider.GetRequiredService<LiliaDBContext>();
                await db.Database.MigrateAsync();
            }

            await host.RunAsync();
            return 0;
        }
    }
}
