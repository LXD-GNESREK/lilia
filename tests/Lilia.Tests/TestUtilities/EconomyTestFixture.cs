using Lilia.Application.Concurrency;
using Lilia.Application.Services;
using Lilia.Domain.Interfaces;
using Lilia.Infrastructure.Data;
using Lilia.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Lilia.Tests.TestUtilities
{
    public sealed class EconomyTestFixture : IAsyncDisposable
    {
        private readonly string _tempDir;
        public string DatabasePath { get; }
        public string ConnectionString { get; }
        public FakeTimeProvider TimeProvider { get; }
        public ServiceProvider ServiceProvider { get; }

        private EconomyTestFixture(
            string tempDir,
            string databasePath,
            string connectionString,
            FakeTimeProvider timeProvider,
            ServiceProvider serviceProvider)
        {
            _tempDir = tempDir;
            DatabasePath = databasePath;
            ConnectionString = connectionString;
            TimeProvider = timeProvider;
            ServiceProvider = serviceProvider;
        }

        public static async Task<EconomyTestFixture> CreateAsync(DateTimeOffset? initialUtcNow = null)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"lilia-tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            string dbPath = Path.Combine(tempDir, "lilia-test.db");
            string connectionString = $"Data Source={dbPath}";

            var timeProvider = new FakeTimeProvider(
                initialUtcNow ?? new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

            var services = new ServiceCollection();
            services.AddSingleton<TimeProvider>(timeProvider);
            services.AddSingleton<SqlitePragmaConnectionInterceptor>();
            services.AddDbContext<LiliaDBContext>((sp, options) =>
                options.UseSqlite(connectionString)
                       .AddInterceptors(sp.GetRequiredService<SqlitePragmaConnectionInterceptor>()));

            services.AddSingleton<IEconomyLockManager, EconomyLockManager>();
            services.AddScoped<IEconomyRepository, EconomyRepository>();
            services.AddScoped<IEconomyUnitOfWork, EconomyUnitOfWork>();
            services.AddScoped<IEconomyService, EconomyService>();
            services.AddScoped<IEconomyConfigService, EconomyConfigService>();
            services.AddScoped<IEconomyMigrationService, EconomyMigrationService>();

            var serviceProvider = services.BuildServiceProvider();

            using (var scope = serviceProvider.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<LiliaDBContext>();
                await db.Database.MigrateAsync();
            }

            return new EconomyTestFixture(tempDir, dbPath, connectionString, timeProvider, serviceProvider);
        }

        public AsyncServiceScope CreateScope() => ServiceProvider.CreateAsyncScope();

        public async ValueTask DisposeAsync()
        {
            await ServiceProvider.DisposeAsync();
            SqliteConnection.ClearAllPools();

            if (Directory.Exists(_tempDir))
            {
                try
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
                catch
                {
                    // Best-effort cleanup for temp SQLite files.
                }
            }
        }
    }
}
