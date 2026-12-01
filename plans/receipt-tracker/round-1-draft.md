# Receipt Tracker: round-1 draft plan

Status: **round-1 draft (plan-writer)**, 2026-11-29. Dev only (`workflow-engine-test`, ref
`utwyvtbzesswpoihmlic`). Nothing here touches `/home/mmcbride/micah/claude/workflow-app-prod`.
Nothing has been executed.

---

## Before implementation: what the user needs to decide

The user prefers to see a proposal before coding when there's more than one plausible design.
Two decisions here qualify:

1. **D1: How "category" is stored (§2).** The recommendation is **one `*_usd` amount key per
   category** (`groceries_usd`, `dining_usd`, ...), the same as Rideshare Expenses. It is not
   a separate `amount` + `category` pair. Under this design, "category" means "which amount key
   is filled", so there's no stored `category` string. The UI still shows the category on every
   receipt ("$42.10 Groceries"), and one receipt can be split across categories. The rejected
   alternative needs an engine extension, and the chat agent wouldn't know the allowed values.
   The user should confirm that the literal "fields: vendor, amount, date, category" spec is
   satisfied by this shape.
2. **D2: A "Total spend" card needs one small, opt-in engine extension (Step 1).** The current
   engine can sum each category, but it can't produce a total across categories: a derived
   field is null on any item missing a component, and each receipt is missing most of them.
   The extension adds `"missing": "zero"` on a derived field, which the Rideshare plan already
   listed as "Phase 2 'missing = 0'". **This step can be cut.** If the user declines it, drop
   Step 1, the `total` field in Step 2, and the matching checks in Step 3. The report then has
   five category cards and no total, like Rideshare Expenses today.

Also flag to the user: **the manual entry path is chat, not an inline form (D3, §4).** The
scan pre-fills each field it reads. Anything it misses or gets wrong is fixed by telling the
chat, the same as Scan VIN and Scan Plate. This follows the 2026-11-20 decision of "no new
generic text-input widget". If "fillable by hand" means on-screen inputs, D3 changes and the UI
step gets bigger.

---

## 1. Codebase facts this plan relies on (verified 2026-11-29)

- **Rideshare Expenses** (`20261120010000_add_rideshare_workflows.sql`) is the flat-log
  precedent:
  - Workflow `item_label 'expense'`, created with `where not exists`, matched to the account via
    `'Joe''s Auto Repair'`.
  - One stage, `'logged'`, with `sequence_order 1` and `is_initial = is_terminal = true`. It's
    inserted with `on conflict (workflow_id, title) do nothing`.
  - Checklist: `date`, six `*_usd` category keys and `description`. **Every key is optional.**
  - `report_config`: `period: "month"`, `item_date_key: "date"`, a `note`, and one
    `item_agg: sum / period_agg: sum` field per category with `unit: "$"` and
    `unit_position: "prefix"`. No total card. The plan explains why: "a derived total is null
    whenever any category is missing."
  - So, as the task asks: **Rideshare Expenses has no category-like field. Category is encoded
    as which `*_usd` key holds the amount.**
- **Report engine, current state** (latest bodies are in
  `20261120000000_report_engine_signed_weights_timestamps_date_key.sql`):
  - Base fields are aggregated per item with `item_agg`, then per period with `period_agg`.
  - Derived fields use `weights` and get a value only for items with **every** component
    (`item_terms` CTE, lines ~163–168 of that migration).
  - `item_date_key` buckets an item by a `YYYY-MM-DD` (or ISO timestamp) value in its data,
    falling back to `created_at`'s local day.
  - Signed weights, `hidden` and `parse: "timestamp"` exist but aren't needed here.
  - **There is no group-by-value.** The engine can't sum one key grouped by another key's
    string value.
  - `private.jsonb_numeric` accepts numbers and numeric strings with `$`, commas and whitespace
    stripped.
- **`scripts/report_series_dev_check.sql`:** the reject loop ends at line 126 with
  `if v_rej <> 37`. The accept block (`1b`) follows it and currently has two entries.
- **`scripts/rideshare_report_dev_check.sql`** is the template for a per-workflow report
  check. It's a `do $$` block that always raises, with success as a message starting `PASS`.
  It switches to the owner as `authenticated` and creates items via `public.create_item`.
