create table workspace (
    id uuid primary key,
    slug text not null unique,
    name text not null,
    kind text not null check (kind in ('personal', 'shared')),
    created_at timestamptz not null default now()
);

create table workspace_member (
    workspace_id uuid not null references workspace (id) on delete cascade,
    user_id uuid not null references app_user (id) on delete cascade,
    role text not null check (role in ('owner', 'editor', 'viewer')),
    created_at timestamptz not null default now(),
    primary key (workspace_id, user_id)
);

create index workspace_member_user_idx on workspace_member (user_id);

insert into workspace (id, slug, name, kind)
values ('00000000-0000-0000-0000-000000000001', 'demo', 'Shared demo ledger', 'shared');

alter table account
    add column workspace_id uuid references workspace (id);

update account
set workspace_id = '00000000-0000-0000-0000-000000000001'
where workspace_id is null;

alter table account
    alter column workspace_id set not null;

-- Account codes are unique within a workspace, not globally:
-- every user naturally wants an account called 'cash'.

alter table account drop constraint account_code_key;

alter table account add constraint account_workspace_code_key unique (workspace_id, code);

create index account_workspace_idx on account (workspace_id);