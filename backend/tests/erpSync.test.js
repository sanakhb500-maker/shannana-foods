// W3: the outbox worker sends every order to the ERP exactly once, whatever goes wrong in between.
// Real PostgreSQL test database (see helpers.js); the ERP is a local fake (fakeErp.js) that can fail on purpose.
import { test, before, after, beforeEach } from 'node:test'
import assert from 'node:assert/strict'
import { prisma, createCatalogFixture, orderData } from './helpers.js'
import { startFakeErp } from './fakeErp.js'

const { createPurchaseOrder } = await import('../src/services/purchaseOrders.service.js')
const { ErpClient } = await import('../src/services/erpSync/erpClient.js')
const { runOnce, claimNext, processClaim, nextRetryDelay } = await import('../src/services/erpSync/outbox.js')

const LEASE_MS = 60_000
const OPTIONS = { batchSize: 50, leaseMs: LEASE_MS }

let fixture
let erp
before(async () => {
  fixture = await createCatalogFixture()
  erp = await startFakeErp()
})
after(async () => {
  await erp?.close()
  await fixture?.cleanup()
  await prisma.$disconnect()
})
// Orders left by other test files in the shared test database are taken out of the queue, so each test sees only its own.
beforeEach(async () => {
  await prisma.purchaseOrder.updateMany({ where: { erpSyncStatus: 'pending' }, data: { erpSyncStatus: null } })
  Object.assign(erp.state, { failWith: [], dropAfterStore: 0, delayAfterStoreMs: 0, rejectWith: null, expireTokens: false })
})

const client = (overrides = {}) => new ErpClient({ baseUrl: erp.url, email: 'site@test.local', password: 'right-password', timeoutMs: 1_000, ...overrides })
const newOrder = async () => (await createPurchaseOrder(orderData(fixture))).order
const row = (id) => prisma.purchaseOrder.findUnique({ where: { id } })
const makeDue = (id) => prisma.purchaseOrder.update({ where: { id }, data: { erpNextAttemptAt: new Date(Date.now() - 1000) } })

test('a new order is sent once and marked synced with the ERP number', async () => {
  const order = await newOrder()
  const counts = await runOnce(client(), OPTIONS)
  assert.equal(counts.synced, 1)

  const saved = await row(order.id)
  assert.equal(saved.erpSyncStatus, 'synced')
  assert.match(saved.erpReference, /^WEB-\d{6}$/)
  assert.equal(saved.erpIncomingOrderId, erp.stored.get(order.publicId).id)
  assert.equal(saved.erpLockedUntil, null)
  assert.equal(saved.erpLastError, null)
  assert.equal(erp.postsFor(order.publicId), 1)

  const sent = erp.stored.get(order.publicId).body
  assert.equal(sent.externalReference, `SF-${String(order.id).padStart(6, '0')}`)
  assert.equal(sent.lines.length, 2)
  assert.deepEqual(Object.keys(sent).filter((k) => /price|admin|note$/i.test(k)), ['customerNote']) // no prices, no admin note

  // nothing more to do: a second run sends nothing
  assert.equal((await runOnce(client(), OPTIONS)).synced, 0)
  assert.equal(erp.postsFor(order.publicId), 1)
})

test('ERP down: the order waits and is sent later, once', async () => {
  const order = await newOrder()
  const closed = await import('node:net').then(({ createServer }) => new Promise((resolve) => {
    const s = createServer().listen(0, '127.0.0.1', () => { const { port } = s.address(); s.close(() => resolve(port)) })
  }))
  const down = client({ baseUrl: `http://127.0.0.1:${closed}` }) // nothing listens there any more
  assert.equal((await runOnce(down, OPTIONS)).retry, 1)

  let saved = await row(order.id)
  assert.equal(saved.erpSyncStatus, 'pending')
  assert.equal(saved.erpSyncAttempts, 1)
  assert.ok(saved.erpNextAttemptAt > new Date(), 'retry is scheduled for later')
  assert.match(saved.erpLastError, /unreachable/)
  assert.equal((await runOnce(client(), OPTIONS)).synced, 0, 'not before its retry time')

  await makeDue(order.id)
  assert.equal((await runOnce(client(), OPTIONS)).synced, 1)
  saved = await row(order.id)
  assert.equal(saved.erpSyncStatus, 'synced')
  assert.equal(saved.erpSyncAttempts, 2)
  assert.equal(erp.postsFor(order.publicId), 1)
})

