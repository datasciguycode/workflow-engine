using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace WorkflowApp.Web.Services;

// Generic Report (2026-11-15) -- parsed from workflows.report_config; see
// 20261115010000_add_workflow_report_config.sql for the shape. ItemAgg is null for a derived field
// (Weights non-null); both aggregation levels are required by the DB CHECK.
public record ReportField(string Key, string Label, string Unit, bool UnitPrefix,
    string? ItemAgg, string PeriodAgg, IReadOnlyDictionary<string, double>? Weights, bool Hidden = false);
public record ReportConfig(string Period, string? ItemNoun, List<ReportField> Fields, string? Note = null);
public record ReportPeriodRow(DateOnly PeriodStart, Dictionary<string, double> Values);

public record WorkflowSummary(string Id, string Name, string ItemLabel, ReportConfig? Report = null);
public record StageSummary(string Id, string Title, int? SequenceOrder, bool IsInitial, bool IsTerminal, List<string> Checklist, List<string> OptionalChecklist);
public record ItemSummary(string Id, string StageId, JsonObject Data, DateTimeOffset CreatedAt);
// search_items RPC result (2026-11-08) -- same shape as ItemSummary plus the job number computed
// server-side (1-based position among the workflow's items ordered by created_at), so the Jobs
// list's search results don't need the full unfiltered item list just to label "Job #N".
public record ItemSearchResult(string Id, string StageId, JsonObject Data, DateTimeOffset CreatedAt, long JobNumber);
public record ChatMessage(string Who, string Body, string? ItemId, string? StageId);
public record ItemEventRow(string EventType, string? StageId, JsonObject? Data, string? FromStageId = null);
// add_note's event data is a plain JSON string (to_jsonb(p_note)), not an object like
// item.created/item.data_changed -- ItemEventRow.Data (typed JsonObject?) can't hold that
// shape, so notes get their own fetch/record rather than forcing a cast that would silently
// come back null (2026-11-07).
public record ItemNote(string Text, string? StageId, DateTimeOffset CreatedAt);
// scan-plate's result -- null from ScanFoodPhotoAsync means the function itself judged the photo
// unreadable/implausible (its own validation rejected it, HTTP 422), distinct from a genuine
// request failure (which still throws, same as ScanVinAsync) (2026-11-12).
// Items is a per-food breakdown, not one combined total (2026-11-14) -- user wants to see what
// each food on the plate contributed, not just the plate's lumped sum.
public record FoodScanItem(string Food, double ProteinG, double CarbsG, double FatG, double FiberG, double SugarG, double CaloriesKcal, double EstimatedGrams);
public record FoodScanResult(IReadOnlyList<FoodScanItem> Items, string UncertaintyNote);
// scan-odometer's result (2026-11-20) -- same null-on-422 contract as FoodScanResult.
public record OdometerScanResult(double Reading, string Unit, string Note);
public record ReceiptScanResult(string? Vendor, double? Amount, string? Currency, string? Date, string? Category, string Note);

// Cloud project config (workflow-engine-test, pointed here 2026-10-31 replacing local dev).
// PublishableKey is the new sb_publishable_... format (replaces the legacy JWT anon key) --
// goes in the same `apikey` header either way.
public static class SupabaseConfig
{
    public const string ApiUrl = "https://utwyvtbzesswpoihmlic.supabase.co";
    public const string PublishableKey = "sb_publishable_Ec1_eTAJtWMb2AaC1ULE7w_8f0BvYsk";
}

public class WorkflowApiClient
{
    private readonly HttpClient _http;
    private readonly AuthState _auth;

    public WorkflowApiClient(HttpClient http, AuthState auth)
    {
        _http = http;
        _http.BaseAddress = new Uri(SupabaseConfig.ApiUrl);
        _auth = auth;
    }

