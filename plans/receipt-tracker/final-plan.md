# Receipt Tracker: final plan

Status: **final (architect review), 2026-11-29. Verdict: approved-with-changes.** Dev only
(`workflow-engine-test`, ref `utwyvtbzesswpoihmlic`). Nothing here touches
`/home/mmcbride/micah/claude/workflow-app-prod`. Nothing has been executed.

Pipeline inputs: `round-1-draft.md`, `round-1-review-notes.md`, `round-1-sanity-check.md` (same
folder). This plan stands on its own; the adjudication of those notes is in §10.

---

## 0. Before implementation: what the user needs to decide or know

The user prefers a proposal before coding when there's more than one plausible design. These
need an answer before Step 1:

1. **D1: category is stored as "which amount key is filled" (§2).** One `*_usd` key per
   category (`groceries_usd`, `dining_usd`, ...), the same as Rideshare Expenses, not an
   `amount` + `category` pair. The UI still shows "$42.10 Groceries" and a receipt can be split
   across categories. Confirm this satisfies "fields: vendor, amount, date, category".
   **Known limitation, now confirmed (not a guess):** the list's search box matches data
   *values* only (`search_items`, `20261108030000`), so searching "groceries" will **not** find
   grocery receipts. "Show me all my dining receipts" has no list view; the report gives
   per-category totals only.
2. **D2: a "Total spend" card needs one small opt-in engine extension (Step 1),
   `"missing": "zero"` on a derived field.** This is the "missing = 0" option the Rideshare
   plan already named as its Phase 2 path for an expense total. **Cuttable:** if declined,
   drop Step 1, the `total` field in Step 2 and the Step 3 engine-check edits; the report then
   has five category cards and no total, like Rideshare Expenses.
