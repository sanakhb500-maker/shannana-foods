import { createHash } from 'node:crypto'
import { prisma } from '../config/prisma.js'

const MAX_INT = 2_147_483_647

export class PurchaseOrderValidationError extends Error {
  constructor(code, field = 'items') {
    super(code)
    this.name = 'PurchaseOrderValidationError'
    this.code = code
    this.field = field
  }
}

/** The same clientRequestId was already used for an order with different content. */
export class PurchaseOrderConflictError extends Error {
  constructor(existingOrderId) {
    super('CLIENT_REQUEST_CONFLICT')
    this.name = 'PurchaseOrderConflictError'
    this.code = 'CLIENT_REQUEST_CONFLICT'
    this.existingOrderId = existingOrderId
  }
}

const ORDER_RESULT_SELECT = {
  id: true,
  publicId: true,
  status: true,
  createdAt: true,
  clientRequestHash: true,
  items: {
    select: {
      productName: true,
      productNameEn: true,
      cartonQuantity: true,
      unitQuantity: true,
      unitsPerCarton: true,
      totalUnits: true,
    },
    orderBy: { id: 'asc' },
  },
}

/**
 * SHA-256 of the order content as validated (customer fields + items sorted by product).
 * Two submissions with the same clientRequestId must carry the same fingerprint to count as a retry.
 */
export function requestFingerprint(data) {
  const field = (value) => (value === undefined || value === '' ? null : value)
  const canonical = {
    customerName: field(data.customerName),
    phone: field(data.phone),
    businessName: field(data.businessName),
    city: field(data.city),
    area: field(data.area),
    address: field(data.address),
    email: field(data.email),
    whatsapp: field(data.whatsapp),
    customerNote: field(data.customerNote),
    items: [...data.items]
      .map((item) => [item.productId, item.cartonQuantity, item.unitQuantity])
      .sort((a, b) => a[0] - b[0]),
  }
  return createHash('sha256').update(JSON.stringify(canonical)).digest('hex')
}

function replayOrConflict(existing, fingerprint) {
  if (existing.clientRequestHash !== fingerprint) throw new PurchaseOrderConflictError(existing.id)
  const { clientRequestHash: _hash, ...order } = existing
  return { order, replayed: true }
}

const findByClientRequest = (clientRequestId) =>
  prisma.purchaseOrder.findUnique({ where: { clientRequestId }, select: ORDER_RESULT_SELECT })

/**
 * Save a guest purchase order and its item snapshots atomically.
 * Prices remain NULL in this phase, and inventory is never changed here.
 *
 * Idempotent when data.clientRequestId is given: a retry of the same submission returns the order already
 * saved ({ replayed: true }) instead of creating a second one; the same id with different content is refused.
 * Every new order is queued for the ERP outbox (erpSyncStatus = pending) in the same transaction; nothing is
 * sent from here, the outbox worker does that only when ERP_SYNC_ENABLED is on.
 */
export async function createPurchaseOrder(data) {
  const clientRequestId = data.clientRequestId ?? null
  const fingerprint = clientRequestId ? requestFingerprint(data) : null

  if (clientRequestId) {
    const existing = await findByClientRequest(clientRequestId)
    if (existing) return replayOrConflict(existing, fingerprint)
  }

  try {
    const order = await insertPurchaseOrder(data, clientRequestId, fingerprint)
    const { clientRequestHash: _hash, ...result } = order
    return { order: result, replayed: false }
  } catch (error) {
    // Two identical submissions raced past the lookup above: the unique index let only one in.
    if (clientRequestId && error?.code === 'P2002') {
      const existing = await findByClientRequest(clientRequestId)
      if (existing) return replayOrConflict(existing, fingerprint)
    }
    throw error
  }
}

function insertPurchaseOrder(data, clientRequestId, fingerprint) {
  return prisma.$transaction(async (tx) => {
    const productIds = data.items.map((item) => item.productId)
    const products = await tx.product.findMany({
      where: {
        id: { in: productIds },
        isActive: true,
        category: { isActive: true },
      },
      select: {
        id: true,
        name: true,
        nameEn: true,
        slug: true,
        cartonUnits: true,
      },
    })

    const productsById = new Map(products.map((product) => [product.id, product]))
    if (productsById.size !== productIds.length) {
      throw new PurchaseOrderValidationError('PRODUCT_UNAVAILABLE')
    }

    const itemSnapshots = data.items.map((item) => {
      const product = productsById.get(item.productId)
      if (item.cartonQuantity > 0 && (!Number.isInteger(product.cartonUnits) || product.cartonUnits <= 0)) {
        throw new PurchaseOrderValidationError('CARTON_NOT_AVAILABLE')
      }

      const unitsPerCarton = product.cartonUnits ?? null
      const totalUnitsBig = (BigInt(item.cartonQuantity) * BigInt(unitsPerCarton ?? 0)) + BigInt(item.unitQuantity)
      if (totalUnitsBig < 1n || totalUnitsBig > BigInt(MAX_INT)) {
        throw new PurchaseOrderValidationError('INVALID_TOTAL_QUANTITY')
      }

      return {
        productId: product.id,
        productName: product.name,
        productNameEn: product.nameEn,
        productSlug: product.slug,
        cartonQuantity: item.cartonQuantity,
        unitQuantity: item.unitQuantity,
        unitsPerCarton,
        totalUnits: Number(totalUnitsBig),
        // No quote/pricing is recorded at order-submission time.
        unitPrice: null,
        priceCurrency: null,
      }
    })

    return tx.purchaseOrder.create({
      data: {
        customerName: data.customerName,
        phone: data.phone,
        businessName: data.businessName,
        city: data.city,
        area: data.area ?? null,
        address: data.address ?? null,
        email: data.email ?? null,
        whatsapp: data.whatsapp ?? null,
        customerNote: data.customerNote ?? null,
        status: 'new',
        clientRequestId,
        clientRequestHash: fingerprint,
        erpSyncStatus: 'pending',
        erpNextAttemptAt: new Date(),
        items: { create: itemSnapshots },
      },
      select: ORDER_RESULT_SELECT,
    })
  })
}
