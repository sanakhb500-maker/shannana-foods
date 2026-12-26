// W1: idempotent guest orders + ERP outbox fields. Runs against a real PostgreSQL test database (see helpers.js).
import { test, before, after } from 'node:test'
import assert from 'node:assert/strict'
import crypto from 'node:crypto'
import { prisma, createCatalogFixture, orderData, agedFormToken } from './helpers.js'

const { createPurchaseOrder, PurchaseOrderConflictError, PurchaseOrderValidationError, requestFingerprint } =
  await import('../src/services/purchaseOrders.service.js')
const { env } = await import('../src/config/env.js')
const { createApp } = await import('../src/app.js')

let fixture
before(async () => { fixture = await createCatalogFixture() })
after(async () => {
  await fixture?.cleanup()
  await prisma.$disconnect()
})

const countByRequest = (clientRequestId) => prisma.purchaseOrder.count({ where: { clientRequestId } })

test('ERP sync is off unless explicitly enabled', () => {
  assert.equal(process.env.ERP_SYNC_ENABLED, undefined)
  assert.equal(env.ERP_SYNC_ENABLED, false)
})

test('a new order is queued for the ERP outbox in the same transaction, with a stable public id', async () => {
  const { order, replayed } = await createPurchaseOrder(orderData(fixture))
  assert.equal(replayed, false)
  assert.match(order.publicId, /^[0-9a-f-]{36}$/)
  const row = await prisma.purchaseOrder.findUnique({ where: { id: order.id }, include: { items: true } })
  assert.equal(row.erpSyncStatus, 'pending')
  assert.equal(row.erpSyncAttempts, 0)
  assert.ok(row.erpNextAttemptAt instanceof Date)
  assert.equal(row.erpSyncedAt, null)
  assert.equal(row.clientRequestId, null)
  assert.equal(row.status, 'new')
  // existing behaviour kept: totals computed on the server, no price, no stock change
  const carton = row.items.find((i) => i.productId === fixture.cartonProduct.id)
  assert.equal(carton.totalUnits, 2 * 12 + 3)
  assert.equal(carton.unitsPerCarton, 12)
  assert.equal(carton.unitPrice, null)
})

test('without clientRequestId (older pages) every submission is a new order, as before', async () => {
  const a = await createPurchaseOrder(orderData(fixture))
  const b = await createPurchaseOrder(orderData(fixture))
  assert.notEqual(a.order.id, b.order.id)
  assert.notEqual(a.order.publicId, b.order.publicId)
})

test('a retried submission with the same clientRequestId returns the saved order and creates nothing', async () => {
  const clientRequestId = crypto.randomUUID()
  const first = await createPurchaseOrder(orderData(fixture, { clientRequestId }))
  const second = await createPurchaseOrder(orderData(fixture, { clientRequestId }))
  assert.equal(first.replayed, false)
  assert.equal(second.replayed, true)
  assert.equal(second.order.id, first.order.id)
  assert.equal(second.order.publicId, first.order.publicId)
  assert.equal(await countByRequest(clientRequestId), 1)
})

test('the fingerprint ignores item order and empty optional fields', async () => {
  const base = orderData(fixture)
  const reordered = { ...base, items: [...base.items].reverse(), area: '', email: undefined }
  assert.equal(requestFingerprint(base), requestFingerprint(reordered))
  const clientRequestId = crypto.randomUUID()
  const first = await createPurchaseOrder({ ...base, clientRequestId })
  const again = await createPurchaseOrder({ ...reordered, clientRequestId })
  assert.equal(again.order.id, first.order.id)
})

test('the same clientRequestId with different content is refused and nothing new is saved', async () => {
  const clientRequestId = crypto.randomUUID()
  const first = await createPurchaseOrder(orderData(fixture, { clientRequestId }))
  await assert.rejects(
    createPurchaseOrder(orderData(fixture, { clientRequestId, customerNote: 'كمية مختلفة' })),
    (error) => error instanceof PurchaseOrderConflictError && error.existingOrderId === first.order.id,
  )
  assert.equal(await countByRequest(clientRequestId), 1)
})

test('parallel duplicate submissions save exactly one order', async () => {
  const clientRequestId = crypto.randomUUID()
  const results = await Promise.all(Array.from({ length: 8 }, () => createPurchaseOrder(orderData(fixture, { clientRequestId }))))
  const ids = new Set(results.map((r) => r.order.id))
  assert.equal(ids.size, 1)
  assert.equal(results.filter((r) => !r.replayed).length, 1)
  assert.equal(await countByRequest(clientRequestId), 1)
})

test('a refused submission does not use up its clientRequestId', async () => {
  const clientRequestId = crypto.randomUUID()
  await prisma.product.update({ where: { id: fixture.unitProduct.id }, data: { isActive: false } })
  try {
    await assert.rejects(createPurchaseOrder(orderData(fixture, { clientRequestId })), PurchaseOrderValidationError)
  } finally {
    await prisma.product.update({ where: { id: fixture.unitProduct.id }, data: { isActive: true } })
  }
  assert.equal(await countByRequest(clientRequestId), 0)
  const { replayed } = await createPurchaseOrder(orderData(fixture, { clientRequestId }))
  assert.equal(replayed, false)
  assert.equal(await countByRequest(clientRequestId), 1)
})

test('the database itself rejects a request id without its fingerprint', async () => {
  const { order } = await createPurchaseOrder(orderData(fixture))
  await assert.rejects(
    prisma.$executeRaw`UPDATE purchase_orders SET client_request_id = ${crypto.randomUUID()}::uuid WHERE id = ${order.id}`,
    /purchase_orders_client_request_pair_chk/,
  )
})

test('HTTP: 201 on first submit, 200 with the same reference on retry, 409 on reuse with other content', async () => {
  const server = createApp().listen(0, '127.0.0.1')
  await new Promise((resolve) => server.once('listening', resolve))
  const origin = `http://127.0.0.1:${server.address().port}`
  const post = (body) => fetch(`${origin}/api/purchase-orders`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', Accept: 'application/json', Origin: origin },
    body: JSON.stringify({ lang: 'ar', formToken: agedFormToken(), website: '', ...body }),
  })
  try {
    const clientRequestId = crypto.randomUUID()
    const body = { ...orderData(fixture), clientRequestId: clientRequestId.toUpperCase() } // case does not matter

    const first = await post(body)
    assert.equal(first.status, 201)
    const firstJson = await first.json()
    assert.match(firstJson.data.order.reference, /^SF-\d{6,}$/)

    const retry = await post(body)
    assert.equal(retry.status, 200)
    const retryJson = await retry.json()
    assert.equal(retryJson.data.order.reference, firstJson.data.order.reference)
    assert.ok(retryJson.data.order.whatsappUrl.startsWith('https://wa.me/'))

    const conflict = await post({ ...body, customerNote: 'تعديل بعد الإرسال' })
    assert.equal(conflict.status, 409)
    const conflictJson = await conflict.json()
    assert.equal(conflictJson.success, false)
    assert.ok(conflictJson.message.includes(firstJson.data.order.reference))

    assert.equal(await countByRequest(clientRequestId), 1)

    const invalid = await post({ ...orderData(fixture), clientRequestId: 'not-a-uuid' })
    assert.equal(invalid.status, 400)
  } finally {
    await new Promise((resolve) => server.close(resolve))
  }
})
