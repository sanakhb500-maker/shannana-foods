(() => {
  const { $, h, api, toast, initShell } = window.Admin

  const STATUS_LABELS = {
    pending: 'بانتظار الإرسال',
    retrying: 'تُعاد المحاولة',
    synced: 'وصل إلى ERP',
    failed: 'فشل — يحتاج مراجعة',
    not_queued: 'قديم، خارج المزامنة',
  }
  const numberFormat = new Intl.NumberFormat('ar-SY')
  const dateFormat = new Intl.DateTimeFormat('ar-SY', { dateStyle: 'medium', timeStyle: 'short' })

  let page = 1
  const pageSize = 20
  let meta = { page: 1, pageSize, total: 0, totalPages: 1 }
  let searchTimer = 0
  let requestSequence = 0

  const referenceOf = (id) => `SF-${String(id).padStart(6, '0')}`
  const formatNumber = (value) => numberFormat.format(Number(value || 0))
  const formatDate = (value) => {
    if (!value) return '—'
    const date = new Date(value)
    return Number.isNaN(date.getTime()) ? '—' : dateFormat.format(date)
  }

  const syncKey = (row) => (row.erpSyncStatus === 'pending' && row.erpSyncAttempts > 0 ? 'retrying' : row.erpSyncStatus ?? 'not_queued')

  // الخطأ التقني يُعرض كما هو، ومعه شرح عربي لما يعنيه وما يجب فعله.
  function explainError(error) {
    if (!error) return ''
    if (/HTTP 409/.test(error)) return 'في ERP طلب بنفس المعرّف لكن بمحتوى مختلف. يلزم التحقق في ERP قبل إعادة الإرسال، وإلا سيفشل مجددًا.'
    if (/HTTP 400/.test(error)) return 'رفض ERP بيانات هذا الطلب (الحقول بين القوسين). يحتاج مراجعة تقنية قبل إعادة الإرسال.'
    if (/sign-in refused|refused the token|HTTP 401/.test(error)) return 'رفض ERP حساب الربط (كلمة مرور خاطئة أو حساب مقفل). راجعي إعدادات ERP_API_* على الخادم.'
    if (/HTTP 403/.test(error)) return 'حساب الربط لا يملك دور Integration في ERP.'
    if (/unreachable|timeout/.test(error)) return 'تعذّر الوصول إلى ERP. ستُعاد المحاولة تلقائيًا.'
    if (/HTTP (5\d\d|429)/.test(error)) return 'خطأ مؤقت في ERP. ستُعاد المحاولة تلقائيًا.'
    return ''
  }

  function statusCell(row) {
    const key = syncKey(row)
    return h('td', { 'data-label': 'حالة الإرسال' },
      h('span', { class: `badge po-status sync-status sync-${key}`, text: STATUS_LABELS[key] }),
      row.sending ? h('small', { class: 'sync-sending', text: '⟳ قيد الإرسال الآن' }) : null,
    )
  }

  function attemptsCell(row) {
    if (!row.erpSyncStatus) return h('td', { 'data-label': 'المحاولات', text: '—' })
    const lines = [h('strong', { class: 'po-primary', text: formatNumber(row.erpSyncAttempts) })]
    if (row.erpLastAttemptAt) lines.push(h('small', { class: 'po-secondary', text: `آخر محاولة: ${formatDate(row.erpLastAttemptAt)}` }))
    if (row.erpSyncStatus === 'pending' && row.erpNextAttemptAt && !row.sending) {
      lines.push(h('small', { class: 'po-secondary', text: `المحاولة التالية: ${formatDate(row.erpNextAttemptAt)}` }))
    }
    return h('td', { 'data-label': 'المحاولات' }, ...lines)
  }

  function erpCell(row) {
    if (!row.erpReference) return h('td', { 'data-label': 'مرجع ERP', text: '—' })
    return h('td', { 'data-label': 'مرجع ERP' },
      h('strong', { class: 'po-primary', dir: 'ltr', text: row.erpReference }),
      h('small', { class: 'po-secondary', text: formatDate(row.erpSyncedAt) }),
    )
  }

  function errorCell(row) {
    if (!row.erpLastError || row.erpSyncStatus === 'synced') return h('td', { 'data-label': 'آخر خطأ', text: '—' })
    const hint = explainError(row.erpLastError)
    return h('td', { 'data-label': 'آخر خطأ' },
      h('code', { class: 'sync-error', text: row.erpLastError }),
      hint ? h('small', { class: 'sync-hint', text: hint }) : null,
    )
  }

  function actionCell(row) {
    const td = h('td', { 'data-label': 'إجراء' })
    if (row.erpSyncStatus === 'failed') {
      td.append(h('button', { class: 'btn btn-primary sync-action', type: 'button', text: 'إعادة الإرسال', dataset: { retry: String(row.id) }, onclick: (e) => retry(row, e.currentTarget) }))
    } else if (row.erpSyncStatus === 'pending' && row.erpSyncAttempts > 0 && !row.sending) {
      td.append(h('button', { class: 'btn btn-ghost sync-action', type: 'button', text: 'أرسل الآن', dataset: { retry: String(row.id) }, onclick: (e) => retry(row, e.currentTarget) }))
    } else {
      td.textContent = '—'
    }
    return td
  }

  function orderRow(row) {
    return h('tr', { dataset: { orderId: String(row.id) } },
      h('td', { 'data-label': 'رقم الطلب' },
        h('strong', { class: 'po-primary', text: referenceOf(row.id) }),
        h('small', { class: 'po-secondary', text: formatDate(row.createdAt) }),
      ),
      h('td', { 'data-label': 'العميل / المحل' },
        h('strong', { class: 'po-primary', text: row.customerName }),
        h('small', { class: 'po-secondary', text: row.businessName }),
      ),
      statusCell(row),
      attemptsCell(row),
      erpCell(row),
      errorCell(row),
      actionCell(row),
    )
  }

  function renderBanner(sync) {
    const banner = $('syncBanner')
    banner.hidden = false
    banner.className = 'sync-banner ' + (sync.enabled ? 'on' : 'off')
    const parts = sync.enabled
      ? [h('b', { text: 'الإرسال إلى ERP يعمل' }), ` — كل ${formatNumber(sync.intervalSeconds)} ثانية إلى `, h('span', { dir: 'ltr', text: sync.erpHost || '—' }), '.']
      : [h('b', { text: 'الإرسال إلى ERP متوقف على هذا الخادم' }), ' (ERP_SYNC_ENABLED=false). الطلبات الجديدة محفوظة وتنتظر، وستُرسل عند التفعيل.']
    if (sync.lastSyncedAt) parts.push(` آخر طلب وصل: ${formatDate(sync.lastSyncedAt)}.`)
    if (sync.oldestPendingAt) parts.push(` أقدم طلب ينتظر: ${formatDate(sync.oldestPendingAt)}.`)
    banner.replaceChildren(...parts)
  }

  function updatePagination() {
    $('pagination').hidden = meta.totalPages <= 1
    $('pageLabel').textContent = `الصفحة ${formatNumber(meta.page)} من ${formatNumber(meta.totalPages)}`
    $('prevPage').disabled = meta.page <= 1
    $('nextPage').disabled = meta.page >= meta.totalPages
  }

  async function load() {
    const seq = ++requestSequence
    $('pageError').hidden = true
    $('loading').hidden = false
    $('empty').hidden = true
    $('ordersTable').hidden = true
    const params = new URLSearchParams({ status: $('statusFilter').value, page: String(page), pageSize: String(pageSize) })
    const search = $('search').value.trim()
    if (search) params.set('search', search)
    try {
      const response = await api('/admin/erp-sync?' + params.toString())
      if (seq !== requestSequence) return
      const rows = response.data || []
      meta = response.meta
      $('rows').replaceChildren(...rows.map(orderRow))
      $('loading').hidden = true
      $('empty').hidden = rows.length !== 0
      $('ordersTable').hidden = rows.length === 0
      $('count').textContent = `إجمالي النتائج: ${formatNumber(meta.total)}`
      const counts = meta.counts || {}
      $('attentionCount').textContent = formatNumber(counts.attention)
      $('pendingCount').textContent = formatNumber(counts.pending)
      $('syncedCount').textContent = formatNumber(counts.synced)
      $('failedCount').textContent = formatNumber(counts.failed)
      for (const card of document.querySelectorAll('.sync-card')) card.classList.toggle('active', card.dataset.filter === $('statusFilter').value)
      renderBanner(meta.sync)
      updatePagination()
    } catch (error) {
      if (error.message === 'unauthorized' || seq !== requestSequence) return
      $('loading').hidden = true
      $('pageError').textContent = 'تعذّر تحميل حالة المزامنة: ' + error.message
      $('pageError').hidden = false
    }
  }

  async function retry(row, button) {
    if (row.erpSyncStatus === 'failed') {
      const hint = explainError(row.erpLastError)
      const question = `إعادة إرسال الطلب ${referenceOf(row.id)} إلى ERP؟` + (hint ? `\n\n${hint}` : '') + '\n\nإعادة الإرسال آمنة: ERP لا يحفظ الطلب مرتين.'
      if (!window.confirm(question)) return
    }
    button.disabled = true
    try {
      await api(`/admin/erp-sync/${row.id}/retry`, { method: 'POST', json: {} })
      toast(`أُعيد الطلب ${referenceOf(row.id)} إلى قائمة الإرسال`)
      await load()
    } catch (error) {
      if (error.message === 'unauthorized') return
      toast(error.message, 'err')
      button.disabled = false
      await load()
    }
  }

  function bindEvents() {
    $('refreshBtn').addEventListener('click', load)
    $('statusFilter').addEventListener('change', () => { page = 1; load() })
    for (const card of document.querySelectorAll('.sync-card')) {
      card.addEventListener('click', () => { $('statusFilter').value = card.dataset.filter; page = 1; load() })
    }
    $('search').addEventListener('input', () => {
      window.clearTimeout(searchTimer)
      searchTimer = window.setTimeout(() => { page = 1; load() }, 300)
    })
    $('prevPage').addEventListener('click', () => { if (page > 1) { page--; load() } })
    $('nextPage').addEventListener('click', () => { if (page < meta.totalPages) { page++; load() } })
  }

  async function start() {
    try {
      await initShell()
      bindEvents()
      await load()
    } catch (error) {
      if (error.message !== 'unauthorized') toast(error.message, 'err')
    }
  }

  start()
})()
