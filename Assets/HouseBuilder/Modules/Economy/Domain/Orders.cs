using System;
using System.Collections.Generic;

namespace HouseBuilder.Modules.Economy.Domain
{
    public enum OrderMode
    {
        Paid,
        Training,
    }

    public enum OrderStatus
    {
        Active,
        Submitted,
        Abandoned,
    }

    public sealed class OrderInstance
    {
        internal OrderInstance(string orderId, string templateId, OrderMode mode, long cycleId, string budgetAccountId, long reward)
        {
            OrderId = orderId;
            TemplateId = templateId;
            Mode = mode;
            CycleId = cycleId;
            BudgetAccountId = budgetAccountId;
            Reward = reward;
        }

        public string OrderId { get; }
        public string TemplateId { get; }
        public OrderMode Mode { get; }
        /// <summary>Monotonic per template for paid orders; 0 for training (ADR-16).</summary>
        public long CycleId { get; }
        public string BudgetAccountId { get; }
        public long Reward { get; }
        public OrderStatus Status { get; internal set; } = OrderStatus.Active;
    }

    /// <summary>
    /// ECO-08/ECO-13 order lifecycle on the same EconomyState (one durable root). Order state changes only after
    /// the economy transaction commits; the economy transaction is the only step that can fail.
    /// </summary>
    public sealed class OrderBook
    {
        private readonly EconomyState _economy;
        private readonly string _projectId;
        private readonly Dictionary<string, long> _cycleCounter = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, OrderInstance> _orders = new Dictionary<string, OrderInstance>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _startCommands = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _closeCommands = new Dictionary<string, string>(StringComparer.Ordinal);
        private long _orderSeq;

        public OrderBook(EconomyState economy, string projectId)
        {
            _economy = economy;
            _projectId = projectId;
        }

        public IReadOnlyDictionary<string, OrderInstance> Orders => _orders;

        public EconomyResult<OrderInstance> Start(string commandId, string templateId, OrderMode mode, long budget, long reward, long budgetCap)
        {
            if (_startCommands.TryGetValue(commandId, out var existing)) return EconomyResult<OrderInstance>.Ok(_orders[existing]);
            foreach (var o in _orders.Values)
                if (o.TemplateId == templateId && o.Status == OrderStatus.Active) return EconomyResult<OrderInstance>.Fail(EconomyError.OrderAlreadyActive);
            if (budget < 0 || reward < 0) return EconomyResult<OrderInstance>.Fail(EconomyError.InvalidAmount);

            _cycleCounter.TryGetValue(templateId, out long last);
            long cycle = mode == OrderMode.Paid ? last + 1 : 0;
            string orderId = _projectId + ":order:" + (_orderSeq + 1);
            string account = orderId + ":budget";
            var tx = new EconomyTransaction(commandId, "order.start:" + templateId + ":" + mode + ":" + budget + ":" + reward, _economy.Revision);
            tx.OpenAccounts.Add((account, budgetCap));
            if (budget > 0) tx.Postings.Add(new Posting(account, budget, ReasonIds.OrderBudget));
            var r = _economy.Apply(tx);
            if (!r.IsOk) return EconomyResult<OrderInstance>.Fail(r.Error);
            _orderSeq++;
            if (mode == OrderMode.Paid) _cycleCounter[templateId] = cycle;
            var order = new OrderInstance(orderId, templateId, mode, cycle, account, mode == OrderMode.Paid ? reward : 0);
            _orders[orderId] = order;
            _startCommands[commandId] = orderId;
            return EconomyResult<OrderInstance>.Ok(order);
        }

        /// <summary>Submit pays the pinned reward once per cycle into the personal account; leftover budget stays in the order account (ECO-T27).</summary>
        public EconomyResult<ulong> Submit(string commandId, string orderId, string personalAccountId)
        {
            if (!_orders.TryGetValue(orderId, out var o)) return EconomyResult<ulong>.Fail(EconomyError.OrderNotActive);
            var tx = new EconomyTransaction(commandId, "order.submit:" + orderId, _economy.Revision);
            if (o.Status != OrderStatus.Active)
            {
                // Replay of the same submit command returns the stored result; anything else is rejected.
                return _closeCommands.TryGetValue(orderId, out var c) && c == commandId
                    ? _economy.Apply(tx)
                    : EconomyResult<ulong>.Fail(EconomyError.OrderNotActive);
            }
            if (o.Mode == OrderMode.Paid)
            {
                tx.ClaimKeys.Add(ShopOperations.ClaimKey(_projectId, orderId, o.TemplateId, o.CycleId));
                if (o.Reward > 0) tx.Postings.Add(new Posting(personalAccountId, o.Reward, ReasonIds.OrderReward));
            }
            var r = _economy.Apply(tx);
            if (r.IsOk)
            {
                o.Status = OrderStatus.Submitted;
                _closeCommands[orderId] = commandId;
            }
            return r;
        }

        /// <summary>Abandon: no reward, no debt; remaining budget is zeroed with reason order.abandon (ECO-T31).</summary>
        public EconomyResult<ulong> Abandon(string commandId, string orderId)
        {
            if (!_orders.TryGetValue(orderId, out var o) || o.Status != OrderStatus.Active) return EconomyResult<ulong>.Fail(EconomyError.OrderNotActive);
            var tx = new EconomyTransaction(commandId, "order.abandon:" + orderId, _economy.Revision);
            long left = _economy.Balance(o.BudgetAccountId);
            if (left > 0) tx.Postings.Add(new Posting(o.BudgetAccountId, -left, ReasonIds.OrderAbandon));
            var r = _economy.Apply(tx);
            if (r.IsOk)
            {
                o.Status = OrderStatus.Abandoned;
                _closeCommands[orderId] = commandId;
            }
            return r;
        }
    }
}
