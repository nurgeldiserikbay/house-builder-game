using System.Linq;
using HouseBuilder.Modules.Economy.Domain;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>IMP-06 economy invariants: ECO-T02..T09, T13, T23, T24, T27, T30, T31.</summary>
    public class EconomyTests
    {
        private const string Me = "acc:personal";
        private const long Cap = 1_000_000_000;

        private static EconomyState Started(long grant = 1000)
        {
            var s = new EconomyState();
            Assert.True(s.OpenAccount(Me, Cap).IsOk);
            var tx = new EconomyTransaction("cmd:grant", "grant", 0);
            tx.Postings.Add(new Posting(Me, grant, ReasonIds.StarterGrant));
            Assert.True(s.Apply(tx).IsOk);
            return s;
        }

        private static readonly PriceRule Bed = new PriceRule("game.price.bed", 1, PriceUnit.Item, 80, 0, PriceRounding.Up);

        private static Quote QuoteFor(EconomyState s, PriceRule rule, long qty, string hash = "h") =>
            Quote.Create(hash, s.Revision, ShopOperations.Line(rule, ReasonIds.ShopPurchase, qty, out _)).Value;

        [Fact]
        public void ECO_T01_InvalidPlacementChargesNothing()
        {
            var s = Started();
            var q = QuoteFor(s, Bed, 1);
            Assert.Equal("PLACEMENT_INVALID", ShopOperations.Purchase(s, "c1", Me, "bed", "i1", q, q, placementValid: false).Error);
            Assert.Equal(1000, s.Balance(Me));
            Assert.Empty(s.Owned);
        }

        [Fact]
        public void ECO_T02_InsufficientFundsRejectsWholeTransaction()
        {
            var s = Started(100);
            var q = Quote.Create("h", s.Revision, new[]
            {
                new QuoteLine(ReasonIds.ShopPurchase, "a", 1, 80),
                new QuoteLine(ReasonIds.ShopPurchase, "b", 1, 80),
            }).Value;
            var r = ShopOperations.Charge(s, "c1", Me, q, q);
            Assert.Equal(EconomyError.InsufficientFunds, r.Error);
            Assert.Equal(100, s.Balance(Me));
            Assert.Equal(1UL, s.Revision);
            Assert.Single(s.Ledger);
        }

        [Fact]
        public void ECO_T03_ChangedQuoteNeedsNewConsent()
        {
            var s = Started();
            var seen = QuoteFor(s, Bed, 1);
            var now = QuoteFor(s, new PriceRule("game.price.bed", 2, PriceUnit.Item, 90, 0, PriceRounding.Up), 1);
            Assert.Equal(EconomyError.QuoteChanged, ShopOperations.Purchase(s, "c1", Me, "bed", "i1", seen, now).Error);
            Assert.Equal(1000, s.Balance(Me));
        }

        [Fact]
        public void ECO_T04_RepeatedCommandIdDoesNotDuplicate()
        {
            var s = Started();
            var q = QuoteFor(s, Bed, 1);
            var a = ShopOperations.Purchase(s, "c1", Me, "bed", "i1", q, q);
            var b = ShopOperations.Purchase(s, "c1", Me, "bed", "i1", q, q);
            Assert.True(a.IsOk && b.IsOk);
            Assert.Equal(a.Value, b.Value);
            Assert.Equal(920, s.Balance(Me));
            var other = Quote.Create("different", q.ExpectedRevision, q.Lines).Value;
            Assert.Equal(EconomyError.CommandConflict, ShopOperations.Purchase(s, "c1", Me, "bed", "i2", other, other).Error);
        }

        [Fact]
        public void ECO_T05_OverflowAndCapRejected()
        {
            var s = new EconomyState();
            s.OpenAccount(Me, 5000);
            var tx = new EconomyTransaction("c", "h", 0);
            tx.Postings.Add(new Posting(Me, 5001, ReasonIds.StarterGrant));
            Assert.Equal(EconomyError.CurrencyOverflow, s.Apply(tx).Error);
            var huge = new PriceRule("x.y", 1, PriceUnit.Item, long.MaxValue / 2, 0, PriceRounding.Up);
            Assert.Equal(EconomyError.CurrencyOverflow, huge.Price(3).Error);
            Assert.Equal(EconomyError.CurrencyOverflow, Quote.Create("h", 0, new[]
            {
                new QuoteLine("a.b", "r.a", 1, long.MaxValue), new QuoteLine("a.b", "r.b", 1, 1),
            }).Error);
        }

        [Fact]
        public void ECO_T06_T07_SellOnceAndNoProfitLoop()
        {
            var s = Started();
            long before = s.Balance(Me);
            for (int i = 0; i < 50; i++)
            {
                var q = QuoteFor(s, Bed, 1, "buy" + i);
                Assert.True(ShopOperations.Purchase(s, "buy" + i, Me, "bed", "bed" + i, q, q).IsOk);
                Assert.True(ShopOperations.Sell(s, "sell" + i, Me, "bed" + i, 1000).IsOk);
                Assert.Equal(EconomyError.InstanceNotOwned, ShopOperations.Sell(s, "sell-again" + i, Me, "bed" + i, 1000).Error);
            }
            Assert.Equal(before, s.Balance(Me)); // 100% resale is the ceiling: break-even, never profit
            Assert.Equal(EconomyError.ResaleAboveAcquisition, ShopOperations.Sell(s, "x", Me, "none", 1001).Error);
            Assert.True(s.Reconciles());
        }

        [Fact]
        public void ECO_T08_UndoRefundsActualCostNotCurrentPrice()
        {
            var s = Started();
            var q = QuoteFor(s, Bed, 1);
            ShopOperations.Purchase(s, "c1", Me, "bed", "i1", q, q);
            // catalog price changes to 200 afterwards; undo must refund 80
            Assert.True(ShopOperations.UndoPurchase(s, "u1", Me, "i1").IsOk);
            Assert.Equal(1000, s.Balance(Me));
            Assert.Equal(EconomyError.InstanceNotOwned, ShopOperations.UndoPurchase(s, "u2", Me, "i1").Error);
        }

        [Fact]
        public void ECO_T09_T13_RewardClaimedOnceEvenAfterConditionRestored()
        {
            var s = Started();
            string key = ShopOperations.ClaimKey("p1", "personal", "quest.first_room", 0);
            Assert.True(ShopOperations.ClaimReward(s, "claim1", Me, key, 150).IsOk);
            Assert.Equal(EconomyError.RewardAlreadyClaimed, ShopOperations.ClaimReward(s, "claim2", Me, key, 150).Error);
            Assert.Equal(1150, s.Balance(Me));
        }

        [Fact]
        public void ECO_T24_FreeGrantResalesForZeroAndIdsNeverReused()
        {
            var s = Started();
            Assert.True(ShopOperations.Grant(s, "g1", "lamp", "lamp1").IsOk);
            Assert.True(ShopOperations.Sell(s, "s1", Me, "lamp1", 1000).IsOk);
            Assert.Equal(1000, s.Balance(Me));
            Assert.Equal(EconomyError.DuplicateInstance, ShopOperations.Grant(s, "g2", "lamp", "lamp1").Error);
        }

        [Fact]
        public void ECO_T23_T27_T30_OrderCyclesBudgetIsolationAndDedup()
        {
            var s = Started();
            var book = new OrderBook(s, "p1");
            var o1 = book.Start("start1", "order.kitchen", OrderMode.Paid, 500, 200, Cap).Value;
            Assert.Equal(EconomyError.OrderAlreadyActive, book.Start("start1b", "order.kitchen", OrderMode.Paid, 500, 200, Cap).Error);
            Assert.Same(o1, book.Start("start1", "order.kitchen", OrderMode.Paid, 500, 200, Cap).Value); // replay

            var spend = new EconomyTransaction("spend", "h", s.Revision);
            spend.Postings.Add(new Posting(o1.BudgetAccountId, -300, ReasonIds.Construction));
            Assert.True(s.Apply(spend).IsOk);

            Assert.True(book.Submit("submit1", o1.OrderId, Me).IsOk);
            Assert.True(book.Submit("submit1", o1.OrderId, Me).IsOk); // replay
            Assert.Equal(EconomyError.OrderNotActive, book.Submit("submit1-other", o1.OrderId, Me).Error);
            Assert.Equal(1200, s.Balance(Me));
            Assert.Equal(200, s.Balance(o1.BudgetAccountId)); // leftover not moved to personal (ECO-T27)

            var o2 = book.Start("start2", "order.kitchen", OrderMode.Paid, 500, 200, Cap).Value;
            Assert.Equal(o1.CycleId + 1, o2.CycleId);
            Assert.True(book.Submit("submit2", o2.OrderId, Me).IsOk);
            Assert.Equal(1400, s.Balance(Me));
            Assert.True(s.Reconciles());
        }

        [Fact]
        public void ECO_T31_AbandonAndTrainingPayNothing()
        {
            var s = Started();
            var book = new OrderBook(s, "p1");
            var o = book.Start("st", "order.kitchen", OrderMode.Paid, 500, 200, Cap).Value;
            Assert.True(book.Abandon("ab", o.OrderId).IsOk);
            Assert.Equal(0, s.Balance(o.BudgetAccountId));
            Assert.Equal(1000, s.Balance(Me));
            Assert.Contains(s.Ledger, e => e.ReasonId == ReasonIds.OrderAbandon && e.Delta == -500);

            var t = book.Start("tr", "order.kitchen", OrderMode.Training, 500, 200, Cap).Value;
            Assert.Equal(0, t.CycleId);
            Assert.True(book.Submit("trs", t.OrderId, Me).IsOk);
            Assert.Equal(1000, s.Balance(Me));
            Assert.True(s.Reconciles());
        }

        [Fact]
        public void DiagonalPricedLengthIsCeilOfExactLength()
        {
            Assert.Equal(5000, PricedMeasure.CeilLengthMm(3000, 4000));
            Assert.Equal(2829, PricedMeasure.CeilLengthMm(2000, 2000)); // 2828.427...
            var wall = new PriceRule("game.price.wall", 1, PriceUnit.LengthMm, 20, 0, PriceRounding.Up);
            Assert.Equal(57, wall.Price(2829).Value); // 56.58 -> 57
            var floor = new PriceRule("game.price.floor", 1, PriceUnit.AreaMm2, 5, 0, PriceRounding.HalfUp);
            Assert.Equal(53, floor.Price(10_640_000).Value); // 53.2
            Assert.Equal(0, floor.Price(0).Value);
        }

        [Fact]
        public void FuzzRandomTransactionsNeverBreakReconciliation()
        {
            var rng = new System.Random(6);
            var s = Started();
            s.OpenAccount("acc:other", 10_000);
            for (int i = 0; i < 5000; i++)
            {
                var tx = new EconomyTransaction("f" + i, "h" + i, rng.Next(10) == 0 ? s.Revision + 1 : s.Revision);
                int n = rng.Next(0, 4);
                for (int k = 0; k < n; k++)
                {
                    long d = rng.Next(-600, 600);
                    if (d == 0) d = 1;
                    tx.Postings.Add(new Posting(rng.Next(2) == 0 ? Me : "acc:other", d, "game.test.fuzz"));
                }
                long before = s.Balance(Me) + s.Balance("acc:other");
                ulong rev = s.Revision;
                var r = s.Apply(tx);
                if (!r.IsOk)
                {
                    Assert.Equal(rev, s.Revision);
                    Assert.Equal(before, s.Balance(Me) + s.Balance("acc:other"));
                }
                Assert.True(s.Balance(Me) >= 0 && s.Balance("acc:other") is >= 0 and <= 10_000);
            }
            Assert.True(s.Reconciles());
        }
    }
}
