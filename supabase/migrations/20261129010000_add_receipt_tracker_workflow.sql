-- Receipt Tracker workflow (2026-11-29, plans/receipt-tracker/final-plan.md). Dev only.
--
-- D1: category is encoded as which *_usd checklist key holds the amount (groceries_usd,
-- dining_usd, gas_usd, supplies_usd, other_usd) -- same pattern as Rideshare Expenses
-- (20261120010000) -- rather than a separate category string field. The chat agent
-- (agent-loop) only ever sees a stage's checklist, never a list of allowed field *values*, so
-- a free-typed category string would silently drop out of every report card on any mismatch.
-- A receipt can be split across categories by filling more than one *_usd key.
--
-- D2: report_config is monthly, bucketed by the receipt's own "date" field (item_date_key, from
-- 20261120000000) rather than created_at, so a receipt dated last month but logged this month
-- lands in the month it was actually spent. A "Total spend" card sums across all five category
-- keys via the "missing": "zero" derived-field extension added in 20261129000000 -- without it,
-- a derived field has no value unless every component (every category) is present, which no
-- single receipt ever satisfies.
--
-- D3: every field is optional. One stage, initial and terminal (a flat log, no next stage to
-- gate anything); "at least one amount filled" isn't expressible in checklist/optional_checklist
-- and isn't needed (a vendor-only or date-only entry is still a valid in-progress receipt).
--
-- Depends on 20261120000000 (item_date_key) and 20261129000000 (missing: zero).

insert into public.workflows (account_id, name, item_label)
select w.account_id, 'Receipt Tracker', 'receipt'
from public.workflows w
where w.name = 'Joe''s Auto Repair'
  and not exists (select 1 from public.workflows x where x.name = 'Receipt Tracker');

insert into public.stages (workflow_id, title, sequence_order, is_initial, is_terminal, checklist, optional_checklist)
select w.id, 'logged', 1, true, true,
  '["vendor","date","groceries_usd","dining_usd","gas_usd","supplies_usd","other_usd"]'::jsonb,
  '["vendor","date","groceries_usd","dining_usd","gas_usd","supplies_usd","other_usd"]'::jsonb
from public.workflows w
where w.name = 'Receipt Tracker'
on conflict (workflow_id, title) do nothing;

update public.workflows
set report_config = '{
  "period": "month",
  "item_noun": "receipt",
  "item_date_key": "date",
  "note": "Totals by the date printed on each receipt (or the day it was logged, if no date was read). A receipt split across categories counts toward each of them, once.",
  "fields": [
    {"key": "total", "label": "Total spend", "unit": "$", "unit_position": "prefix",
     "period_agg": "sum", "missing": "zero",
     "weights": {"groceries_usd": 1, "dining_usd": 1, "gas_usd": 1, "supplies_usd": 1, "other_usd": 1}},
    {"key": "groceries_usd", "label": "Groceries", "unit": "$", "unit_position": "prefix", "item_agg": "sum", "period_agg": "sum"},
    {"key": "dining_usd",    "label": "Dining",    "unit": "$", "unit_position": "prefix", "item_agg": "sum", "period_agg": "sum"},
    {"key": "gas_usd",       "label": "Gas",       "unit": "$", "unit_position": "prefix", "item_agg": "sum", "period_agg": "sum"},
    {"key": "supplies_usd",  "label": "Supplies",  "unit": "$", "unit_position": "prefix", "item_agg": "sum", "period_agg": "sum"},
    {"key": "other_usd",     "label": "Other",     "unit": "$", "unit_position": "prefix", "item_agg": "sum", "period_agg": "sum"}
  ]
}'::jsonb
where name = 'Receipt Tracker' and report_config is null;
