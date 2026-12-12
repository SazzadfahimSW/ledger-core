create table api_key (
    id uuid primary key,
    name text not null,
    key_hash bytea not null unique,
    created_at timestamptz not null default now(),
    revoked_at timestamptz
);

comment on table api_key is
    'Only the SHA-256 of each key is stored. A dump of this table yields no usable keys.';