test('ERP error 5xx is retried', async () => {
  const order = await newOrder()
  erp.state.failWith = [503]
  assert.equal((await runOnce(client(), OPTIONS)).retry, 1)
  assert.match((await row(order.id)).erpLastError, /HTTP 503/)
  await makeDue(order.id)
  assert.equal((await runOnce(client(), OPTIONS)).synced, 1)
  assert.equal(erp.stored.size >= 1, true)
})

test('the ERP stored the order but the answer was lost: the resend gets the same order, nothing is duplicated', async () => {
  const order = await newOrder()
  erp.state.dropAfterStore = 1
  assert.equal((await runOnce(client(), OPTIONS)).retry, 1)
  assert.equal((await row(order.id)).erpSyncStatus, 'pending')

  await makeDue(order.id)
  assert.equal((await runOnce(client(), OPTIONS)).synced, 1)
  assert.equal(erp.postsFor(order.publicId), 2, 'sent twice')
  assert.equal([...erp.stored.keys()].filter((k) => k === order.publicId).length, 1, 'stored once')
  assert.equal((await row(order.id)).erpReference, erp.stored.get(order.publicId).number)
})

test('the ERP answered too late (timeout): the resend is safe too', async () => {
  const order = await newOrder()
  erp.state.delayAfterStoreMs = 1_500 // client timeout is 1 s
  assert.equal((await runOnce(client(), OPTIONS)).retry, 1)
  assert.match((await row(order.id)).erpLastError, /timeout/)
  erp.state.delayAfterStoreMs = 0
  await makeDue(order.id)
  assert.equal((await runOnce(client(), OPTIONS)).synced, 1)
  assert.equal(erp.stored.get(order.publicId).id, (await row(order.id)).erpIncomingOrderId)
})

test('an expired token is renewed once and the order still goes through', async () => {
  const order = await newOrder()
  const c = client()
  await runOnce(c, OPTIONS) // signs in
  const order2 = await newOrder()
  erp.state.expireTokens = true
  const signInsBefore = erp.state.signIns
  assert.equal((await runOnce(c, OPTIONS)).synced, 1)
  assert.equal(erp.state.signIns, signInsBefore + 1)
  assert.equal((await row(order2.id)).erpSyncStatus, 'synced')
  assert.equal((await row(order.id)).erpSyncStatus, 'synced')
})

test('a wrong password keeps orders waiting (configuration problem, not the order)', async () => {
  const order = await newOrder()
  assert.equal((await runOnce(client({ password: 'wrong' }), OPTIONS)).retry, 1)
  const saved = await row(order.id)
  assert.equal(saved.erpSyncStatus, 'pending')
  assert.match(saved.erpLastError, /sign-in refused \(HTTP 401\)/)
  assert.doesNotMatch(saved.erpLastError, /wrong/)
})

test('a refused sign-in is not hammered: one attempt per round, then a pause (the ERP would lock the account)', async () => {
  const orders = [await newOrder(), await newOrder(), await newOrder()]
  const c = client({ password: 'wrong' })
  const before = erp.state.signIns
  assert.equal((await runOnce(c, OPTIONS)).retry, 1, 'the round stops after the first order')
  assert.equal(erp.state.signIns, before + 1)
  const untouched = await prisma.purchaseOrder.count({ where: { id: { in: orders.map((o) => o.id) }, erpSyncAttempts: 0 } })
  assert.equal(untouched, 2)

  // the next rounds, right after: no new sign-in until the pause is over
  await prisma.purchaseOrder.updateMany({ where: { id: { in: orders.map((o) => o.id) } }, data: { erpNextAttemptAt: new Date(Date.now() - 1000) } })
  await runOnce(c, OPTIONS)
  await runOnce(c, OPTIONS)
  assert.equal(erp.state.signIns, before + 1)
  assert.match((await row(orders[0].id)).erpLastError, /waiting before the next sign-in/)
})