    private async Task<HttpRequestMessage> NewRequestAsync(HttpMethod method, string path)
    {
        var jwt = await _auth.GetValidAccessTokenAsync();
        var req = new HttpRequestMessage(method, path);
        req.Headers.Add("apikey", SupabaseConfig.PublishableKey);
        req.Headers.Add("Authorization", $"Bearer {jwt}");
        return req;
    }

    public async Task<List<WorkflowSummary>> GetWorkflowsAsync()
    {
        var req = await NewRequestAsync(HttpMethod.Get, "/rest/v1/workflows?select=id,name,item_label&order=name.asc");
        var res = await _http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var rows = await res.Content.ReadFromJsonAsync<List<JsonObject>>() ?? [];
        return rows.Select(r => new WorkflowSummary(
            r["id"]!.GetValue<string>(),
            r["name"]!.GetValue<string>(),
            r["item_label"]!.GetValue<string>()
        )).ToList();
    }

    public async Task<WorkflowSummary?> GetWorkflowAsync(string workflowId)
    {
        var req = await NewRequestAsync(HttpMethod.Get, $"/rest/v1/workflows?id=eq.{workflowId}&select=id,name,item_label,report_config");
        var res = await _http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var rows = await res.Content.ReadFromJsonAsync<List<JsonObject>>() ?? [];
        var r = rows.FirstOrDefault();
        return r is null ? null : new WorkflowSummary(
            r["id"]!.GetValue<string>(), r["name"]!.GetValue<string>(), r["item_label"]!.GetValue<string>(),
            ParseReportConfig(r["report_config"]));
    }

    // Defensive mirror of the DB CHECK (workflows_report_config_shape), not a second source of
    // aggregation defaults -- never throws, skips anything it can't make sense of (2026-11-15).
    private static ReportConfig? ParseReportConfig(JsonNode? node)
    {
        if (node is null || node is JsonValue v && v.TryGetValue<object?>(out var o) && o is null)
            return null;
        if (node is not JsonObject obj) return null;

        var period = obj["period"]?.GetValue<string>();
        if (period is not ("day" or "week" or "month")) return null;

        var itemNoun = obj["item_noun"] is JsonValue inv && inv.TryGetValue<string>(out var iv) ? iv : null;
        var note = obj["note"] is JsonValue nv && nv.TryGetValue<string>(out var n) ? n : null;

        var fields = new List<ReportField>();
        if (obj["fields"] is JsonArray fieldsArr)
        {
            foreach (var fn in fieldsArr)
            {
                if (fn is not JsonObject f) continue;
                var key = f["key"] is JsonValue kv && kv.TryGetValue<string>(out var k) ? k : null;
                if (string.IsNullOrEmpty(key)) continue;
                var periodAgg = f["period_agg"]?.GetValue<string>();
                if (periodAgg is not ("sum" or "avg" or "last")) continue;

                string? itemAgg = null;
                IReadOnlyDictionary<string, double>? weights = null;
                if (f["weights"] is JsonObject weightsObj)
                {
                    var w = new Dictionary<string, double>();
                    var ok = true;
                    foreach (var (wk, wv) in weightsObj)
                    {
                        if (wv is JsonValue wval && wval.TryGetValue<double>(out var wd)) w[wk] = wd;
                        else { ok = false; break; }
                    }
                    if (!ok) continue;
                    weights = w;
                }
                else
                {
                    itemAgg = f["item_agg"]?.GetValue<string>();
                    if (itemAgg is not ("sum" or "avg" or "last")) continue;
                }

                var label = f["label"] is JsonValue lv && lv.TryGetValue<string>(out var l) ? l : HumanizeKey(key);
                var unit = f["unit"] is JsonValue uv && uv.TryGetValue<string>(out var u) ? u : "";
                var unitPrefix = f["unit_position"] is JsonValue upv && upv.TryGetValue<string>(out var up) && up == "prefix";

                var hidden = f["hidden"] is JsonValue hv && hv.TryGetValue<bool>(out var h) && h;

                fields.Add(new ReportField(key, label, unit, unitPrefix, itemAgg, periodAgg, weights, hidden));
            }
        }
        if (fields.Count == 0) return null;

        return new ReportConfig(period, itemNoun, fields, note);
    }

