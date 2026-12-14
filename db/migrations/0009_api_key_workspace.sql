alter table api_key
    add column workspace_id uuid not null
        default '00000000-0000-0000-0000-000000000001'
        references workspace (id);