import { icon, esc, money, num, compact, status, $, $$, on, modal, toast, dataTable, debounce, downloadCsv } from '../ui.js';
import { products, categories, stores } from '../data.js';

export default function render(el, ctx) {
  const f = { q: '', cat: '', status: '', tab: 'levels' };
  const low = products.filter((p) => p.status === 'Low stock').length, out = products.filter((p) => p.status === 'Out of stock').length;
  const soon = products.filter((p) => p.expiry && (new Date(p.expiry) - new Date(2026, 11, 14)) / 864e5 < 45);

  el.innerHTML = `
  <div class="page-head">
    <div><div class="crumb">Catalog & stock · ${esc(ctx.storeName())}</div><h1>Inventory</h1><p>Track stock on hand, days of cover, expiry and movements in real time.</p></div>
    <div class="actions">
      <button class="btn" data-count>${icon('clipboard', 16)} Stock count</button>
      <button class="btn" data-transfer>${icon('transfer', 16)} Transfer</button>
      <button class="btn primary" data-adjust>${icon('plus', 16)} Adjust stock</button>
    </div>
  </div>
  <div class="grid g-kpi">
    ${[['Stock value (cost)', compact(products.reduce((a, p) => a + p.cost * p.stock, 0)), 'wallet', 'var(--s1)', ''],
      ['Units on hand', num(products.reduce((a, p) => a + p.stock, 0)), 'layers', 'var(--s3)', ''],
      ['Low stock', low, 'alert', 'var(--warn)', 'Low stock'], ['Out of stock', out, 'x', 'var(--bad)', 'Out of stock'],
      ['Expiring ≤ 45 days', soon.length, 'clock', 'var(--s2)', 'expiry']]
      .map(([l, v, i, c, filt]) => `<button class="card kpi" style="text-align:left;cursor:pointer" data-kpi="${filt}"><div class="kpi-top"><span class="kpi-label">${l}</span><span class="kpi-icon" style="background:color-mix(in srgb, ${c} 12%, white);color:${c}">${icon(i, 18)}</span></div><div class="kpi-value">${v}</div><div class="kpi-foot">${filt ? 'Click to filter' : 'All locations'}</div></button>`).join('')}
  </div>

  <div class="ai-banner mt" style="margin-bottom:0">
    <span class="ai-ico">${icon('brain', 20)}</span>
    <div class="txt"><b>AI inventory prediction</b><span>${products.filter((p) => p.daysCover <= 7).length} items will run out within 7 days. Reordering now avoids an estimated <b>Rs 3.4L</b> in lost sales.</span></div>
    <a class="btn ai sm" href="#/ai">${icon('sparkles', 14)} See recommendations</a>
  </div>

  <div class="card mt">
    <div class="tabs" style="padding:0 16px;margin:0">${[['levels', 'Stock levels'], ['expiry', 'Expiry tracking'], ['moves', 'Movements'], ['transfers', 'Transfers']].map(([k, l]) => `<button data-tab="${k}" class="${k === 'levels' ? 'on' : ''}">${l}</button>`).join('')}</div>
    <div data-pane></div>
  </div>`;

  const pane = $('[data-pane]', el);
  let table;
  const filtered = () => products.filter((p) => {
    const q = f.q.toLowerCase();
    return (!q || p.name.toLowerCase().includes(q) || p.sku.toLowerCase().includes(q)) && (!f.cat || p.category === f.cat) && (!f.status || p.status === f.status);
  });

  function levels() {
    pane.innerHTML = `<div class="toolbar">
      <div class="input-icon">${icon('search', 18)}<input class="input" data-q placeholder="Search product or SKU" value="${esc(f.q)}" aria-label="Search inventory"></div>
      <select class="select" data-f="cat" aria-label="Category"><option value="">All categories</option>${categories.map((c) => `<option ${f.cat === c ? 'selected' : ''}>${c}</option>`).join('')}</select>
      <div class="seg">${['', 'In stock', 'Low stock', 'Out of stock'].map((s) => `<button data-st="${s}" class="${f.status === s ? 'on' : ''}">${s || 'All'}</button>`).join('')}</div>
      <span class="grow"></span><button class="btn sm" data-csv>${icon('download', 14)} CSV</button></div><div data-table></div>`;
    table = dataTable($('[data-table]', pane), {
      pageSize: 12, rows: filtered(),
      columns: [
        { key: 'name', label: 'Product', sort: true, render: (p) => `<div class="cell-main"><span class="thumb">${p.emoji}</span><div><b>${esc(p.name)}</b><small class="mono">${p.sku}</small></div></div>` },
        { key: 'category', label: 'Category', sort: true },
        { key: 'stock', label: 'On hand', num: true, sort: true, render: (p) => `<b>${num(p.stock)}</b>` },
        { key: 'reorder', label: 'Reorder at', num: true, sort: true },
        { key: 'daysCover', label: 'Days of cover', sort: true, render: (p) => { const d = p.daysCover, c = d === 0 ? 'bad' : d <= 7 ? 'warn' : 'good'; return `<div class="row"><div class="meter ${c}" style="width:90px"><span style="width:${Math.min(100, (d / 30) * 100)}%"></span></div><span class="tnum" style="font-size:12.5px">${d}d</span></div>`; } },
        { key: 'value', label: 'Value', num: true, sort: (p) => p.cost * p.stock, render: (p) => money(p.cost * p.stock) },
        { key: 'status', label: 'Status', sort: true, render: (p) => status(p.status) },
        { key: 'a', label: '', render: (p) => `<button class="btn sm" data-adj="${p.id}">Adjust</button>` },
      ],
    });
    $('[data-q]', pane).addEventListener('input', debounce((e) => { f.q = e.target.value; table.setRows(filtered()); }));
  }
  function expiry() {
    const rows = products.filter((p) => p.expiry).map((p) => ({ ...p, days: Math.round((new Date(p.expiry) - new Date(2026, 11, 14)) / 864e5) })).sort((a, b) => a.days - b.days);
    pane.innerHTML = '<div data-table></div>';
    dataTable($('[data-table]', pane), {
      rows, pageSize: 12,
      columns: [
        { key: 'name', label: 'Product', render: (p) => `<div class="cell-main"><span class="thumb">${p.emoji}</span><div><b>${esc(p.name)}</b><small>Batch B-2026-${p.id.slice(1)}</small></div></div>` },
        { key: 'category', label: 'Category' }, { key: 'stock', label: 'Qty', num: true },
        { key: 'expiry', label: 'Expires', sort: true }, { key: 'days', label: 'Days left', num: true, sort: true, render: (p) => `<b style="color:${p.days < 30 ? 'var(--bad)' : p.days < 60 ? 'var(--warn)' : 'inherit'}">${p.days}</b>` },
        { key: 's', label: 'Status', render: (p) => status(p.days < 30 ? 'Expiring' : 'Healthy') },
        { key: 'a', label: '', render: (p) => p.days < 60 ? `<button class="btn sm" data-markdown="${esc(p.name)}">${icon('tag', 14)} Markdown 20%</button>` : '' },
      ],
    });
  }
  function moves() {
    const types = [['Sale', 'Grocery'], ['Purchase receipt', ''], ['Adjustment', ''], ['Transfer out', ''], ['Return', '']];
    const rows = products.slice(0, 18).map((p, i) => { const [t] = types[i % 5]; const q = t === 'Sale' || t === 'Transfer out' ? -((i * 7) % 23 + 1) : (i * 11) % 60 + 6;
      return { id: 'M' + i, when: `14 Dec, ${String(15 - (i >> 2)).padStart(2, '0')}:${String((i * 13) % 60).padStart(2, '0')}`, product: `${p.emoji} ${p.name}`, type: t, qty: q, store: stores[i % 5].name, ref: t === 'Sale' ? 'INV-' + (88412 - i) : t === 'Purchase receipt' ? 'PO-' + (24120 + i) : 'ADJ-' + (900 + i), by: ['Kashif Nawaz', 'Talha Saeed', 'Nadia Shah'][i % 3] }; });
    pane.innerHTML = '<div data-table></div>';
    dataTable($('[data-table]', pane), { rows, pageSize: 12, columns: [
      { key: 'when', label: 'Time' }, { key: 'product', label: 'Product', render: (r) => `<b>${esc(r.product)}</b>` }, { key: 'type', label: 'Type', render: (r) => `<span class="badge plain">${r.type}</span>` },
      { key: 'qty', label: 'Qty', num: true, render: (r) => `<b style="color:${r.qty < 0 ? 'var(--bad)' : 'var(--good)'}">${r.qty > 0 ? '+' : ''}${r.qty}</b>` },
      { key: 'store', label: 'Store' }, { key: 'ref', label: 'Reference', render: (r) => `<span class="mono">${r.ref}</span>` }, { key: 'by', label: 'User' }] });
  }
  function transfers() {
    const rows = [['TR-3391', 'Gulberg Flagship', 'F-7 Markaz', 9, 240, 'Pending approval'], ['TR-3390', 'Clifton Block 4', 'DHA Phase 5', 4, 96, 'In transit'], ['TR-3389', 'DHA Phase 5', 'Johar Town Café', 6, 120, 'Received'], ['TR-3388', 'Gulberg Flagship', 'Clifton Block 4', 12, 410, 'Received'], ['TR-3387', 'F-7 Markaz', 'Gulberg Flagship', 3, 36, 'Cancelled']]
      .map(([id, from, to, skus, units, st]) => ({ id, from, to, skus, units, st }));
    pane.innerHTML = '<div data-table></div>';
    dataTable($('[data-table]', pane), { rows, columns: [
      { key: 'id', label: 'Transfer', render: (r) => `<b class="mono">${r.id}</b>` }, { key: 'from', label: 'From' }, { key: 'to', label: 'To', render: (r) => `${icon('arrowRight', 14, 'style="vertical-align:-2px;color:var(--text-3)"')} ${esc(r.to)}` },
      { key: 'skus', label: 'SKUs', num: true }, { key: 'units', label: 'Units', num: true }, { key: 'st', label: 'Status', render: (r) => status(r.st) }] });
  }
  const tabs = { levels, expiry, moves, transfers };
  levels();

  on(el, 'click', '[data-tab]', (e, b) => { f.tab = b.dataset.tab; $$('[data-tab]', el).forEach((x) => x.classList.toggle('on', x === b)); tabs[f.tab](); });
  on(el, 'click', '[data-st]', (e, b) => { f.status = b.dataset.st; $$('[data-st]', el).forEach((x) => x.classList.toggle('on', x === b)); table.setRows(filtered()); });
  on(el, 'change', '[data-f]', (e, s) => { f[s.dataset.f] = s.value; table.setRows(filtered()); });
  on(el, 'click', '[data-kpi]', (e, b) => {
    const k = b.dataset.kpi; if (!k) return;
    if (k === 'expiry') { $('[data-tab="expiry"]', el).click(); return; }
    f.status = k; $('[data-tab="levels"]', el).click();
  });
  on(el, 'click', '[data-csv]', () => downloadCsv('inventory.csv', filtered(), [{ key: 'sku', label: 'SKU' }, { key: 'name', label: 'Product' }, { key: 'stock', label: 'On hand' }, { key: 'reorder', label: 'Reorder level' }, { key: 'status', label: 'Status' }]));
  on(el, 'click', '[data-markdown]', (e, b) => toast(`Markdown for ${b.dataset.markdown} sent for approval`));
  on(el, 'click', '[data-adj]', (e, b) => adjust(products.find((p) => p.id === b.dataset.adj)));
  on(el, 'click', '[data-adjust]', () => adjust());
  on(el, 'click', '[data-transfer]', () => modal({
    title: 'New stock transfer', subtitle: 'Move stock between locations. Transfers above Rs 50,000 need approval.',
    body: `<div class="form-grid"><div class="field"><label>From</label><select class="select">${stores.map((s) => `<option>${esc(s.name)}</option>`).join('')}</select></div>
      <div class="field"><label>To</label><select class="select">${stores.map((s, i) => `<option ${i === 3 ? 'selected' : ''}>${esc(s.name)}</option>`).join('')}</select></div>
      <div class="field full"><label>Products</label><select class="select">${products.map((p) => `<option>${esc(p.name)} (${p.stock} on hand)</option>`).join('')}</select></div>
      <div class="field"><label>Quantity</label><input class="input" type="number" value="24"></div><div class="field"><label>Expected arrival</label><input class="input" type="date" value="2026-12-16"></div></div>`,
    foot: '<button class="btn" data-close>Cancel</button><button class="btn primary" data-ok>Create transfer</button>',
    onMount: ({ el: m, close }) => on(m, 'click', '[data-ok]', () => { close(); toast('Transfer TR-3392 created'); }),
  }));
  on(el, 'click', '[data-count]', () => modal({
    title: 'Start stock count', subtitle: 'Counts freeze nothing — sales during the count are reconciled automatically.',
    body: `<div class="form-grid"><div class="field"><label>Store</label><select class="select">${stores.map((s) => `<option>${esc(s.name)}</option>`).join('')}</select></div>
      <div class="field"><label>Scope</label><select class="select"><option>Full count</option><option>Cycle count (ABC — A items)</option>${categories.map((c) => `<option>Category: ${c}</option>`).join('')}</select></div>
      <div class="field full"><label>Assign to</label><select class="select"><option>Talha Saeed</option><option>Kashif Nawaz</option></select></div><div class="field full"><label class="row"><input type="checkbox" checked> Blind count (hide expected quantities)</label></div></div>`,
    foot: '<button class="btn" data-close>Cancel</button><button class="btn primary" data-ok>Start count</button>',
    onMount: ({ el: m, close }) => on(m, 'click', '[data-ok]', () => { close(); toast('Stock count SC-118 started — counters notified on handhelds'); }),
  }));

  function adjust(p) {
    modal({
      title: 'Adjust stock', subtitle: p ? `${p.emoji} ${esc(p.name)} · ${p.stock} on hand` : 'Record damage, expiry, theft or a recount',
      body: `<div class="form-grid">${p ? '' : `<div class="field full"><label>Product</label><select class="select">${products.map((x) => `<option>${esc(x.name)}</option>`).join('')}</select></div>`}
        <div class="field"><label>Type</label><select class="select"><option>Remove (−)</option><option>Add (+)</option><option>Set exact quantity</option></select></div>
        <div class="field"><label>Quantity</label><input class="input" type="number" value="1" min="0" autofocus></div>
        <div class="field full"><label>Reason</label><select class="select"><option>Damaged</option><option>Expired</option><option>Theft / shrinkage</option><option>Recount correction</option><option>Internal use</option></select></div>
        <div class="field full"><label>Note</label><textarea class="input" placeholder="Optional details for the audit log"></textarea></div></div>`,
      foot: '<button class="btn" data-close>Cancel</button><button class="btn primary" data-ok>Save adjustment</button>',
      onMount: ({ el: m, close }) => on(m, 'click', '[data-ok]', () => { close(); toast('Adjustment saved and logged to audit trail'); }),
    });
  }
}
