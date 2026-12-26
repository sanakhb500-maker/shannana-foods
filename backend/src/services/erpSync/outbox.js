// Transactional outbox: every new purchase order is saved with erp_sync_status = 'pending' in the same transaction
// as the order itself (purchaseOrders.service.js). This module sends those orders to the ERP, one at a time.
//
// Exactly once in the ERP, even across failures:
//  - an order is claimed with a short lease (erp_locked_until) using FOR UPDATE SKIP LOCKED, so two workers or two
//    server instances never send the same order at the same time; a crashed worker's lease simply runs out;
//  - the ERP stores each order once per public_id and answers a resend with the stored order, so sending again after
//    a lost response, a timeout or a restart is always safe;
//  - the result is written only while the lease is still ours (erp_locked_until unchanged), so a late, slow worker
//    cannot overwrite what another one recorded.
import { prisma } from '../../config/prisma.js'

const MAX_ERROR_LENGTH = 500
const BASE_RETRY_MS = 30_000
const MAX_RETRY_MS = 60 * 60_000

const orderReference = (id) => `SF-${String(id).padStart(6, '0')}`

/** When to try again after the given number of failed attempts: 30 s, 1 min, 2 min, ... capped at 1 h, with ±20% jitter. */
export function nextRetryDelay(attempts, random = Math.random) {
  const base = Math.min(BASE_RETRY_MS * 2 ** Math.max(0, attempts - 1), MAX_RETRY_MS)
  return Math.round(base * (0.8 + 0.4 * random()))
}

/** Claims the next due order for `leaseMs`. Returns { id, lease } or null when nothing is due. */
export async function claimNext(leaseMs) {
  const rows = await prisma.$queryRaw`
    UPDATE purchase_orders
       SET erp_locked_until = now() + make_interval(secs => ${leaseMs / 1000}::double precision)
     WHERE id = (
       SELECT id FROM purchase_orders
        WHERE erp_sync_status = 'pending'
          AND erp_next_attempt_at <= now()
          AND (erp_locked_until IS NULL OR erp_locked_until < now())
        ORDER BY erp_next_attempt_at, id
        LIMIT 1
        FOR UPDATE SKIP LOCKED)
    RETURNING id, erp_locked_until AS lease`
  return rows.length ? { id: rows[0].id, lease: rows[0].lease } : null
}

/** The order as the ERP's integration API expects it. Only what the customer sent; no prices, no admin notes. */
export function buildPayload(order) {
  return {
    externalId: order.publicId,
    externalReference: orderReference(order.id),
    submittedAt: order.createdAt.toISOString(),
    customerName: order.customerName,
    phone: order.phone,
    businessName: order.businessName,
    city: order.city,
    area: order.area,
    address: order.address,
    email: order.email,
    whatsApp: order.whatsapp,
    customerNote: order.customerNote,
    lines: order.items.map((item) => ({
      productId: item.productId,
      productSlug: item.productSlug,
      productName: item.productName,
      productNameEn: item.productNameEn,
      cartonQuantity: item.cartonQuantity,
      unitQuantity: item.unitQuantity,
      unitsPerCarton: item.unitsPerCarton,
      totalUnits: item.totalUnits,
    })),
  }
}

/** Writes the outcome of one send, only if the lease is still ours. Returns true when it was recorded. */
async function record(claim, data) {
  const { count } = await prisma.purchaseOrder.updateMany({
    where: { id: claim.id, erpSyncStatus: 'pending', erpLockedUntil: claim.lease },
    data: { ...data, erpLockedUntil: null, erpLastAttemptAt: new Date() },
  })
  return count === 1
}

/** Sends one claimed order and records the outcome. Returns 'synced' | 'retry' | 'permanent' | 'lost-lease'. */
export async function processClaim(claim, client) {
  const order = await prisma.purchaseOrder.findUnique({
    where: { id: claim.id },
    include: { items: { orderBy: { id: 'asc' } } },
  })
  if (!order) return 'lost-lease'

  let result
  try {
    result = await client.sendIncomingOrder(buildPayload(order))
  } catch (error) {
    result = { outcome: 'retry', error: `unexpected: ${error?.name ?? 'error'}` }
  }
  claim.stopBatch = Boolean(result.stopBatch)

  const attempts = order.erpSyncAttempts + 1
  let data
  if (result.outcome === 'synced') {
    data = {
      erpSyncStatus: 'synced', erpSyncAttempts: attempts, erpSyncedAt: new Date(), erpNextAttemptAt: null,
      erpIncomingOrderId: result.erpId, erpReference: result.erpNumber.slice(0, 40), erpLastError: null,
    }
  } else if (result.outcome === 'permanent') {
    data = { erpSyncStatus: 'failed', erpSyncAttempts: attempts, erpNextAttemptAt: null, erpLastError: result.error.slice(0, MAX_ERROR_LENGTH) }
  } else {
    data = {
      erpSyncAttempts: attempts,
      erpNextAttemptAt: new Date(Date.now() + nextRetryDelay(attempts)),
      erpLastError: result.error.slice(0, MAX_ERROR_LENGTH),
    }
  }
  return (await record(claim, data)) ? result.outcome : 'lost-lease'
}

/** Sends up to `batchSize` due orders, one after the other. Returns counts per outcome. */
export async function runOnce(client, { batchSize, leaseMs, keepGoing = () => true }) {
  const counts = { synced: 0, retry: 0, permanent: 0, 'lost-lease': 0 }
  for (let i = 0; i < batchSize && keepGoing(); i++) {
    const claim = await claimNext(leaseMs)
    if (!claim) break
    counts[await processClaim(claim, client)]++
    if (claim.stopBatch) break // ERP down or account refused: the other orders would fail the same way
  }
  return counts
}
