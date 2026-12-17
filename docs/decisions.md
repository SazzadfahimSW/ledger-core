# Design decisions

Short notes on the choices that were not obvious, written when they were made.

---

## 1. Money is a signed `bigint` of minor units

**Context.** A ledger has to be exact. Binary floating point cannot represent 0.10, and `decimal`
carries a rounding mode that has to be decided somewhere. An amount also means nothing without its
currency, and passing `(long amount, string currency)` pairs around invites mixing them up.

**Decision.** Amounts are stored as `bigint` minor units — cents, paisa — and signed: debits
positive, credits negative. A `Money` value type carries the amount and currency together, refuses
to combine two currencies, and is the only way to express an amount in the domain.

`Money` is a record *class*, not a `readonly record struct`. A struct would allow `default(Money)`,
producing a value with a null currency that never passed through the constructor, silently
defeating the validation.

**Consequences.**

- "Balanced" means the lines sum to zero, which is the cheapest possible check.
- No rounding exists to get wrong. `long` holds roughly 9.2 x 10^18 minor units, which is ample.
- Comparing or adding different currencies throws rather than producing a meaningless number.
- Not yet modelled: currencies with a different exponent. JPY has no minor unit and KWD has three;
  the code currently assumes the caller knows which scale it is working in.

---

## 2. Correctness rules live in the database

**Context.** The rules that matter here — debits equal credits, nothing is edited after the fact,
a line's currency matches its account — stay true only if nothing can bypass them.
Application-level checks are bypassed by a future code path, a data-fix script, or anyone with a
`psql` prompt.

**Decision.** Enforce them in PostgreSQL:

- **Debits equal credits** — a deferred constraint trigger. A row-level `CHECK` cannot see sibling
  rows, and both legs of an entry do not exist until the transaction is nearly done, so the check
  runs at `COMMIT`.
- **Currency matching** — `entry_line (account_id, currency)` is a composite foreign key to
  `account (id, currency)`. A line in the wrong currency is unrepresentable, with no trigger.
- **Append-only** — `BEFORE UPDATE OR DELETE` triggers on `journal_entry` and `entry_line` reject
  every mutation.

Application-level validation still exists, but only to produce a better error message. The
database is what makes the rule true.

**Consequences.**

- Violations surface at `COMMIT`, not at the offending statement. The insert succeeds and the
  commit fails, which surprises people reading the code for the first time.
- Constraint names become a coupling between the migrations and C#. They are centralised in
  `PostgresErrors.cs` so a rename breaks exactly one file.
- Correcting a mistaken entry means posting a reversing entry rather than editing the original —
  which is what double-entry bookkeeping requires anyway.

---

## 3. Hand-written SQL migrations, applied by DbUp

**Context.** The schema depends on deferred constraint triggers, plpgsql functions, composite
foreign keys and generated identity columns. Migration generators either cannot express these or
express them badly, and the schema here is the specification rather than a projection of a C#
model.

**Decision.** Plain `.sql` files in `db/migrations`, applied in filename order by DbUp, which
records what it has run in a `schemaversions` table. The same files run in tests, in development,
and in any deployment.

**Consequences.**

- The SQL is the source of truth, and there is no model-versus-schema drift to manage.
- Every migration is reviewable as the statements that will actually execute.
- Migrations run at startup only in Development, so a clone works after `docker compose up`. In
  production this becomes a deliberate deployment step rather than something the application does
  to itself on boot.
- No automatic rollback. A mistake is corrected by writing the next migration.

---

## 4. Which concurrency strategy to ship

**Context.** An append-only journal has no write contention: concurrent entries insert different
rows and cannot lose each other's work. Contention appears only once a rule depends on current
state — here, that an account may not go overdrawn, which forces read, decide, write.

The naive version read the balance and wrote on a separate connection. Ten concurrent withdrawals
of 200 from an account holding 1000 all succeeded, leaving -1000.

**Decision.** Three correct implementations were built and measured against the same workload:
200 transfers at 20-way concurrency, every one against the same account.

