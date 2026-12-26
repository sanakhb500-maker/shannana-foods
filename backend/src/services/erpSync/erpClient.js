// Talks to the ERP's integration API with an Integration-role account.
// Every answer is turned into one of three outcomes, which decide what the outbox does with the order:
//   synced    – the ERP has stored it (201 the first time, 200 when it was already there)
//   retry     – temporary or configuration problem: send again later (network, timeout, 5xx, 429, sign-in, 401/403/404);
//               when the ERP cannot be reached or refuses the account, `stopBatch` ends the round for the other orders too
//   permanent – the ERP refused this order's content (400) or holds other content under its id (409): needs a person
// Error texts are short technical descriptions; they never contain customer data or the password.

const TOKEN_MARGIN_MS = 5 * 60_000
// After a refused sign-in (wrong password, rate limit, locked account) the client waits before trying again:
// 1 min, 2, 4, 8, then every 15 min. Retrying at once would only lock the account (5 failures = 15 min in the ERP).
const SIGN_IN_COOLDOWN_MS = 60_000
const MAX_SIGN_IN_COOLDOWN_MS = 15 * 60_000

export class ErpClient {
  constructor({ baseUrl, email, password, timeoutMs = 15_000, fetchImpl = globalThis.fetch }) {
    this.baseUrl = baseUrl.replace(/\/+$/, '')
    this.email = email
    this.password = password
    this.timeoutMs = timeoutMs
    this.fetch = fetchImpl
    this.token = null
    this.tokenExpiresAt = 0
    this.signInFailures = 0
    this.signInBlockedUntil = 0
    this.lastSignInError = ''
  }

  async #request(path, { method = 'GET', body, token } = {}) {
    const headers = { Accept: 'application/json', 'X-Lang': 'en' }
    if (body !== undefined) headers['Content-Type'] = 'application/json'
    if (token) headers.Authorization = `Bearer ${token}`
    let response
    try {
      response = await this.fetch(`${this.baseUrl}${path}`, {
        method,
        headers,
        body: body === undefined ? undefined : JSON.stringify(body),
        signal: AbortSignal.timeout(this.timeoutMs),
        redirect: 'error',
      })
    } catch (error) {
      const reason = error?.name === 'TimeoutError' ? `timeout after ${this.timeoutMs} ms` : (error?.cause?.code ?? error?.cause?.message ?? error?.message ?? 'network error')
      return { status: 0, json: null, networkError: String(reason).slice(0, 100) }
    }
    let json = null
    try { json = await response.json() } catch { /* not JSON (proxy error page, empty body) */ }
    return { status: response.status, json }
  }

  async #signIn() {
    const res = await this.#request('/api/v1/auth/token', { method: 'POST', body: { email: this.email, password: this.password } })
    const token = res.json?.data?.token
    if (res.status !== 200 || typeof token !== 'string') {
      this.token = null
      if (res.networkError) return { ok: false, error: `ERP unreachable (sign-in): ${res.networkError}` }
      this.signInFailures++
      this.signInBlockedUntil = Date.now() + Math.min(SIGN_IN_COOLDOWN_MS * 2 ** (this.signInFailures - 1), MAX_SIGN_IN_COOLDOWN_MS)
      this.lastSignInError = `ERP sign-in refused (HTTP ${res.status})`
      return { ok: false, error: this.lastSignInError }
    }
    this.signInFailures = 0
    this.signInBlockedUntil = 0
    const expires = Date.parse(res.json.data.expiresAt)
    this.token = token
    this.tokenExpiresAt = Number.isFinite(expires) ? expires - TOKEN_MARGIN_MS : Date.now() + 30 * 60_000
    return { ok: true }
  }

  async #ensureToken() {
    if (this.token && Date.now() < this.tokenExpiresAt) return { ok: true }
    if (Date.now() < this.signInBlockedUntil) return { ok: false, error: `${this.lastSignInError}; waiting before the next sign-in` }
    return this.#signIn()
  }

  /** Sends one order. Safe to call again for the same order: the ERP answers with the stored one. */
  async sendIncomingOrder(payload) {
    for (let attempt = 1; attempt <= 2; attempt++) {
      const auth = await this.#ensureToken()
      // without a session no order can go through: stop this round instead of trying every order
      if (!auth.ok) return { outcome: 'retry', error: auth.error, stopBatch: true }

      const res = await this.#request('/api/v1/integration/incoming-orders', { method: 'POST', body: payload, token: this.token })
      if (res.status === 401 && attempt === 1) { this.token = null; continue } // token expired or revoked: sign in once more

      if (res.status === 200 || res.status === 201) {
        const data = res.json?.data
        if (!Number.isInteger(data?.id) || typeof data?.number !== 'string') {
          return { outcome: 'retry', error: `ERP answered HTTP ${res.status} without an order id` }
        }
        return { outcome: 'synced', erpId: data.id, erpNumber: data.number, replayed: res.status === 200 }
      }
      if (res.status === 400 || res.status === 409) {
        return { outcome: 'permanent', error: `ERP refused the order (HTTP ${res.status}): ${summarize(res.json)}` }
      }
      if (res.status === 0) return { outcome: 'retry', error: `ERP unreachable: ${res.networkError}`, stopBatch: true }
      return { outcome: 'retry', error: `ERP answered HTTP ${res.status}` }
    }
    return { outcome: 'retry', error: 'ERP refused the token (HTTP 401)', stopBatch: true }
  }
}

/** The ERP's message and the names of the fields it rejected; field values are left out. */
function summarize(json) {
  const message = typeof json?.message === 'string' ? json.message : 'no message'
  const fields = json?.errors && typeof json.errors === 'object' ? Object.keys(json.errors).slice(0, 10).join(', ') : ''
  return (fields ? `${message} [${fields}]` : message).slice(0, 300)
}