    private static string HumanizeKey(string key)
    {
        var withoutUnit = key.EndsWith("_g") ? key[..^2]
            : key.EndsWith("_lbs") ? key[..^4]
            : key;
        var spaced = withoutUnit.Replace('_', ' ');
        return spaced.Length == 0 ? spaced : char.ToUpperInvariant(spaced[0]) + spaced[1..];
    }

    // Generic weekly/daily/monthly figures (2026-11-15), driven entirely by workflows.report_config
    // -- see report_series in 20261115010000_add_workflow_report_config.sql.
    public async Task<List<ReportPeriodRow>> GetReportSeriesAsync(string workflowId, DateOnly from, DateOnly to, string tz)
    {
        var req = await NewRequestAsync(HttpMethod.Post, "/rest/v1/rpc/report_series");
        req.Content = JsonContent.Create(new JsonObject
        {
            ["p_workflow_id"] = workflowId,
            ["p_from"] = from.ToString("yyyy-MM-dd"),
            ["p_to"] = to.ToString("yyyy-MM-dd"),
            ["p_tz"] = tz,
        });
        var res = await _http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var rows = await res.Content.ReadFromJsonAsync<List<JsonObject>>() ?? [];
        return rows.Select(r =>
        {
            var values = new Dictionary<string, double>();
            if (r["field_values"] is JsonObject fv)
            {
                foreach (var (k, v) in fv)
                {
                    if (v is JsonValue jv && jv.TryGetValue<double>(out var d)) values[k] = d;
                }
            }
            return new ReportPeriodRow(DateOnly.Parse(r["period_start"]!.GetValue<string>()), values);
        }).ToList();
    }

    public async Task<List<StageSummary>> GetStagesAsync(string workflowId)
    {
        var req = await NewRequestAsync(HttpMethod.Get,
            $"/rest/v1/stages?workflow_id=eq.{workflowId}&select=id,title,sequence_order,is_initial,is_terminal,checklist,optional_checklist&order=sequence_order.asc.nullslast");
        var res = await _http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var rows = await res.Content.ReadFromJsonAsync<List<JsonObject>>() ?? [];
        return rows.Select(r => new StageSummary(
            r["id"]!.GetValue<string>(),
            r["title"]!.GetValue<string>(),
            r["sequence_order"]?.GetValue<int?>(),
            r["is_initial"]!.GetValue<bool>(),
            r["is_terminal"]!.GetValue<bool>(),
            r["checklist"] is JsonArray arr
                ? arr.Select(v => v!.GetValue<string>()).ToList()
                : [],
            r["optional_checklist"] is JsonArray optArr
                ? optArr.Select(v => v!.GetValue<string>()).ToList()
                : []
        )).ToList();
    }

    public async Task<List<ItemSummary>> GetItemsAsync(string workflowId)
    {
        var req = await NewRequestAsync(HttpMethod.Get,
            $"/rest/v1/items?workflow_id=eq.{workflowId}&select=id,stage_id,data,created_at&order=updated_at.desc");
        var res = await _http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var rows = await res.Content.ReadFromJsonAsync<List<JsonObject>>() ?? [];
        return rows.Select(r => new ItemSummary(
            r["id"]!.GetValue<string>(),
            r["stage_id"]!.GetValue<string>(),
            r["data"]!.AsObject(),
            r["created_at"]!.GetValue<DateTimeOffset>()
        )).ToList();
    }

