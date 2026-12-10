
[![CI](https://github.com/SazzadfahimSW/ledger-core/actions/workflows/ci.yml/badge.svg)](https://github.com/SazzadfahimSW/ledger-core/actions/workflows/ci.yml)
# ledger-core

A double-entry ledger service in ASP.NET Core and PostgreSQL. Correctness under concurrency and
failure is the point; the feature surface is deliberately small.

## Invariants

These must hold at all times, under any sequence of crashes, retries, or concurrent requests.

1. Every journal entry's debits equal its credits.
2. The signed sum of all entry lines across the ledger is zero.
3. An acknowledged transfer is never applied twice.
4. A stored balance always equals the sum of that account's lines.
5. No entry is modified or deleted after it is written.

Every test in this repo checks one of these.

## Design

**Money is `bigint` minor units, signed.** Debits positive, credits negative, so "balanced" means
sums to zero — the cheapest possible check. A `Money` value type carries the currency and refuses
to combine two different ones. It's a record class rather than a struct so that `default(Money)`
can't produce a value with a null currency that never went through the constructor.

**The rules live in the database, not in application code.** Debits equalling credits is a
deferred constraint trigger, because a row-level `CHECK` cannot see sibling rows and both legs of
an entry don't exist until the transaction is nearly done. A line in the wrong currency is
impossible by construction: `entry_line (account_id, currency)` is a foreign key to
`account (id, currency)`. The journal is append-only, enforced by triggers that reject every
`UPDATE` and `DELETE`. None of this can be bypassed by a future code path, a migration script, or
someone at a `psql` prompt.

**Balances are maintained, and checked.** `account_balance` is updated inside the same transaction
as the entry. Because a maintained total can drift, `GET /reconciliation` recomputes every balance
from the journal and reports any disagreement. A test deliberately corrupts a balance row and
asserts reconciliation catches it — a consistency check that only ever returns "all clear" proves
nothing.

## Concurrency

A ledger that lets two concurrent withdrawals see the same balance will invent money. This is
measured, not assumed.

### The race

The naive implementation reads the balance, checks it, then writes. Ten simultaneous withdrawals
of 200 from an account holding 1000:

| | succeeded | final balance |
|---|---|---|
| naive | 10 / 10 | **−1000** |

Every caller read 1000 before any of them had written. (Recorded from a run during development;
the current suite tests only the three correct strategies.)

### Three fixes, all correct

**Row lock** — `SELECT … FOR UPDATE` on the account row inside the transaction. The row is a mutex
for that account. Writers queue.

**Serializable** — no locks taken. Postgres detects the read/write dependency at commit, aborts one
transaction with `40001`, and the caller retries with exponential backoff and full jitter.

**Optimistic version** — reads the balance and its version without locking, then commits only if
the version is untouched. The conditional update is both the check and, once it succeeds, the hold
for the rest of the transaction. It is not lock-free; it is conflict-detecting.

### Cost under contention

Every transaction against the same account — deliberately the worst case for anything that retries.

| strategy | 10 concurrent withdrawals | 200 transfers @ 20 concurrent | retries / conflicts |
|---|---|---|---|
| row lock | 5/10, balance 0, 84 ms | 105 /s | 0 |
| serializable | 5/10, balance 0, 208 ms | 80 /s | 420 |
| optimistic version | 5/10, balance 0, 321 ms | 68 /s | 441 |

**When contention concentrates on one row, blocking beats retrying.** A lock pays for waiting; a
retry scheme pays for the aborted work *and* the backoff before trying again. Serializable threw
away roughly two attempts per success; optimistic versioning rather more. Spread the same load
across many accounts and this inverts — conflicts become rare, the retry schemes stop paying for
them, and the lock is left adding waiting for no benefit.

### Two things this benchmark does not show

**Narrowing the read did not reduce conflicts.** The balance read was originally a `sum()` over an
index range; it is now a single row by primary key. Serializable's retries went from 533 to 420 —
essentially unchanged. The conflict was never about how much the transaction read, but that every
transaction reads and writes the same row.

**Materialising the balance made this workload slower.** Row-lock throughput fell from 133/s to
105/s once each transfer began updating two balance rows in addition to writing the entry. The
stored balance buys cheap reads, and this benchmark measures no reads at all. The read-side win is
real but unmeasured here; measuring it is the obvious next step.

Numbers are from one laptop and are comparative, not absolute.

**What I'd ship:** row locking where contention concentrates on single hot accounts; serializable
for multi-account operations, where the deterministic lock ordering needed to avoid deadlock is
easy to get wrong.

## Running it

```bash
docker compose up -d                              # Postgres only; run the API from your IDE
dotnet test                                       # integration tests against real Postgres
dotnet run --project src/Ledger.Api

docker compose --profile full up -d --build       # or the whole stack in containers
curl http://localhost:8080/health
```

Migrations are plain SQL in `db/migrations`, applied by DbUp in filename order — at startup in
Development, and by the test fixture before each run. `/health` checks the database, not just
the process; the service is useless without it.

## Endpoints

| | |
|---|---|
| `POST /accounts` | create an account and its balance row |
| `POST /entries` | post a balanced journal entry |
| `GET /accounts/{id}/balance` | maintained balance, 404 if the account is unknown |
| `GET /reconciliation` | every account whose stored balance disagrees with its journal |

## Decisions

Non-obvious choices are recorded in [docs/decisions.md](docs/decisions.md) — money
representation, where the invariants live, concurrency strategy, idempotency semantics.
## Known gaps

- A retried idempotency key returns 409 rather than replaying the original response. Correct
  idempotency returns the first result; this is the next thing to fix.
- No read-side benchmark, so the stored balance's benefit is unquantified.
- No observability beyond test instrumentation.