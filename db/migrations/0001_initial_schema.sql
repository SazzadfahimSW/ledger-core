-- Money is stored as signed minor units (e.g. cents) in bigint.
-- Debits are positive, credits negative, so a balanced entry sums to zero.

create table account (
    id          uuid        primary key,
    code        text        not null unique,
    name        text        not null,
    kind        text        not null check (kind in ('asset','liability','equity','revenue','expense')),
    currency    char(3)     not null check (currency ~ '^[A-Z]{3}$'),
    created_at  timestamptz not null default now(),
    constraint account_id_currency_uniq unique (id, currency)
);

create table journal_entry (
    id              uuid        primary key,
    idempotency_key text        not null unique,
    description     text        not null,
    occurred_at     timestamptz not null,
    created_at      timestamptz not null default now()
);

create table entry_line (
    id           bigint  generated always as identity primary key,
    entry_id     uuid    not null references journal_entry (id),
    account_id   uuid    not null,
    currency     char(3) not null,
    amount_minor bigint  not null check (amount_minor <> 0),
    constraint entry_line_account_currency_fk
        foreign key (account_id, currency) references account (id, currency)
);

create index entry_line_entry_id_idx   on entry_line (entry_id);
create index entry_line_account_id_idx on entry_line (account_id);

-- Invariant 1: debits equal credits, per currency.
-- A row CHECK cannot span rows, so this is a deferred constraint trigger:
-- it runs at COMMIT, once every leg of the entry is present.
create function assert_entry_balanced() returns trigger
language plpgsql as $$
declare
    imbalance bigint;
begin
    select coalesce(sum(amount_minor), 0)
      into imbalance
      from entry_line
     where entry_id = new.entry_id
       and currency = new.currency;

    if imbalance <> 0 then
        raise exception 'journal entry % is unbalanced by % minor units in %',
            new.entry_id, imbalance, new.currency
            using errcode = 'check_violation';
    end if;

    return null;
end;
$$;

create constraint trigger entry_line_balanced
    after insert on entry_line
    deferrable initially deferred
    for each row
    execute function assert_entry_balanced();

-- Invariant 5: the journal is append-only.
create function forbid_mutation() returns trigger
language plpgsql as $$
begin
    raise exception 'the journal is append-only: % on % is not allowed', tg_op, tg_table_name
        using errcode = 'check_violation';
end;
$$;

create trigger journal_entry_immutable
    before update or delete on journal_entry
    for each row execute function forbid_mutation();

create trigger entry_line_immutable
    before update or delete on entry_line
    for each row execute function forbid_mutation();