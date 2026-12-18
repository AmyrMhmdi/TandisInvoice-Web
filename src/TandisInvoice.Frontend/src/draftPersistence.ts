// Transport/state only. Core owns parsing, dates, calculations and validation.
export type DraftDocument = Record<string, unknown> & {
  id: string; revision: string; status: string; items: Record<string, unknown>[];
};
export type EditorInput = {
  id: string; revision: string; bankAccountId: string | null; replacesInvoiceId: string | null;
  proposedInvoiceNumber: string | null; customer: Record<string, string | null>;
  companySnapshotJson: string; dateText: string; taxBasisPoints: string; saleType: string;
  contractNumber: string; description: string; notes: string;
  items: { productId: string | null; name: string; productCode: string; sstid: string; unit: string;
    quantityText: string; unitPriceText: string; discountText: string }[];
};
export type DraftEditor = { document: DraftDocument; input: EditorInput;amountInWords?:string|null;taxPercentText?:string|null };
export type PendingDraft = { key: string; body: string; actor: string };

export function isDocument(value: unknown): value is DraftDocument {
  if (!value || typeof value !== 'object') return false;
  const item = value as Record<string, unknown>;
  return typeof item.id === 'string' && /^[0-9]+$/.test(item.id) &&
    typeof item.revision === 'string' && /^[0-9]+$/.test(item.revision) &&
    (item.status === 'Draft' || item.status === 'Issued' || item.status === 'Cancelled') && Array.isArray(item.items);
}

export async function readDraft(id: string): Promise<DraftEditor> {
  const response = await fetch(`/api/sandbox/drafts/${encodeURIComponent(id)}/editor`, { cache: 'no-store', credentials: 'same-origin' });
  if (!response.ok) throw new Error(response.status === 404 ? 'پیش‌نویس پیدا نشد.' : response.status === 403 || response.status === 401
    ? 'ورود ویندوز و میزبان محلی SQL لازم است.' : 'بازکردن پیش‌نویس انجام نشد.');
  const result = await response.json() as DraftEditor;
  if (!isDocument(result.document) || result.document.id!==id || !result.input || typeof result.input.dateText !== 'string'
    || !Array.isArray(result.input.items) || result.input.items.length !== result.document.items.length)
    throw new Error('پاسخ پیش‌نویس معتبر نیست؛ ویرایش متوقف شد.');
  return result;
}

export function composeDraft(base: DraftDocument | null, preview: Record<string, unknown>, rowIds: number[]): DraftDocument {
  const result = { ...(base ?? preview) } as DraftDocument;
  for (const field of ['customer', 'companySnapshotJson', 'date', 'taxBasisPoints', 'contractNumber',
    'description', 'saleType', 'notes', 'bankAccountId', 'proposedInvoiceNumber']) result[field] = preview[field];
  const lines = preview.items as Record<string, unknown>[];
  result.items = lines.map((line, index) => {
    const original = base?.items[rowIds[index] - 1];
    const unchanged = original && base?.taxBasisPoints === preview.taxBasisPoints &&
      ['productId', 'productName', 'productCode', 'sstid', 'unit', 'quantityMicros', 'unitPriceRials', 'discountRials']
        .every(field => original[field] === line[field]);
    return { ...(original ?? {}), ...line, storedAmounts: unchanged ? original.storedAmounts : null };
  });
  // Preserve number, revision, relationships and all non-editable historical fields.
  return result;
}

const storageKey = (actor: string) => `tandis.pendingDraft.${actor}`;
export function readPending(actor: string): PendingDraft | null {
  const text = localStorage.getItem(storageKey(actor));
  if (!text) return null;
  const value = JSON.parse(text) as PendingDraft;
  if (value.actor !== actor || typeof value.key !== 'string' || typeof value.body !== 'string'
    || !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value.key)
    || !isDocument(JSON.parse(value.body)))
    throw new Error('درخواست ذخیرهٔ معلق نامعتبر است؛ پیش از ذخیرهٔ تازه بررسی شود.');
  return value;
}
export function keepPending(value: PendingDraft) { localStorage.setItem(storageKey(value.actor), JSON.stringify(value)); }
export function clearPending(actor: string) { localStorage.removeItem(storageKey(actor)); }

export class DraftHttpError extends Error {
  constructor(public status: number, public code: string, message: string) { super(message); }
}
export async function sendDraft(value: PendingDraft): Promise<DraftDocument> {
  const response = await fetch('/api/sandbox/drafts', { method: 'POST', credentials: 'same-origin',
    headers: { 'Content-Type': 'application/json', 'Idempotency-Key': value.key }, body: value.body });
  let result: Record<string, unknown> = {};
  try { result = await response.json() as Record<string, unknown>; } catch { /* Preserve pending request on ambiguous replies. */ }
  if (!response.ok) throw new DraftHttpError(response.status, String(result.code ?? ''),
    response.status === 401 || response.status === 403 ? 'ورود ویندوز لازم است؛ پس از ورود فقط همان درخواست را تکرار کنید.' :
    response.status >= 500 ? 'نتیجهٔ ذخیره نامشخص است؛ فقط همان درخواست را دوباره ارسال کنید.' :
      String(result.error ?? 'ذخیره انجام نشد.'));
  if (!isDocument(result)) throw new Error('پاسخ ذخیره نامعتبر است؛ فقط همان درخواست را دوباره ارسال کنید.');
  return result;
}
