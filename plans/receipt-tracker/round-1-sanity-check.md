# Receipt Tracker round-1 draft: sanity check

Scope: independent technical review of `plans/receipt-tracker/round-1-draft.md` against the
actual codebase (migrations, `WorkflowDetail.razor`, `WorkflowApiClient.cs`,
`WorkflowReport.razor`, `scan-odometer`/`scan-plate`, `agent-loop`, `search_items`,
`update_data`, the Rideshare Expenses migration it's modeled on, and the generic-report-feature
and uber-mileage-tracker final plans it extends). I did not read the parallel review-notes
file. Overall verdict at the bottom.

I re-derived the SQL by hand against the actual `20261120000000` and `20261120010000`
migration bodies (not just the draft's description of them) and traced the Blazor code paths
(`IsClosed`, `FieldText`, `FieldUnitSuffixes`, date-filter defaults, `ParseReportConfig`,
`ScanOdometerAsync`) line-by-line. The draft's "codebase facts" section (§1) is accurate
everywhere I checked it, including the subtle ones (`IsClosed`'s `IsInitial: false` guard,
`ParseReportConfig` silently ignoring unknown keys, `update_data`'s null-deletes-the-key
semantics). That's a meaningfully higher bar than most draft plans clear, and it means the
findings below are mostly about design tradeoffs and one factual correction, not "the plan
misread the code."

---

## Must address before implementation

None. I found nothing that should block implementation as a correctness/safety blocker. The
two items below ("worth considering") are real but neither threatens data integrity or breaks
anything if deferred exactly as the draft proposes.

## Worth considering

### 1. (Critique — factual correction) The draft's own "not load-bearing" assumption about `search_items` is verifiably false, in the direction that matters

§2 and §9.4 say: "`search_items` already matches data keys and values, so 'groceries' still
finds receipts, assuming it matches keys. I haven't verified that; it's not load-bearing." and
later list it as Assumption 4: "**`search_items` matches data keys**... It isn't load-bearing."

I read the actual function (`supabase/migrations/20261108030000_add_search_items.sql`):

```sql
or exists (
  select 1
  from jsonb_each_text(n.data) as kv(key, value)
  where kv.value ilike '%' || p_query || '%'
)
```

It matches **values only** (`kv.value`), never `kv.key`. So typing "groceries" into the Jobs
list search box will **not** find a receipt whose only trace of being a grocery purchase is
the key name `groceries_usd` — the value there is just a number like `42.10`, and "groceries"
won't substring-match `"42.1"`. It would only hit if the word happened to appear in `vendor`,
`note`, or the stage title.

This doesn't change the D1 decision (Option A is still the right call for the reasons given —
see my independent take below), but it sharpens a real cost of it that the draft
under-weighted as "probably fine, unverified." Concretely: there is currently **no way at all**
to pull up "all my dining receipts" except the report page's aggregate totals (which show a
number, not a list) or scrolling the full item list by eye. Worth stating to the user as an
explicit, now-confirmed limitation of Option A rather than an open question, since it may
affect whether they're happy with "category = which key is filled" once they actually try to
find a receipt later.

### 2. (Alternative) The Total card's engine change is more invasive than the problem requires

