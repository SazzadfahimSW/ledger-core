create table app_user (
    id uuid primary key,
    email text not null unique,
    password_hash text not null,
    created_at timestamptz not null default now()
);

create table user_session (
    id uuid primary key,
    user_id uuid not null references app_user (id) on delete cascade,
    token_hash bytea not null unique,
    created_at timestamptz not null default now(),
    expires_at timestamptz not null,
    revoked_at timestamptz
);

create index user_session_user_idx on user_session (user_id);

comment on column user_session.token_hash is
    'Only the SHA-256 of the session token is stored, as with api_key. The cookie holds the token itself.';