3. **D4 (new in final review): the chat agent needs to see the open receipt's current data
   (Step 5d).** Today `agent-loop` never sees `item.data`: it gets stage checklists, a queue of
   ids/labels, and the selected item's id/name. So after a scan, "category is dining" can't
   work — the agent doesn't know the amount or which key currently holds it. Recommended fix:
   the client sends the open item's data with each chat message (same optional-field pattern
   as `client_local_date`), plus one generic sentence in `update_data`'s description telling
   the agent to null the old key when it moves a value. This is a **shared change to every
   workflow's chat** (and also fixes the same silent double-count exposure already live on
   Rideshare Expenses). If declined: skip Step 5d and change the receipt hint text to "tell
   the chat the amount **and** category, and which category it was under (e.g. '$42.10 is
   dining, not other')".

Flag to the user (no decision needed unless they object):

- **Manual entry is chat, not an inline form (D3, §4).** Same as Scan VIN/Plate, per the
  2026-11-20 "no new generic text-input widget" decision.
- **The receipt list defaults to today's receipts only.** `WorkflowDetail.razor`'s date filter
  starts at today and filters on `created_at` for every non-"meal date" workflow (line 720).
  Opening Receipt Tracker next week shows an empty list until "Clear" is tapped. This is
  existing shared behavior (Rideshare Expenses does the same), not changed here; Step 7.7 checks
  it. If the user wants a flat log to default to "all", that's a separate generic change.

---

## 1. Codebase facts this plan relies on (verified 2026-11-29)

- **Rideshare Expenses** (`20261120010000_add_rideshare_workflows.sql`) is the flat-log
  precedent: workflow created with `where not exists`, attached to the account via
  `'Joe''s Auto Repair'`; one stage `'logged'`, `sequence_order 1`,
  `is_initial = is_terminal = true`, `on conflict (workflow_id, title) do nothing`; checklist
  `date`, six `*_usd` keys and `description`, all optional; `report_config` monthly with
  `item_date_key: "date"`, one `sum/sum` `$`-prefix field per category, no total. Category is
  encoded as which `*_usd` key holds the amount.
- **Report engine** (latest bodies in
  `20261120000000_report_engine_signed_weights_timestamps_date_key.sql`):
  - `report_fields_valid` at lines 40–80; the `parse` arm is line 56, `when f ? 'weights'` is
    line 57.
  - `report_series` at lines 156–293. `derived_terms` lines 174–179; `item_terms_all` lines
    235–241; `item_terms` (the A.4(a) "every component" rule) lines 242–247; `item_vals` lines
    262–270; `period_vals` lines 271–283.
  - Base fields aggregate per item (`item_agg`) then per period (`period_agg`). Derived fields
    (`weights`) get an item value only when every component is present. No group-by-value.
  - `private.jsonb_numeric` accepts numbers and numeric strings with `$`, commas, whitespace.
  - `item_date_key` buckets by a `YYYY-MM-DD` (or ISO timestamp) in item data, else
    `created_at`'s local day.
- **`scripts/report_series_dev_check.sql`:** reject loop ends at line 126 with
  `if v_rej <> 37`; accept block `1b` follows with two entries.
- **`scripts/rideshare_report_dev_check.sql`:** template for a per-workflow check (`do $$`
  that always raises, so nothing persists; success message starts `PASS`; owner via
  `set local role authenticated`; items via `public.create_item`).
- **`search_items`** (`20261108030000_add_search_items.sql` line 46–47) matches
  `jsonb_each_text(data)` **values** only, never keys.
- **`WorkflowDetail.razor` (1588 lines):** scan blocks gated on
  `_selectedStageId == _selectedItem.StageId` plus a checklist convention (`vin` line 120,
  `protein_g` line 137, `*_odometer` lines 161–163). `PhotoScanButton`
  (`web/Shared/PhotoScanButton.razor`) takes `InputId`, `Label`, `Busy`, `OnFileSelected`,
  `ErrorMessage`. `ReadPhotoAsJpegBase64Async` line 1064; `ReadNumeric` line 1261;
  `FieldUnitSuffixes` line 893 (`_usd` → `$` prefix, 2 decimals); `FieldText` line 642 (bare
  `YYYY-MM-DD` → "November 28, 2026"); `IsClosed` line 703 never hides an initial-stage item;
  date filter defaults to today on `created_at` (lines 720, 742–751); `ItemDisplayName` line
  795. Chat send at ~line 1535 calls `Api.SendAgentMessageAsync(...)` and reloads `_items` /
  `_selectedItem` after every reply.
- **`WorkflowApiClient.cs`:** `ScanOdometerAsync` line 431 (null on 422, throws otherwise);
  `SendAgentMessageAsync` ~line 471 builds the agent-loop body with optional `selected_*` and
  `client_local_date` fields; `ParseReportConfig` ignores unknown field keys.
- **`agent-loop/index.ts`:** `fetchStages` (line 112) selects only
  `id,title,sequence_order,is_initial,is_terminal,checklist`. Tools are `create_item`,
  `move_stage`, `update_data`, `add_note` — **no read tool, and item data is never sent.**
  `update_data`'s description is at line 167. `systemPrompt(...)` builds `selectedContext`
  (line 277) and `dateLine` (line 274) per request. `RequestBody` is at ~line 36.
- **Edge functions:** `scan-odometer/index.ts` is the one-shot template
  (`npm:@anthropic-ai/sdk@0.32.1`, `MODEL = "claude-sonnet-5-5"`, CORS, 405/401/400, 200/422/502,
  photo never stored). Its only 400 condition is a missing `image_base64`/`media_type`.
- **`supabase/config.toml`:** explicit `verify_jwt = true` blocks exist for `scan-plate` and
  `scan-odometer` (lines 397–406; `scan-vin` has none).
- **Latest migration:** `20261124000000_clear_notes.sql`. New files use `20261129…`.

---

## 2. D1: data model, one amount key per category

**Checklist:** `vendor`, `date`, `groceries_usd`, `dining_usd`, `gas_usd`, `supplies_usd`,
`other_usd`. All optional (one stage, no next stage to gate; "at least one amount" isn't
expressible; `IsClosed` ignores initial stages). No `description`: free text goes in notes.

A receipt normally fills `vendor`, `date` and one category key; a split receipt fills two.

**Rejected: `amount_usd` + `category` string, with a filtered-base-field engine extension.**
Cleaner for recategorizing and for the total, but: (1) the chat agent can't see allowed
category values (it sees only checklists), so free-typed values would silently drop out of
every card unless a new generic "field options" concept is built; (2) it's a bigger engine
change (`source`/`where` contract, `raw_segments` rules for cleared snapshots); (3) Rideshare
Expenses already uses Option A.

**Accepted costs:**

- **Recategorizing** requires nulling the old key and setting the new one. Mitigated by Step 5d
  (agent sees current data + `update_data` instruction) and by the "Split across" line in the
  receipt block (Step 6c), which makes an accidental double visible.
- **No category search** (see §0.1).
- **Renaming/removing a category** orphans old values. Add new keys instead. Adding one is
  content-only: append `<name>_usd` to the stage `checklist`/`optional_checklist`, add a field
  and a `total` weight to `report_config`. The scan reads categories from the request, so no
  function edit.

**Naming:** workflow `'Receipt Tracker'`, `item_label 'receipt'`, stage `'logged'`. List shows
"+ New Receipt" and rows "Logged 2026-11-29" (plus ` HH:mm` for same-day siblings). Showing the
vendor in row names needs a generic `ItemDisplayName` change: out of scope.

---

## 3. D2: report shape

- **Period `month`**, **`item_date_key: "date"`** (a receipt from the 30th scanned on the 2nd
  lands in the month it was spent; no date → `created_at`).
- **Cards in order:** Total, Groceries, Dining, Gas, Supplies, Other. All `$` prefix,
  `period_agg: sum`; categories `item_agg: sum`.
- **Total** is a derived field with weight 1 per category key and `"missing": "zero"`: its item
  value is the sum of whichever components are present; an item with none has no value.
- **`note`:** "Totals by the date printed on each receipt (or the day it was logged, if no date
  was read). A receipt split across categories counts toward each of them, once."

Rejected: weekly period (too sparse per category); a stored `total_usd` (two sources of
truth); client-side total in `WorkflowReport.razor` (per-workflow logic in a generic page); a
period-level "sum of other fields' totals" stage (see §10, S2).

---

## 4. D3: entry flow — scan and chat are either/or

- **[Scan receipt]** fills vendor, amount (into a category key) and date; it names what it
  couldn't read.
- **Chat** fills or corrects anything: "Kroger, $42.10 groceries yesterday", "date was the
  27th", "it's dining, not other".
