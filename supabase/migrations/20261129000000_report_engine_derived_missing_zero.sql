-- One generic report-engine extension (2026-11-29), needed by the Receipt Tracker workflow
-- (plans/receipt-tracker/final-plan.md, Step 1) but kept fully generic -- no per-workflow code,
-- same discipline as 20261115010000/20261120000000:
--   "missing": "zero" on a derived field: its item value is the weighted sum of whichever
--   components are present (absent components contribute 0); an item with NONE of the
--   components present still has no value for the field (no change there). This is for summing
--   mutually exclusive category amounts -- Receipt Tracker's "Total spend" card (a receipt fills
--   exactly one or a few of several category keys, never all of them), and the total Rideshare
--   Expenses deferred (plans/uber-mileage-tracker/final-plan.md).
--
-- Opt-in: absent "missing" (or any value other than "zero") leaves the existing A.4(a) "every
-- component present" rule in item_terms completely untouched, so Nutrition Tracker, Rideshare
-- Mileage and Rideshare Expenses -- none of which use this key -- must return byte-identical
-- report_series output before and after this migration (verified in Step 4).
--
-- create or replace of report_fields_valid does not re-validate existing report_config rows --
-- only drop/re-add of the CHECK constraint does that (20261115010000/20261120000000's 1d). No
-- row uses "missing" yet, so no re-validation is needed here.

-- 1a. private.report_fields_valid: create or replace with the same signature, so the CHECK
-- constraint's dependency on this function survives. Body copied verbatim from 20261120000000
-- except the one new arm.
create or replace function private.report_fields_valid(p_fields jsonb)
returns boolean
language sql
immutable
set search_path = ''
as $$
  select case
    when jsonb_typeof(p_fields) = 'array' and jsonb_array_length(p_fields) > 0 then
      coalesce((
        select bool_and(coalesce(
          case when jsonb_typeof(f) <> 'object' then false
               when coalesce(jsonb_typeof(f -> 'key'), '') <> 'string' or (f ->> 'key') = '' then false
               when coalesce(f ->> 'period_agg', '') not in ('sum', 'avg', 'last') then false
               when f ? 'hidden' and jsonb_typeof(f -> 'hidden') <> 'boolean' then false
               when f ? 'parse' and (f ? 'weights' or coalesce(f ->> 'parse', '') <> 'timestamp') then false
               -- NEW: missing, if present, is "zero" and only on a derived field
               when f ? 'missing' and (not (f ? 'weights') or coalesce(f ->> 'missing', '') <> 'zero') then false
               when f ? 'weights' then
                 not (f ? 'item_agg')
                 and case when jsonb_typeof(f -> 'weights') = 'object' then
                       coalesce((
                         select bool_and(coalesce(
                           case when jsonb_typeof(w.value) <> 'number' then false
                                when (w.value #>> '{}')::numeric = 0 then false
                                else exists (
                                  select 1 from jsonb_array_elements(p_fields) g
                                  where jsonb_typeof(g) = 'object'
                                    and g ->> 'key' = w.key
                                    and not (g ? 'weights'))
                           end, false))
                         from jsonb_each(f -> 'weights') w
                       ), false)
                     else false end
               else coalesce(f ->> 'item_agg', '') in ('sum', 'avg', 'last')
          end, false))
        from jsonb_array_elements(p_fields) f
      ), false)
      and (select count(*) = count(distinct f ->> 'key') from jsonb_array_elements(p_fields) f)
    else false
  end;
$$;

-- 1b. report_series. create or replace with the same signature/return type, still
-- language sql stable security invoker set search_path = ''. Body copied verbatim from
-- 20261120000000 except derived_terms, item_terms_all and item_terms.
create or replace function public.report_series(p_workflow_id uuid, p_from date, p_to date, p_tz text default 'UTC')
returns table (period_start date, item_count bigint, field_values jsonb, field_counts jsonb)
language sql
stable
security invoker
set search_path = ''
as $$
  with cfg as (
    select w.report_config as c
    from public.workflows w
    where w.id = p_workflow_id and w.report_config is not null
  ),
  base_fields as (
    select f ->> 'key' as key, f ->> 'item_agg' as item_agg, f ->> 'period_agg' as period_agg,
           f ->> 'parse' as parse
    from cfg, jsonb_array_elements(cfg.c -> 'fields') as f
    where not (f ? 'weights')
  ),
  derived_terms as (
    select f ->> 'key' as key, f ->> 'period_agg' as period_agg,
           coalesce(f ->> 'missing', '') = 'zero' as missing_zero,            -- NEW
           w.key as comp, (w.value #>> '{}')::numeric as weight
    from cfg, jsonb_array_elements(cfg.c -> 'fields') as f, jsonb_each(f -> 'weights') as w
    where f ? 'weights'
  ),
  its as (
    select i.id, i.stage_id, i.data, i.created_at,
      case cfg.c ->> 'period'
        when 'day'   then d.local_date
        when 'week'  then date_trunc('week',  d.local_date::timestamp)::date
        when 'month' then date_trunc('month', d.local_date::timestamp)::date
      end as period_start
    from public.items i
    cross join cfg
    cross join lateral (
      select coalesce(private.item_local_date(i.data -> (cfg.c ->> 'item_date_key'), p_tz),
                      (i.created_at at time zone p_tz)::date) as local_date
    ) d
    where i.workflow_id = p_workflow_id
      and d.local_date between p_from and p_to
  ),
  raw_segments as (
    select its.id as item_id, its.stage_id, f.key,
           case when f.parse = 'timestamp' then private.jsonb_epoch(its.data -> f.key)
                else private.jsonb_numeric(its.data -> f.key) end as v,
           9223372036854775807::bigint as seq
    from its cross join base_fields f
    where its.data ? f.key
    union all
    select e.item_id, e.from_stage_id, f.key,
           case when f.parse = 'timestamp' then private.jsonb_epoch(e.data -> 'cleared' -> f.key)
                else private.jsonb_numeric(e.data -> 'cleared' -> f.key) end,
           e.seq
    from public.item_events e
    join its on its.id = e.item_id
    cross join base_fields f
    where e.event_type = 'item.stage_changed' and e.data -> 'cleared' ? f.key
  ),
  segments as (
    select distinct on (r.item_id, r.stage_id, r.key) r.item_id, r.stage_id, r.key, r.v, r.seq
    from raw_segments r
    order by r.item_id, r.stage_id, r.key, r.seq desc
  ),
  item_base as (
    select s.item_id, s.key, f.period_agg,
      case f.item_agg
        when 'sum'  then sum(s.v)
        when 'avg'  then avg(s.v)
        when 'last' then (array_agg(s.v order by s.seq desc) filter (where s.v is not null))[1]
      end as v
    from segments s
    join base_fields f on f.key = s.key
    group by s.item_id, s.key, f.item_agg, f.period_agg
  ),
  item_terms_all as (
    -- derived fields: one weighted term per (item, derived field, component that has a value)
    select ib.item_id, d.key, d.period_agg, d.missing_zero, d.comp, d.weight * ib.v as e   -- CHANGED
    from derived_terms d
    join item_base ib on ib.key = d.comp
    where ib.v is not null
  ),
  item_terms as (
    -- A.4 (a): a derived field's item value uses only items that have EVERY component --
    -- unless the field opts into "missing": "zero" (20261129000000), where any present
    -- component suffices (absent components contribute 0; an item with none has no row here).
    select t.* from item_terms_all t
    where t.missing_zero                                                      -- NEW
       or (select count(*) from item_terms_all t2 where t2.item_id = t.item_id and t2.key = t.key)
        = (select count(*) from derived_terms d2 where d2.key = t.key)
  ),
  required as (
    select distinct r #>> '{}' as key
    from cfg, jsonb_array_elements(coalesce(cfg.c -> 'item_requires', '[]'::jsonb)) as r
  ),
  kept as (
    select its.id as item_id
    from its
    where (select count(*) from item_base ib
           where ib.item_id = its.id and ib.v is not null
             and ib.key in (select rq.key from required rq))
        = (select count(*) from required)
  ),
  item_vals as (
    select ib.item_id, ib.key, ib.period_agg, ib.v
    from item_base ib join kept k on k.item_id = ib.item_id
    union all
    select t.item_id, t.key, t.period_agg, sum(t.e)
    from item_terms t join kept k on k.item_id = t.item_id
    group by t.item_id, t.key, t.period_agg
  ),
  period_vals as (
    select its.period_start, iv.key,
      case iv.period_agg
        when 'sum'  then sum(iv.v)
        when 'avg'  then avg(iv.v)
        when 'last' then (array_agg(iv.v order by its.created_at desc, its.id desc) filter (where iv.v is not null))[1]
      end as v,
      count(iv.v) as n
    from item_vals iv
    join its on its.id = iv.item_id
    group by its.period_start, iv.key, iv.period_agg
  )
  select p.period_start,
         count(*) as item_count,
         coalesce((select jsonb_object_agg(pv.key, pv.v) from period_vals pv
                   where pv.period_start = p.period_start and pv.v is not null), '{}'::jsonb),
         coalesce((select jsonb_object_agg(pv.key, pv.n) from period_vals pv
                   where pv.period_start = p.period_start and pv.n > 0), '{}'::jsonb)
  from its p
  group by p.period_start
  order by p.period_start;
$$;
revoke all on function public.report_series(uuid, date, date, text) from public;
grant execute on function public.report_series(uuid, date, date, text) to authenticated;
