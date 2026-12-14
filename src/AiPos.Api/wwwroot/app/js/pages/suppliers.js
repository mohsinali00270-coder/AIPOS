import { icon, esc, money, compact, status, $, on, drawer, modal, toast, dataTable, debounce, initials } from '../ui.js';
import { suppliers, products, purchaseOrders } from '../data.js';

export default function render(el, ctx) {
  const f = { q: '', city: '' };
  el.innerHTML = `
  <div class="page-head">
    <div><div class="crumb">Catalog & stock</div><h1>Suppliers</h1><p>Vendor contacts, performance, payment terms and balances.</p></div>
    <div class="actions"><button class="btn primary" data-new>${icon('plus', 16)} Add supplier</button></div>
  </div>
  <div class="grid g-4">
    ${[['Active suppliers', suppliers.filter((s) => s.status === 'Active').length, 'truck', 's1'], ['Spend (12 months)', compact(suppliers.reduce((a, s) => a + s.spend, 0)), 'wallet', 's5'],
      ['Payables outstanding', compact(suppliers.reduce((a, s) => a + s.balance, 0)), 'receipt', 's2'], ['Avg on-time delivery', Math.round(suppliers.reduce((a, s) => a + s.onTime, 0) / suppliers.length) + '%', 'clock', 's3']]
      .map(([l, v, i, c]) => `<div class="card kpi"><div class="kpi-top"><span class="kpi-label">${l}</span><span class="kpi-icon" style="background:color-mix(in srgb, var(--${c}) 12%, white);color:var(--${c})">${icon(i, 18)}</span></div><div class="kpi-value">${v}</div></div>`).join('')}
  </div>
  <div class="card mt">
    <div class="toolbar"><div class="input-icon">${icon('search', 18)}<input class="input" data-q placeholder="Search supplier or contact" aria-label="Search suppliers"></div>
      <select class="select" data-city aria-label="City"><option value="">All cities</option>${[...new Set(suppliers.map((s) => s.city))].map((c) => `<option>${c}</option>`).join('')}</select></div>
    <div data-table></div>
  </div>`;

  const filtered = () => suppliers.filter((s) => (!f.q || (s.name + s.contact).toLowerCase().includes(f.q.toLowerCase())) && (!f.city || s.city === f.city));
  const table = dataTable($('[data-table]', el), {
    rows: filtered(), onRow: open,
    columns: [
      { key: 'name', label: 'Supplier', sort: true, render: (s) => `<div class="cell-main"><span class="avatar sm soft">${initials(s.name)}</span><div><b>${esc(s.name)}</b><small>${esc(s.contact)} · ${esc(s.phone)}</small></div></div>` },
      { key: 'city', label: 'City', sort: true }, { key: 'products', label: 'Products', num: true, sort: true },
      { key: 'leadTime', label: 'Lead time', num: true, sort: true, render: (s) => `${s.leadTime} days` },
      { key: 'onTime', label: 'On-time', sort: true, render: (s) => `<div class="row"><div class="meter ${s.onTime >= 92 ? 'good' : s.onTime >= 85 ? 'warn' : 'bad'}" style="width:70px"><span style="width:${s.onTime}%"></span></div><span class="tnum">${s.onTime}%</span></div>` },
      { key: 'terms', label: 'Terms' }, { key: 'balance', label: 'Balance due', num: true, sort: true, render: (s) => money(s.balance) },
      { key: 'status', label: 'Status', render: (s) => status(s.status) },
    ],
  });
  $('[data-q]', el).addEventListener('input', debounce((e) => { f.q = e.target.value; table.setRows(filtered()); }));
  $('[data-city]', el).addEventListener('change', (e) => { f.city = e.target.value; table.setRows(filtered()); });
  on(el, 'click', '[data-new]', () => modal({
    title: 'Add supplier', body: `<div class="form-grid"><div class="field full"><label>Company name</label><input class="input" autofocus></div><div class="field"><label>Contact person</label><input class="input"></div>
      <div class="field"><label>Phone</label><input class="input" type="tel" placeholder="+92"></div><div class="field"><label>NTN</label><input class="input"></div><div class="field"><label>Payment terms</label><select class="select"><option>Net 30</option><option>Net 15</option><option>COD</option></select></div></div>`,
    foot: '<button class="btn" data-close>Cancel</button><button class="btn primary" data-ok>Save supplier</button>',
    onMount: ({ el: m, close }) => on(m, 'click', '[data-ok]', () => { close(); toast('Supplier added'); }),
  }));

  function open(s) {
    const items = products.filter((p) => p.supplier === s.name);
    const pos = purchaseOrders.filter((p) => p.supplier === s.name);
    drawer({
      wide: true, title: esc(s.name), subtitle: `${esc(s.city)} · ${s.terms} · rating ${s.rating} ★`,
      body: `<div class="stat-mini"><div><small>12-mo spend</small><b>${compact(s.spend)}</b></div><div><small>On-time</small><b>${s.onTime}%</b></div><div><small>Balance</small><b>${compact(s.balance)}</b></div></div>
        <div class="stack" style="margin:20px 0"><div class="row">${icon('user', 16)} ${esc(s.contact)}</div><div class="row">${icon('phone', 16)} ${esc(s.phone)}</div><div class="row">${icon('mail', 16)} orders@${s.name.toLowerCase().replace(/[^a-z]/g, '')}.pk</div></div>
        <h4 style="font-size:14px;margin-bottom:8px">Products supplied (${items.length})</h4>
        <ul class="list card" style="box-shadow:none">${items.map((p) => `<li><span class="thumb" style="width:32px;height:32px;font-size:16px">${p.emoji}</span><div class="grow"><b>${esc(p.name)}</b><small>Cost ${money(p.cost)}</small></div>${status(p.status)}</li>`).join('') || '<li class="subtle">None yet</li>'}</ul>
        <h4 style="font-size:14px;margin:20px 0 8px">Recent purchase orders</h4>
        <ul class="list card" style="box-shadow:none">${pos.map((p) => `<li><div class="grow"><b class="mono">${p.id}</b><small>${p.date}</small></div><b class="tnum">${compact(p.total)}</b>${status(p.status)}</li>`).join('') || '<li class="subtle">No orders</li>'}</ul>`,
      foot: `<button class="btn" data-close>Close</button><a class="btn primary" href="#/purchases">${icon('plus', 16)} New PO</a>`,
    });
  }
}