- Neither gates the other.

Rejected: an inline four-input form (first generic text-entry form, contrary to 2026-11-20).
If the user wants it, it goes inside the Step 6c block and builds the same patch as the scan.

**Re-scan replaces, it doesn't add** (opposite of Scan Plate). The scan patch sets the chosen
category key and nulls every other category key. When the receipt already has an amount, the
user confirms **after** the scan returns, with the actual old and new values in the prompt
(Step 6c).

---

## 5. Implementation steps

### Step 0. Preconditions

- `git status`: the only untracked paths should be `plans/diet-workflow/test-plate.jpg`
  (intentional, never commit) and `plans/receipt-tracker/` (this plan's own folder; it gets
  committed with the work). No modified tracked files. Anything else: **stop and ask**.
- `supabase migration list --linked` shows every local migration through `20261124000000`
  applied remotely. Otherwise **stop and ask**.
- Ask the user for two or three real receipt photos (a grocery receipt, a restaurant receipt
  with a tip line, ideally one faded/crumpled). **Keep them in the session scratchpad, never in
  the repo** — this is a public repo and receipts carry card last-4, addresses, sometimes names.
- Record the session scratchpad path once for later commands:
  `SNAP=<the session's scratchpad directory>` (a real absolute path, e.g.
  `/tmp/claude-1000/.../scratchpad`).

### Step 1. Engine migration (skip if D2 declined): `supabase/migrations/20261129000000_report_engine_derived_missing_zero.sql`

Header comment states: what `"missing": "zero"` does (derived item value = weighted sum of the
components present; an item with none has no value); why (summing mutually exclusive category
amounts — Receipt Tracker's Total, and Rideshare Expenses' deferred total); that it's opt-in so
Nutrition's A.4(a) rule is untouched; that Nutrition, Rideshare Mileage and Rideshare Expenses
must return byte-identical output (Step 4); that `create or replace` of `report_fields_valid`
doesn't re-check existing rows, which is fine because no row uses the key yet.

**1a. `private.report_fields_valid`:** `create or replace`, same signature. Copy the body
verbatim from `20261120000000` (lines 40–80) and add one arm after the `parse` arm (line 56),
before `when f ? 'weights'`:

```sql
               -- NEW: missing, if present, is "zero" and only on a derived field
               when f ? 'missing' and (not (f ? 'weights') or coalesce(f ->> 'missing', '') <> 'zero') then false
```

**1b. `public.report_series`:** `create or replace`, same signature/return type, still
`language sql stable security invoker set search_path = ''`, same revoke/grant lines after.
Copy the `20261120000000` body (lines 156–295) verbatim except three CTEs:

```sql
  derived_terms as (
    select f ->> 'key' as key, f ->> 'period_agg' as period_agg,
           coalesce(f ->> 'missing', '') = 'zero' as missing_zero,            -- NEW
           w.key as comp, (w.value #>> '{}')::numeric as weight
    from cfg, jsonb_array_elements(cfg.c -> 'fields') as f, jsonb_each(f -> 'weights') as w
    where f ? 'weights'
  ),
  ...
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
```

`item_vals` selects `t.item_id, t.key, t.period_agg, sum(t.e)` explicitly, so the extra
column needs no other change. With `missing` absent, `missing_zero` is false and the `where`
reduces to the old clause exactly.

### Step 2. Content migration: `supabase/migrations/20261129010000_add_receipt_tracker_workflow.sql`

Header summarizes D1 (category = which `*_usd` key; Rideshare precedent; agent-visibility
reason), D2 (monthly, `item_date_key`, Total via `missing: zero`), D3 (scan or chat), and the
dependencies on `20261120000000` and `20261129000000`.

```sql
insert into public.workflows (account_id, name, item_label)
select w.account_id, 'Receipt Tracker', 'receipt'
from public.workflows w
where w.name = 'Joe''s Auto Repair'
  and not exists (select 1 from public.workflows x where x.name = 'Receipt Tracker');

-- One stage, initial and terminal: a flat log. Every field optional (no next stage to gate;
-- "at least one amount" isn't expressible; a missing date falls back to created_at).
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
```

If D2 is declined, delete the `total` object; nothing else changes.

Workflow visibility on Home is assumed to follow account membership (Rideshare needed no extra
step); Step 7.1 verifies.

### Step 3. Dev check scripts and pre-push snapshots

**`scripts/report_series_dev_check.sql`** (skip if D2 declined):

- Append two reject entries to the reject array (add a comma after the current last entry):
  ```sql
  -- missing on a base field
  '{"period": "week", "fields": [{"key": "x", "missing": "zero", "item_agg": "sum", "period_agg": "avg"}]}',
  -- missing not "zero"
  '{"period": "week", "fields": [{"key": "x", "item_agg": "sum", "period_agg": "avg"}, {"key": "k", "missing": "null", "period_agg": "avg", "weights": {"x": 1}}]}'
  ```
- Line 126: `37` → **`39`** in both the condition and the message.
- Append one accept entry to block `1b`:
  ```sql
  -- missing: zero on a derived field
  '{"period": "week", "fields": [{"key": "x", "item_agg": "sum", "period_agg": "sum"}, {"key": "y", "item_agg": "sum", "period_agg": "sum"}, {"key": "t", "missing": "zero", "period_agg": "sum", "weights": {"x": 1, "y": 1}}]}'
  ```

