// Single-purpose receipt extraction from a photo (2026-11-29, plans/receipt-tracker/). Same
// one-shot shape as scan-vin/scan-plate/scan-odometer: no chat history, photo never stored.
// Unlike scan-odometer (one number), a receipt yields four independent fields, and each one is
// validated and nulled independently -- a smudged date must not throw away a legible total.
// 422 only when nothing usable was read. The category list comes from the caller (the stage's
// *_usd checklist keys), so adding a category is a content migration, not an edit here.

import Anthropic from "npm:@anthropic-ai/sdk@0.32.1";

const ANTHROPIC_API_KEY = Deno.env.get("ANTHROPIC_API_KEY")!;
const MODEL = "claude-sonnet-5-5";

type RequestBody = { image_base64: string; media_type: string; categories: string[] };
type ReceiptScan = {
  vendor: string | null;
  amount: number | null; // grand total actually paid, incl. tax and any written tip
  currency: string | null; // ISO 4217 if printed/inferable, else null
  date: string | null; // YYYY-MM-DD
  category: string | null; // one of body.categories, else null
  note: string;
};

const MAX_AMOUNT = 50_000;
const CATEGORY_RE = /^[a-z][a-z_]{0,30}$/;

const corsHeaders = {
  "Access-Control-Allow-Origin": "*",
  "Access-Control-Allow-Headers": "authorization, apikey, content-type",
  "Access-Control-Allow-Methods": "POST, OPTIONS",
};

function isValidDate(s: string): boolean {
  const m = s.match(/^(\d{4})-(\d{2})-(\d{2})$/);
  if (!m) return false;
  const [, yStr, moStr, dStr] = m;
  const y = Number(yStr), mo = Number(moStr), d = Number(dStr);
  if (y < 2000) return false;
  const t = Date.UTC(y, mo - 1, d);
  const check = new Date(t);
  if (check.getUTCFullYear() !== y || check.getUTCMonth() !== mo - 1 || check.getUTCDate() !== d) {
    return false; // rejects e.g. 2026-02-30 (JS Date would roll it into March)
  }
  const tomorrow = Date.now() + 24 * 60 * 60 * 1000;
  return t <= tomorrow;
}

function parseScan(raw: string, categories: string[]): ReceiptScan | null {
  let p: unknown;
  try {
    p = JSON.parse(raw);
  } catch {
    return null;
  }
  if (typeof p !== "object" || p === null) return null;
  const { vendor, amount, currency, date, category, note } = p as Record<string, unknown>;

  const outVendor = typeof vendor === "string" && vendor.trim() !== "" ? vendor.trim().slice(0, 100) : null;

  let outAmount: number | null = null;
  if (typeof amount === "number" && Number.isFinite(amount) && amount > 0 && amount <= MAX_AMOUNT) {
    if (Math.abs(amount * 100 - Math.round(amount * 100)) < 1e-6) outAmount = amount;
  }

  const outCurrency = typeof currency === "string" && /^[A-Z]{3}$/.test(currency) ? currency : null;

  const outDate = typeof date === "string" && isValidDate(date) ? date : null;

  const outCategory = typeof category === "string" && categories.includes(category) ? category : null;

  const outNote = typeof note === "string" ? note.slice(0, 300) : "";

  if (outVendor === null && outAmount === null && outDate === null) return null;

  return { vendor: outVendor, amount: outAmount, currency: outCurrency, date: outDate, category: outCategory, note: outNote };
}

Deno.serve(async (req) => {
  if (req.method === "OPTIONS") {
    return new Response(null, { headers: corsHeaders });
  }
  if (req.method !== "POST") {
    return new Response("method not allowed", { status: 405, headers: corsHeaders });
  }

  const authHeader = req.headers.get("Authorization");
  if (!authHeader?.startsWith("Bearer ")) {
    return new Response(JSON.stringify({ error: "missing bearer token" }), {
      status: 401,
      headers: corsHeaders,
    });
  }

  let body: RequestBody;
  try {
    body = await req.json();
  } catch {
    return new Response(JSON.stringify({ error: "invalid JSON body" }), {
      status: 400,
      headers: corsHeaders,
    });
  }
  if (!body.image_base64 || !body.media_type) {
    return new Response(JSON.stringify({ error: "image_base64 and media_type are required" }), {
      status: 400,
      headers: corsHeaders,
    });
  }
  const categories = body.categories;
  if (
    !Array.isArray(categories) ||
    categories.length === 0 ||
    categories.length > 20 ||
    !categories.every((c) => typeof c === "string" && CATEGORY_RE.test(c))
  ) {
    return new Response(JSON.stringify({ error: "categories must be a non-empty array of at most 20 lowercase category keys" }), {
      status: 400,
      headers: corsHeaders,
    });
  }

  try {
    const anthropic = new Anthropic({ apiKey: ANTHROPIC_API_KEY });
    const response = await anthropic.messages.create({
      model: MODEL,
      max_tokens: 512,
      system:
        "You are given a photo of a purchase receipt. Extract:\n" +
        "- vendor: the store/restaurant name as printed at the top (short, e.g. \"Kroger\", not the address).\n" +
        "- amount: the GRAND TOTAL actually paid -- after tax, discounts and any tip written or printed on " +
        "the receipt. NOT the subtotal, NOT a line item, NOT \"change due\", NOT a \"you saved\" figure, NOT " +
        "cash back. If a tip line is blank or illegible, use the total before tip and say so in note.\n" +
        "- currency: ISO code (e.g. \"USD\") if a symbol or code makes it clear, else null.\n" +
        "- date: the transaction date as YYYY-MM-DD. Receipts in the US print month first. If the year is " +
        "two digits, assume 20xx. If no date is legible, null.\n" +
        `- category: the single best fit for the purchase as a whole, from exactly this list: ` +
        `${categories.join(", ")}. Mostly-food store purchases are "groceries"; restaurants, cafes and ` +
        `takeout are "dining"; fuel stations "gas" (but a convenience-store snack-only receipt at a gas ` +
        `station is not gas). If nothing fits${categories.includes("other") ? ', use "other"' : ", use null"}.\n` +
        "Respond with ONLY a JSON object, no markdown:\n" +
        '{"vendor": <string|null>, "amount": <number|null>, "currency": <string|null>, ' +
        '"date": <string|null>, "category": <string|null>, "note": "<short>"}.\n' +
        "Use null for any field you cannot read with confidence -- never guess digits. In note, briefly " +
        "flag anything uncertain (faded total, handwritten tip, mixed purchase). Never include card " +
        "numbers, account/loyalty numbers or personal names in any field.\n" +
        'If the photo is not a receipt, respond with all fields null and note "not a receipt".',
      messages: [
        {
          role: "user",
          content: [
            {
              type: "image",
              // deno-lint-ignore no-explicit-any
              source: { type: "base64", media_type: body.media_type as any, data: body.image_base64 },
            },
            { type: "text", text: "Extract the receipt details from this photo." },
          ],
        },
      ],
    });

    const text = response.content
      .filter((b): b is Anthropic.TextBlock => b.type === "text")
      .map((b) => b.text)
      .join("")
      .trim();

    const scan = parseScan(text, categories);

    return new Response(JSON.stringify(scan ?? { error: "could not read a vendor, amount or date reliably from this photo" }), {
      status: scan ? 200 : 422,
      headers: { "Content-Type": "application/json", ...corsHeaders },
    });
  } catch (e) {
    return new Response(JSON.stringify({ error: `scan-receipt failed: ${e}` }), {
      status: 502,
      headers: corsHeaders,
    });
  }
});