- **Web: `WorkflowDetail.razor` (1588 lines):**
  - Each scan block is gated on `_selectedStageId == _selectedItem.StageId` plus a checklist
    convention: `vin` at line 120, `protein_g` at line 137, a key ending `_odometer` at
    lines 161–163.
  - `PhotoScanButton` (`web/Shared/PhotoScanButton.razor`) takes `InputId`, `Label`, `Busy`,
    `OnFileSelected` and `ErrorMessage`.
  - `ReadPhotoAsJpegBase64Async(IBrowserFile)` is at line 1064 and resizes to 1600 px JPEG.
  - `ReadNumeric(JsonNode?)` is at line 1261. It mirrors `jsonb_numeric`.
  - `FieldUnitSuffixes` (line 893) already renders `_usd` as a `$` prefix with two decimals.
    `ChecklistLabel("groceries_usd")` gives "Groceries".
  - `FieldText` (line 642) already renders a bare `YYYY-MM-DD` on a date-ish key as
    "November 28, 2026".
  - `IsClosed` (line 703) never hides an item in an initial stage, so single-stage logs are
    always listed.
  - Non-meal-date workflows get Show/Hide closed plus a date filter **defaulting to today,
    applied to `created_at`** (lines 720, 742–751).
  - `ItemDisplayName` (line 795) gives non-job items "`<Stage> yyyy-MM-dd`", plus ` HH:mm` when
    there's a same-day sibling.
- **Web: `WorkflowApiClient.cs`:**
  - `ScanOdometerAsync` (line 431) is the client template. It returns null on 422 and throws
    on any other non-2xx status.
  - `ParseReportConfig` ignores unknown field keys, so a `"missing"` key on a derived field
    needs **no client change**.
- **Web: `WorkflowReport.razor`:** shows one card per non-hidden field for the focused period.
  `$` values are formatted N0/N2, and the basis line is `"total"` for `period_agg: sum`.
- **Edge functions:**
  - `scan-odometer/index.ts` (123 lines) is the closest template. It follows the
    one-shot pattern:
    - `npm:@anthropic-ai/sdk@0.32.1` with `MODEL = "claude-sonnet-5-5"`
    - CORS, plus 405/401/400 handling
    - 200, 422 (unreliable) or 502 (upstream) responses
    - the photo is never stored
  - `config.toml` has an explicit `verify_jwt = true` block per scan function (lines 397–406),
    with a reason.
- **`agent-loop`** already does what chat entry needs:
  - It already sends today's local date and tells the model to write `date` as `YYYY-MM-DD`
    (`dateLine`, ~line 271).
  - It already passes each stage's checklist to the model. So the `*_usd` category keys
    describe themselves to the agent with no prompt change.
  - Its `fetchStages` selects only
    `id,title,sequence_order,is_initial,is_terminal,checklist`. Nothing else about the workflow
    reaches the agent, and that matters for D1.
- **Latest migration:** `20261124000000_clear_notes.sql`. New files use `20261129…`.

---

## 2. Decision D1: data model, one amount key per category

**Chosen (Option A):** the checklist is
`vendor`, `date`, `groceries_usd`, `dining_usd`, `gas_usd`, `supplies_usd`, `other_usd`.

- A receipt normally fills `vendor`, `date` and one category key.
- A split receipt, such as a Target run with groceries and supplies, fills two keys. Neither
  the engine nor the UI needs anything new to support it.

**Rejected (Option B): an `amount_usd` + `category` string pair, plus an engine extension.**
The extension would be a "filtered base field",
`{"key": "groceries", "source": "amount_usd", "where": {"key": "category", "equals": "groceries"}}`.
Option B is cleaner in two ways: recategorizing changes one string, and a Total card comes free
from summing `amount_usd`. It was rejected for three reasons:

1. **The chat agent can't see the allowed category values.**
   - It sees only stage checklists (`fetchStages`), so it would write `"grocery"`, `"food"` or
     `"Groceries "` as it saw fit.
   - Any value that matches no configured `equals` silently drops out of every category card.
   - Fixing this needs a new generic "field options" concept: a schema column, a change to the
     `agent-loop` fetch and prompt, and probably UI.
   - Under Option A, the category set **is** the checklist, which both the agent and the
     checklist UI already read.
2. **It's a bigger engine change.**
   - It needs a new `source`/`where` contract in `report_fields_valid`.
   - It needs `raw_segments` changes, including a rule for which data row the `where` key is
     read from on cleared-snapshot segments.
   - Option A plus D2 touches only the derived-term filter.
3. **Precedent.** Rideshare Expenses already works this way, and a split receipt is natural
   under Option A but awkward under B.

**Costs of Option A, accepted:**

