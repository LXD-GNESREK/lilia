using System.Data;
using Lilia.Domain.Interfaces;
using Lilia.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Lilia.Infrastructure.Persistence
{
    public sealed class EconomyUnitOfWork : IEconomyUnitOfWork
    {
        private readonly LiliaDBContext _dbContext;

        public EconomyUnitOfWork(LiliaDBContext dbContext)
        {
            _dbContext = dbContext;
        }

        public async Task<T> ExecuteInImmediateTransactionAsync<T>(
            Func<CancellationToken, Task<T>> action,
            CancellationToken ct = default)
        {
            var connection = _dbContext.Database.GetDbConnection();
            bool openedHere = false;

            if (connection.State != ConnectionState.Open)
            {
                await _dbContext.Database.OpenConnectionAsync(ct);
                openedHere = true;
            }

            _dbContext.ChangeTracker.Clear();

            if (connection is not SqliteConnection sqliteConnection)
            {
                await using var genericTx = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                try
                {
                    var result = await action(ct);
                    await genericTx.CommitAsync(ct);
                    return result;
                }
                catch
                {
                    await genericTx.RollbackAsync(CancellationToken.None);
                    throw;
                }
                finally
                {
                    if (openedHere)
                    {
                        await _dbContext.Database.CloseConnectionAsync();
                    }
                }
            }

            await using var sqliteTx = sqliteConnection.BeginTransaction(IsolationLevel.Serializable, deferred: false);
            await _dbContext.Database.UseTransactionAsync(sqliteTx, ct);

            try
            {
                var result = await action(ct);
                await sqliteTx.CommitAsync(ct);
                return result;
            }
            catch
            {
                await sqliteTx.RollbackAsync(CancellationToken.None);
                throw;
            }
            finally
            {
                await _dbContext.Database.UseTransactionAsync(null, CancellationToken.None);
                if (openedHere)
                {
                    await _dbContext.Database.CloseConnectionAsync();
                }
            }
        }

        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            return _dbContext.SaveChangesAsync(ct);
        }
    }
}
