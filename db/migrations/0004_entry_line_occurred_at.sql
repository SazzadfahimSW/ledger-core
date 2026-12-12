alter table entry_line
    add column occurred_at timestamptz;

alter table entry_line disable trigger user;

update entry_line el
set occurred_at = je.occurred_at
from journal_entry je
where je.id = el.entry_id;

alter table entry_line enable trigger user;

alter table entry_line
    alter column occurred_at set not null;

create or replace function copy_entry_occurred_at() returns trigger as $$
begin
    select je.occurred_at into new.occurred_at
    from journal_entry je
    where je.id = new.entry_id;

    if new.occurred_at is null then
        raise exception 'entry % does not exist', new.entry_id;
    end if;

    return new;
end;
$$ language plpgsql;

create trigger entry_line_occurred_at
    before insert on entry_line
    for each row execute function copy_entry_occurred_at();

create index entry_line_account_history_idx
    on entry_line (account_id, occurred_at desc, entry_id desc);

comment on column entry_line.occurred_at is
    'Copied from journal_entry by trigger so account history can be paged from one index. Cannot drift: entry_line is append-only and the column is not writable by the application.';