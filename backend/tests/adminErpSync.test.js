// W4: the admin screen for the ERP sync: statuses and errors, and re-sending a failed order.
import { test, before, after, beforeEach } from 'node:test'
import assert from 'node:assert/strict'
import { prisma, createCatalogFixture, orderData, createAdminSession, startApp } from './helpers.js'
import { startFakeErp } from './fakeErp.js'

const { createPurchaseOrder } = await import('../src/services/purchaseOrders.service.js')
const { ErpClient } = await import('../src/services/erpSync/erpClient.js')
const { runOnce } = await import('../src/services/erpSync/outbox.js')

let fixture, admin, app, erp
before(async () => {
  fixture = await createCatalogFixture()
  admin = await createAdminSession()
  app = await startApp()
  erp = await startFakeErp()
})
after(async () => {
  await app?.close()
  await erp?.close()
  await admin?.cleanup()
  await fixture?.cleanup()
  await prisma.$disconnect()
})
beforeEach(async () => {
  await prisma.purchaseOrder.updateMany({ where: { erpSyncStatus: 'pending' }, data: { erpSyncStatus: null } })
})

const reference = (id) => `SF-${String(id).padStart(6, '0')}`
const call = (path, { method = 'GET', cookie = admin.cookie, origin = app.origin } = {}) => fetch(`${app.origin}${path}`, {
  method,
  redirect: 'manual',
  headers: { Accept: 'application/json', ...(cookie ? { Cookie: cookie } : {}), ...(origin ? { Origin: origin } : {}), ...(method === 'POST' ? { 'Content-Type': 'application/json' } : {}) },
  body: method === 'POST' ? '{}' : undefined,
})
const json = async (res) => ({ status: res.status, body: await res.json() })

/** One order in each sync state. */
async function ordersInEveryState() {
  const make = async (data) => {
    const { order } = await createPurchaseOrder(orderData(fixture))
    if (data) await prisma.purchaseOrder.update({ where: { id: order.id }, data })
    return order.id
  }
  return {
    fresh: await make(null),
    retrying: await make({ erpSyncAttempts: 2, erpLastError: 'ERP unreachable: ECONNREFUSED', erpLastAttemptAt: new Date(), erpNextAttemptAt: new Date(Date.now() + 600_000) }),
    failed: await make({ erpSyncStatus: 'failed', erpSyncAttempts: 1, erpLastError: 'ERP refused the order (HTTP 400): Validation failed. [Phone]', erpNextAttemptAt: null }),
    synced: await make({ erpSyncStatus: 'synced', erpSyncAttempts: 1, erpSyncedAt: new Date(), erpReference: 'WEB-000777', erpIncomingOrderId: 777, erpNextAttemptAt: null }),
    old: await make({ erpSyncStatus: null, erpNextAttemptAt: null }),
  }
}

test('the screen and its API need an admin session; writes also need the site origin', async () => {
  assert.equal((await call('/api/admin/erp-sync', { cookie: null })).status, 401)
  assert.equal((await call('/api/admin/erp-sync/1/retry', { method: 'POST', cookie: null })).status, 401)
  assert.equal((await call('/api/admin/erp-sync/1/retry', { method: 'POST', origin: null })).status, 403)

  const page = await call('/admin/erp-sync', { cookie: null })
  assert.equal(page.status, 302)
  assert.equal(page.headers.get('location'), '/admin/login')
  const signedIn = await call('/admin/erp-sync')
  assert.equal(signedIn.status, 200)
  assert.match(await signedIn.text(), /مزامنة طلبات الموقع مع ERP/)
})