Step 1 adds `"missing": "zero"` to a **derived field**, which is evaluated inside `item_terms`
— the item-level CTE that every workflow's derived fields (currently just Rideshare Mileage's
`miles`/`hours`) share. The draft is careful about this (verbatim-copies the CTEs, byte-diffs
three existing workflows' output before/after, re-runs both existing dev-check scripts), so the
risk is well-mitigated — but it's still touching shared, load-bearing SQL that Mileage depends
on, to solve a problem that doesn't actually need item-level logic.

Walk through why: every category field here is `period_agg: "sum"` with weight 1, and the
components are mutually exclusive per item (a receipt has 0–2 of the 5 category keys filled).
Because `period_agg: sum` is linear, summing the five **already-computed, independent
period-level category totals** that `report_series` already returns gives exactly the same
number as computing a weighted item-level sum first and then summing that over the period —
for *this* shape of derived field. (`52.10 + 1018.50 + 0 + 12.50 + 0 = 1083.10`, matching the
draft's own worked example in Step 3.1 exactly.)

That's categorically different from the two cases that justified "derived fields are computed
in the RPC, not in Blazor" in the generic-report-feature and uber-mileage plans:
- Nutrition's calories-from-macros needed the *per-day* values before averaging (averaging
  doesn't commute with the weighted sum) — genuinely needs item-level computation.
- Mileage's `miles = end_odometer − start_odometer` is a subtraction across two fields that
  are each `period_agg: "last"`, not `"sum"` — you can't recover total miles by subtracting two
  period-level "last" values, you need the item-level subtraction first. Also genuinely needs
  item-level computation.

Receipt Tracker's Total needs neither of those properties. A cheaper, equally-generic fix
exists: add the weighted total as a **new, final aggregation stage that reads already-computed
`period_vals`** (i.e., a third level on top of `item_base` → `period_vals`, parallel to how
`period_vals` is already a second level on top of `item_base`), rather than adding a new
column and `or` branch to `item_terms`/`item_terms_all`. This confines the entire change to
code that only ever reads other fields' finished period totals, so it's structurally
impossible for it to affect Mileage's `miles`/`hours` computation — no byte-diff regression
test would even be needed for that CTE, only for the new terminal step.

This is "worth considering," not blocking, because the chosen approach is correct and the
draft's regression-testing discipline (byte-identical output on Nutrition/Mileage/Expenses,
both existing dev-check scripts) already neutralizes most of the risk. But since D2 already
flags this whole step as optional/cuttable pending the user's answer, it's worth presenting
the user a materially-lower-risk way to get the same card if they want it, rather than only
"build it exactly like this, or not at all."

### 3. (Critique) The double-counting mitigation for the plan's own top uncertainty is cheap enough to do now, not defer

The plan's flagged top uncertainty (§8, "the agent recategorizes without nulling the old key")
is real: under Option A, "that was dining, not groceries" requires the agent to both set
`dining_usd` and null `groceries_usd`, and nothing enforces that it does the second half. The
mitigation is a visible "Split across: ..." line, with a generic `update_data` prompt-text fix
named as a possible follow-up "if Step 7.5 shows it happening."

I'd push back on waiting for the live test to decide. The fix is: one additional sentence in
`update_data`'s tool description in `agent-loop/index.ts` (which I read — it's a single shared
string across every workflow, e.g. `"when moving a value from one `*_usd` key to another on
the same item, null the old key so it isn't double-counted"`). This is:
- Zero code-path risk — it's a prompt-text change to a tool description, not logic.
- Already-scoped generically — it doesn't name Receipt Tracker or any specific key pattern.
- A fix for a **live, shipped, unaddressed exposure** on Rideshare Expenses today, not just a
  hypothetical for the new workflow — Rideshare Expenses has the identical `*_usd`-key-swap
  risk right now with no mitigation at all (no "Split across" display there either, since that
  UI element doesn't exist until Step 6c builds it).
- Addressing a failure mode that's silent by default (it shows up only if the user happens to
  notice the Split-across line, or notices their monthly total looks too high).

Given the cost is close to zero and the benefit extends to an already-shipped workflow, I'd
fold this into Step 5/5c now rather than treating it as a maybe-later follow-up contingent on
what one live-test chat message happens to do.

### 4. (Critique) Inherited UI default will hide most of a receipt log by default, untested by Step 7

I traced `WorkflowDetail.razor`'s date-filter state:

```csharp
private DateOnly? _filterDate = DateOnly.FromDateTime(DateTime.Now);
...
var baseItems = _showClosed ? _items! : _items!.Where(i => !IsClosed(i));
return _filterDate is { } d
    ? baseItems.Where(i => DateOnly.FromDateTime(i.CreatedAt.ToLocalTime().DateTime) == d)
    : baseItems;
```

For any workflow whose `ItemLabel` isn't `"meal date"` (Receipt Tracker's is `"receipt"`),
`_filterDate` starts out as **today**, not null, and the list is filtered to items created
today unless the user taps "Clear." That's existing, already-shipped behavior shared with
Rideshare Expenses — not a regression this plan introduces — but Receipt Tracker inherits it
for a workflow shape (a flat log accumulated over weeks, reviewed occasionally) where it's a
real trap: open the app next week to log one more receipt, and every previously-logged receipt
has silently disappeared from the list by default, with no visual cue other than an easy-to-
miss date-filter control.

The draft's Step 7 live-check #7 only tests "two receipts logged today both show" and "a
back-dated receipt still lists under today" (both about `date` vs. `created_at` bucketing) —
it never exercises "open the workflow on a day with no new activity and confirm last week's
receipts are still reachable." Worth adding as an explicit live-check line and worth mentioning
to the user up front, since they may only have experienced this default on Rideshare Expenses
without having characterized it as "this is how it'll behave for receipts too."

