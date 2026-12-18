namespace Lilia.Presentation.Services
{
    public interface IGuildPrefixCache
    {
        Task<string> GetPrefixAsync(ulong guildId, CancellationToken ct = default);
        void Invalidate(ulong guildId);
    }
}
