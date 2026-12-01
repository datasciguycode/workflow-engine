# Receipt Tracker round-1 draft: plan-reviewer notes

Reviewed cold against the repo (migrations through `20261124000000`, `WorkflowDetail.razor`,
`WorkflowApiClient.cs`, `WorkflowReport.razor`, `PhotoScanButton.razor`, `scan-odometer`/
`scan-plate`/`scan-vin`, `supabase/config.toml`, `scripts/report_series_dev_check.sql`,
`scripts/rideshare_report_dev_check.sql`, `agent-loop/index.ts`, and the Rideshare/generic-report
final plans). Verdict is at the bottom.

Almost every line-number and behavior citation in §1 ("codebase facts") checked out exactly
against the current repo — `WorkflowDetail.razor`'s 1588 lines, the `vin`/`protein_g`/`_odometer`
checklist gates, `ReadPhotoAsJpegBase64Async` (1064), `ReadNumeric` (1261), `FieldUnitSuffixes`
(893), `FieldText` (642), `IsClosed` (703), the date-filter defaulting to today on `created_at`
(720/742-751), `ScanOdometerAsync` (431), `ParseReportConfig` ignoring unknown keys,
`fetchStages`'s column list, `dateLine`, and the CHECK/`report_fields_valid`/`report_series`
bodies in `20261120000000`. The arithmetic worked through in Step 3's dev-check expectations
(52.10/12.5/1018.50/1083.10, counts of 3/4) is internally correct against the engine logic in
Step 1. This is a well-grounded plan. The issues below are structural/communication issues, not
corrections to the underlying design.

## Issues

1. **Wrong line-number citation for `item_terms` (§1, "Report engine, current state").** The plan
   says: *"Derived fields use `weights` and get a value only for items with every component
   (`item_terms` CTE, lines ~163–168 of that migration)."* In the actual file
   (`20261120000000_report_engine_signed_weights_timestamps_date_key.sql`), `item_terms_all` is at
   line 235 and `item_terms` (with the "A.4(a)" comment the plan is describing) is at lines
   242–247. Lines 163–168 are inside `base_fields`/`derived_terms`, not `item_terms`. A reader who
   opens the file to that range to sanity-check the claim before editing it in Step 1 will land in
   the wrong place. Minor on its own, but Step 1 instructs copying this exact migration's body
   verbatim and editing three specific CTEs — getting oriented in the wrong part of the file is an
   avoidable stumble for whoever executes this.

2. **"config.toml has an explicit verify_jwt block per scan function" overstates what's there
   (§1).** The plan says: *"`config.toml` has an explicit `verify_jwt = true` block per scan
   function (lines 397–406), with a reason."* Lines 397–406 contain blocks for `scan-plate` and
   `scan-odometer` only; `scan-vin` has no such block in `config.toml` at all. This doesn't affect
   executability (Step 5b correctly says to add the new block "after `[functions.scan-odometer]`"
   using the same pattern as those two), but the stated fact is one data point broader than what's
   actually true, and a reader relying on §1 as ground truth could be misled into thinking every
   scan function already has one.

3. **Section numbering skips 6 and 7.** Top-level headings go `## 1`, `## 2`, `## 3`, `## 4`,
   `## 5. Implementation steps` (which internally nests `### Step 0` through `### Step 8`), then
   jumps straight to `## 8. Risks and edge cases`, `## 9. Assumptions not verified`,
   `## 10. Out of scope`. There is no `## 6` or `## 7`. It's recoverable from context — Steps 6
   and 7 clearly live inside section 5 — but it reads as if a renumbering pass (probably when
   "Implementation steps" was collapsed into one section containing all the Steps) wasn't carried
   through to the sections that follow it. Worth a fix before this becomes `final-plan.md`, since
   cross-references elsewhere in the plan (e.g. "§8" in Step 7.5, and "(§8)" again later) depend
   on the reader resolving this correctly.

4. **Step 0's precondition will likely fail exactly as worded, on the plan's own territory.** Step
   0 says: *"`git status` should be clean apart from the intentionally untracked
   `plans/diet-workflow/test-plate.jpg`."* The repo's actual current status (per this session's
   git snapshot) also has `plans/receipt-tracker/` itself untracked — which necessarily includes
   this very draft, and will include whatever `round-N` files and `final-plan.md` accumulate
   before Step 0 is ever run. As literally written, an implementer following Step 0 would have to
   guess whether the plan folder counts as "clean" or triggers "stop and ask" — the one case this
   precondition exists to catch. This should either name `plans/receipt-tracker/` as also
   expected-untracked, or say explicitly that plan markdown files don't count, before Step 0 is
   executable without a judgment call.

