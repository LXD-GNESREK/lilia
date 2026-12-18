using Lilia.Application.Concurrency;
using Lilia.Application.DTOs;
using Lilia.Domain.Entities.Economy;
using Lilia.Domain.Interfaces;

namespace Lilia.Application.Services
{
    public sealed class EconomyConfigService : IEconomyConfigService
    {
        public const int MinRoleIncomeIntervalSeconds = 60;
        public const int MaxRoleIncomeIntervalSeconds = 31_536_000; // 365 days

        private readonly IEconomyRepository _repository;
        private readonly IEconomyUnitOfWork _unitOfWork;
        private readonly IEconomyLockManager _lockManager;
        private readonly TimeProvider _timeProvider;

        public EconomyConfigService(
            IEconomyRepository repository,
            IEconomyUnitOfWork unitOfWork,
            IEconomyLockManager lockManager,
            TimeProvider timeProvider)
        {
            _repository = repository;
            _unitOfWork = unitOfWork;
            _lockManager = lockManager;
            _timeProvider = timeProvider;
        }

        public async Task<GuildEconomyConfig> GetOrCreateConfigAsync(ulong guildId, CancellationToken ct = default)
        {
            var existing = await _repository.GetGuildConfigAsync(guildId, ct);
            if (existing != null)
            {
                return existing;
            }

            using var guildLock = await _lockManager.AcquireGuildExclusiveLockAsync(guildId, ct);
            return await _unitOfWork.ExecuteInImmediateTransactionAsync(async token =>
            {
                var config = await _repository.GetGuildConfigAsync(guildId, token);
                if (config != null)
                {
                    return config;
                }

                config = new GuildEconomyConfig(guildId, _timeProvider.GetUtcNow().UtcDateTime);
                await _repository.AddGuildConfigAsync(config, token);
                await _unitOfWork.SaveChangesAsync(token);
                return config;
            }, ct);
        }

        public async Task<Result<GuildEconomyConfig>> UpdateConfigAsync(
            ulong guildId,
            Action<GuildEconomyConfig> mutator,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(mutator);

            using var guildLock = await _lockManager.AcquireGuildExclusiveLockAsync(guildId, ct);
            return await _unitOfWork.ExecuteInImmediateTransactionAsync(async token =>
            {
                DateTime utcNow = _timeProvider.GetUtcNow().UtcDateTime;
                var existing = await _repository.GetGuildConfigAsync(guildId, token);
                bool isNew = existing == null;
                var config = existing ?? new GuildEconomyConfig(guildId, utcNow);

                var candidate = config.Clone();
                mutator(candidate);

                var validationError = ValidateAndNormalize(candidate);
                if (validationError != null)
                {
                    return Result<GuildEconomyConfig>.Failure(EconomyErrorCodes.InvalidConfig, validationError);
                }

                config.CopyFrom(candidate, utcNow);
                if (isNew)
                {
                    await _repository.AddGuildConfigAsync(config, token);
                }

                await _unitOfWork.SaveChangesAsync(token);
                return Result<GuildEconomyConfig>.Success(config);
            }, ct);
        }

        public async Task<IReadOnlyList<RoleIncomeRuleDto>> GetRoleIncomeRulesAsync(
            ulong guildId,
            CancellationToken ct = default)
        {
            var rules = await _repository.GetRoleIncomeConfigsAsync(guildId, ct);
            return rules
                .OrderByDescending(r => r.Amount)
                .ThenBy(r => r.RoleId)
                .Select(r => new RoleIncomeRuleDto(r.RoleId, r.Amount, r.IntervalSeconds))
                .ToList();
        }