### 5. (Critique, minor) The re-scan confirm dialog undersells its blast radius on a split receipt

Step 6c's replace-semantics confirm fires whenever *any* category key already has a non-null
value, with the fixed text "Replace this receipt's amount with the scan?" If the item already
has a legitimate **split** (e.g., the Target example: `groceries_usd: 10, supplies_usd: 12.5`,
entered by chat), accepting that confirm wipes *both* category values, not "the amount"
(singular) as the wording implies. Low severity — it's consistent with the stated design
("replace, not add") and no data is lost without an explicit confirm — but the wording should
probably vary when more than one category is already filled, e.g. "This receipt is split
across N categories ($X total) — replace all of it with this scan?"

### 6. (Critique, minor) The non-USD/no-matching-category fallback branches make the confirm a silent no-op

Still in Step 6c: the "null every other category key" step only happens inside the branch
where a new category amount is actually being written. In the two guard branches (non-USD
currency; no matching/"other" category key available), the patch writes *nothing* for amount
and *also* doesn't null the existing category key(s). That's safe (nothing is destroyed) but
means: the user got the "Replace this receipt's amount with the scan?" confirm, said yes, and
then — in those two specific failure modes — literally nothing changes except a note appearing.
Not a data-integrity issue, just a UX rough edge worth being aware of; no fix required unless
it surprises someone in Step 7.

---

## Things I checked and believe the draft got right (no finding, stated for completeness)

- **D1 (Option A, one `*_usd` key per category) is the correct call**, independently verified:
  `agent-loop/index.ts`'s `fetchStages` really does select only
  `id,title,sequence_order,is_initial,is_terminal,checklist` — the agent genuinely has no way
  to see an allowed-values list for a `category` string field, which is the load-bearing reason
  Option B was rejected. I agree with the decision and don't see a better third option.
- **D3 (chat-only manual entry, no inline form)** is consistent with the cited 2026-11-20 "no
  new generic text-input widget" precedent and with how Scan VIN/Plate/Odometer corrections
  already work. I don't see a reason to prefer an inline form here either.
- **The engine SQL diff itself (Step 1), read line-by-line against `20261120000000`, is
  correct**: the validator's new `missing` arm is placed so it can't be shadowed by the
  existing `weights`/`item_agg` arms, the `item_terms`/`item_terms_all` change degrades to the
  exact old behavior when `missing` is absent (confirmed by tracing `missing_zero` through to
  the `where` clause), and the worked numeric example in Step 3.1 checks out exactly by hand.
  My finding #2 above is about risk surface/placement, not correctness.
- **`IsClosed` really does exempt initial stages** (`{ IsTerminal: true, IsInitial: false }`
  pattern match), so the single `logged` stage (`is_initial = is_terminal = true`) is correctly
  never hidden — matches the draft's claim and the Rideshare Expenses precedent exactly.
- **The rollback ordering (web → function → content → engine)** is sound, including the
  specific reasoning for why content rollback must precede engine rollback (so no row still
  using `"missing"` outlives the function that validates it).

---

## Summary

- Critique (factual correction): 1 (`search_items` assumption — now resolved as false, not a
  blocker but worth stating plainly to the user).
- Critique (process/mitigation sequencing): 2 (double-counting fix could be done now for
  near-zero cost; date-filter default needs a live-check line and a heads-up to the user).
- Critique (minor UX wording/edge case): 2 (confirm-dialog wording on splits; silent no-op in
  two fallback branches).
- Alternative: 1 (Total card can be built as a period-level-only addition instead of touching
  the shared `item_terms` CTE — lower blast radius for the same number).
- Cut-this: 0. I don't think any step should be removed outright; D2's Total card is already
  correctly framed by the draft as optional/cuttable, and I didn't find grounds to cut anything
  else (D3's rejection of an inline form, the single-stage flat-log shape, the "no description
  field" call, etc. all hold up).

**Verdict: nothing here blocks the plan as written.** The engine migration, the content
migration, the edge function design, and the web changes are all internally consistent with
the actual codebase and with each other, and the draft's own regression-testing plan (byte-diff
three live workflows' report output, re-run both existing dev-check scripts) is adequate for
the one genuinely invasive change (Step 1). The items above are worth relaying to the user
before or during implementation — particularly #1 (search doesn't do what the draft hoped),
#2 (a lower-risk way to get the Total card, if wanted), and #3 (the double-counting fix is
cheap enough to just do) — but none of them require stopping to re-plan.
