# ledger-core

[![CI](https://github.com/SazzadfahimSW/ledger-core/actions/workflows/ci.yml/badge.svg)](https://github.com/SazzadfahimSW/ledger-core/actions/workflows/ci.yml)

**Live: https://ledger-core-3b66.onrender.com** — sign up and you get your own workspace to post into.

![The ledger-core console running the Naive strategy, overdrawn by $900](docs/dashboard.png)

A double-entry ledger service where correctness is enforced by PostgreSQL rather than
trusted to application code, with an Angular console on top that makes the parts you
would otherwise have to take on faith — idempotent retries, concurrent overdraft
protection, journal-versus-balance reconciliation — things you can click.

Built with .NET 11, PostgreSQL 17, Angular and raw ADO.NET. No ORM: every query is SQL
you can read.

> The free instance sleeps after 15 minutes idle. The first request may take up to a
> minute while the container and the database both wake up.

## Invariants

These hold no matter what the application does, because the database refuses to store
anything else.

| # | Invariant | Enforced by |
|---|---|---|
| 1 | Every journal entry sums to zero, per currency | Deferred constraint trigger (`assert_entry_balanced`) |
| 2 | Posted entries and lines are never edited or deleted | `before update or delete` triggers |
| 3 | A line can never carry a currency its account does not hold | Composite foreign key `(account_id, currency)` |
| 4 | Materialised balances equal the sum of the journal | Maintained in-transaction, provable via `/reconciliation` |
| 5 | A retried write never posts twice | Unique idempotency key plus a SHA-256 request fingerprint |
| 6 | A request can only touch accounts inside its own workspace | Checked before every entry and transfer |

Invariant 1 cannot be a row-level `CHECK`, because the condition spans rows that do not
all exist yet mid-transaction. A constraint trigger marked `deferrable initially deferred`
runs at commit, which is the first moment the question can be asked.

## Design notes

**Money is an integer.** Amounts are signed `bigint` minor units — cents, not dollars.
`Money` is a record *class*, not a struct, so there is no `default(Money)` that bypasses
the constructor's currency validation. Debits are positive, credits negative; an entry
balances when its lines sum to zero. The only division by 100 in the whole system is in
one Angular pipe, at the last possible moment.

**Balances are materialised, and that made writes slower.** `account_balance` is updated
inside the same transaction as the entry. Recomputing from the journal on every read is
correct but gets slower with history; a stored balance is O(1) to read and can drift, so
`/reconciliation` recomputes from the journal and reports any account where the two
disagree. The honest cost: in a write-heavy benchmark it took throughput from 133/s to
105/s. It buys read performance that this benchmark doesn't measure.

**Idempotency is a fingerprint, not just a key.** Each entry stores the SHA-256 of its
description and lines. A retry with the same key and the same content replays the
original entry and returns 200. The same key with *different* content returns 409 — that
is a client bug, not a retry. `occurredAt` is deliberately excluded from the fingerprint,
since a retry naturally carries a later timestamp.

**Pagination is keyset, not offset.** On an append-only journal, `offset` both drifts
(new rows shift later pages) and degrades (Postgres walks the rows it discards). Cursors
are opaque and versioned, and the entry cursor is a composite of `(occurred_at, entry_id)`
because timestamps tie, and a tie at a page boundary either duplicates or skips a row.

`entry_line.occurred_at` is denormalised from its entry so one index serves the account
filter and the time sort together. A `before insert` trigger writes it and the table is
append-only, so the copy cannot drift — the application has no way to set it.

**Two ways to authenticate, one way to authorize.** An `X-API-Key` header means a machine
client; no header means a browser with a session cookie. A policy scheme picks the handler
per request, and both land on the same scope and role checks. Sessions are stored
server-side as token hashes rather than encrypted cookies, because the container does not
persist data-protection keys and every deploy would otherwise sign everyone out.

Passwords use PBKDF2-HMAC-SHA512 at 210,000 iterations, and an unknown email still runs a
dummy verification so login timing does not reveal which addresses are registered. Argon2id
would be better and needs a third-party package; the trade-off is recorded in
[docs/decisions.md](docs/decisions.md). API keys are hashed with plain SHA-256 on purpose —
they are 256 bits of CSPRNG output, so there is no dictionary for a slow hash to defend
against.

**Workspaces carry the authorization model.** Every user gets a personal workspace on
signup plus viewer access to a shared one, so a public instance can let people write
without letting them write on each other. Account codes are unique per workspace rather
than globally, and a workspace you are not a member of returns 404 rather than 403 — the
API cannot be used to enumerate what exists.

## Concurrency

The hard case: many transfers out of one account at once, where each checks the balance
before deciding. Four strategies were implemented and measured against the same race —
200 transfers, 20-way concurrency, one source account, on a 4-core laptop.

| Strategy | Throughput | Retries / conflicts | Gave up | Overdraws? |
|---|---|---|---|---|
| `Naive` | — | — | — | **Yes** — reads the balance outside the transaction |
| `RowLock` | 78/s | 0 | 0 | No |
| `OptimisticBalance` | 44/s | 727 version conflicts | 3 | No |
| `Serializable` | 42/s | 845 serialization retries | 1 | No |

The console runs a smaller version of the same race — 40 transfers of $100 against a
balance that only covers 24 of them. The three safe strategies each commit 24, refuse 16
and stop at exactly $0.00. `Naive` commits 33 and ends $900 overdrawn.

`RowLock` ships, configurable via `Ledger:TransferStrategy`. `Naive` is kept as the
control: it is the version that looks right and loses money, and the test proving it
fails is more convincing than the three that pass.

The throughput test asserts consistency rather than success. Under this much contention
some transfers legitimately exhaust their retry budget and return 503; what must hold is
that every attempt either committed or gave up, that no money was created or destroyed,
and that the source never went negative.

Two measurements that contradicted a prediction, kept because they did:

- Making the balance read a single-row primary-key lookup was expected to collapse the
  serializable retry count. It barely moved. SSI conflicts on the data being written, not
  on the index range being read.
- Adding a workspace membership check before each transfer cost more than the one query
  it adds. A longer transaction widens the window for conflicts, and more conflicts mean
  more retries, which lengthen things further — the optimistic and serializable strategies
  roughly doubled their counters while row locking, which serialises up front, did not.

## Running it

**Everything in containers:**

```
docker compose --profile full up --build
```

Then open http://localhost:8080.

**For development**, two terminals:

```
docker compose up -d
dotnet run --project src/Ledger.Api
```

```
cd web
npm start
```

The Angular dev server proxies the API, so the browser sees one origin and session
cookies behave exactly as they do in production. Open http://localhost:4200.

Local configuration goes in `src/Ledger.Api/appsettings.Development.json`, which is
gitignored. Copy `appsettings.Development.example.json` and fill in your connection
string and a bootstrap API key.

**Tests** need Docker running — they start a real PostgreSQL via Testcontainers rather
than mocking the database, which is the only way to test triggers and isolation levels:

```
dotnet test
```

54 tests, all against real Postgres.

## API

Everything except `/health` requires either an `X-API-Key` header or a session cookie.
Ledger routes are scoped to a workspace you are a member of.

| Method | Route | |
|---|---|---|
| GET | `/health` | Liveness and database check, unauthenticated |
| POST | `/auth/signup` | Creates a user, a personal workspace, and a session |
| POST | `/auth/login` | |
| POST | `/auth/logout` | |
| GET | `/auth/me` | |
| GET | `/workspaces` | Workspaces you belong to, with your role |
| GET | `/workspaces/{slug}/accounts` | Keyset paginated |
| POST | `/workspaces/{slug}/accounts` | |
| GET | `/workspaces/{slug}/accounts/{id}/balance` | |
| GET | `/workspaces/{slug}/accounts/{id}/entries` | Keyset paginated, newest first |
| POST | `/workspaces/{slug}/entries` | Must balance to zero |
| POST | `/workspaces/{slug}/transfers` | Idempotent; 422 on overdraft |
| GET | `/workspaces/{slug}/reconciliation` | Journal versus stored balances |
| GET | `/workspaces/{slug}/summary` | Totals by account kind |
| GET | `/workspaces/{slug}/activity` | Daily entry counts and volume |
| POST | `/workspaces/{slug}/demo/seed` | Chart of accounts plus two weeks of entries |
| POST | `/workspaces/{slug}/demo/contention` | Runs the concurrency demo server-side |

Status codes worth noting: a missing credential is 401, a credential without the right
scope or role is 403, an overdraft is 422, a reused idempotency key with different
content is 409, and exhausted serialization retries is 503.

## Where to look first

- `db/migrations/0001_initial_schema.sql` — the triggers that do the enforcing
- `src/Ledger.Api/Services/TransferService.cs` — the four concurrency strategies
- `tests/Ledger.Tests/ConcurrencyTests.cs` — the test that proves `Naive` loses money
- `src/Ledger.Api/IdempotencyFingerprint.cs` — replay versus conflict
- [docs/decisions.md](docs/decisions.md) — why each of these, and what it cost

## Known gaps

- No UI for creating accounts — use the seeder or the API directly
- No endpoint for issuing or revoking API keys; revocation is a SQL update
- Single instance only: migrations run at startup without a lock, so two instances
  starting together could race
- One currency per account and no conversion between them
- The free database is capped at 1 GB, and the free instance sleeps after 15 minutes