-- Receipt Tracker report write-path checks against dev (plans/receipt-tracker/final-plan.md,
-- Step 3). Runs after Step 4's push, because it needs the real Receipt Tracker workflow and the
-- "missing": "zero" engine extension from 20261129000000.
-- ALWAYS ends in an exception so every write below is rolled back; success is an error message
-- beginning 'PASS'. Safe to re-run.
-- All test items are back-dated into January 2026 (America/Chicago), which predates any real
-- Receipt Tracker activity, so real receipts never mix into the asserted numbers.
do $$
declare
  v_wf  uuid; v_uid uuid;
  d_a uuid; d_b uuid; d_c uuid; d_d uuid; d_e uuid; d_f uuid;
  v_fv jsonb; v_fc jsonb; v_rows int;
begin
  ---------------------------------------------------------------- setup (as the CLI's role)
  select id into v_wf from public.workflows where name = 'Receipt Tracker';
  if v_wf is null then
    raise exception 'SETUP: Receipt Tracker workflow not found (Step 4 push not applied?)';
  end if;
  select am.user_id into v_uid
  from public.account_members am
  join public.workflows w on w.account_id = am.account_id
  where w.id = v_wf and am.role = 'owner'
  order by am.created_at
  limit 1;
  if v_uid is null then raise exception 'SETUP: owner not found'; end if;
  if exists (
    select 1 from public.items
    where workflow_id = v_wf
      and (created_at < '2026-03-01'
           or (data ->> 'date') like '2025-12%'
           or (data ->> 'date') like '2026-01%')
  ) then
    raise exception 'SETUP: real Receipt Tracker items exist in the test window; it is not isolated';
  end if;

  ---------------------------------------------------------------- become the real user
  perform set_config('request.jwt.claims',
                     json_build_object('sub', v_uid, 'role', 'authenticated')::text, true);
  set local role authenticated;

  ---------------------------------------------------------------- 1. category sums and Total
  select id into d_a from public.create_item(v_wf, jsonb_build_object(
    'vendor', 'Kroger', 'date', '2026-01-05', 'groceries_usd', 42.10));
  select id into d_b from public.create_item(v_wf, jsonb_build_object(
    'vendor', 'Target', 'date', '2026-01-20', 'groceries_usd', 10, 'supplies_usd', 12.5));
  select id into d_c from public.create_item(v_wf, jsonb_build_object(
    'vendor', 'Diner', 'date', '2026-01-21', 'dining_usd', '$1,018.50'));
  select id into d_d from public.create_item(v_wf, jsonb_build_object(
    'vendor', 'Unknown', 'date', '2026-01-22'));

  select count(*) into v_rows from public.report_series(v_wf, '2026-01-01', '2026-01-31', 'America/Chicago');
  if v_rows <> 1 then raise exception 'FAIL case1: % rows (want 1)', v_rows; end if;

  select field_values, field_counts into v_fv, v_fc
  from public.report_series(v_wf, '2026-01-01', '2026-01-31', 'America/Chicago');
  select item_count into v_rows
  from public.report_series(v_wf, '2026-01-01', '2026-01-31', 'America/Chicago');
  if v_rows <> 4 then raise exception 'FAIL case1 item_count: % (want 4)', v_rows; end if;
  if (v_fv ->> 'groceries_usd')::numeric is distinct from 52.10 then
    raise exception 'FAIL case1 groceries_usd: % (want 52.10)', v_fv;
  end if;
  if (v_fv ->> 'supplies_usd')::numeric is distinct from 12.5 then
    raise exception 'FAIL case1 supplies_usd: % (want 12.5)', v_fv;
  end if;
  if (v_fv ->> 'dining_usd')::numeric is distinct from 1018.50 then
    raise exception 'FAIL case1 dining_usd: % (want 1018.50, string "$1,018.50" via jsonb_numeric)', v_fv;
  end if;
  if (v_fv ->> 'total')::numeric is distinct from 1083.10 then
    raise exception 'FAIL case1 total: % (want 1083.10 = 52.10 + 12.5 + 1018.50)', v_fv;
  end if;
  if v_fv ? 'gas_usd' or v_fv ? 'other_usd' then
    raise exception 'FAIL case1: gas_usd/other_usd present with no value: %', v_fv;
  end if;
  if (v_fc ->> 'total')::int is distinct from 3 then
    raise exception 'FAIL case1 field_counts.total: % (want 3 -- receipts A, B, C have an amount; D has none)', v_fc;
  end if;

  ---------------------------------------------------------------- 2. date bucketing (item_date_key, not created_at)
  select id into d_e from public.create_item(v_wf, jsonb_build_object(
    'vendor', 'Shell', 'date', '2025-12-31', 'gas_usd', 40));
  reset role;   -- back-dating needs the CLI role; RLS/grant paths are exercised by everything else
  update public.items set created_at = '2026-01-02 15:00-06' where id = d_e;
  set local role authenticated;

  select field_values into v_fv
  from public.report_series(v_wf, '2025-12-01', '2026-01-31', 'America/Chicago')
  where period_start = '2025-12-01';
  if (v_fv ->> 'gas_usd')::numeric is distinct from 40 or (v_fv ->> 'total')::numeric is distinct from 40 then
    raise exception 'FAIL case2: receipt E (date 2025-12-31, created_at Jan 2) should bucket into December: %', v_fv;
  end if;

  select field_values into v_fv
  from public.report_series(v_wf, '2025-12-01', '2026-01-31', 'America/Chicago')
  where period_start = '2026-01-01';
  if (v_fv ->> 'total')::numeric is distinct from 1083.10 then
    raise exception 'FAIL case2: January total changed by receipt E: %', v_fv;
  end if;

  ---------------------------------------------------------------- 3. unparseable date falls back to created_at
  select id into d_f from public.create_item(v_wf, jsonb_build_object(
    'vendor', 'Corner Store', 'date', 'Jan 3', 'other_usd', 5));
  reset role;
  update public.items set created_at = '2026-01-15 12:00-06' where id = d_f;
  set local role authenticated;

  select field_values into v_fv
  from public.report_series(v_wf, '2026-01-01', '2026-01-31', 'America/Chicago');
  if (v_fv ->> 'other_usd')::numeric is distinct from 5 then
    raise exception 'FAIL case3: receipt F (unparseable date "Jan 3") should fall back to created_at (January): %', v_fv;
  end if;
  if (v_fv ->> 'total')::numeric is distinct from 1088.10 then
    raise exception 'FAIL case3: January total should include receipt F: % (want 1088.10)', v_fv;
  end if;

  raise exception 'PASS (all rolled back): category sums (groceries 52.10 split across A/B, supplies 12.5, dining 1018.50 via string-with-$ parsing) and Total 1083.10 via missing:zero ok, field_counts.total 3 ok, item_date_key buckets receipt E into December despite a January created_at, unparseable date on receipt F falls back to created_at (January), January total correctly rises to 1088.10';
end;
$$;
