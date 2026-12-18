using System.Globalization;
using Discord.WebSocket;
using Lilia.Application.Services;
using Microsoft.Extensions.Configuration;

namespace Lilia.Presentation.Preconditions
{
    public sealed class EconomyAuthorizationService : IEconomyAuthorizationService
    {
        private readonly IEconomyConfigService _configService;
        private readonly IConfiguration _configuration;

        public EconomyAuthorizationService(
            IEconomyConfigService configService,
            IConfiguration configuration)
        {
            _configService = configService;
            _configuration = configuration;
        }

        public async Task<bool> IsAdminStaffAsync(SocketGuildUser user, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(user);

            if (user.Id == user.Guild.OwnerId || user.GuildPermissions.Administrator)
            {
                return true;
            }

            var config = await _configService.GetOrCreateConfigAsync(user.Guild.Id, ct);
            if (config.AdminStaffRoleId.HasValue)
            {
                return user.Roles.Any(r => r.Id == config.AdminStaffRoleId.Value);
            }

            string? fallbackRaw = _configuration["Roles:AdminStaffRoleID"];
            if (ulong.TryParse(fallbackRaw, NumberStyles.None, CultureInfo.InvariantCulture, out ulong fallbackRoleId) &&
                fallbackRoleId != 0)
            {
                return user.Roles.Any(r => r.Id == fallbackRoleId);
            }

            return false;
        }

        public async Task<bool> IsEconomyStaffAsync(SocketGuildUser user, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(user);

            if (await IsAdminStaffAsync(user, ct))
            {
                return true;
            }

            var config = await _configService.GetOrCreateConfigAsync(user.Guild.Id, ct);
            return config.EconomyStaffRoleId.HasValue &&
                   user.Roles.Any(r => r.Id == config.EconomyStaffRoleId.Value);
        }
    }
}