test('ERP unreachable: the round stops instead of waiting for every order to time out', async () => {
  const orders = [await newOrder(), await newOrder()]
  erp.state.delayAfterStoreMs = 1_500
  const counts = await runOnce(client(), OPTIONS)
  assert.equal(counts.retry, 1)
  assert.equal(counts.synced, 0)
  assert.equal(await prisma.purchaseOrder.count({ where: { id: { in: orders.map((o) => o.id) }, erpSyncAttempts: 0 } }), 1)
})

test('an order the ERP refuses (400) is marked failed for review, without customer data in the error', async () => {
  const order = await newOrder()
  erp.state.rejectWith = 400
  assert.equal((await runOnce(client(), OPTIONS)).permanent, 1)
  const saved = await row(order.id)
  assert.equal(saved.erpSyncStatus, 'failed')
  assert.match(saved.erpLastError, /HTTP 400/)
  assert.match(saved.erpLastError, /Phone/)
  assert.doesNotMatch(saved.erpLastError, /963933000000/)
  erp.state.rejectWith = null
  assert.equal((await runOnce(client(), OPTIONS)).synced, 0, 'a failed order is not sent again by itself')
})

test('a 409 (same id, other content in the ERP) is marked failed, not retried', async () => {
  const order = await newOrder()
  erp.state.rejectWith = 409
  erp.stored.set(order.publicId, { id: 999, number: 'WEB-000999', content: '{}', body: {} })
  assert.equal((await runOnce(client(), OPTIONS)).permanent, 1)
  assert.match((await row(order.id)).erpLastError, /HTTP 409/)
})

test('a worker that died mid-send: the order is taken over after its lease and still stored once', async () => {
  const order = await newOrder()
  // worker A claims the order, sends it, and "crashes" before recording the answer
  const claimA = await claimNext(LEASE_MS)
  assert.equal(claimA.id, order.id)
  await client().sendIncomingOrder((await import('../src/services/erpSync/outbox.js')).buildPayload(await prisma.purchaseOrder.findUnique({ where: { id: order.id }, include: { items: { orderBy: { id: 'asc' } } } })))

  // while A's lease runs, nobody else may take the order
  assert.equal(await claimNext(LEASE_MS), null)

  // the lease runs out (server restarted): worker B takes over
  await prisma.purchaseOrder.update({ where: { id: order.id }, data: { erpLockedUntil: new Date(Date.now() - 1000) } })
  assert.equal((await runOnce(client(), OPTIONS)).synced, 1)
  assert.equal(erp.postsFor(order.publicId), 2)
  assert.equal([...erp.stored.keys()].filter((k) => k === order.publicId).length, 1)

  // A comes back late: its result is not written over B's
  assert.equal(await processClaim(claimA, client()), 'lost-lease')
  assert.equal((await row(order.id)).erpSyncStatus, 'synced')
})

test('two workers at the same time send each order exactly once', async () => {
  const orders = await Promise.all(Array.from({ length: 12 }, () => newOrder()))
  const [a, b] = await Promise.all([runOnce(client(), OPTIONS), runOnce(client(), OPTIONS)])
  assert.equal(a.synced + b.synced, 12)
  for (const order of orders) assert.equal(erp.postsFor(order.publicId), 1)
})

test('orders that are not queued (older orders, already synced or failed) are never sent', async () => {
  const old = await newOrder()
  await prisma.purchaseOrder.update({ where: { id: old.id }, data: { erpSyncStatus: null } })
  assert.equal((await runOnce(client(), OPTIONS)).synced, 0)
  assert.equal(erp.postsFor(old.publicId), 0)
})

test('retry delays grow and are capped at one hour', () => {
  const mid = () => 0.5
  assert.equal(nextRetryDelay(1, mid), 30_000)
  assert.equal(nextRetryDelay(2, mid), 60_000)
  assert.equal(nextRetryDelay(5, mid), 480_000)
  assert.equal(nextRetryDelay(50, mid), 3_600_000)
  assert.ok(nextRetryDelay(1, () => 0) >= 24_000 && nextRetryDelay(1, () => 1) <= 36_000)
})