        public async Task<Result<RoleIncomeRuleDto>> SetRoleIncomeRuleAsync(
            ulong guildId,
            ulong roleId,
            long amount,
            int intervalSeconds,
            CancellationToken ct = default)
        {
            if (roleId == 0)
            {
                return Result<RoleIncomeRuleDto>.Failure(
                    EconomyErrorCodes.InvalidRoleIncomeConfig,
                    "A valid Discord role ID is required.");
            }

            if (amount <= 0)
            {
                return Result<RoleIncomeRuleDto>.Failure(
                    EconomyErrorCodes.InvalidRoleIncomeConfig,
                    "Role income amount must be greater than zero.");
            }

            if (intervalSeconds < MinRoleIncomeIntervalSeconds || intervalSeconds > MaxRoleIncomeIntervalSeconds)
            {
                return Result<RoleIncomeRuleDto>.Failure(
                    EconomyErrorCodes.InvalidRoleIncomeConfig,
                    $"Role income interval must be between {MinRoleIncomeIntervalSeconds} seconds (1m) and {MaxRoleIncomeIntervalSeconds} seconds (365d).");
            }

            using var guildLock = await _lockManager.AcquireGuildExclusiveLockAsync(guildId, ct);
            return await _unitOfWork.ExecuteInImmediateTransactionAsync(async token =>
            {
                DateTime utcNow = _timeProvider.GetUtcNow().UtcDateTime;
                var rule = new RoleIncomeConfig(guildId, roleId, amount, intervalSeconds, utcNow);
                await _repository.UpsertRoleIncomeConfigAsync(rule, token);
                await _unitOfWork.SaveChangesAsync(token);

                return Result<RoleIncomeRuleDto>.Success(
                    new RoleIncomeRuleDto(roleId, amount, intervalSeconds));
            }, ct);
        }

        public async Task<Result<bool>> RemoveRoleIncomeRuleAsync(
            ulong guildId,
            ulong roleId,
            CancellationToken ct = default)
        {
            if (roleId == 0)
            {
                return Result<bool>.Failure(
                    EconomyErrorCodes.InvalidRoleIncomeConfig,
                    "A valid Discord role ID is required.");
            }

            using var guildLock = await _lockManager.AcquireGuildExclusiveLockAsync(guildId, ct);
            return await _unitOfWork.ExecuteInImmediateTransactionAsync(async token =>
            {
                bool deleted = await _repository.DeleteRoleIncomeConfigAsync(guildId, roleId, token);
                if (!deleted)
                {
                    return Result<bool>.Failure(
                        EconomyErrorCodes.RoleIncomeNotFound,
                        "No role-income rule is configured for that role.");
                }

                await _repository.DeleteRoleIncomeClaimsForRoleAsync(guildId, roleId, token);
                await _unitOfWork.SaveChangesAsync(token);
                return Result<bool>.Success(true);
            }, ct);
        }

        private static string? ValidateAndNormalize(GuildEconomyConfig candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate.CommandPrefix))
            {
                return "Command prefix cannot be empty or whitespace.";
            }

            string trimmedPrefix = candidate.CommandPrefix.Trim();
            if (trimmedPrefix.Length is < 1 or > 5)
            {
                return "Command prefix length must be between 1 and 5 characters.";
            }

            if (trimmedPrefix.Any(char.IsWhiteSpace))
            {
                return "Command prefix cannot contain whitespace.";
            }

            candidate.CommandPrefix = trimmedPrefix;

            if (string.IsNullOrWhiteSpace(candidate.CurrencyName))
            {
                return "Currency name cannot be empty.";
            }

            string trimmedName = candidate.CurrencyName.Trim();
            if (trimmedName.Length > 64)
            {
                return "Currency name cannot exceed 64 characters.";
            }

            candidate.CurrencyName = trimmedName;

            if (string.IsNullOrWhiteSpace(candidate.CurrencySymbol))
            {
                return "Currency symbol cannot be empty.";
            }

            string trimmedSymbol = candidate.CurrencySymbol.Trim();
            if (trimmedSymbol.Length > 16)
            {
                return "Currency symbol cannot exceed 16 characters.";
            }

            candidate.CurrencySymbol = trimmedSymbol;

            if (candidate.WorkMinPayout < 0)
            {
                return "Work minimum payout cannot be negative.";
            }

            if (candidate.WorkMaxPayout < candidate.WorkMinPayout)
            {
                return "Work maximum payout must be greater than or equal to the minimum payout.";
            }

            if (candidate.WorkCooldownSeconds < 0)
            {
                return "Work cooldown seconds cannot be negative.";
            }

            return null;
        }
    }
}
