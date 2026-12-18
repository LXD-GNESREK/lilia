using Lilia.Application.DTOs;

namespace Lilia.Application.Migration
{
    public interface IUnbExporter
    {
        string Mode { get; }
        Task<Result<UnbExportResult>> ExportAsync(UnbExportOptions options, CancellationToken ct = default);
    }

    public interface IDiscordGuildMemberResolver
    {
        Task<IReadOnlyDictionary<string, ulong>> ResolveUniqueMemberNamesAsync(ulong guildId, CancellationToken ct = default);
    }
}
