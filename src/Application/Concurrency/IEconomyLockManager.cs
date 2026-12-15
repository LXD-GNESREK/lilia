namespace Lilia.Application.Concurrency
{
    public interface IEconomyLockManager
    {
        Task<IDisposable> AcquireUserLockAsync(ulong guildId, ulong userId, CancellationToken ct = default);
        Task<IDisposable> AcquireTwoUserLocksAsync(ulong guildId, ulong userA, ulong userB, CancellationToken ct = default);
        Task<IDisposable> AcquireGuildExclusiveLockAsync(ulong guildId, CancellationToken ct = default);
    }
}