test('statuses, counts and errors are listed, and each filter shows the right orders', async () => {
  const ids = await ordersInEveryState()
  const list = async (status) => (await json(await call(`/api/admin/erp-sync?status=${status}&pageSize=100`))).body
  const idsOf = (body) => body.data.map((r) => r.id)

  const all = await list('all')
  for (const id of Object.values(ids)) assert.ok(idsOf(all).includes(id))
  const { counts, sync } = all.meta
  assert.equal(counts.attention, counts.failed + counts.retrying)
  assert.ok(counts.failed >= 1 && counts.retrying >= 1 && counts.synced >= 1 && counts.not_queued >= 1)
  assert.equal(sync.enabled, false) // ERP_SYNC_ENABLED is off by default
  assert.ok(sync.oldestPendingAt)

  assert.deepEqual(idsOf(await list('failed')).filter((id) => Object.values(ids).includes(id)), [ids.failed])
  assert.deepEqual(idsOf(await list('retrying')).filter((id) => Object.values(ids).includes(id)), [ids.retrying])
  assert.deepEqual(idsOf(await list('synced')).filter((id) => Object.values(ids).includes(id)), [ids.synced])
  assert.deepEqual(idsOf(await list('not_queued')).filter((id) => Object.values(ids).includes(id)), [ids.old])
  assert.deepEqual(idsOf(await list('attention')).filter((id) => Object.values(ids).includes(id)).sort(), [ids.retrying, ids.failed].sort())
  assert.deepEqual(idsOf(await list('pending')).filter((id) => Object.values(ids).includes(id)).sort(), [ids.fresh, ids.retrying].sort())

  const failedRow = all.data.find((r) => r.id === ids.failed)
  assert.match(failedRow.erpLastError, /HTTP 400/)
  assert.equal(all.data.find((r) => r.id === ids.synced).erpReference, 'WEB-000777')

  // search by the customer's reference
  const found = await json(await call(`/api/admin/erp-sync?search=${reference(ids.failed)}`))
  assert.deepEqual(idsOf(found.body), [ids.failed])

  assert.equal((await call('/api/admin/erp-sync?status=bogus')).status, 400)
})

test('re-sending a failed order puts it back in the queue, and the worker then delivers it once', async () => {
  const { failed } = await ordersInEveryState()
  const before = await prisma.purchaseOrder.findUnique({ where: { id: failed }, include: { items: true } })

  const { status, body } = await json(await call(`/api/admin/erp-sync/${failed}/retry`, { method: 'POST' }))
  assert.equal(status, 200)
  assert.equal(body.data.erpSyncStatus, 'pending')
  const after1 = await prisma.purchaseOrder.findUnique({ where: { id: failed }, include: { items: true } })
  assert.ok(after1.erpNextAttemptAt <= new Date())
  // only the sync columns change: the order's business status and content stay as they were
  assert.equal(after1.status, before.status)
  assert.deepEqual(after1.items, before.items)
  assert.equal(after1.customerName, before.customerName)

  const client = new ErpClient({ baseUrl: erp.url, email: 'site@test.local', password: 'right-password', timeoutMs: 1_000 })
  await runOnce(client, { batchSize: 50, leaseMs: 60_000 })
  const done = await prisma.purchaseOrder.findUnique({ where: { id: failed } })
  assert.equal(done.erpSyncStatus, 'synced')
  assert.equal(done.erpLastError, null)
  assert.equal(erp.postsFor(done.publicId), 1)
})

test('"send now" on an order waiting for its next retry makes it due at once', async () => {
  const { retrying } = await ordersInEveryState()
  assert.equal((await call(`/api/admin/erp-sync/${retrying}/retry`, { method: 'POST' })).status, 200)
  const row = await prisma.purchaseOrder.findUnique({ where: { id: retrying } })
  assert.equal(row.erpSyncStatus, 'pending')
  assert.ok(row.erpNextAttemptAt <= new Date())
  assert.equal(row.erpSyncAttempts, 2, 'the attempt history is kept')
})

test('re-sending is refused for orders already in the ERP, older orders, orders being sent, and unknown orders', async () => {
  const { synced, old, fresh } = await ordersInEveryState()
  await prisma.purchaseOrder.update({ where: { id: fresh }, data: { erpLockedUntil: new Date(Date.now() + 60_000) } })

  for (const [id, expected] of [[synced, 409], [old, 409], [fresh, 409], [2_000_000_000, 404]]) {
    const { status, body } = await json(await call(`/api/admin/erp-sync/${id}/retry`, { method: 'POST' }))
    assert.equal(status, expected, `${id}: ${body.message}`)
    assert.equal(body.success, false)
  }
  assert.equal((await prisma.purchaseOrder.findUnique({ where: { id: synced } })).erpSyncStatus, 'synced')
  assert.equal((await prisma.purchaseOrder.findUnique({ where: { id: old } })).erpSyncStatus, null)
  assert.equal((await call('/api/admin/erp-sync/abc/retry', { method: 'POST' })).status, 400)
})

test('a row being sent right now is flagged for the screen', async () => {
  const { fresh } = await ordersInEveryState()
  await prisma.purchaseOrder.update({ where: { id: fresh }, data: { erpLockedUntil: new Date(Date.now() + 60_000) } })
  const { body } = await json(await call(`/api/admin/erp-sync?search=${reference(fresh)}`))
  assert.equal(body.data[0].sending, true)
})
