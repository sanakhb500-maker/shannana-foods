// Shared setup for the backend tests (node:test, real PostgreSQL).
//
// The tests write to a database, so they only ever run against a dedicated test database:
//   TEST_DATABASE_URL must be set and its database name must end with "_test".
// The production/development DATABASE_URL (or backend/.env) is never used.
// Prepare the test database once with:  DATABASE_URL=$TEST_DATABASE_URL npx prisma migrate deploy
import fs from 'node:fs'
import path from 'node:path'
import crypto from 'node:crypto'
import { fileURLToPath } from 'node:url'

const testUrl = process.env.TEST_DATABASE_URL
if (!testUrl) throw new Error('TEST_DATABASE_URL is not set (a PostgreSQL database whose name ends with _test).')
const dbName = new URL(testUrl).pathname.replace(/^\//, '')
if (!dbName.endsWith('_test')) throw new Error(`Refusing to run tests on database "${dbName}": its name must end with _test.`)

// Set before any application module is imported (env.js validates process.env once, at import time).
process.env.DATABASE_URL = testUrl
process.env.NODE_ENV = 'test'
process.env.JWT_SECRET ??= crypto.randomBytes(32).toString('hex')
process.env.WHATSAPP_NUMBER ??= '963900000000'
process.env.ORDER_WHATSAPP_NUMBER ??= '963900000001'

export const { prisma } = await import('../src/config/prisma.js')

// Fail early and clearly when the test database is behind the migrations in the repository.
const migrationsDir = path.join(path.dirname(fileURLToPath(import.meta.url)), '..', 'prisma', 'migrations')
const expected = fs.readdirSync(migrationsDir).filter((name) => /^\d{14}_/.test(name))
const applied = (await prisma.$queryRaw`SELECT migration_name FROM _prisma_migrations WHERE finished_at IS NOT NULL`)
  .map((row) => row.migration_name)
const missing = expected.filter((name) => !applied.includes(name))
if (missing.length) throw new Error(`Test database is missing migrations: ${missing.join(', ')}. Run prisma migrate deploy on it first.`)

/** A form token that is already old enough to pass the minimum fill time. */
export function agedFormToken(ageMs = 5_000) {
  const key = crypto.createHmac('sha256', process.env.JWT_SECRET).update('sf-form-token-v1').digest()
  const ts = Date.now() - ageMs
  return `${ts}.${crypto.createHmac('sha256', key).update(String(ts)).digest('base64url')}`
}

const runId = crypto.randomBytes(4).toString('hex')

/** Creates an active category with two products (one sold by carton of 12). Returns ids and a cleanup function. */
export async function createCatalogFixture() {
  const category = await prisma.category.create({ data: { name: `Test category ${runId}`, slug: `test-cat-${runId}` } })
  const cartonProduct = await prisma.product.create({
    data: { name: `منتج كرتون ${runId}`, slug: `test-carton-${runId}`, categoryId: category.id, cartonUnits: 12, imageUrl: '/img/products/test.png' },
  })
  const unitProduct = await prisma.product.create({
    data: { name: `منتج مفرد ${runId}`, slug: `test-unit-${runId}`, categoryId: category.id, imageUrl: '/img/products/test.png' },
  })
  return {
    category,
    cartonProduct,
    unitProduct,
    async cleanup() {
      await prisma.purchaseOrder.deleteMany({ where: { items: { some: { productId: { in: [cartonProduct.id, unitProduct.id] } } } } })
      await prisma.product.deleteMany({ where: { categoryId: category.id } })
      await prisma.category.delete({ where: { id: category.id } })
    },
  }
}

/** A valid order body, as the validator would hand it to the service. */
export function orderData(fixture, overrides = {}) {
  return {
    customerName: 'عميل تجريبي',
    phone: '+963933000000',
    businessName: 'محل تجريبي',
    city: 'دمشق',
    items: [
      { productId: fixture.cartonProduct.id, cartonQuantity: 2, unitQuantity: 3 },
      { productId: fixture.unitProduct.id, cartonQuantity: 0, unitQuantity: 5 },
    ],
    ...overrides,
  }
}

/** An active admin account in the test database and a session cookie for it, signed by the site's own session code. */
export async function createAdminSession() {
  const { default: argon2 } = await import('argon2')
  const { signSession, COOKIE_NAME } = await import('../src/services/auth.service.js')
  const user = await prisma.user.create({
    data: { name: 'Test admin', email: `admin-${crypto.randomBytes(4).toString('hex')}@test.local`, passwordHash: await argon2.hash(crypto.randomBytes(16).toString('hex')) },
  })
  return {
    user,
    cookie: `${COOKIE_NAME}=${signSession(user)}`,
    cleanup: () => prisma.user.delete({ where: { id: user.id } }),
  }
}

/** Starts the site on a random local port. */
export async function startApp() {
  const { createApp } = await import('../src/app.js')
  const server = createApp().listen(0, '127.0.0.1')
  await new Promise((resolve) => server.once('listening', resolve))
  return { origin: `http://127.0.0.1:${server.address().port}`, close: () => new Promise((resolve) => server.close(resolve)) }
}
