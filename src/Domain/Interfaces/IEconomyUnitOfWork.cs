namespace Lilia.Domain.Interfaces
{
    public interface IEconomyUnitOfWork
    {
        Task<T> ExecuteInImmediateTransactionAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct = default);
        Task<int> SaveChangesAsync(CancellationToken ct = default);
    }
}
