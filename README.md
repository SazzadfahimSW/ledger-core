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