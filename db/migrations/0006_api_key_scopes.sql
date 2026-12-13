alter table api_key
    add column scopes text[] not null default array['read', 'write'];

comment on column api_key.scopes is
    'What this key may do. The default keeps existing keys working; new keys are issued with the narrowest set that does the job.';