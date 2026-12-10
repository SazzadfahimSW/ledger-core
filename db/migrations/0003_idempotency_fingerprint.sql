
alter table journal_entry
    add column request_fingerprint text;

comment on column journal_entry.request_fingerprint is
    'SHA-256 of the description and lines. Null on rows written before this migration.';