| strategy | throughput | retries / conflicts |
|---|---|---|
| row lock (`SELECT ... FOR UPDATE`) | 105 /s | 0 |
| `SERIALIZABLE` with retry | 80 /s | 420 |
| optimistic version check | 68 /s | 441 |

Ship **row locking** where contention concentrates on single hot accounts. Prefer `SERIALIZABLE`
for operations spanning several accounts, where the deterministic lock ordering needed to avoid
deadlock is easy to get wrong.

**Consequences.**

- When contention concentrates on one row, blocking beats retrying: a lock pays only for waiting,
  while a retry pays for the aborted work *and* the backoff.
- A held lock lasts until commit, so transactions must stay short. No network calls inside one.
- Retry schemes need backoff with jitter and a give-up path, which surfaces as 503 rather than
  500 — the request was valid and would likely succeed later.
- This benchmark is the worst case for retrying. Spread the same load across many accounts and the
  ranking inverts, because conflicts become rare and the lock is left adding waiting for nothing.

---

## 5. Balances are maintained, and reconciled

**Context.** Deriving a balance by summing the journal is correct and gets slower with every entry
an account accumulates. A maintained total is fast but can drift from the journal it claims to
summarise, and a drifted ledger that nobody checks is worse than a slow one.

**Decision.** `account_balance` is updated inside the same transaction as the entry that changes
it, and the update asserts it affected exactly one row — a missing balance row fails loudly
instead of silently diverging. Balance rows are created with their account, in one transaction.

`GET /reconciliation` recomputes every balance from the journal and reports disagreements. A test
deliberately corrupts a balance row and asserts reconciliation catches it.

**Consequences.**

- Reads became a single-row lookup by primary key instead of an aggregate.
- Writes became more expensive. Row-lock throughput fell from 133/s to 105/s once each transfer
  started updating two extra rows. This benchmark measures no reads at all, so the read-side win
  is real but unquantified here.
- Narrowing the balance read did **not** reduce `SERIALIZABLE` conflicts (533 to 420). The
  conflict was never about how much each transaction read, but that every transaction reads and
  writes the same row.
- Balance updates are ordered by account id so concurrent entries touching the same accounts take
  their row locks in the same order and cannot deadlock.

---

## 6. Retries replay; reused keys conflict

**Context.** A client that times out does not know whether its request landed. It will retry, and
the money must not move twice. But a client that reuses one key for two genuinely different
requests has a bug, and silently returning the first result would hide it.

Rejecting every repeat of a key — the original behaviour — is wrong: it fails the honest retry,
which is the case idempotency exists to serve.

**Decision.** Store a SHA-256 fingerprint of the request alongside the key: the description plus
the lines, ordered by account so that the same entry described in a different order fingerprints
identically.

On a unique-key violation, look up the existing entry and compare fingerprints. Equal means a
retry — return the original entry id with `200 OK` and `replayed: true`. Different means the key
was reused for different work — `409 Conflict`.

`occurredAt` is excluded from the fingerprint. A client retrying after a timeout usually
regenerates it, and treating that as a different request would defeat the purpose.

**Consequences.**

- The replay lookup needs a fresh connection, because the transaction that hit the conflict is
  aborted and unusable.
- The row is guaranteed visible by then: PostgreSQL blocks a conflicting insert until the
  transaction holding that key commits or rolls back, and only then raises the violation.
- `201` on first write, `200` on replay — the retry created nothing, and saying otherwise would be
  a lie to any client that cares.
- Rows written before the fingerprint column existed have a null fingerprint and replay without
  comparison.
- The transfer strategies still raise a conflict on a repeated key. They exist for the benchmark
  and have no HTTP surface, so this is recorded rather than fixed.

## 7. Account history is read from a denormalised column

`entry_line.occurred_at` is a copy of its parent entry's timestamp.

Paging an account's history means filtering on `entry_line.account_id` and ordering by
`journal_entry.occurred_at` — two tables. Postgres therefore has to read every line for
the account, join, sort, and discard all but one page, so the cost grows with the
account's whole history rather than with the page size. With the timestamp on
`entry_line`, one index on `(account_id, occurred_at desc, entry_id desc)` serves the
filter and the sort together and stops after `limit` rows.

