// A small stand-in for the ERP's integration API, with switches to make it fail the way a real network does.
// It keeps orders by externalId like the real ERP: 201 the first time, 200 for the same content again, 409 for other content.
import http from 'node:http'

export async function startFakeErp() {
  const stored = new Map() // externalId -> { id, number, body }
  const state = {
    posts: [], // every order POST received (externalId)
    signIns: 0,
    validTokens: new Set(),
    // switches for the next order POSTs
    failWith: [], // e.g. [503, 503]: answer these statuses (without storing) to the next POSTs
    dropAfterStore: 0, // store the order, then cut the connection before answering
    delayAfterStoreMs: 0, // store the order, then answer late (longer than the client's timeout)
    rejectWith: null, // 400 or 409 for every POST
    expireTokens: false, // answer 401 once to every token issued so far
  }
  let nextId = 1

  const server = http.createServer(async (req, res) => {
    const chunks = []
    for await (const chunk of req) chunks.push(chunk)
    const body = chunks.length ? JSON.parse(Buffer.concat(chunks).toString('utf8')) : null
    const send = (status, json) => { res.writeHead(status, { 'Content-Type': 'application/json' }); res.end(JSON.stringify(json)) }

    if (req.method === 'POST' && req.url === '/api/v1/auth/token') {
      state.signIns++
      if (body?.email !== 'site@test.local' || body?.password !== 'right-password') return send(401, { success: false, message: 'Invalid email or password.' })
      const token = `tok-${state.signIns}`
      state.validTokens.add(token)
      return send(200, { success: true, data: { token, expiresAt: new Date(Date.now() + 12 * 3600_000).toISOString(), roles: ['Integration'] } })
    }

    if (req.method === 'POST' && req.url === '/api/v1/integration/incoming-orders') {
      const token = (req.headers.authorization ?? '').replace(/^Bearer /, '')
      if (state.expireTokens) { state.validTokens.clear(); state.expireTokens = false }
      if (!state.validTokens.has(token)) return send(401, { success: false, message: 'Unauthorized' })
      state.posts.push(body.externalId)
      if (state.failWith.length) return send(state.failWith.shift(), { success: false, message: 'Unexpected server error.' })
      if (state.rejectWith === 400) return send(400, { success: false, message: 'Validation failed.', errors: { Phone: ["'Phone' must not be empty."] } })

      const key = body.externalId
      const content = JSON.stringify(body)
      let status = 201
      let order = stored.get(key)
      if (order) {
        if (order.content !== content || state.rejectWith === 409) {
          return send(409, { success: false, message: `Order ${order.number} was already received with different content.` })
        }
        status = 200
      } else {
        order = { id: nextId, number: `WEB-${String(nextId).padStart(6, '0')}`, content, body }
        nextId++
        stored.set(key, order)
      }
      if (state.dropAfterStore > 0) { state.dropAfterStore--; return req.socket.destroy() }
      if (state.delayAfterStoreMs) await new Promise((r) => setTimeout(r, state.delayAfterStoreMs))
      return send(status, { success: true, data: { id: order.id, number: order.number, externalId: key, status: 'Received' } })
    }
    send(404, { success: false, message: 'Not found.' })
  })

  await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve))
  return {
    url: `http://127.0.0.1:${server.address().port}`,
    stored,
    state,
    postsFor: (externalId) => state.posts.filter((id) => id === externalId).length,
    close: () => new Promise((resolve) => { server.closeAllConnections?.(); server.close(resolve) }),
  }
}
