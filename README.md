# ledger-core

A double-entry ledger service. Correctness under concurrency and failure is the point;
the feature surface is deliberately small.

## Invariants

These must hold at all times, under any sequence of crashes, retries, or concurrent requests.

1. Every journal entry's debits equal its credits.
2. The signed sum of all entry lines across the ledger is zero.
3. An acknowledged transfer is never applied twice.
4. A stored balance always equals the sum of that account's lines.
5. No entry is modified or deleted after it is written.

Every test in this repo checks one of these.

## Concurrency

A ledger that lets two concurrent withdrawals see the same balance will invent money.
This is measured, not assumed.

### The race

`TransferNaiveAsync` reads the balance, checks it, then writes — on separate connections.
Ten simultaneous withdrawals of 200 from an account holding 1000:

| | succeeded | final balance |
|---|---|---|
| naive | 10 / 10 | **−1000** |

Every caller read 1000 before any of them had written.

### Two fixes

**Row lock** — `SELECT … FOR UPDATE` on the account row inside the transaction. The row acts as
a mutex for that account; the balance isn't stored there. Writers queue behind it.

**Serializable** — no locks taken. Postgres detects the read/write dependency at commit, aborts
one transaction with `40001`, and the caller retries with exponential backoff and full jitter.

Both are correct: 5 of 10 succeed, final balance 0.

### Cost under contention

200 transfers, 20 concurrent, every one against the same account:

| strategy | throughput | retries | correct |
|---|---|---|---|
| row lock | 133 /s | 0 | yes |
| serializable | 72 /s | 533 | yes |

Serializable retried 533 times to land 200 transfers — about three aborts per success. Row
locking was roughly 1.8× faster on this workload.

### What this does and doesn't show

The benchmark concentrates every transaction on one account, which is precisely the case
serializable handles worst: each insert conflicts with every concurrent read over the same
index range. Spread the same load across many accounts and the conflict rate collapses,
serializable stops retrying, and the lock's advantage disappears — at that point it is only
adding waiting.

Part of serializable's wall-clock cost is the backoff sleeping rather than database work, so
the figure measures this implementation, not SSI in isolation.

Numbers are from one laptop and are comparative, not absolute.

**What I'd ship:** row locking where contention concentrates on single hot accounts;
serializable for multi-account operations, where the deterministic lock ordering needed to
avoid deadlock is easy to get wrong.