The copy cannot drift, because the application cannot write it: a `before insert` trigger
reads it from the entry, and `entry_line` is append-only, so there is no update path that
could change one without the other. The migration that added it had to disable the
append-only trigger to backfill existing rows — the one place in the schema that steps
around its own rule, and only inside that migration.

Cost: one more column, one more trigger, and a migration that is not purely additive.

**Not chosen:** keeping the join and accepting the scan. Correct, and fine at demo size;
it degrades exactly where a ledger is expected to grow.

## 8. Passwords and API keys are hashed differently, on purpose

Passwords: PBKDF2-HMAC-SHA512, 210,000 iterations, 16-byte salt.
API keys and session tokens: plain SHA-256.

These look inconsistent and are not. A slow hash exists to make guessing expensive, and
guessing is only a threat when the secret has low entropy — human-chosen passwords do.
An API key here is 256 bits straight from a CSPRNG, and a session token likewise; there
is no dictionary, no pattern and no realistic search space, so a slow hash would add
latency to every single request and defend against nothing.

OWASP's current figure for PBKDF2-HMAC-SHA256 is 600,000 iterations and 210,000 for the
SHA-512 variant. SHA-512 at 210,000 was chosen because it meets the recommendation at
roughly a third of the CPU, which matters on a 0.1 vCPU instance where a login already
takes about a second.

The stored format carries its own iteration count (`pbkdf2-sha512$210000$salt$hash`), so
the work factor can be raised later without invalidating existing passwords — old hashes
verify at their own count and get rewritten on next login.

**Not chosen:** Argon2id, which OWASP lists first and which is memory-hard, so each guess
costs an attacker RAM as well as CPU. It needs a third-party package and 19 MiB per login
on a 512 MB instance. This is the weakest decision in the project and the first one I would
revisit on real hardware.

**Also deliberate:** an unknown email still runs a verification against a dummy hash before
returning. Without it, a wrong password costs 210,000 iterations and an unknown address
returns instantly, and that difference lets anyone enumerate registered emails with a
stopwatch.

## 9. Migrations run at startup, behind a flag

`Ledger:RunMigrationsOnStartup` defaults to on in Development and is set explicitly in
production via `render.yaml`.

The alternative was to tie migrations to the Development environment, which is what the
first version did — and which would have meant running production as Development to get a
schema, turning on `Include Error Detail` and putting row values into error messages. The
flag separates "should the schema be applied" from "how verbose should failures be",
which were never the same question.

This is safe only because exactly one instance starts at a time. DbUp takes no lock, so
two instances booting together could both find the journal table empty and both try to
apply the same script. Scaling past one instance means moving migrations to a separate
step that runs before the new version starts.

Recorded here rather than discovered later: the deployment is single-instance, and that
is load-bearing.

## 10. Workspaces carry authorization, and absence is 404

Accounts belong to a workspace. Users hold a role in each workspace they are a member of
(`owner`, `editor`, `viewer`), and every ledger route is scoped to one.

Two consequences shaped the schema. Account codes became unique per workspace rather than
globally, because every user naturally wants an account called `cash` — which meant
replacing the constraint and the error-code check that maps a duplicate to 409. And API
keys are bound to a workspace, so a machine client acts inside exactly one, with its role
implied by its scopes.

Entries and transfers verify that every account they name belongs to the workspace in the
path. Without that check, an account id — a value that appears in every API response — is
enough to post into someone else's books. This is the only authorization check that cannot
be expressed as a policy on the endpoint, because it depends on the request body.

A workspace you are not a member of returns **404, not 403**. 403 would confirm that it
exists, turning the API into a way to enumerate workspaces by slug. Inside a workspace you
can reach, a write your role does not permit is 403, because there the existence is no
longer a secret.

**Not chosen:** a single shared ledger with global roles. Simpler, but a public demo then
means anyone can write on the data everyone sees. Per-user sandboxes plus a shared
read-only workspace let strangers use the write paths without using them on each other.