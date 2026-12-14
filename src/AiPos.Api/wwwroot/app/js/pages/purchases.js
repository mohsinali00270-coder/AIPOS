import { icon, esc, money, num, compact, status, $, $$, on, drawer, modal, toast, dataTable, debounce } from '../ui.js';
import { purchaseOrders, suppliers, stores, products } from '../data.js';

const STAGES = ['Draft', 'Pending approval', 'Approved', 'Sent', 'Partially received', 'Received'];

export default function render(el, ctx) {
  const f = { q: '', status: '', supplier: '' };
  const openValue = purchaseOrders.filter((p) => !['Received', 'Cancelled'].includes(p.status)).reduce((a, p) => a + p.total, 0);

  el.innerHTML = `
  <div class="page-head">
    <div><div class="crumb">Catalog & stock</div><h1>Purchase orders</h1><p>Create, approve, send and receive purchase orders from your suppliers.</p></div>
    <div class="actions"><button class="btn ai" data-ai>${icon('sparkles', 16)} AI reorder</button><button class="btn primary" data-new>${icon('plus', 16)} New purchase order</button></div>
  </div>
  <div class="grid" style="grid-template-columns:repeat(auto-fit,minmax(150px,1fr))">
    ${STAGES.map((s) => { const list = purchaseOrders.filter((p) => p.status === s); return `<button class="card kpi" style="text-align:left;cursor:pointer" data-stage="${s}">
      <div class="kpi-top"><span class="kpi-label">${s}</span>${status(s).replace(esc(s), '')}</div><div class="kpi-value">${list.length}</div><div class="kpi-foot">${compact(list.reduce((a, p) => a + p.total, 0))}</div></button>`; }).join('')}
  </div>
  <div class="card mt">
    <div class="toolbar">
      <div class="input-icon">${icon('search', 18)}<input class="input" data-q placeholder="Search PO number or supplier" aria-label="Search purchase orders"></div>
      <select class="select" data-f="status" aria-label="Status"><option value="">All statuses</option>${[...STAGES, 'Cancelled'].map((s) => `<option>${s}</option>`).join('')}</select>
      <select class="select" data-f="supplier" aria-label="Supplier"><option value="">All suppliers</option>${suppliers.map((s) => `<option>${esc(s.name)}</option>`).join('')}</select>
      <span class="grow"></span><span class="muted" style="font-size:13px">Open commitments <b style="color:var(--text)">${money(openValue)}</b></span>
    </div>
    <div data-table></div>
  </div>`;

  const filtered = () => purchaseOrders.filter((p) => {
    const q = f.q.toLowerCase();
    return (!q || p.id.toLowerCase().includes(q) || p.supplier.toLowerCase().includes(q)) && (!f.status || p.status === f.status) && (!f.supplier || p.supplier === f.supplier);
  });
  const table = dataTable($('[data-table]', el), {
    rows: filtered(), onRow: openPO,
    columns: [
      { key: 'id', label: 'PO number', sort: true, render: (p) => `<b class="mono">${p.id}</b>${p.ai ? ` <span class="badge brand plain" title="Drafted by AI">${icon('sparkles', 12)} AI</span>` : ''}` },
      { key: 'supplier', label: 'Supplier', sort: true, render: (p) => `<b>${esc(p.supplier)}</b>` },
      { key: 'store', label: 'Deliver to', sort: true },
      { key: 'date', label: 'Ordered', sort: true },
      { key: 'expected', label: 'Expected', sort: true },
      { key: 'items', label: 'Items', num: true, sort: true },
      { key: 'total', label: 'Total', num: true, sort: true, render: (p) => `<b>${money(p.total)}</b>` },
      { key: 'status', label: 'Status', sort: true, render: (p) => `${status(p.status)}${p.status === 'Partially received' ? `<div class="meter warn" style="margin-top:6px;width:90px"><span style="width:${p.received}%"></span></div>` : ''}` },
    ],
  });
  const apply = () => table.setRows(filtered());
  $('[data-q]', el).addEventListener('input', debounce((e) => { f.q = e.target.value; apply(); }));
  on(el, 'change', '[data-f]', (e, s) => { f[s.dataset.f] = s.value; apply(); });
  on(el, 'click', '[data-stage]', (e, b) => { f.status = f.status === b.dataset.stage ? '' : b.dataset.stage; $('[data-f="status"]', el).value = f.status; apply(); });
  on(el, 'click', '[data-new]', () => newPO(false));
  on(el, 'click', '[data-ai]', () => newPO(true));

  function openPO(po) {
    const sup = suppliers.find((s) => s.name === po.supplier) || suppliers[0];
    const lines = products.filter((p) => p.supplier === po.supplier).concat(products).slice(0, Math.min(5, po.items)).map((p, i) => ({ p, qty: 12 * (i + 2) }));
    const idx = STAGES.indexOf(po.status);
    drawer({
      wide: true, title: `${po.id}`, subtitle: `${esc(po.supplier)} · ${esc(po.store)}`,
      body: `
        <div class="row between" style="margin-bottom:12px">${status(po.status)}<b style="font-size:20px" class="tnum">${money(po.total)}</b></div>
        <div class="stepper" aria-label="Progress">${STAGES.map((s, i) => `<span class="${po.status === 'Cancelled' ? '' : i < idx || po.status === 'Received' ? 'done' : i === idx ? 'cur' : ''}" title="${s}"></span>`).join('')}</div>
        <div class="row between subtle" style="font-size:11.5px;margin-top:6px"><span>Draft</span><span>Received</span></div>
        <div class="stat-mini" style="margin:20px 0"><div><small>Ordered</small><b>${po.date}</b></div><div><small>Expected</small><b>${po.expected}</b></div><div><small>Terms</small><b>${sup.terms}</b></div></div>
        <h4 style="font-size:14px;margin-bottom:8px">Line items</h4>
        <div class="card" style="box-shadow:none"><table class="tbl"><thead><tr><th>Product</th><th class="num">Qty</th><th class="num">Unit cost</th><th class="num">Total</th></tr></thead>
          <tbody>${lines.map(({ p, qty }) => `<tr><td>${p.emoji} ${esc(p.name)}</td><td class="num">${qty}</td><td class="num">${money(p.cost)}</td><td class="num">${money(p.cost * qty)}</td></tr>`).join('')}</tbody></table></div>
        <h4 style="font-size:14px;margin:20px 0 12px">Activity</h4>
        <ul class="timeline">
          <li><span class="tdot good"></span><b>Created by ${esc(po.by)}</b><br><small class="subtle">${po.date} 10:14</small></li>
          ${idx >= 1 || po.status === 'Received' ? `<li><span class="tdot ${idx === 1 ? 'warn' : 'good'}"></span><b>${idx === 1 ? 'Waiting for approval — Area Manager' : 'Approved by Ayesha Khan'}</b><br><small class="subtle">Workflow: Large purchase order approval</small></li>` : ''}
          ${idx >= 3 || po.status === 'Received' ? '<li><span class="tdot good"></span><b>Sent to supplier by email & WhatsApp</b><br><small class="subtle">Supplier acknowledged</small></li>' : ''}
          ${po.status === 'Received' || po.status === 'Partially received' ? `<li><span class="tdot ${po.status === 'Received' ? 'good' : 'warn'}"></span><b>${po.received}% received at ${esc(po.store)}</b><br><small class="subtle">GRN-${po.id.slice(3)}</small></li>` : ''}
        </ul>`,
      foot: po.status === 'Pending approval' ? '<button class="btn danger" data-act="Rejected">Reject</button><button class="btn success" data-act="Approved">Approve</button>'
        : ['Approved', 'Sent', 'Partially received'].includes(po.status) ? `<button class="btn" data-act="pdf">${icon('download', 16)} PDF</button><button class="btn primary" data-act="Received">${icon('check', 16)} Receive goods</button>`
        : `<button class="btn" data-act="pdf">${icon('download', 16)} PDF</button><button class="btn" data-act="dup">${icon('copy', 16)} Duplicate</button>`,
      onMount: ({ el: d, close }) => on(d, 'click', '[data-act]', (e, b) => {
        const a = b.dataset.act;
        if (a === 'pdf') return toast(`${po.id}.pdf downloaded`);
        if (a === 'dup') { close(); return toast(`Draft copy of ${po.id} created`); }
        po.status = a; if (a === 'Received') po.received = 100; close(); apply(); toast(`${po.id} ${a.toLowerCase()}`);
      }),
    });
  }

  function newPO(ai) {
    const lines = (ai ? products.filter((p) => p.status !== 'In stock') : products.slice(0, 3)).slice(0, 6).map((p) => ({ p, qty: ai ? Math.max(24, Math.ceil(((p.sold30 / 30) * 14 - p.stock) / 12) * 12) : 12 }));
    modal({
      wide: true, title: ai ? `${icon('sparkles', 18, 'style="color:var(--brand);vertical-align:-3px"')} AI-recommended purchase order` : 'New purchase order',
      subtitle: ai ? 'Quantities cover 14 days of forecast demand plus supplier lead time. Edit anything before saving.' : 'Add items, then submit for approval or send to the supplier.',
      body: `<div class="form-grid" style="margin-bottom:16px">
          <div class="field"><label>Supplier</label><select class="select">${suppliers.map((s) => `<option>${esc(s.name)}</option>`).join('')}</select></div>
          <div class="field"><label>Deliver to</label><select class="select">${stores.map((s) => `<option>${esc(s.name)}</option>`).join('')}</select></div></div>
        <div class="card" style="box-shadow:none"><div class="table-wrap"><table class="tbl"><thead><tr><th>Product</th>${ai ? '<th class="num">On hand</th><th class="num">Forecast 14d</th>' : ''}<th class="num" style="width:110px">Order qty</th><th class="num">Line total</th></tr></thead>
        <tbody>${lines.map(({ p, qty }, i) => `<tr><td>${p.emoji} ${esc(p.name)}</td>${ai ? `<td class="num">${p.stock}</td><td class="num">${Math.round((p.sold30 / 30) * 14)}</td>` : ''}
          <td class="num"><input class="input" type="number" data-line="${i}" value="${qty}" style="height:34px;text-align:right" aria-label="Order quantity"></td><td class="num" data-lt="${i}">${money(p.cost * qty)}</td></tr>`).join('')}</tbody></table></div>
          <div class="row between" style="padding:12px 16px;border-top:1px solid var(--border)"><span class="muted">Total</span><b data-pot style="font-size:18px"></b></div></div>`,
      foot: '<button class="btn" data-close>Cancel</button><button class="btn" data-save="Draft">Save draft</button><button class="btn primary" data-save="Pending approval">Submit for approval</button>',
      onMount: ({ el: m, close }) => {
        const calc = () => { let t = 0; $$('[data-line]', m).forEach((inp) => { const l = lines[+inp.dataset.line]; l.qty = +inp.value || 0; t += l.qty * l.p.cost; $(`[data-lt="${inp.dataset.line}"]`, m).textContent = money(l.qty * l.p.cost); }); $('[data-pot]', m).textContent = money(t); return t; };
        m.addEventListener('input', calc); calc();
        on(m, 'click', '[data-save]', (e, b) => {
          const id = 'PO-' + (24136 + purchaseOrders.length);
          purchaseOrders.unshift({ id, supplier: $('select', m).value, store: $$('select', m)[1].value, date: '2026-12-14', expected: '2026-12-19', items: lines.length, total: calc(), status: b.dataset.save, received: 0, by: 'Ayesha Khan', ai });
          close(); apply(); toast(`${id} ${b.dataset.save === 'Draft' ? 'saved as draft' : 'submitted for approval'}`);
        });
      },
    });
  }
}