**New `scripts/receipt_report_dev_check.sql`**, on `rideshare_report_dev_check.sql`'s
skeleton: one `do $$` block that always raises; a SETUP guard that the workflow and owner exist
and that no real Receipt Tracker item has a `date` in 2025-12 or 2026-01 or a `created_at`
before 2026-03-01; `set local role authenticated` as the owner before any `report_series` call;
items via `public.create_item`; `created_at` back-dated under `reset role`. Timezone
`America/Chicago` throughout.

1. **Category sums and Total** (`2026-01-01..2026-01-31`):
   - A `{"vendor": "Kroger", "date": "2026-01-05", "groceries_usd": 42.10}`
   - B (split) `{"vendor": "Target", "date": "2026-01-20", "groceries_usd": 10, "supplies_usd": 12.5}`
   - C (string amount) `{"vendor": "Diner", "date": "2026-01-21", "dining_usd": "$1,018.50"}`
   - D (vendor only) `{"vendor": "Unknown", "date": "2026-01-22"}`
   - Expect one row, `period_start = 2026-01-01`, `item_count = 4`; `field_values` groceries
     52.10, supplies 12.5, dining 1018.50, total 1083.10, no `gas_usd`/`other_usd` keys;
     `field_counts ->> 'total' = 3`. Compare with `is distinct from` (exact decimals).
   - If D2 was declined, drop the `total` assertions.
2. **Date bucketing:** E with `created_at = '2026-01-02 15:00-06'` and
   `{"date": "2025-12-31", "gas_usd": 40}`. Query `2025-12-01..2026-01-31`: two rows; December
   gas 40, total 40; January unchanged.
3. **Unparseable date falls back:** F with January `created_at` and
   `{"date": "Jan 3", "other_usd": 5}` lands in January; January total +5.

**Before Step 4, snapshot the three existing report workflows** (only needed if Step 1 runs):

```bash
cd /home/mmcbride/micah/claude/workflow-app
for wf in 'Nutrition Tracker' 'Rideshare Mileage' 'Rideshare Expenses'; do
  supabase db query --linked "select * from public.report_series((select id from public.workflows where name = '$wf'), '2026-10-01', '2026-11-30', 'America/Chicago')" \
    > "$SNAP/before_${wf// /_}.txt"
done
```

### Step 4. Push migrations and verify

```bash
cd /home/mmcbride/micah/claude/workflow-app
supabase migration list --linked
supabase db push --linked --dry-run
```

The dry run must list **exactly** `20261129000000_report_engine_derived_missing_zero.sql` and
`20261129010000_add_receipt_tracker_workflow.sql` (only the second if D2 declined). Anything
else: stop.

```bash
supabase db push --linked
supabase db query --linked -f scripts/report_series_dev_check.sql     # PASS
supabase db query --linked -f scripts/rideshare_report_dev_check.sql  # PASS
supabase db query --linked -f scripts/receipt_report_dev_check.sql    # PASS
for wf in 'Nutrition Tracker' 'Rideshare Mileage' 'Rideshare Expenses'; do
  supabase db query --linked "select * from public.report_series((select id from public.workflows where name = '$wf'), '2026-10-01', '2026-11-30', 'America/Chicago')" \
    > "$SNAP/after_${wf// /_}.txt"
  diff "$SNAP/before_${wf// /_}.txt" "$SNAP/after_${wf// /_}.txt" && echo "$wf identical"
done
```

All three must be identical. If not, stop and roll back the engine (§8).

### Step 5. Edge functions

**5a. New `supabase/functions/scan-receipt/index.ts`.** Copy
`supabase/functions/scan-odometer/index.ts`. Keep unchanged: `corsHeaders`; the OPTIONS/405/401
handling; the **shape** of a 400 response (status and `{error}` body) — the 400 *conditions*
grow by one (categories validation, below); the Anthropic call shape with
`MODEL = "claude-sonnet-5-5"`; the text-block join; 200/422/502 semantics. Replace the header
comment, `RequestBody`, the result type, the validator and the prompt.

```ts
// Single-purpose receipt extraction from a photo (2026-11-29, plans/receipt-tracker/). Same
// one-shot shape as scan-vin/scan-plate/scan-odometer: no chat history, photo never stored.
// Unlike scan-odometer (one number), a receipt yields four independent fields, and each one is
// validated and nulled independently -- a smudged date must not throw away a legible total.
// 422 only when nothing usable was read. The category list comes from the caller (the stage's
// *_usd checklist keys), so adding a category is a content migration, not an edit here.

type RequestBody = { image_base64: string; media_type: string; categories: string[] };
type ReceiptScan = {
  vendor: string | null;
  amount: number | null;        // grand total actually paid, incl. tax and any written tip
  currency: string | null;      // ISO 4217 if printed/inferable, else null
  date: string | null;          // YYYY-MM-DD
  category: string | null;      // one of body.categories, else null
  note: string;
};

const MAX_AMOUNT = 50_000;
const CATEGORY_RE = /^[a-z][a-z_]{0,30}$/;
```

**400 conditions:** missing `image_base64`/`media_type` (as today), **or** `categories` not a
non-empty array of at most 20 strings each matching `CATEGORY_RE`.

