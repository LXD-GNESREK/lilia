namespace Lilia.Application.DTOs
{
    public sealed record Result<T>(bool IsSuccess, T? Value, string? ErrorCode, string? ErrorMessage)
    {
        public static Result<T> Success(T value) => new(true, value, null, null);

        public static Result<T> Failure(string errorCode, string errorMessage) =>
            new(false, default, errorCode, errorMessage);
    }

    public sealed record WorkResult(
        long EarnedAmount,
        long NewBalance,
        DateTime NextWorkAtUtc,
        string CurrencySymbol);

    public sealed record TransferResult(
        long Amount,
        long SenderNewBalance,
        long RecipientNewBalance,
        string CurrencySymbol);

    public sealed record BurnResult(
        long BurnedAmount,
        long NewBalance,
        string? Memo,
        string CurrencySymbol);

    public sealed record LeaderboardEntry(int Rank, ulong UserId, long Balance);

    public sealed record GuildEconomySnapshot(
        long TotalMoneySupply,
        int AccountCount,
        IReadOnlyList<LeaderboardEntry> PageEntries,
        int TotalPages);

    public sealed record AccountSummary(
        ulong UserId,
        long Balance,
        int Rank,
        int TotalAccounts,
        DateTime? LastWorkAtUtc,
        string CurrencySymbol);

    public sealed record RoleIncomeRuleDto(ulong RoleId, long Amount, int IntervalSeconds);

    public sealed record CollectedRoleItem(ulong RoleId, long Amount, DateTime NextReadyAtUtc);

    public sealed record CooldownRoleItem(ulong RoleId, long Amount, DateTime NextReadyAtUtc);

    public sealed record CollectRoleIncomeResult(
        long TotalCollected,
        long NewBalance,
        IReadOnlyList<CollectedRoleItem> CollectedRoles,
        IReadOnlyList<CooldownRoleItem> CooldownRoles,
        string CurrencySymbol);

    public static class EconomyErrorCodes
    {
        public const string WorkCooldown = "WORK_COOLDOWN";
        public const string InvalidAmount = "INVALID_AMOUNT";
        public const string SelfTransfer = "SELF_TRANSFER";
        public const string InsufficientFunds = "INSUFFICIENT_FUNDS";
        public const string BalanceOverflow = "BALANCE_OVERFLOW";
        public const string InvalidConfirmationToken = "INVALID_CONFIRMATION_TOKEN";
        public const string InvalidPagination = "INVALID_PAGINATION";
        public const string ReminderNotFound = "REMINDER_NOT_FOUND";
        public const string InvalidConfig = "INVALID_CONFIG";
        public const string SnapshotNotFound = "SNAPSHOT_NOT_FOUND";
        public const string InvalidSnapshot = "INVALID_SNAPSHOT";
        public const string GuildIdMismatch = "GUILD_ID_MISMATCH";
        public const string ChecksumMismatch = "CHECKSUM_MISMATCH";
        public const string DuplicateUserIds = "DUPLICATE_USER_IDS";
        public const string InvalidEntryTotals = "INVALID_ENTRY_TOTALS";
        public const string GrandTotalMismatch = "GRAND_TOTAL_MISMATCH";
        public const string ReportedTotalMismatch = "REPORTED_TOTAL_MISMATCH";
        public const string UnresolvedUsersPresent = "UNRESOLVED_USERS_PRESENT";
        public const string NegativeBalancesPresent = "NEGATIVE_BALANCES_PRESENT";
        public const string AccountsAlreadyExist = "ACCOUNTS_ALREADY_EXIST";
        public const string PostImportSupplyMismatch = "POST_IMPORT_SUPPLY_MISMATCH";
        public const string NoEligibleRoleIncome = "NO_ELIGIBLE_ROLE_INCOME";
        public const string RoleIncomeOnCooldown = "ROLE_INCOME_ON_COOLDOWN";
        public const string InvalidRoleIncomeConfig = "INVALID_ROLE_INCOME_CONFIG";
        public const string RoleIncomeNotFound = "ROLE_INCOME_NOT_FOUND";
    }
}
