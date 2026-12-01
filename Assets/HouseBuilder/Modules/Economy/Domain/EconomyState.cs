using System;
using System.Collections.Generic;

namespace HouseBuilder.Modules.Economy.Domain
{
    public readonly struct Posting
    {
        public Posting(string accountId, long delta, string reasonId, int ruleVersion = 1)
        {
            AccountId = accountId;
            Delta = delta;
            ReasonId = reasonId;
            RuleVersion = ruleVersion;
        }

        public string AccountId { get; }
        public long Delta { get; }
        public string ReasonId { get; }
        public int RuleVersion { get; }
    }

    public sealed class LedgerEntry
    {
        public LedgerEntry(string entryId, string transactionId, string commandId, string accountId, long delta, string reasonId, int ruleVersion, ulong revision)
        {
            EntryId = entryId;
            TransactionId = transactionId;
            CommandId = commandId;
            AccountId = accountId;
            Delta = delta;
            ReasonId = reasonId;
            RuleVersion = ruleVersion;
            Revision = revision;
        }

        public string EntryId { get; }
        public string TransactionId { get; }
        public string CommandId { get; }
        public string AccountId { get; }
        public long Delta { get; }
        public string ReasonId { get; }
        public int RuleVersion { get; }
        public ulong Revision { get; }
    }

    /// <summary>Owned inventory instance with authoritative acquisition cost (ECO-11).</summary>
    public sealed class OwnedInstance
    {
        public OwnedInstance(string instanceId, string definitionRef, long acquisitionCost)
        {
            InstanceId = instanceId;
            DefinitionRef = definitionRef;
            AcquisitionCost = acquisitionCost;
        }

        public string InstanceId { get; }
        public string DefinitionRef { get; }
        /// <summary>0 for free grants: resale of a free grant is 0.</summary>
        public long AcquisitionCost { get; }
    }

    /// <summary>One atomic economy change: postings, reward claims and inventory ownership (TRANSACTION_MODEL).</summary>
    public sealed class EconomyTransaction
    {
        public EconomyTransaction(string commandId, string payloadHash, ulong expectedRevision)
        {
            CommandId = commandId;
            PayloadHash = payloadHash;
            ExpectedRevision = expectedRevision;
        }

        public string CommandId { get; }
        public string PayloadHash { get; }
        public ulong ExpectedRevision { get; }
        /// <summary>Accounts opened at zero balance as part of this transaction (e.g. an order budget account).</summary>
        public List<(string accountId, long cap)> OpenAccounts { get; } = new List<(string, long)>();
        public List<Posting> Postings { get; } = new List<Posting>();
        public List<string> ClaimKeys { get; } = new List<string>();
        public List<OwnedInstance> AddInstances { get; } = new List<OwnedInstance>();
        public List<string> RemoveInstances { get; } = new List<string>();
    }

    /// <summary>
    /// Project-scoped economy aggregate: wallets, append-only ledger, reward claims, owned instances and
    /// command dedup. Apply validates everything first and mutates only on success (no partial writes).
    /// </summary>
    public sealed class EconomyState
    {
        private sealed class Account
        {
            public long Balance;
            public long Cap;
        }

        private readonly Dictionary<string, Account> _accounts = new Dictionary<string, Account>(StringComparer.Ordinal);
        private readonly List<LedgerEntry> _ledger = new List<LedgerEntry>();
        private readonly HashSet<string> _claims = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, OwnedInstance> _owned = new Dictionary<string, OwnedInstance>(StringComparer.Ordinal);
        private readonly HashSet<string> _retiredInstances = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, (string hash, ulong revision)> _commands = new Dictionary<string, (string, ulong)>(StringComparer.Ordinal);

        public ulong Revision { get; private set; }
        public IReadOnlyList<LedgerEntry> Ledger => _ledger;
        public IReadOnlyCollection<string> Claims => _claims;
        public IReadOnlyDictionary<string, OwnedInstance> Owned => _owned;

        public long Balance(string accountId) => _accounts.TryGetValue(accountId, out var a) ? a.Balance : throw new KeyNotFoundException(accountId);
        public bool HasAccount(string accountId) => _accounts.ContainsKey(accountId);

        /// <summary>Accounts open at zero; money only enters through ledger postings (e.g. starter grant).</summary>
        public EconomyResult<bool> OpenAccount(string accountId, long cap)
        {
            if (cap <= 0) return EconomyResult<bool>.Fail(EconomyError.InvalidAmount);
            if (_accounts.ContainsKey(accountId)) return EconomyResult<bool>.Fail(EconomyError.DuplicateAccount);
            _accounts[accountId] = new Account { Balance = 0, Cap = cap };
            return EconomyResult<bool>.Ok(true);
        }

