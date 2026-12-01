using System.Collections.Generic;

namespace HouseBuilder.Modules.Economy.Domain
{
    public static class ReasonIds
    {
        public const string StarterGrant = "game.economy.starter_grant";
        public const string ShopPurchase = "game.shop.purchase";
        public const string ShopSell = "game.shop.sell";
        public const string Undo = "game.history.undo";
        public const string QuestReward = "game.quest.reward";
        public const string OrderBudget = "game.order.budget";
        public const string OrderReward = "game.order.reward";
        public const string OrderAbandon = "order.abandon";
        public const string Construction = "game.construction.build";
    }

    /// <summary>Shop/inventory commands built on EconomyState (ECO-04/05/06). Each call is one atomic transaction.</summary>
    public static class ShopOperations
    {
        /// <summary>
        /// Purchase with quote recheck. <paramref name="consented"/> is what the player saw; <paramref name="current"/>
        /// is recomputed at commit. <paramref name="placementValid"/> models PurchaseAndPlace (ECO-T01).
        /// </summary>
        public static EconomyResult<ulong> Purchase(EconomyState state, string commandId, string accountId,
            string definitionRef, string instanceId, Quote consented, Quote current, bool placementValid = true)
        {
            if (!consented.SameAs(current)) return EconomyResult<ulong>.Fail(EconomyError.QuoteChanged);
            if (!placementValid) return EconomyResult<ulong>.Fail("PLACEMENT_INVALID");
            var tx = new EconomyTransaction(commandId, current.CommandPayloadHash, current.ExpectedRevision);
            if (current.Total > 0) tx.Postings.Add(new Posting(accountId, -current.Total, ReasonIds.ShopPurchase));
            tx.AddInstances.Add(new OwnedInstance(instanceId, definitionRef, current.Total));
            return state.Apply(tx);
        }

        /// <summary>Free grant (reward/creative-free): acquisition cost 0, so resale is 0 (ECO-T24).</summary>
        public static EconomyResult<ulong> Grant(EconomyState state, string commandId, string definitionRef, string instanceId)
        {
            var tx = new EconomyTransaction(commandId, "grant:" + instanceId, state.Revision);
            tx.AddInstances.Add(new OwnedInstance(instanceId, definitionRef, 0));
            return state.Apply(tx);
        }

        /// <summary>Resale = floor(acquisition * permille / 1000), never above acquisition (ECO-T06/T07).</summary>
        public static EconomyResult<ulong> Sell(EconomyState state, string commandId, string accountId, string instanceId, int resalePermille)
        {
            if (resalePermille < 0 || resalePermille > 1000) return EconomyResult<ulong>.Fail(EconomyError.ResaleAboveAcquisition);
            if (!state.Owned.TryGetValue(instanceId, out var inst)) return EconomyResult<ulong>.Fail(EconomyError.InstanceNotOwned);
            long credit = inst.AcquisitionCost * resalePermille / 1000;
            var tx = new EconomyTransaction(commandId, "sell:" + instanceId + ":" + resalePermille, state.Revision);
            if (credit > 0) tx.Postings.Add(new Posting(accountId, credit, ReasonIds.ShopSell));
            tx.RemoveInstances.Add(instanceId);
            return state.Apply(tx);
        }

        /// <summary>Undo refunds the actual recorded cost, not the current catalog price (ECO-T08).</summary>
        public static EconomyResult<ulong> UndoPurchase(EconomyState state, string commandId, string accountId, string instanceId)
        {
            if (!state.Owned.TryGetValue(instanceId, out var inst)) return EconomyResult<ulong>.Fail(EconomyError.InstanceNotOwned);
            var tx = new EconomyTransaction(commandId, "undo:" + instanceId, state.Revision);
            if (inst.AcquisitionCost > 0) tx.Postings.Add(new Posting(accountId, inst.AcquisitionCost, ReasonIds.Undo));
            tx.RemoveInstances.Add(instanceId);
            return state.Apply(tx);
        }

        /// <summary>Charge for construction lines of a quote (no inventory instance).</summary>
        public static EconomyResult<ulong> Charge(EconomyState state, string commandId, string accountId, Quote consented, Quote current)
        {
            if (!consented.SameAs(current)) return EconomyResult<ulong>.Fail(EconomyError.QuoteChanged);
            var tx = new EconomyTransaction(commandId, current.CommandPayloadHash, current.ExpectedRevision);
            if (current.Total > 0) tx.Postings.Add(new Posting(accountId, -current.Total, ReasonIds.Construction));
            return state.Apply(tx);
        }

        public static string ClaimKey(string projectId, string scopeInstanceId, string questId, long cycleId) =>
            projectId + "|" + scopeInstanceId + "|" + questId + "|" + cycleId;

        /// <summary>Quest reward claim: unique key prevents double payment (ECO-T13, ECO-T09).</summary>
        public static EconomyResult<ulong> ClaimReward(EconomyState state, string commandId, string accountId, string claimKey, long reward)
        {
            if (reward < 0) return EconomyResult<ulong>.Fail(EconomyError.InvalidAmount);
            var tx = new EconomyTransaction(commandId, "claim:" + claimKey, state.Revision);
            tx.ClaimKeys.Add(claimKey);
            if (reward > 0) tx.Postings.Add(new Posting(accountId, reward, ReasonIds.QuestReward));
            return state.Apply(tx);
        }

        public static IReadOnlyList<QuoteLine> Line(PriceRule rule, string reasonId, long quantity, out string error)
        {
            var r = rule.Price(quantity);
            error = r.Error;
            return r.IsOk ? new[] { new QuoteLine(reasonId, rule.RuleId, rule.Version, r.Value) } : new QuoteLine[0];
        }
    }
}