    // Tap-to-search on the Jobs list (2026-11-08) -- runs server-side via the search_items RPC
    // instead of loading every item and filtering client-side, so the Jobs list itself can stay
    // on a cheap default fetch (or, later, a paged one) regardless of search volume. See
    // supabase/migrations/20261108030000_add_search_items.sql for what it matches against.
    public async Task<List<ItemSearchResult>> SearchItemsAsync(string workflowId, string query)
    {
        var req = await NewRequestAsync(HttpMethod.Post, "/rest/v1/rpc/search_items");
        req.Content = JsonContent.Create(new JsonObject
        {
            ["p_workflow_id"] = workflowId,
            ["p_query"] = query,
        });
        var res = await _http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var rows = await res.Content.ReadFromJsonAsync<List<JsonObject>>() ?? [];
        return rows.Select(r => new ItemSearchResult(
            r["id"]!.GetValue<string>(),
            r["stage_id"]!.GetValue<string>(),
            r["data"]!.AsObject(),
            r["created_at"]!.GetValue<DateTimeOffset>(),
            r["job_number"]!.GetValue<long>()
        )).ToList();
    }

    // Not for display (there's no structured log in the UI -- see WorkflowDetail.razor) but for
    // deriving which stage a data field belongs to: item.created/item.data_changed events already
    // carry stage_id (fixed 2026-10-20) and the data/patch that was written, so replaying them in
    // order gives "this key was last written while at stage X" (2026-10-25).
    // Since 20261115000000, item.stage_changed events also carry data = {"cleared": {...}}. Any
    // future replay of events to derive per-key values must filter to
    // item.created/item.data_changed, otherwise a cleared snapshot gets mistaken for a patch.
    public async Task<List<ItemEventRow>> GetItemEventsAsync(string itemId)
    {
        var req = await NewRequestAsync(HttpMethod.Get,
            $"/rest/v1/item_events?item_id=eq.{itemId}&select=event_type,stage_id,from_stage_id,data&order=created_at.asc");
        var res = await _http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var rows = await res.Content.ReadFromJsonAsync<List<JsonObject>>() ?? [];
        return rows.Select(r => new ItemEventRow(
            r["event_type"]!.GetValue<string>(),
            r["stage_id"]?.GetValue<string>(),
            r["data"] as JsonObject,
            r["from_stage_id"]?.GetValue<string>()
        )).ToList();
    }

    // For display (see WorkflowDetail.razor's Notes section, added 2026-11-07): every add_note
    // call for this item, most recent first. Kept separate from GetItemEventsAsync because a
    // note's data is a plain JSON string (to_jsonb(p_note)), not an object.
    public async Task<List<ItemNote>> GetNotesAsync(string itemId)
    {
        var req = await NewRequestAsync(HttpMethod.Get,
            $"/rest/v1/item_events?item_id=eq.{itemId}&event_type=eq.item.note_added&select=data,stage_id,created_at&order=created_at.desc");
        var res = await _http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var rows = await res.Content.ReadFromJsonAsync<List<JsonObject>>() ?? [];
        return rows.Select(r => new ItemNote(
            r["data"]!.GetValue<string>(),
            r["stage_id"]?.GetValue<string>(),
            r["created_at"]!.GetValue<DateTimeOffset>()
        )).ToList();
    }

    // item_events is append-only (no UPDATE/DELETE policy, ever -- 20261012035437), so clearing
    // notes can't delete the item.note_added rows themselves. clear_notes (20261124000000) instead
    // stamps a marker event for the stage being cleared; this fetches the latest marker per stage
    // so the UI can hide any note at or before it (replay-the-log, same approach item.stage_changed
    // already uses for its own "cleared" snapshot).
    public async Task<Dictionary<string, DateTimeOffset>> GetNoteClearMarkersAsync(string itemId)
    {
        var req = await NewRequestAsync(HttpMethod.Get,
            $"/rest/v1/item_events?item_id=eq.{itemId}&event_type=eq.item.notes_cleared&select=stage_id,created_at&order=created_at.desc");
        var res = await _http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var rows = await res.Content.ReadFromJsonAsync<List<JsonObject>>() ?? [];
        var markers = new Dictionary<string, DateTimeOffset>();
        foreach (var r in rows)
        {
            var stageId = r["stage_id"]?.GetValue<string>();
            // Latest wins -- rows arrive newest-first, so only the first marker seen per stage.
            if (stageId is not null && !markers.ContainsKey(stageId))
                markers[stageId] = r["created_at"]!.GetValue<DateTimeOffset>();
        }
        return markers;
    }

