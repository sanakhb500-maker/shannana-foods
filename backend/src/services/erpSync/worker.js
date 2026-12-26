// Runs the outbox in the background of the web server, only when ERP_SYNC_ENABLED=true.
import { ErpClient } from './erpClient.js'
import { runOnce } from './outbox.js'

export function createErpSyncWorker({ env, client, log = console }) {
  const erp = client ?? new ErpClient({
    baseUrl: env.ERP_API_URL,
    email: env.ERP_API_EMAIL,
    password: env.ERP_API_PASSWORD,
    timeoutMs: env.ERP_REQUEST_TIMEOUT_MS,
  })
  // Long enough for one order (sign-in + send, each with its timeout), short enough that a crashed worker's order
  // is picked up again soon after a restart.
  let timer = null
  let running = null
  let stopped = true
  // on shutdown, finish the order in hand but claim no new one
  const options = { batchSize: env.ERP_SYNC_BATCH_SIZE, leaseMs: 3 * env.ERP_REQUEST_TIMEOUT_MS + 30_000, keepGoing: () => !stopped }

  async function tick() {
    try {
      const counts = await runOnce(erp, options)
      const busy = counts.synced + counts.retry + counts.permanent + counts['lost-lease']
      if (busy) {
        log.log(`ERP sync: ${counts.synced} sent, ${counts.retry} to retry, ${counts.permanent} failed (needs review), ${counts['lost-lease']} skipped`)
      }
      // a full batch means more may be waiting: go again right away
      return busy === options.batchSize
    } catch (error) {
      log.error(`ERP sync: ${error?.message?.trim().split('\n').pop() ?? error}`)
      return false
    }
  }

  function schedule(delay) {
    if (stopped) return
    timer = setTimeout(async () => {
      running = tick()
      const more = await running
      running = null
      schedule(more ? 0 : env.ERP_SYNC_INTERVAL_MS)
    }, delay)
    timer.unref?.()
  }

  return {
    start() {
      if (!stopped) return
      stopped = false
      log.log(`ERP sync: on (${env.ERP_API_URL}, every ${env.ERP_SYNC_INTERVAL_MS / 1000} s)`)
      schedule(1_000)
    },
    /** Stops scheduling and waits for the order in progress, if any. */
    async stop() {
      stopped = true
      clearTimeout(timer)
      if (running) await running
    },
    tick,
  }
}
