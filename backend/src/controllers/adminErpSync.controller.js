import { ok, fail } from '../utils/apiResponse.js'
import { erpSyncListQuery } from '../validators/adminErpSync.validators.js'
import { purchaseOrderIdParam } from '../validators/adminPurchaseOrders.validators.js'
import { listErpSync, retryErpSync, ErpSyncRetryError } from '../services/adminErpSync.service.js'

const errorsOf = (issues) => issues.map((issue) => ({ field: issue.path.join('.') || 'body', message: issue.message }))
const reference = (id) => `SF-${String(id).padStart(6, '0')}`

const RETRY_REFUSED = {
  not_found: [404, 'الطلب غير موجود'],
  synced: [409, 'هذا الطلب وصل إلى ERP مسبقًا، ولا حاجة لإعادة إرساله.'],
  not_queued: [409, 'هذا طلب قديم من قبل ربط ERP، ولا يُرسل من هذه الشاشة.'],
  sending: [409, 'الطلب قيد الإرسال الآن. انتظري لحظات ثم حدّثي القائمة.'],
}

export async function list(req, res) {
  const parsed = erpSyncListQuery.safeParse(req.query)
  if (!parsed.success) return fail(res, 400, 'معاملات البحث غير صحيحة', errorsOf(parsed.error.issues))
  const result = await listErpSync(parsed.data)
  return ok(res, result.rows, result.meta)
}

export async function retry(req, res) {
  const parsed = purchaseOrderIdParam.safeParse(req.params)
  if (!parsed.success) return fail(res, 400, 'رقم الطلب غير صالح', errorsOf(parsed.error.issues))
  try {
    const row = await retryErpSync(parsed.data.id)
    // سجل تدقيق مختصر بدون بيانات العميل
    console.log(`ERP sync: ${reference(row.id)} re-queued by admin #${req.admin.id}`)
    return ok(res, row)
  } catch (error) {
    if (error instanceof ErpSyncRetryError) {
      const [status, message] = RETRY_REFUSED[error.reason]
      return fail(res, status, message)
    }
    throw error
  }
}
