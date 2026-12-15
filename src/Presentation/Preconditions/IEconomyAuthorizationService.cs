using Discord.WebSocket;

namespace Lilia.Presentation.Preconditions
{
    public interface IEconomyAuthorizationService
    {
        Task<bool> IsAdminStaffAsync(SocketGuildUser user, CancellationToken ct = default);
        Task<bool> IsEconomyStaffAsync(SocketGuildUser user, CancellationToken ct = default);
    }
}