- **Recategorizing by chat** ("that was dining, not groceries") needs the agent to null
  `groceries_usd` and set `dining_usd`. `update_data`'s null-deletes semantics support that,
  but the agent can forget the null, which double-counts the receipt. Mitigation: the receipt
  block shows a visible "Split across: ..." line whenever more than one category key is
  filled (Step 6c), so an accidental double shows on screen. Rideshare Expenses has the same
  exposure today.
- **There's no stored `category` string to filter or search on.** Search (`search_items`)
  already matches data keys and values, so "groceries" still finds receipts, assuming it
  matches keys. I haven't verified that; it's not load-bearing.

**Default categories:** `groceries`, `dining`, `gas`, `supplies`, `other`. That's the task's
suggested set. It's deliberately short, because each category costs a checklist row and a
report card. Adding one later takes a content-only migration: append `<name>_usd` to the
stage's `checklist`/`optional_checklist`, then add a field and a `total` weight in
`report_config`. The scan function reads the category list from the request (§5), so the
scan needs no edit.

**All checklist keys are optional,** the same as Rideshare Expenses:

- There's no next stage, so "required" would only add a cosmetic `*`.
- `IsClosed` ignores initial stages, so required keys wouldn't affect the list either.
- A star on all five amount keys would be wrong ("at least one" isn't expressible).

**No `description` field.** The spec names four fields. Free text belongs in notes, and the
"Save as note" checkbox already exists.

**Workflow naming:**

- Name `'Receipt Tracker'`, `item_label 'receipt'`, stage title `'logged'`.
- The list reads "+ New Receipt", and rows read "Logged 2026-11-29" or "Logged 2026-11-29 14:05".
- Showing the vendor in the row name would need a generic `ItemDisplayName` change. That's out
  of scope (§10).

---

## 3. Decision D2: report shape

- **Period: `month`.** Spending is budgeted and reviewed monthly, and it matches Rideshare
  Expenses. A week of receipts is too sparse to read per category. The engine allows one period
  per workflow. The stepper pages month by month, and a per-workflow period switcher is out of
  scope (it's already a Rideshare Phase 2 item).
- **`item_date_key: "date"`.** A receipt from the 30th that's scanned on the 2nd must land in the
  month it was spent. The receipt's printed date is exactly this key. No date means the item
  falls back to `created_at`. **This is the only existing extension Receipt Tracker uses.**
  Signed weights, `hidden` and `parse: "timestamp"` aren't needed.
- **Cards, in order:** Total, then Groceries, Dining, Gas, Supplies and Other. Each is
  `item_agg: sum`, `period_agg: sum`, `$` prefix. The basis line reads "total".
- **Total** is a derived field: `weights` of 1 on each category key, plus the new
  `"missing": "zero"` (Step 1). Without the flag it would be null on every single-category
  receipt.
- **`note`:** "Totals by the date printed on each receipt (or the day it was logged, if no
  date was read). A receipt split across categories counts toward each of them, once."

Rejected:

- **Weekly period.** It's too sparse per category, as above.
- **Storing a `total_usd` alongside the category key.** That's two sources of truth, and the
  rideshare plan rejected the same thing for miles.
- **Computing the total client-side in `WorkflowReport.razor`.** That's per-workflow logic in
  the generic page.

---

## 4. Decision D3: entry flow, with scan and chat as either/or

The flow matches Scan VIN and Scan Plate:

- **[Scan receipt]** fills whatever it can read (vendor, amount into a category key, date).
  It names whatever it couldn't read.
- **Chat** fills or corrects any field independently: "Kroger, $42.10 groceries yesterday", or
  "date was the 27th".
- Neither path gates the other. A receipt can be entered entirely by chat, entirely by scan, or
  by any mix.

Rejected: an inline four-input form (vendor/amount/category/date) inside the receipt block. It
would be the first generic-ish text-entry form, contrary to the 2026-11-20 "no new generic
text-input widget" decision. Chat already covers this, including dates via the agent's
`dateLine`. **This rejection needs the user's confirmation** (see the top of this plan). If the
user wants the form, add it inside the Step 6c block: four inputs and a Save that builds the
same patch as the scan path.

**Re-scan semantics: replace, not add.** This is the opposite of Scan Plate, which is additive
by design for multi-shot meals. A receipt has one total, so adding a second scan would double
it. A scan's patch sets the chosen category key and **nulls every other category key**. If any
category key already has a value, the client first asks for a native `confirm()`: "Replace this
receipt's amount with the scan?". Clear All and its confirm already exist for the
wipe-everything case.

---

## 5. Implementation steps

### Step 0. Preconditions

- `git status` should be clean apart from the intentionally untracked
  `plans/diet-workflow/test-plate.jpg`.
- `supabase migration list --linked` must show every local migration through `20261124000000`
  as applied remotely. **Stop and ask** if it doesn't.
- Ask the user for two or three real receipt photos for the Step 5c smoke test: one grocery
  receipt, one restaurant receipt with a tip line, and ideally one faded or crumpled.
  **Keep them untracked and outside `plans/` if possible.** This is a public repo, and receipts
  carry card last-4 digits, store addresses and sometimes names. Put them in the session
  scratchpad, not the repo.

### Step 1. Engine migration (cut this step if D2 is declined): `supabase/migrations/20261129000000_report_engine_derived_missing_zero.sql`

The header comment says:

- what `"missing": "zero"` does: a derived field's item value is the weighted sum of whichever
  components it has, and an item with **none** of them still has no value
- why it exists: summing mutually exclusive category amounts (the Receipt Tracker Total, and
  Rideshare's deferred expense Total)
- that it's opt-in, so Nutrition's A.4(a) "missing macro is unknown, not 0" rule is untouched
- that existing configs (Nutrition, Rideshare Mileage, Rideshare Expenses) must return
  byte-identical output (Step 4)
- that, like before, `create or replace` of `report_fields_valid` doesn't re-check existing
  rows. That's fine because no row uses the new key.

**1a. `private.report_fields_valid`:** `create or replace`, same signature. **Copy the body
verbatim from `20261120000000`** and add one arm directly after the `parse` arm, before
`when f ? 'weights'`:

```sql
               -- NEW: missing, if present, is "zero" and only on a derived field
               when f ? 'missing' and (not (f ? 'weights') or coalesce(f ->> 'missing', '') <> 'zero') then false
```

**1b. `public.report_series`:** `create or replace` with the same signature and return type,
still `language sql stable security invoker set search_path = ''`. **Copy the
`20261120000000` body verbatim**, except for these three CTEs:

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

`item_vals` already groups `item_terms` by `(item_id, key, period_agg)`. Because `missing_zero`
is a new column on `item_terms`, `item_vals`' `select t.item_id, t.key, t.period_agg, sum(t.e)`
still compiles unchanged: it doesn't select `missing_zero`.

**Why not the CHECK?** `missing` is per-field, so it belongs in `report_fields_valid`, the same
place as `hidden` and `parse`. There's no constraint drop and re-add, so there's no window
where existing rows get re-validated.

### Step 2. Content migration: `supabase/migrations/20261129010000_add_receipt_tracker_workflow.sql`

The header summarizes D1 (category = which `*_usd` key, Rideshare precedent, the agent-visibility
reason), D2 (monthly, `item_date_key`, Total via `missing: zero`) and D3 (scan or chat). It
notes the dependency on `20261120000000` (`item_date_key`) and `20261129000000` (`missing`).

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

If D2 is declined, delete the `total` object, and nothing else changes.

**Workflow visibility:** how the Home page lists workflows wasn't checked. Rideshare's two
workflows appeared with no extra step, so this plan assumes membership through the shared
account is enough. Step 7 verifies it.

### Step 3. Dev check scripts

**`scripts/report_series_dev_check.sql`** (edit; skip this if D2 is declined):

- Append two reject entries to the reject array:
  ```sql
  -- missing on a base field
  '{"period": "week", "fields": [{"key": "x", "missing": "zero", "item_agg": "sum", "period_agg": "avg"}]}',
  -- missing not "zero"
  '{"period": "week", "fields": [{"key": "x", "item_agg": "sum", "period_agg": "avg"}, {"key": "k", "missing": "null", "period_agg": "avg", "weights": {"x": 1}}]}'
  ```
- Change line 126's `37` to **`39`**, in both the condition and the message.
- Append one accept entry to block `1b`:
  ```sql
  -- missing: zero on a derived field
  '{"period": "week", "fields": [{"key": "x", "item_agg": "sum", "period_agg": "sum"}, {"key": "y", "item_agg": "sum", "period_agg": "sum"}, {"key": "t", "missing": "zero", "period_agg": "sum", "weights": {"x": 1, "y": 1}}]}'
  ```

**New `scripts/receipt_report_dev_check.sql`.** Copy `rideshare_report_dev_check.sql`'s
skeleton:

- one `do $$` block that always raises
- a SETUP guard that the workflow and owner exist and that **no real Receipt Tracker items
  carry a `date` in 2025-12 or 2026-01, or a `created_at` before 2026-03-01**
- `set local role authenticated` as the owner before any `report_series` call
- items created via `public.create_item`
- `created_at` back-dated under `reset role` where needed

All cases query with `America/Chicago`.

1. **Category sums and Total** (month `2026-01-01..2026-01-31`):
   - A: `{"vendor": "Kroger", "date": "2026-01-05", "groceries_usd": 42.10}`
   - B, a split receipt: `{"vendor": "Target", "date": "2026-01-20", "groceries_usd": 10, "supplies_usd": 12.5}`
   - C, a dining receipt with a string amount: `{"vendor": "Diner", "date": "2026-01-21", "dining_usd": "$1,018.50"}`
   - D, vendor only: `{"vendor": "Unknown", "date": "2026-01-22"}`
   - Expect one row with `period_start = 2026-01-01` and `item_count = 4`.
   - Expect `field_values`: groceries 52.10, supplies 12.5, dining 1018.50, total 1083.10, and
     no `gas_usd`/`other_usd` keys.
   - Expect `field_counts ->> 'total' = 3`. D has no components, so it has no total.
   - Compare with `is distinct from`. All values are exact decimals, so no tolerance is
     needed.
2. **Date bucketing:** E has `created_at = '2026-01-02 15:00-06'` and
   `{"date": "2025-12-31", "gas_usd": 40}`.
   - Querying `2025-12-01..2026-01-31` gives two rows. December has gas 40 and total 40.
   - January is unchanged from case 1.
3. **Unparseable date falls back:** F has `created_at` in January and `{"date": "Jan 3", "other_usd": 5}`.
   It lands in January, and January's total rises by 5.
4. **Regression:** the edited `report_series_dev_check.sql` and
   `rideshare_report_dev_check.sql` both still pass.

**Before Step 4**, snapshot the real outputs to the implementing session's scratchpad. The
`report_series` body changes, so all three existing report workflows need a snapshot.

```bash
for wf in 'Nutrition Tracker' 'Rideshare Mileage' 'Rideshare Expenses'; do
  supabase db query --linked "select * from public.report_series((select id from public.workflows where name = '$wf'), '2026-10-01', '2026-11-30', 'America/Chicago')" \
    > "<scratchpad>/before_${wf// /_}.txt"
done
```

### Step 4. Push migrations and verify

```bash
cd /home/mmcbride/micah/claude/workflow-app
supabase migration list --linked
supabase db push --linked --dry-run
```

The dry run must list **exactly** `20261129000000_report_engine_derived_missing_zero.sql` and
`20261129010000_add_receipt_tracker_workflow.sql` (or only the second if D2 is declined). If
it lists anything else, stop.

```bash
supabase db push --linked
supabase db query --linked -f scripts/report_series_dev_check.sql     # PASS
supabase db query --linked -f scripts/rideshare_report_dev_check.sql  # PASS
supabase db query --linked -f scripts/receipt_report_dev_check.sql    # PASS
# re-run the three snapshots to after_*.txt; diff each pair -- must be identical
```

### Step 5. Edge function: `supabase/functions/scan-receipt/index.ts`

**Copy `supabase/functions/scan-odometer/index.ts`** and keep these parts unchanged:

- `corsHeaders`
- OPTIONS/405/401/400 handling
- the Anthropic call shape with `MODEL = "claude-sonnet-5-5"`
- the text-block join
- the 200/422/502 semantics

Replace the header comment, `RequestBody`, the result type, the validator and the prompt.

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

**Request validation** (400): `categories` must be a non-empty array of at most 20 strings,
each matching `CATEGORY_RE`.

**`parseScan(raw, categories)`** returns `ReceiptScan | null`:

- `JSON.parse` failure, or a non-object result, returns null.
- **`vendor`:** a string, trimmed and truncated to 100 chars. Empty or non-string becomes null.
- **`amount`:** a finite number with `0 < amount <= MAX_AMOUNT` and at most 2 decimals
  (`Math.abs(a*100 - Math.round(a*100)) < 1e-6`). Anything else becomes null.
- **`currency`:** a string matching `/^[A-Z]{3}$/`, else null.
- **`date`:**
  - It must match `/^\d{4}-\d{2}-\d{2}$/` and survive a `Date.UTC` round-trip, so `2026-02-30`
    is rejected.
  - The year must be at least 2000.
  - It can't be after **UTC today + 1 day**. The function doesn't know the client's
    timezone, and a future date is almost certainly a misread of a two-digit year.
  - Anything else becomes null.
- **`category`:** a string that's in `categories`, else null.
- **`note`:** a string, else `""`, truncated to 300 chars.
- If `vendor`, `amount` and `date` are all null, return null, which gives a **422**.
- Bad fields are nulled, not rejected. This is the deliberate difference from scan-plate's
  all-or-nothing validator.

**System prompt** (`max_tokens: 512`), built with the request's category list:

```
You are given a photo of a purchase receipt. Extract:
- vendor: the store/restaurant name as printed at the top (short, e.g. "Kroger", not the address).
- amount: the GRAND TOTAL actually paid -- after tax, discounts and any tip written or printed on
  the receipt. NOT the subtotal, NOT a line item, NOT "change due", NOT a "you saved" figure. If a
  tip line is blank or illegible, use the total before tip and say so in note.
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

**5b. `supabase/config.toml`:** add after `[functions.scan-odometer]`:

```toml
# scan-receipt: same reasoning as scan-plate above.
[functions.scan-receipt]
verify_jwt = true
```

**5c. Check, deploy and smoke-test:**

```bash
deno check supabase/functions/scan-receipt/index.ts
supabase functions deploy scan-receipt --project-ref utwyvtbzesswpoihmlic --use-api
supabase functions list --project-ref utwyvtbzesswpoihmlic     # ACTIVE, verify_jwt true
```

Smoke test with curl, using a user JWT, as in the earlier scan plans, and with
`"categories": ["groceries","dining","gas","supplies","other"]`:

- The grocery receipt should give the grand total, not the subtotal, with category `groceries`.
- The restaurant receipt should give a total that includes a written tip, or a note saying the
  tip was blank.
- A non-receipt photo, such as the dashboard photo, should give 422.
- A request with no `categories` should give 400. So should one with `categories: ["Bad Key"]`.

**`agent-loop`: no change.** Chat entry already works through the existing checklist-in-prompt
and `dateLine`.

### Step 6. Web changes

**6a. `web/Services/WorkflowApiClient.cs`:**

- Add next to `OdometerScanResult`:
  ```csharp
  public record ReceiptScanResult(string? Vendor, double? Amount, string? Currency, string? Date, string? Category, string Note);
  ```
- Add `ScanReceiptAsync(string imageBase64, string mediaType, IReadOnlyList<string> categories)`
  returning `ReceiptScanResult?`.
  - Model it on `ScanOdometerAsync` (line 431): null on 422, throws on any other non-2xx.
  - The body adds `["categories"] = new JsonArray(categories.Select(c => (JsonNode?)c).ToArray())`.
  - Read each field null-tolerantly. For example, Vendor is
    `json["vendor"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null`, and Amount
    uses `TryGetValue<double>`.

No change to `ParseReportConfig`: it already ignores `missing`.

**6b. `WorkflowDetail.razor`, gating convention.** The receipt block renders when:

- `_selectedStageId == _selectedItem.StageId`, and
- the stage checklist contains `"vendor"`, and
- the checklist has at least one key ending `_usd`.

The category list is those `_usd` keys with the suffix stripped, in checklist order.

This is a checklist convention, the same kind as `vin`, `protein_g` and `*_odometer`, so any
future workflow with `vendor` plus `*_usd` keys gets the scanner. Rideshare Expenses has
`*_usd` keys but no `vendor`, so its UI is unchanged. Place the block after the odometer block,
before the `scheduled_at` block.

**6c. The block:**

```
[ Scan receipt ]                                      <- PhotoScanButton, InputId "receipt-photo-input"
hint: "Photograph the whole receipt, flat, including the total and date. Anything the scan
       misses or gets wrong -- tell the chat (e.g. "category is dining", "date was the 27th")."
(after a scan)   _receiptScanNote line (model note + "Couldn't read: date, category" list)
(if >1 category key filled)  "Split across: Groceries $10.00, Supplies $12.50"
```

- `ErrorMessage="@_receiptScanError"`
- State: `_scanningReceipt`, `_receiptScanError`, `_receiptScanNote`

The "Split across" line uses `ReadNumeric` for each value, so agent-written strings still
count.

**`OnReceiptPhotoSelected(InputFileChangeEventArgs e)`:**

1. Guard on `_scanningReceipt` or a null `_selectedItem`. Set busy and clear the error and note.
2. Work out the category keys and names from the current stage (6b).
3. If any category key already has a non-null value, call
   `JS.InvokeAsync<bool>("confirm", "Replace this receipt's amount with the scan?")`. Return if
   the user declines. The precedent for this is `ClearChecklistAsync`.
4. `base64 = await ReadPhotoAsJpegBase64Async(e.File)`, then
   `result = await Api.ScanReceiptAsync(base64, "image/jpeg", names)`.
   - If the result is null, show "Couldn't read that receipt -- try a flatter, better-lit photo,
     or tell the chat the details." and return.
5. Build the patch:
   - `vendor` if non-null.
   - `date` if non-null.
   - **Amount:**
     - If `Currency` is non-null and not `"USD"`, don't write the amount, and add "Receipt
       appears to be in {Currency} -- tell the chat the USD amount." to the note line.
       That's the same idea as the odometer's km rejection.
     - Otherwise, if `Amount` is non-null, pick `cat = Category ?? ("other" if in names else
       null)`.
       - If `cat` is non-null, set `patch[$"{cat}_usd"] = Amount` and set **every other
         category key to `null`**. That's replace semantics, §4.
       - If `Category` was null, add "Category unclear -- filed under Other; tell the chat if
         it belongs elsewhere."
       - If `cat` is null (there's no "other" key), don't write the amount, and add "Category
         unclear -- tell the chat the category."
   - If the patch is empty, show an error and return. The function's 422 rule makes this
     unlikely.
6. Call `Api.UpdateDataAsync(_selectedItem.Id, patch)`.
7. Write an audit note through `Api.AddNoteAsync(..., _selectedStageId)`. The note contains
   only extracted fields, never raw receipt text:
   `"Scanned receipt: {vendor ?? "?"}, ${amount:0.00 or "?"}, {date ?? "no date"}, {Category ?? "no category"}" + (note is empty ? "" : $" -- {note}")`.
8. Set `_receiptScanNote` to the model note, plus a "Couldn't read: …" list of the null fields
   among vendor, amount, date and category, plus any messages from step 5.
9. Reload `_items` and `_selectedItem`, then call `LoadNotes`. That's the same tail as
   `OnVinPhotoSelected`.
10. Catch exceptions into `_receiptScanError = $"Scan failed: {ex.Message}"`, and clear busy
    in `finally`.

Number formatting uses `CultureInfo.InvariantCulture`, as in the odometer code.

**6d. No other web changes:**

- `_usd` prefix rendering works as is, giving `☑ $42.10 Groceries`.
- Date-only display works as is, giving `Date: November 28, 2026`.
- `IsClosed` already treats an initial stage as never closed.
- The report page already renders the cards and the note.
- Same-day name disambiguation already exists.

**6e. Build:** run `dotnet build web/`, then a local UI pass. Push to `main` (which deploys
Pages) only when the user asks to commit and push.

### Step 7. Live checks on a phone (dev site)

1. **Workflow appears** on Home. "+ New Receipt" creates an item and drops into `Logged`.
2. **Scan, happy path.** Scan a grocery receipt. The checklist shows `Vendor: Kroger`,
   `$xx.xx Groceries` and `Date: <printed date>`. A "Scanned receipt: ..." note appears.
3. **Re-scan** the same item with the restaurant receipt. The confirm appears. After
   accepting, `groceries_usd` is gone and `dining_usd` is set: one category only, with no
   "Split across" line.
4. **Chat-only receipt.** Create a new receipt and send "Shell, $38.20 gas, yesterday". Vendor,
   `gas_usd` and yesterday's date are written.
5. **Chat correction.** Send "that should be supplies, not gas". Check whether the agent nulls
   `gas_usd`. If it doesn't, the "Split across" line exposes it. **Record the outcome.** If the
   agent reliably fails here, that's an input to revisiting D1 or adding a prompt hint (§8).
6. **Partial scan.** Scan a receipt with the date torn off or covered. Vendor and amount are
   written, and the note line says "Couldn't read: date". Then send "date was Nov 20" in chat.
7. **List.** Two receipts logged today both show, named "Logged 2026-11-29 HH:mm". The
   date filter defaults to today by `created_at`, so a back-dated receipt still lists under
   today.
8. **Report.** "This month" shows Total equal to the sum of the category cards, plus the
   note. A receipt dated last month (by scan or chat) shows in last month and not this month.
9. **Regressions:**
   - The Nutrition, Rideshare Mileage and Rideshare Expenses reports are unchanged. They're
     already byte-diffed in Step 4. Eyeball them once.
   - Rideshare Expenses shows no receipt scanner.
   - Scan Plate, Scan VIN and Scan odometer still work.

### Step 8. Milestone bookkeeping (when the user asks)

Add "Receipt Tracker workflow + scan-receipt + derived `missing: zero`" to `PROGRESS.md`'s
dev-only list. Point it at `plans/receipt-tracker/final-plan.md`.

---

## 8. Risks and edge cases

- **Engine regression.** Mitigations:
  - The CTEs are copied verbatim, and the `item_terms` change is a single `or`.
  - Three existing report workflows are byte-diffed before and after.
  - Both existing check scripts are re-run.
  - With `missing` absent, `missing_zero` is false and the `where` clause reduces to the old
    one exactly.
- **The agent recategorizes without nulling the old key** (D1 cost). The receipt is then
  double-counted in Total and in both cards. It's visible via "Split across". If Step 7.5
  shows it happening, one fix is a generic sentence in `update_data`'s tool description:
  "when moving a value from one `*_usd` key to another, null the old key". That's a follow-up,
  not in this plan.
- **Wrong total (subtotal or line item) read as amount.** The prompt targets the grand total,
  and the note flags doubt. The value is shown prominently on the checklist and in the audit
  note. Accepted, the same way odometer misreads are.
- **Two-digit-year or day/month confusion.** The prompt states the US month-first order. The
  validator nulls future dates. A plausible wrong past date such as 03/04 vs 04/03 is
  accepted. It's visible on the checklist and fixable by chat.
- **A grand total that includes a cash-back line.** Some grocery receipts fold cash back into
  the "total tendered". The prompt says "total paid for the purchase". Accepted as a known
  misread class.
- **Privacy.** The photo is never stored, the same as the other scans. Notes hold only
  extracted fields. The prompt forbids card, loyalty and personal-name data. Test photos stay
  out of the public repo (Step 0).
- **Category set drift.** Adding a category is content-only (§2). Renaming or removing one
  orphans existing values under the old key, which then drop out of the report. Don't rename;
  add a new key instead.
- **`gas_usd` exists in both Receipt Tracker and Rideshare Expenses.** They're separate
  workflows with separate configs, so nothing collides. Some double-logging could happen if
  the user is also a rideshare driver. That's out of scope.

**Rollback, in this order:**

1. **Web:** revert the commit(s) and push to `main`.
2. **Function:** run
   `supabase functions delete scan-receipt --project-ref utwyvtbzesswpoihmlic` and remove the
   `config.toml` block.
3. **Content:**
   - **Ask the user first** if real receipts exist.
   - Save a `scripts/receipt_content_rollback.sql` modeled exactly on the Rideshare rollback
     SQL in `plans/uber-mileage-tracker/final-plan.md` §8 step 3, with the workflow set being
     `name = 'Receipt Tracker'` and an expected count of 1.
   - Then delete the migration file and run
     `supabase migration repair --status reverted 20261129010000 --linked`.
4. **Engine:**
   - Write a forward migration that re-issues the `20261120000000` versions of
     `report_fields_valid` and `report_series` verbatim.
   - Remove the Step 3 edits from `report_series_dev_check.sql`, including setting the count
     back to 37.
   - Any config still using `missing` would then fail validation on its next update, but
     existing rows aren't re-checked. Content rollback (step 3) runs first for that reason.

---

## 9. Assumptions not verified

1. **`claude-sonnet-5-5` reliably tells the grand total from the subtotal** and reads
   faded thermal-paper receipts. Step 5c checks this with real photos.
2. **Home lists every workflow in the shared account**, so no grant or visibility step is
   needed for a new workflow. Rideshare needed none.
3. **The user's receipts are USD and US-format dates.** The currency guard handles non-USD;
   day-first dates aren't handled.
4. **`search_items` matches data keys** (so "groceries" finds `groceries_usd` receipts). It
   isn't load-bearing.
5. **Personal spending, not business/tax.** No tax note is in the report config, unlike
   Rideshare. If these are business receipts, the categories and note should change, and
   that's a question for the user.

---

## 10. Out of scope

- **Prod.** Nothing is ported.
- **A stored `category` string, or group-by-value in the engine** (Option B, §2).
- **Line-item extraction and auto-splitting** a receipt across categories. Splits are by chat.
- **Showing the vendor in list-row names.** That needs a generic `ItemDisplayName` change.
  It's a reasonable follow-up, since rows all read "Logged <date>".
- **Storing receipt photos as evidence.** Same deferral as the odometer photos.
- **An inline manual-entry form** (D3), unless the user asks for it.
- **Adding a Total card to Rideshare Expenses** with the new `missing: zero`. It's trivial
  afterwards, but it's a separate content change to a shipped workflow. Ask the user.
- **Budgets/goals, multi-currency conversion, a per-workflow period switcher, and an
  `agent-loop` prompt change** (only if Step 7.5 shows it's needed).
- **Extracting scan blocks into components.** WorkflowDetail.razor keeps growing. A fourth
  inline block follows the convention, and a refactor of all four is a separate task.
