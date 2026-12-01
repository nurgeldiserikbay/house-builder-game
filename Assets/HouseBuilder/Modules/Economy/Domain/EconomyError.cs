namespace HouseBuilder.Modules.Economy.Domain
{
    /// <summary>Stable economy error codes. A failed transaction never changes wallets, ledger, inventory or claims.</summary>
    public static class EconomyError
    {
        public const string RevisionMismatch = "REVISION_MISMATCH";
        public const string CommandConflict = "COMMAND_CONFLICT";
        public const string UnknownAccount = "UNKNOWN_ACCOUNT";
        public const string DuplicateAccount = "DUPLICATE_ACCOUNT";
        public const string InsufficientFunds = "INSUFFICIENT_FUNDS";
        public const string CurrencyOverflow = "CURRENCY_OVERFLOW";
        public const string InvalidAmount = "INVALID_AMOUNT";
        public const string QuoteChanged = "QUOTE_CHANGED";
        public const string RewardAlreadyClaimed = "REWARD_ALREADY_CLAIMED";
        public const string InstanceNotOwned = "INSTANCE_NOT_OWNED";
        public const string DuplicateInstance = "DUPLICATE_INSTANCE";
        public const string ResaleAboveAcquisition = "RESALE_ABOVE_ACQUISITION";
        public const string OrderNotActive = "ORDER_NOT_ACTIVE";
        public const string OrderAlreadyActive = "ORDER_ALREADY_ACTIVE";
        public const string InvalidPriceRule = "INVALID_PRICE_RULE";
    }

    public readonly struct EconomyResult<T>
    {
        public readonly T Value;
        public readonly string Error;

        private EconomyResult(T value, string error)
        {
            Value = value;
            Error = error;
        }

        public bool IsOk => Error == null;
        public static EconomyResult<T> Ok(T value) => new EconomyResult<T>(value, null);
        public static EconomyResult<T> Fail(string error) => new EconomyResult<T>(default, error);
        public override string ToString() => IsOk ? "Ok(" + Value + ")" : "Fail(" + Error + ")";
    }
}
