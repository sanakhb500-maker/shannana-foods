// شاشة مزامنة الطلبات مع ERP: عرض حالة إرسال كل طلب، وإعادة إرسال الطلبات الفاشلة.
// لا تغيّر حالة الطلب التجارية (جديد/قيد المراجعة/...) ولا محتواه؛ فقط تعيده إلى قائمة الإرسال.
import { prisma } from '../config/prisma.js'
import { env } from '../config/env.js'
import { searchConditions } from './adminPurchaseOrders.service.js'

export const SYNC_FILTERS = ['all', 'attention', 'pending', 'retrying', 'synced', 'failed', 'not_queued']

const ROW_SELECT = {
  id: true,
  customerName: true,
  businessName: true,
  phone: true,
  city: true,
  status: true,
  createdAt: true,
  publicId: true,
  erpSyncStatus: true,
  erpSyncAttempts: true,
  erpNextAttemptAt: true,
  erpLastAttemptAt: true,
  erpLockedUntil: true,
  erpLastError: true,
  erpSyncedAt: true,
  erpReference: true,
  erpIncomingOrderId: true,
}

export class ErpSyncRetryError extends Error {
  /** @param {'not_found'|'synced'|'not_queued'|'sending'} reason */
  constructor(reason) {
    super(`ERP_SYNC_RETRY_${reason.toUpperCase()}`)
    this.name = 'ErpSyncRetryError'
    this.reason = reason
  }
}

function filterWhere(filter) {
  switch (filter) {
    case 'pending': return { erpSyncStatus: 'pending' }
    case 'retrying': return { erpSyncStatus: 'pending', erpSyncAttempts: { gt: 0 } }
    case 'synced': return { erpSyncStatus: 'synced' }
    case 'failed': return { erpSyncStatus: 'failed' }
    case 'not_queued': return { erpSyncStatus: null }
    // ما يحتاج انتباهًا: فشل نهائي، أو طلب لم يصل بعد محاولة واحدة على الأقل
    case 'attention': return { OR: [{ erpSyncStatus: 'failed' }, { erpSyncStatus: 'pending', erpSyncAttempts: { gt: 0 } }] }
    default: return {}
  }
}

/** A row as the screen shows it; `sending` is true while a worker holds the order. */
function present(row, now = new Date()) {
  return { ...row, sending: Boolean(row.erpLockedUntil && row.erpLockedUntil > now) }
}

function erpHost() {
  if (!env.ERP_API_URL) return null
  try { return new URL(env.ERP_API_URL).host } catch { return null }
}

export async function listErpSync({ status, search, page, pageSize }) {
  const filter = filterWhere(status)
  const where = search ? { AND: [filter, { OR: searchConditions(search) }] } : filter

  const [total, rows, grouped, retrying, oldestPending, lastSynced] = await Promise.all([
    prisma.purchaseOrder.count({ where }),
    prisma.purchaseOrder.findMany({
      where,
      orderBy: [{ createdAt: 'desc' }, { id: 'desc' }],
      skip: (page - 1) * pageSize,
      take: pageSize,
      select: ROW_SELECT,
    }),
    prisma.purchaseOrder.groupBy({ by: ['erpSyncStatus'], _count: { _all: true } }),
    prisma.purchaseOrder.count({ where: filterWhere('retrying') }),
    prisma.purchaseOrder.findFirst({ where: { erpSyncStatus: 'pending' }, orderBy: { createdAt: 'asc' }, select: { createdAt: true } }),
    prisma.purchaseOrder.findFirst({ where: { erpSyncStatus: 'synced' }, orderBy: { erpSyncedAt: 'desc' }, select: { erpSyncedAt: true } }),
  ])

  const counts = { all: 0, pending: 0, retrying, synced: 0, failed: 0, not_queued: 0 }
  for (const group of grouped) {
    counts[group.erpSyncStatus ?? 'not_queued'] = group._count._all
    counts.all += group._count._all
  }
  counts.attention = counts.failed + counts.retrying

  const now = new Date()
  return {
    rows: rows.map((row) => present(row, now)),
    meta: {
      page,
      pageSize,
      total,
      totalPages: Math.max(1, Math.ceil(total / pageSize)),
      counts,
      sync: {
        enabled: env.ERP_SYNC_ENABLED,
        erpHost: erpHost(),
        intervalSeconds: Math.round(env.ERP_SYNC_INTERVAL_MS / 1000),
        oldestPendingAt: oldestPending?.createdAt ?? null,
        lastSyncedAt: lastSynced?.erpSyncedAt ?? null,
      },
    },
  }
}

/**
 * Puts an order back in the send queue now: a failed order (after the cause was fixed), or a pending one waiting for
 * its next retry. Refused for an order already in the ERP, an older order outside the sync, or one being sent right now.
 * Sending again is always safe: the ERP stores each order once.
 */
export async function retryErpSync(id) {
  const now = new Date()
  const { count } = await prisma.purchaseOrder.updateMany({
    where: {
      id,
      OR: [
        { erpSyncStatus: 'failed' },
        { erpSyncStatus: 'pending', OR: [{ erpLockedUntil: null }, { erpLockedUntil: { lt: now } }] },
      ],
    },
    data: { erpSyncStatus: 'pending', erpNextAttemptAt: now, erpLockedUntil: null },
  })
  const row = await prisma.purchaseOrder.findUnique({ where: { id }, select: ROW_SELECT })
  if (count === 1) return present(row)
  if (!row) throw new ErpSyncRetryError('not_found')
  if (row.erpSyncStatus === 'synced') throw new ErpSyncRetryError('synced')
  if (row.erpSyncStatus === null) throw new ErpSyncRetryError('not_queued')
  throw new ErpSyncRetryError('sending')
}
