

create table account_balance (
    account_id    uuid    primary key references account (id),
    currency      char(3) not null,
    balance_minor bigint  not null default 0,
    version       bigint  not null default 0,
    constraint account_balance_currency_fk
        foreign key (account_id, currency) references account (id, currency)
);

insert into account_balance (account_id, currency, balance_minor)
select a.id, a.currency, coalesce(sum(l.amount_minor), 0)
from account a
left join entry_line l on l.account_id = a.id
group by a.id, a.currency;