**`parseScan(raw, categories)`** → `ReceiptScan | null`:

- `JSON.parse` failure or non-object → null.
- `vendor`: string, trimmed, truncated to 100 chars; empty/non-string → null.
- `amount`: finite number, `0 < amount <= MAX_AMOUNT`, at most 2 decimals
  (`Math.abs(a*100 - Math.round(a*100)) < 1e-6`); else null.
- `currency`: string matching `/^[A-Z]{3}$/`, else null.
- `date`: matches `/^\d{4}-\d{2}-\d{2}$/`, survives a `Date.UTC` round-trip (rejects
  `2026-02-30`), year ≥ 2000, not after UTC today + 1 day; else null.
- `category`: a string in `categories`, else null.
- `note`: string else `""`, truncated to 300 chars.
- If `vendor`, `amount` and `date` are all null → return null → **422**.
- Bad fields are nulled, not rejected (deliberately unlike scan-plate's all-or-nothing).

**System prompt** (`max_tokens: 512`):

```
You are given a photo of a purchase receipt. Extract:
- vendor: the store/restaurant name as printed at the top (short, e.g. "Kroger", not the address).
- amount: the GRAND TOTAL actually paid -- after tax, discounts and any tip written or printed on
  the receipt. NOT the subtotal, NOT a line item, NOT "change due", NOT a "you saved" figure, NOT
  cash back. If a tip line is blank or illegible, use the total before tip and say so in note.
- currency: ISO code (e.g. "USD") if a symbol or code makes it clear, else null.
- date: the transaction date as YYYY-MM-DD. Receipts in the US print month first. If the year is
  two digits, assume 20xx. If no date is legible, null.
- category: the single best fit for the purchase as a whole, from exactly this list:
  ${categories.join(", ")}. Mostly-food store purchases are "groceries"; restaurants, cafes and
  takeout are "dining"; fuel stations "gas" (but a convenience-store snack-only receipt at a gas
  station is not gas). If nothing fits${categories.includes("other") ? ', use "other"' : ", use null"}.
Respond with ONLY a JSON object, no markdown:
{"vendor": <string|null>, "amount": <number|null>, "currency": <string|null>,
 "date": <string|null>, "category": <string|null>, "note": "<short>"}.
Use null for any field you cannot read with confidence -- never guess digits. In note, briefly
flag anything uncertain (faded total, handwritten tip, mixed purchase). Never include card
numbers, account/loyalty numbers or personal names in any field.
If the photo is not a receipt, respond with all fields null and note "not a receipt".
```

User text block: `"Extract the receipt details from this photo."`

**5b. `supabase/config.toml`**, after `[functions.scan-odometer]`:

```toml
# scan-receipt: same reasoning as scan-plate above.
[functions.scan-receipt]
verify_jwt = true
```

**5c. Check, deploy, smoke-test:**

```bash
cd /home/mmcbride/micah/claude/workflow-app
deno check supabase/functions/scan-receipt/index.ts
supabase functions deploy scan-receipt --project-ref utwyvtbzesswpoihmlic --use-api
supabase functions list --project-ref utwyvtbzesswpoihmlic     # ACTIVE, verify_jwt true
```

curl with a user JWT (as in earlier scan plans), photos from `$SNAP`, and
`"categories": ["groceries","dining","gas","supplies","other"]`:

- Grocery receipt → grand total (not subtotal), category `groceries`.
- Restaurant receipt → total including a written tip, or a note that the tip was blank.
- Non-receipt photo (e.g. a dashboard photo) → 422.
- No `categories` → 400; `categories: ["Bad Key"]` → 400.

**5d. `agent-loop`: open item's data + recategorize instruction (skip if D4 declined).**
Generic, optional-field change, same pattern as `client_local_date` in the Rideshare plan:

- `supabase/functions/agent-loop/index.ts`:
  - `RequestBody`: add `selected_item_data?: Record<string, unknown>;` with a comment (agent
    has no read tool; without the open item's current values it can't correct a scanned
    value relative to what's there, e.g. "category is dining" after a scan — 2026-11-29,
    plans/receipt-tracker/).
  - Pass it into `systemPrompt(...)` as a new trailing parameter. In `selectedContext`, when
    present and an object, append:
    `` ` Its current data is: ${json}.` `` where `json = JSON.stringify(data)`; if
    `json.length > 4000`, omit the sentence entirely (never truncate mid-JSON).
  - `update_data` description (line 167): append one sentence:
    `"When the user says a value belongs under a different field (e.g. an amount recorded under the wrong category key), set the new key AND null the old key in the same patch, so the value isn't counted twice."`
- `web/Services/WorkflowApiClient.cs` `SendAgentMessageAsync`: add
  `JsonObject? selectedItemData = null` as the last parameter; body
  `["selected_item_data"] = selectedItemData?.DeepClone()`.
- `web/Pages/WorkflowDetail.razor` chat send (~line 1535): pass
  `selectedItemData: _selectedItem?.Data` (use whatever the item model's data property/type
  actually is; deep-clone/convert to `JsonObject` if needed).
- Deploy: `supabase functions deploy agent-loop --project-ref utwyvtbzesswpoihmlic --use-api`.
  Order-independent with the web deploy: old clients omit the field; the old function ignores
  it.
- Regression: send one chat message on an existing mechanic job and one on a Nutrition meal;
  both behave as before (no reading back of data — the existing "Do not read back the data
  you just wrote" rule still applies).

### Step 6. Web changes

**6a. `web/Services/WorkflowApiClient.cs`:**

- Next to `OdometerScanResult`:
  ```csharp
  public record ReceiptScanResult(string? Vendor, double? Amount, string? Currency, string? Date, string? Category, string Note);
  ```
- `ScanReceiptAsync(string imageBase64, string mediaType, IReadOnlyList<string> categories)`
  → `ReceiptScanResult?`, modeled on `ScanOdometerAsync`: null on 422, throw on other non-2xx.
  Body adds `["categories"] = new JsonArray(categories.Select(c => (JsonNode?)c).ToArray())`.
  Read each field null-tolerantly (`json["vendor"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null`;
  `TryGetValue<double>` for amount).

**6b. Gating** in `WorkflowDetail.razor`: render the receipt block when
`_selectedStageId == _selectedItem.StageId`, the stage checklist contains `"vendor"`, and it has
at least one key ending `_usd`. Category names = those keys minus `_usd`, in checklist order.
Rideshare Expenses has `*_usd` but no `vendor`, so it's unaffected. Place after the odometer
block, before the `scheduled_at` block.

**6c. The block:**

```
[ Scan receipt ]                                      <- PhotoScanButton, InputId "receipt-photo-input"
hint: "Photograph the whole receipt, flat, including the total and date. Anything the scan
       misses or gets wrong -- tell the chat (e.g. "category is dining", "date was the 27th")."
(after a scan)   _receiptScanNote line (model note + "Couldn't read: date, category" list)
(if >1 category key filled)  "Split across: Groceries $10.00, Supplies $12.50"
```

(If D4 is declined, the hint's chat example becomes "\"$42.10 is dining, not other\"".)

`ErrorMessage="@_receiptScanError"`; state `_scanningReceipt`, `_receiptScanError`,
`_receiptScanNote`. "Split across" uses `ReadNumeric` per value so agent-written strings count.

**`OnReceiptPhotoSelected(InputFileChangeEventArgs e)`:**

1. Guard on `_scanningReceipt` or null `_selectedItem`. Set busy; clear error and note.
2. Compute category keys/names from the current stage (6b).
3. `base64 = await ReadPhotoAsJpegBase64Async(e.File)`;
   `result = await Api.ScanReceiptAsync(base64, "image/jpeg", names)`. Null →
   "Couldn't read that receipt -- try a flatter, better-lit photo, or tell the chat the
   details." and return.
4. Build the patch:
   - `vendor` if non-null; `date` if non-null.
   - Amount:
     - `Currency` non-null and not `"USD"` → don't write an amount; add "Receipt appears to be
       in {Currency} -- tell the chat the USD amount." to the note.
     - Else if `Amount` non-null: `cat = Category ?? ("other" if in names else null)`.
       - `cat` non-null → `patch[$"{cat}_usd"] = Amount` and **every other category key = null**.
         If `Category` was null, add "Category unclear -- filed under Other; tell the chat if it
         belongs elsewhere."
       - `cat` null → don't write the amount; add "Category unclear -- tell the chat the
         category."
   - Empty patch → show an error and return.
5. **Confirm only when the patch actually replaces amounts:** if the patch writes a category
   amount and the item currently has ≥1 non-null category key, call
   `JS.InvokeAsync<bool>("confirm", msg)` (precedent: `ClearChecklistAsync`), where `msg` names
   the real values, e.g. one key: "Replace Groceries $10.00 with Dining $42.10 from this scan?";
   several: "This receipt is split across Groceries $10.00, Supplies $12.50 -- replace all of it
   with Dining $42.10 from this scan?". Declined → write nothing, set the note to "Scan
   discarded.", return. (No confirm when the scan writes no amount, so a non-USD or
   no-category scan never shows a confirm that then does nothing.)
6. `Api.UpdateDataAsync(_selectedItem.Id, patch)`.
7. Audit note via `Api.AddNoteAsync(..., _selectedStageId)`, extracted fields only:
   `"Scanned receipt: {vendor ?? "?"}, ${amount:0.00 or "?"}, {date ?? "no date"}, {Category ?? "no category"}" + (note is empty ? "" : $" -- {note}")`.
8. `_receiptScanNote` = model note + "Couldn't read: …" (null fields among vendor, amount, date,
   category) + any step-4 messages.
9. Reload `_items` and `_selectedItem`, then `LoadNotes` (same tail as `OnVinPhotoSelected`).
10. Catch → `_receiptScanError = $"Scan failed: {ex.Message}"`; clear busy in `finally`.

`CultureInfo.InvariantCulture` for number formatting, as in the odometer code.

**6d. No other web changes:** `_usd` rendering, date-only display, `IsClosed`, report page
cards/note, same-day name disambiguation all work as is. `ParseReportConfig` already ignores
`missing`.

**6e. Build:** `dotnet build web/`, then a local UI pass. Push to `main` (deploys Pages) only
when the user asks to commit and push.

### Step 7. Live checks on a phone (dev site)

1. **Workflow appears** on Home; "+ New Receipt" creates an item in `Logged`.
2. **Scan, happy path** (grocery receipt): `Vendor: Kroger`, `$xx.xx Groceries`,
   `Date: <printed date>`; a "Scanned receipt: ..." note appears; no confirm shown.
3. **Re-scan** the same item with the restaurant receipt: confirm names old and new values;
   after accepting, only `dining_usd` is set, no "Split across". Re-scan again and **decline**:
   nothing changes.
4. **Chat-only receipt:** new receipt, "Shell, $38.20 gas, yesterday" → vendor, `gas_usd`,
   yesterday's date.
5. **Chat correction after a scan** (the D4 case): scan a receipt, then send "category is
   supplies". With Step 5d: amount moves to `supplies_usd`, old key gone, no "Split across".
   Also try it on a receipt entered by chat. **Record the outcome**; if the agent still leaves
   the old key, note it for a follow-up rather than patching ad hoc.
6. **Partial scan** (date covered): vendor and amount written, note says "Couldn't read: date";
   then "date was Nov 20" in chat.
7. **List:** two receipts logged today both show as "Logged 2026-11-29 HH:mm". Then set the date
   filter to a past day / tap Clear and confirm older receipts are reachable — and confirm with
   the user that the today-by-default behavior (§0) is acceptable for a receipt log.
8. **Report:** "This month" Total equals the sum of category cards, plus the note. A receipt
   dated last month shows in last month only.
9. **Regressions:** Nutrition, Rideshare Mileage, Rideshare Expenses reports unchanged (already
   byte-diffed; eyeball once); Rideshare Expenses shows no receipt scanner; Scan Plate/VIN/
   odometer still work; mechanic and Nutrition chat still work (Step 5d).

### Step 8. Milestone bookkeeping (when the user asks)

Add "Receipt Tracker workflow + scan-receipt + derived `missing: zero` + agent-loop sees open
item data" to `PROGRESS.md`'s dev-only list, pointing at `plans/receipt-tracker/final-plan.md`.
Commit `plans/receipt-tracker/` with the work. Never commit receipt photos.

---

## 6. Risks and edge cases

- **Engine regression (Step 1).** Verbatim copy, single `or` in `item_terms`, degrades exactly
  when `missing` is absent; three workflows byte-diffed; both existing checks re-run.
- **Agent recategorizes without nulling the old key** → double count in Total and two cards.
  Mitigated by Step 5d and visible via "Split across". Step 7.5 measures it.
- **Agent prompt change affects every workflow (Step 5d).** It's additive context and one
  sentence; regression-checked on mechanic and Nutrition chat. Item data is the user's own and
  already flows to Anthropic through chat tool calls; the 4000-char cap keeps token cost
  bounded.
- **Wrong total (subtotal, line item, cash back).** Prompt targets the grand total; value shown
  prominently and in the audit note. Accepted, like odometer misreads.
- **Two-digit year / day-month confusion.** US order stated; future dates nulled; a plausible
  wrong past date is accepted and fixable by chat.
- **Privacy.** Photo never stored; notes hold extracted fields only; prompt forbids card/
  loyalty/name data; test photos stay in the scratchpad.
- **Category rename/remove** orphans values; add keys instead.
- **`gas_usd` in both Receipt Tracker and Rideshare Expenses**: separate workflows/configs, no
  collision.

## 7. Rollback, in this order

1. **Web:** revert the commit(s), push to `main`.
2. **Functions:** `supabase functions delete scan-receipt --project-ref utwyvtbzesswpoihmlic`;
   remove its `config.toml` block. Revert the Step 5d `agent-loop` edit and redeploy (harmless
   to leave: old clients don't send the field).
3. **Content:** **ask the user first** if real receipts exist. Save
   `scripts/receipt_content_rollback.sql` modeled on the Rideshare rollback SQL in
   `plans/uber-mileage-tracker/final-plan.md` §8 step 3 (workflow set
   `name = 'Receipt Tracker'`, expected count 1). Then delete the migration file and run
   `supabase migration repair --status reverted 20261129010000 --linked`.
4. **Engine:** forward migration re-issuing the `20261120000000` versions of
   `report_fields_valid` and `report_series` verbatim; revert the Step 3 edits to
   `report_series_dev_check.sql` (count back to 37). Content rollback runs first so no config
   using `missing` outlives the validator that allows it.

## 8. Assumptions not verified

1. `claude-sonnet-5-5` distinguishes grand total from subtotal and reads faded thermal paper
   (Step 5c checks with real photos).
2. Home lists every workflow in the shared account (Step 7.1).
3. Receipts are USD with US date order (non-USD guarded; day-first not handled).
4. Personal spending, not business/tax (no tax note). If business, categories and note should
   change — ask the user.

## 9. Out of scope

- Prod. Nothing is ported.
- A stored `category` string or group-by-value engine support (Option B); category search.
- Line-item extraction / auto-splitting (splits are by chat).
- Vendor in list-row names (generic `ItemDisplayName` change).
- Storing receipt photos.
- An inline manual-entry form, unless the user asks.
- Changing the list's today-by-default date filter for flat logs (generic; ask the user).
- A Total card on Rideshare Expenses using `missing: zero` (trivial afterwards; separate change
  to a shipped workflow — ask the user).
- Budgets/goals, currency conversion, per-workflow period switcher.
- Extracting the four inline scan blocks into components (separate refactor).

---

## 10. Architect review: adjudication and verdict

### Verdict: **approved-with-changes**

The draft's design (D1/D2/D3), engine SQL and dev checks are sound; I re-checked the
`20261120000000` bodies, `search_items`, `agent-loop` and the chat call site. What changed from
the draft:

1. **Added D4 / Step 5d (not raised by either earlier stage):** `agent-loop` never sees
   `item.data` and has no read tool, so the draft's own advertised correction path ("tell the
   chat 'category is dining'") cannot work after a scan — the agent knows neither the amount
   nor the key holding it. Fix: send the open item's data (same optional-field pattern as
   `client_local_date`) plus the sanity-check's `update_data` sentence. Made a user decision
   because it touches every workflow's chat.
2. Re-scan confirm moved to **after** the scan, only when amounts are actually replaced, with
   real old/new values in the text (fixes sanity-check #5 and #6 together).
3. Step 0 precondition, the scan-receipt 400 wording, line citations, config.toml claim,
   section numbering, the `<scratchpad>` placeholder (now `$SNAP`), and the `search_items`
   assumption (now a stated limitation) all corrected.
4. Date-filter default surfaced to the user (§0) and given a live check (7.7).

### Plan-reviewer findings

| # | Finding | Decision |
|---|---|---|
| R1 | `item_terms` line citation wrong | **Valid.** §1 now cites 235–241 / 242–247 and the other CTE ranges. |
| R2 | config.toml "per scan function" overstated | **Valid.** §1 says scan-plate and scan-odometer only. |
| R3 | Section numbering skips 6–7 | **Valid.** Renumbered §6–§10; cross-references updated. |
| R4 | Step 0 git-status precondition ignores `plans/receipt-tracker/` | **Valid.** Named as expected-untracked and to be committed with the work. |
| R5 | "keep 400 handling unchanged" vs. new 400 condition | **Valid.** 5a now says the 400 response shape is unchanged and the conditions grow by one. |
| R6 | `<scratchpad>` placeholder in a runnable block | **Valid.** `SNAP` set once in Step 0; the after-snapshot diff loop is now written out too. |
| R7 | `search_items` key-matching assumption is false | **Valid** (verified, line 46–47). Moved from "assumption" to a stated D1 limitation for the user. |

### Sanity-check findings

| # | Finding | Decision |
|---|---|---|
| S1 | `search_items` matches values only | **Valid**; same as R7. |
| S2 | Compute Total as a period-level sum of category totals instead of touching `item_terms` | **Rejected; original stands.** The arithmetic is right for `sum` fields, but: (a) it doesn't actually lower blast radius — a new terminal stage still has to change the shared final `select`/`period_vals` path every workflow uses, so the byte-diff regression test is needed either way; (b) it needs a *new* config concept (a field computed from other fields' period totals, valid only for `period_agg: sum`) with its own validator rules and an undefined `field_counts` meaning, whereas `missing: zero` is a one-key extension of the existing derived-field contract with a natural count (receipts with any amount = 3 in check 1); (c) `missing = 0` is the path the Rideshare plan already named for exactly this total, so it fits the engine's planned evolution. The chosen change is a single `or` that provably reduces to the old clause when unused. |
| S3 | Add the `update_data` "null the old key" sentence now, not as a follow-up | **Valid, and extended.** Adopted in Step 5d — but on its own it's insufficient, because the agent can't see which key holds the amount (see D4). Both pieces ship together. Also benefits Rideshare Expenses. |
| S4 | Date filter defaults to today; untested | **Valid.** Flagged in §0, live check 7.7 extended. Not changed: it's a shared, recently user-chosen behavior; changing it is a separate generic decision. |
| S5 | Confirm text undersells a split | **Valid.** Confirm text names every value being replaced. |
| S6 | Confirm can be a no-op in non-USD/no-category branches | **Valid.** Confirm moved after the scan and shown only when an amount is actually written. Costs one scan call when the user declines; acceptable. |

### Architectural fit

- Fits the established patterns: content-only workflow migration on the Rideshare template;
  opt-in, per-field engine extension validated in `report_fields_valid` (same as `hidden`/
  `parse`); checklist-convention gating for a scan block; one-shot scan function; optional
  agent-loop request field mirroring `client_local_date`.
- `WorkflowDetail.razor` gains a fourth inline scan block (already ~1600 lines). Accepted per
  convention; extracting scan blocks into components is a worthwhile separate refactor.
- The scan prompt's category guidance mentions "groceries/dining/gas" by name while the list
  itself is caller-supplied. Harmless (an unlisted name is nulled by the validator), but if
  another workflow ever reuses `vendor` + `*_usd` with different categories, that guidance text
  should become conditional.

### Most worth flagging to the user before starting

1. D4: the chat agent can't currently see an item's data, so correcting a scanned receipt's
   category by chat needs the Step 5d change, which touches every workflow's chat (small,
   additive, regression-checked). Confirm, or accept the "state amount and category" fallback.
2. D1's confirmed limitation: no category search in the list, and the list defaults to today's
   receipts only (existing behavior).