    public async Task ClearNotesAsync(string itemId, string stageId)
    {
        var req = await NewRequestAsync(HttpMethod.Post, "/rest/v1/rpc/clear_notes");
        req.Content = JsonContent.Create(new JsonObject
        {
            ["p_item_id"] = itemId,
            ["p_stage_id"] = stageId,
        });
        var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"clear_notes failed ({(int)res.StatusCode}): {await res.Content.ReadAsStringAsync()}");
    }

    // Same RPC the agent's move_stage tool calls (supabase/functions/agent-loop/index.ts) --
    // used directly by the UI's "Done" button so advancing a stage doesn't require going through
    // chat once its checklist is already complete (2026-11-05).
    // Same RPC the agent's create_item tool calls (the no-explicit-stage overload, which always
    // lands in whichever stage is_initial) -- used directly for workflows whose initial stage
    // needs no chat-gathered info to exist (e.g. Nutrition Tracker's Breakfast, which only ever
    // gets filled in by Scan Plate or a later chat correction, never at creation time) so
    // clicking "+ New Item" doesn't force going through chat first (2026-11-14).
    public async Task<string> CreateItemAsync(string workflowId)
    {
        var req = await NewRequestAsync(HttpMethod.Post, "/rest/v1/rpc/create_item");
        req.Content = JsonContent.Create(new JsonObject { ["p_workflow_id"] = workflowId });
        var res = await _http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"create_item failed ({(int)res.StatusCode}): {text}");
        // PostgREST returns a single-row RPC result as a bare object in some configurations and
        // a one-element array in others -- handle both rather than guess (2026-11-14).
        var node = JsonNode.Parse(text)!;
        var obj = node is JsonArray arr ? arr[0]!.AsObject() : node.AsObject();
        return obj["id"]!.GetValue<string>();
    }

    public async Task MoveStageAsync(string itemId, string toStageId)
    {
        var req = await NewRequestAsync(HttpMethod.Post, "/rest/v1/rpc/move_stage");
        req.Content = JsonContent.Create(new JsonObject
        {
            ["p_item_id"] = itemId,
            ["p_to_stage_id"] = toStageId,
        });
        var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"move_stage failed ({(int)res.StatusCode}): {await res.Content.ReadAsStringAsync()}");
    }

    // Same RPC the agent's update_data tool calls -- used directly by the VIN-scan button so
    // writing the extracted value is deterministic and doesn't need a model round trip at all,
    // same reasoning as AddNoteAsync below (2026-11-11).
    public async Task UpdateDataAsync(string itemId, JsonObject patch)
    {
        var req = await NewRequestAsync(HttpMethod.Post, "/rest/v1/rpc/update_data");
        req.Content = JsonContent.Create(new JsonObject
        {
            ["p_item_id"] = itemId,
            ["p_patch"] = patch,
        });
        var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"update_data failed ({(int)res.StatusCode}): {await res.Content.ReadAsStringAsync()}");
    }

    // One-shot image read, not part of the chat/tool-use loop -- the photo is never stored or
    // added to any conversation history, it's read once here and discarded (2026-11-11).
    public async Task<string?> ScanVinAsync(string imageBase64, string mediaType)
    {
        var req = await NewRequestAsync(HttpMethod.Post, "/functions/v1/scan-vin");
        req.Content = JsonContent.Create(new JsonObject
        {
            ["image_base64"] = imageBase64,
            ["media_type"] = mediaType,
        });
        var res = await _http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"scan-vin failed ({(int)res.StatusCode}): {text}");
        var json = JsonNode.Parse(text)!.AsObject();
        return json["vin"]?.GetValue<string>();
    }

    // 422 means scan-plate's own validation judged the estimate unreliable (not a request
    // failure) -- returns null for that case so the caller can show a "try again" message, same
    // as ScanVinAsync returning a null vin, rather than throwing for an expected outcome.
    public async Task<FoodScanResult?> ScanFoodPhotoAsync(string imageBase64, string mediaType, double portion)
    {
        var req = await NewRequestAsync(HttpMethod.Post, "/functions/v1/scan-plate");
        req.Content = JsonContent.Create(new JsonObject
        {
            ["image_base64"] = imageBase64,
            ["media_type"] = mediaType,
            ["portion"] = portion,
        });
        var res = await _http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        if (res.StatusCode == System.Net.HttpStatusCode.UnprocessableEntity) return null;
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"scan-plate failed ({(int)res.StatusCode}): {text}");
        var json = JsonNode.Parse(text)!.AsObject();
        var items = json["items"]!.AsArray()
            .Select(i => i!.AsObject())
            .Select(i => new FoodScanItem(
                i["food"]!.GetValue<string>(),
                i["protein_g"]!.GetValue<double>(),
                i["carbs_g"]!.GetValue<double>(),
                i["fat_g"]!.GetValue<double>(),
                i["fiber_g"]!.GetValue<double>(),
                i["sugar_g"]!.GetValue<double>(),
                i["calories_kcal"]!.GetValue<double>(),
                i["estimated_grams"]!.GetValue<double>()))
            .ToList();
        return new FoodScanResult(items, json["uncertainty_note"]!.GetValue<string>());
    }

    // 422 means scan-odometer's own validation judged the reading unreliable (not a request
    // failure) -- same null-on-422 contract as ScanFoodPhotoAsync/ScanVinAsync.
    public async Task<OdometerScanResult?> ScanOdometerAsync(string imageBase64, string mediaType)
    {
        var req = await NewRequestAsync(HttpMethod.Post, "/functions/v1/scan-odometer");
        req.Content = JsonContent.Create(new JsonObject
        {
            ["image_base64"] = imageBase64,
            ["media_type"] = mediaType,
        });
        var res = await _http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        if (res.StatusCode == System.Net.HttpStatusCode.UnprocessableEntity) return null;
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"scan-odometer failed ({(int)res.StatusCode}): {text}");
        var json = JsonNode.Parse(text)!.AsObject();
        return new OdometerScanResult(
            json["reading"]!.GetValue<double>(),
            json["unit"]!.GetValue<string>(),
            json["note"]!.GetValue<string>());
    }

    // 422 means scan-receipt's own validation judged nothing usable (no vendor, amount or date)
    // readable from the photo -- same null-on-422 contract as the other scan functions. Each
    // field is read null-tolerantly: scan-receipt nulls bad fields individually rather than
    // rejecting the whole scan, so a legible total with an illegible date is still useful.
    public async Task<ReceiptScanResult?> ScanReceiptAsync(string imageBase64, string mediaType, IReadOnlyList<string> categories)
    {
        var req = await NewRequestAsync(HttpMethod.Post, "/functions/v1/scan-receipt");
        req.Content = JsonContent.Create(new JsonObject
        {
            ["image_base64"] = imageBase64,
            ["media_type"] = mediaType,
            ["categories"] = new JsonArray(categories.Select(c => (JsonNode?)c).ToArray()),
        });
        var res = await _http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        if (res.StatusCode == System.Net.HttpStatusCode.UnprocessableEntity) return null;
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"scan-receipt failed ({(int)res.StatusCode}): {text}");
        var json = JsonNode.Parse(text)!.AsObject();
        return new ReceiptScanResult(
            json["vendor"] is JsonValue vendor && vendor.TryGetValue<string>(out var vendorStr) ? vendorStr : null,
            json["amount"] is JsonValue amount && amount.TryGetValue<double>(out var amountVal) ? amountVal : null,
            json["currency"] is JsonValue currency && currency.TryGetValue<string>(out var currencyStr) ? currencyStr : null,
            json["date"] is JsonValue date && date.TryGetValue<string>(out var dateStr) ? dateStr : null,
            json["category"] is JsonValue category && category.TryGetValue<string>(out var categoryStr) ? categoryStr : null,
            json["note"]!.GetValue<string>());
    }

    // Same RPC the agent's add_note tool calls -- used directly by the chat box's "Save as
    // note" checkbox so logging a note is deterministic and doesn't require an AI round trip
    // at all (2026-11-08). stageId is the stage page the note was saved from, or null when saved
    // from the job overview page -- that's what makes it a job-level vs. stage-level note.
    public async Task AddNoteAsync(string itemId, string note, string? stageId)
    {
        var req = await NewRequestAsync(HttpMethod.Post, "/rest/v1/rpc/add_note");
        req.Content = JsonContent.Create(new JsonObject
        {
            ["p_item_id"] = itemId,
            ["p_note"] = note,
            ["p_stage_id"] = stageId,
        });
        var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"add_note failed ({(int)res.StatusCode}): {await res.Content.ReadAsStringAsync()}");
    }

    // messages is the running Anthropic-shaped message array, passed through opaquely (text,
    // tool_use, and tool_result blocks all round-trip through here -- see agent-loop/index.ts).
    public async Task<(string Reply, JsonArray Messages)> SendAgentMessageAsync(
        string workflowId, JsonArray queue, JsonArray messages,
        string? selectedItemId = null, string? selectedItemLabel = null, string? selectedStageTitle = null,
        string? selectedStageId = null, string? selectedItemDisplayName = null, int? selectedStageMessageCount = null,
        string? clientLocalDate = null, JsonObject? selectedItemData = null)
    {
        var body = new JsonObject
        {
            ["workflow_id"] = workflowId,
            ["queue"] = queue.DeepClone(),
            ["messages"] = messages.DeepClone(),
            ["selected_item_id"] = selectedItemId,
            ["selected_item_label"] = selectedItemLabel,
            ["selected_stage_title"] = selectedStageTitle,
            ["selected_stage_id"] = selectedStageId,
            ["selected_item_display_name"] = selectedItemDisplayName,
            ["selected_stage_message_count"] = selectedStageMessageCount,
            ["client_local_date"] = clientLocalDate,
            ["selected_item_data"] = selectedItemData?.DeepClone(),
        };
        var req = await NewRequestAsync(HttpMethod.Post, "/functions/v1/agent-loop");
        req.Content = JsonContent.Create(body);
        var res = await _http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"agent-loop failed ({(int)res.StatusCode}): {text}");
        var json = JsonNode.Parse(text)!.AsObject();
        return (json["reply"]!.GetValue<string>(), json["messages"]!.AsArray());
    }

    // Persists chat as the only history record (2026-10-21 UI redesign). Ordered by created_at so
    // callers can just render them top-to-bottom as they come back.
    public async Task<List<ChatMessage>> GetChatMessagesAsync(string workflowId)
    {
        var req = await NewRequestAsync(HttpMethod.Get,
            $"/rest/v1/chat_messages?workflow_id=eq.{workflowId}&select=who,body,item_id,stage_id&order=created_at.asc");
        var res = await _http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var rows = await res.Content.ReadFromJsonAsync<List<JsonObject>>() ?? [];
        return rows.Select(r => new ChatMessage(
            r["who"]!.GetValue<string>(),
            r["body"]!.GetValue<string>(),
            r["item_id"]?.GetValue<string>(),
            r["stage_id"]?.GetValue<string>()
        )).ToList();
    }

    public async Task AddChatMessageAsync(string workflowId, string who, string body, string? itemId, string? stageId)
    {
        var req = await NewRequestAsync(HttpMethod.Post, "/rest/v1/chat_messages");
        req.Content = JsonContent.Create(new JsonObject
        {
            ["workflow_id"] = workflowId,
            ["item_id"] = itemId,
            ["stage_id"] = stageId,
            ["who"] = who,
            ["body"] = body,
        });
        var res = await _http.SendAsync(req);
        res.EnsureSuccessStatusCode();
    }
}