5. **Step 5's intro and its own validation spec disagree about whether "400 handling" changes.**
   The copy-from-`scan-odometer` bullet list says to keep unchanged: *"CORS; OPTIONS/405/401/400
   handling; the Anthropic call shape...; the text-block join; the 200/422/502 semantics."*
   Immediately after, under "Request validation (400)," the plan requires a genuinely new check
   that doesn't exist in `scan-odometer`: *"`categories` must be a non-empty array of at most 20
   strings, each matching `CATEGORY_RE`."* `scan-odometer`'s only 400 condition is
   `!body.image_base64 || !body.media_type` (confirmed in the source) — there's no categories
   field to validate there at all. Taken literally, "keep ... 400 handling ... unchanged" and "add
   a new 400 condition" are in tension. The likely intended reading — the *response shape/status*
   for a 400 is unchanged, but the *conditions* that trigger one grow by one — is inferable, but
   it does require the reader to resolve an apparent contradiction rather than follow the text as
   given. Worth one clarifying clause, e.g. "...except the 400 branch, which also validates
   `categories`."

6. **A literal, unresolved placeholder in a command the plan presents as executable.** Step 3's
   pre-Step-4 snapshot loop is given as a runnable bash block:
   ```bash
   for wf in 'Nutrition Tracker' 'Rideshare Mileage' 'Rideshare Expenses'; do
     supabase db query --linked "..." > "<scratchpad>/before_${wf// /_}.txt"
   done
   ```
   `<scratchpad>` is not a shell variable or a real path — run as-is, this fails with "No such
   file or directory." The surrounding prose ("snapshot ... to the implementing session's
   scratchpad") makes the intent clear, but the code block itself needs the implementer to notice
   the angle brackets are a hole to fill in, not literal syntax. A one-line note ("replace
   `<scratchpad>` with the actual scratchpad directory") would remove the need to guess.

7. **Minor, self-flagged but now resolvable: §9.4's "not load-bearing" assumption checks out
   false, not unknown.** The plan lists as an unverified assumption: *"`search_items` matches
   data keys (so 'groceries' finds `groceries_usd` receipts)."* `search_items`
   (`20261108030000_add_search_items.sql`) is explicitly documented and written to match only
   **values** in `item.data`, "field-name-agnostic" by design — it does not match keys at all.
   Since Option A (D1) stores the category exclusively as which key is filled, with no value
   anywhere containing the word "groceries," searching "groceries" on a Receipt Tracker item will
   not find it today. The plan already hedges this as "not load-bearing," so this isn't a blocking
   gap, but since the answer was one migration-read away, it's worth resolving in the next draft
   rather than leaving it as an open question — it's a real (if minor) product gap in D1 that the
   user should know about, not just an unverified fact.

## Not issues (checked and found consistent)

- D1/D2/D3's costs-and-rejections sections are each followed through consistently into Steps 1–3
  and into §10 Out of scope (e.g., the D2 opt-out path correctly threads through Step 1, the
  `total` field in Step 2, and the two check-script edits in Step 3).
- The engine migration's SQL (Step 1) and the dev-check additions (Step 3) are logically
  consistent with each other and with the existing `20261120000000` validator/CTE structure —
  traced the `missing`/`weights` interaction through by hand against both the reject and accept
  cases.
- The `ReceiptScanResult` record (6a) and the edge function's `ReceiptScan` type (5) match field
  names, order and nullability.
- The re-scan "replace, not add" semantics (§4) are consistent with the confirm-dialog step (6c.3)
  and the Step 7.3 live-check scenario.
- The rollback section's reference to "`plans/uber-mileage-tracker/final-plan.md` §8 step 3" for
  the content-rollback SQL template resolves to the right section and the right shape (temp table
  + count guard + cascading deletes), differing only in workflow name/count as stated.

## Verdict

Seven issues, none of them serious enough on their own to block building from this draft — the
design decisions (D1/D2/D3) are sound and clearly reasoned, and the step-by-step mechanics
(migrations, edge function, web changes, dev checks) are detailed enough that an implementer could
carry them out with at most the handful of judgment calls listed above. Issues 4 and 5 are the
ones worth fixing before this becomes `final-plan.md`: #4 because it's a precondition check that,
as worded, doesn't match the repo's actual current state and would force a "stop and ask" the
plan didn't intend; #5 because it's a direct textual tension in the one piece of new code
(the edge function) that has no existing template to fall back on. The rest (#1, #2, #3, #6, #7)
are worth a quick cleanup pass but wouldn't by themselves justify a full extra review round.
