using System;
using System.Collections.Generic;

namespace HouseBuilder.Modules.Economy.Domain
{
    public enum PriceUnit
    {
        Item,
        /// <summary>Rate per metre; quantity in whole millimetres.</summary>
        LengthMm,
        /// <summary>Rate per square metre; quantity in whole square millimetres.</summary>
        AreaMm2,
        Fixed,
    }

    public enum PriceRounding
    {
        Up,
        Down,
        HalfUp,
    }

    /// <summary>Immutable versioned price rule (ECO-03). Rates are integer minor units; no floats anywhere.</summary>
    public sealed class PriceRule
    {
        public PriceRule(string ruleId, int version, PriceUnit unit, long rate, long minimum, PriceRounding rounding)
        {
            RuleId = ruleId;
            Version = version;
            Unit = unit;
            Rate = rate;
            Minimum = minimum;
            Rounding = rounding;
        }

        public string RuleId { get; }
        public int Version { get; }
        public PriceUnit Unit { get; }
        public long Rate { get; }
        public long Minimum { get; }
        public PriceRounding Rounding { get; }

        public EconomyResult<long> Price(long quantity)
        {
            if (Version < 1 || Rate < 0 || Minimum < 0 || quantity < 0)
                return EconomyResult<long>.Fail(EconomyError.InvalidPriceRule);
            try
            {
                long amount;
                switch (Unit)
                {
                    case PriceUnit.Item: amount = checked(Rate * quantity); break;
                    case PriceUnit.Fixed: amount = Rate; break;
                    case PriceUnit.LengthMm: amount = Divide(checked(Rate * quantity), 1_000, Rounding); break;
                    case PriceUnit.AreaMm2: amount = DivideWide(Rate, quantity, 1_000_000, Rounding); break;
                    default: return EconomyResult<long>.Fail(EconomyError.InvalidPriceRule);
                }
                if (quantity == 0 && Unit != PriceUnit.Fixed) return EconomyResult<long>.Ok(0);
                return EconomyResult<long>.Ok(Math.Max(amount, Minimum));
            }
            catch (OverflowException)
            {
                return EconomyResult<long>.Fail(EconomyError.CurrencyOverflow);
            }
        }

        private static long Divide(long num, long den, PriceRounding r)
        {
            long q = num / den, rem = num % den;
            switch (r)
            {
                case PriceRounding.Up: return rem > 0 ? q + 1 : q;
                case PriceRounding.HalfUp: return rem * 2 >= den ? q + 1 : q;
                default: return q;
            }
        }

        private static long DivideWide(long rate, long quantity, long den, PriceRounding r)
        {
            var num = new System.Numerics.BigInteger(rate) * quantity;
            var q = System.Numerics.BigInteger.DivRem(num, den, out var rem);
            if (r == PriceRounding.Up && rem > 0) q += 1;
            if (r == PriceRounding.HalfUp && rem * 2 >= den) q += 1;
            if (q > long.MaxValue) throw new OverflowException();
            return (long)q;
        }
    }

    /// <summary>
    /// Single defined integer measure for priced lengths (ECO-03): a diagonal wall's length is the
    /// ceiling of its exact Euclidean length in mm. Never derived from a float mesh.
    /// </summary>
    public static class PricedMeasure
    {
        public static long CeilLengthMm(long dx, long dz)
        {
            long sq = checked(dx * dx + dz * dz);
            long r = (long)Math.Sqrt(sq);
            while (r > 0 && checked(r * r) > sq) r--;
            while (checked((r + 1) * (r + 1)) <= sq) r++;
            return r * r == sq ? r : r + 1;
        }
    }

    public readonly struct QuoteLine
    {
        public QuoteLine(string reasonId, string priceRuleId, int priceRuleVersion, long amount)
        {
            ReasonId = reasonId;
            PriceRuleId = priceRuleId;
            PriceRuleVersion = priceRuleVersion;
            Amount = amount;
        }

        public string ReasonId { get; }
        public string PriceRuleId { get; }
        public int PriceRuleVersion { get; }
        public long Amount { get; }
    }

    /// <summary>Quote bound to a command payload hash and revision (ECO-03, economy-quote.v1).</summary>
    public sealed class Quote
    {
        private Quote(string payloadHash, ulong expectedRevision, IReadOnlyList<QuoteLine> lines, long total)
        {
            CommandPayloadHash = payloadHash;
            ExpectedRevision = expectedRevision;
            Lines = lines;
            Total = total;
        }

        public string CommandPayloadHash { get; }
        public ulong ExpectedRevision { get; }
        public IReadOnlyList<QuoteLine> Lines { get; }
        public long Total { get; }

        public static EconomyResult<Quote> Create(string payloadHash, ulong expectedRevision, IReadOnlyList<QuoteLine> lines)
        {
            long total = 0;
            foreach (var l in lines)
            {
                if (l.Amount < 0) return EconomyResult<Quote>.Fail(EconomyError.InvalidAmount);
                try { total = checked(total + l.Amount); }
                catch (OverflowException) { return EconomyResult<Quote>.Fail(EconomyError.CurrencyOverflow); }
            }
            return EconomyResult<Quote>.Ok(new Quote(payloadHash, expectedRevision, new List<QuoteLine>(lines), total));
        }

        /// <summary>Commit-time recheck (ECO-T03): any difference requires new consent, never a silent charge.</summary>
        public bool SameAs(Quote other)
        {
            if (other == null || other.Total != Total || other.CommandPayloadHash != CommandPayloadHash ||
                other.ExpectedRevision != ExpectedRevision || other.Lines.Count != Lines.Count)
                return false;
            for (int i = 0; i < Lines.Count; i++)
            {
                var a = Lines[i];
                var b = other.Lines[i];
                if (a.Amount != b.Amount || a.PriceRuleId != b.PriceRuleId || a.PriceRuleVersion != b.PriceRuleVersion || a.ReasonId != b.ReasonId)
                    return false;
            }
            return true;
        }
    }
}