        public EconomyResult<ulong> Apply(EconomyTransaction tx)
        {
            // Dedup: same commandId + same payload returns the stored result (ECO-T04); different payload conflicts.
            if (_commands.TryGetValue(tx.CommandId, out var prior))
                return prior.hash == tx.PayloadHash ? EconomyResult<ulong>.Ok(prior.revision) : EconomyResult<ulong>.Fail(EconomyError.CommandConflict);
            if (tx.ExpectedRevision != Revision) return EconomyResult<ulong>.Fail(EconomyError.RevisionMismatch);

            var opening = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var (id, cap) in tx.OpenAccounts)
            {
                if (cap <= 0) return EconomyResult<ulong>.Fail(EconomyError.InvalidAmount);
                if (_accounts.ContainsKey(id) || opening.ContainsKey(id)) return EconomyResult<ulong>.Fail(EconomyError.DuplicateAccount);
                opening[id] = cap;
            }

            // Validate postings against a scratch copy of balances.
            var scratch = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var p in tx.Postings)
            {
                bool isNew = opening.ContainsKey(p.AccountId);
                if (!isNew && !_accounts.ContainsKey(p.AccountId)) return EconomyResult<ulong>.Fail(EconomyError.UnknownAccount);
                if (p.Delta == 0 || p.Delta == long.MinValue) return EconomyResult<ulong>.Fail(EconomyError.InvalidAmount);
                long current = scratch.TryGetValue(p.AccountId, out var s) ? s : isNew ? 0 : _accounts[p.AccountId].Balance;
                long next;
                try { next = checked(current + p.Delta); }
                catch (OverflowException) { return EconomyResult<ulong>.Fail(EconomyError.CurrencyOverflow); }
                scratch[p.AccountId] = next;
            }
            foreach (var kv in scratch)
            {
                if (kv.Value < 0) return EconomyResult<ulong>.Fail(EconomyError.InsufficientFunds);
                long cap = opening.TryGetValue(kv.Key, out var newCap) ? newCap : _accounts[kv.Key].Cap;
                if (kv.Value > cap) return EconomyResult<ulong>.Fail(EconomyError.CurrencyOverflow);
            }

            var newClaims = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in tx.ClaimKeys)
                if (_claims.Contains(key) || !newClaims.Add(key)) return EconomyResult<ulong>.Fail(EconomyError.RewardAlreadyClaimed);

            var removing = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in tx.RemoveInstances)
                if (!_owned.ContainsKey(id) || !removing.Add(id)) return EconomyResult<ulong>.Fail(EconomyError.InstanceNotOwned);
            var adding = new HashSet<string>(StringComparer.Ordinal);
            foreach (var inst in tx.AddInstances)
            {
                if (inst.AcquisitionCost < 0) return EconomyResult<ulong>.Fail(EconomyError.InvalidAmount);
                if (_owned.ContainsKey(inst.InstanceId) || _retiredInstances.Contains(inst.InstanceId) || removing.Contains(inst.InstanceId) || !adding.Add(inst.InstanceId))
                    return EconomyResult<ulong>.Fail(EconomyError.DuplicateInstance);
            }

            // Commit.
            ulong rev = Revision + 1;
            for (int i = 0; i < tx.Postings.Count; i++)
            {
                var p = tx.Postings[i];
                _ledger.Add(new LedgerEntry(tx.CommandId + ":" + i, tx.CommandId, tx.CommandId, p.AccountId, p.Delta, p.ReasonId, p.RuleVersion, rev));
            }
            foreach (var kv in opening) _accounts[kv.Key] = new Account { Balance = 0, Cap = kv.Value };
            foreach (var kv in scratch) _accounts[kv.Key].Balance = kv.Value;
            foreach (var k in newClaims) _claims.Add(k);
            foreach (var id in removing)
            {
                _owned.Remove(id);
                _retiredInstances.Add(id);
            }
            foreach (var inst in tx.AddInstances) _owned[inst.InstanceId] = inst;
            _commands[tx.CommandId] = (tx.PayloadHash, rev);
            Revision = rev;
            return EconomyResult<ulong>.Ok(rev);
        }

        /// <summary>Load-time check (ECO-02/ECO-11): every balance equals the sum of its ledger entries.</summary>
        public bool Reconciles()
        {
            var sums = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var e in _ledger)
            {
                if (!_accounts.ContainsKey(e.AccountId)) return false;
                sums.TryGetValue(e.AccountId, out var s);
                sums[e.AccountId] = checked(s + e.Delta);
            }
            foreach (var kv in _accounts)
            {
                sums.TryGetValue(kv.Key, out var s);
                if (s != kv.Value.Balance || kv.Value.Balance < 0 || kv.Value.Balance > kv.Value.Cap) return false;
            }
            return true;
        }
    }
}
