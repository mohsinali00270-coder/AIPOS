import { icon, esc, compact, num, status, $, on, modal, toast, delta } from '../ui.js';
import { stores } from '../data.js';
import { barChart } from '../charts.js';

export default function render(el, ctx) {
  el.innerHTML = `
  <div class="page-head">
    <div><div class="crumb">Business</div><h1>Stores</h1><p>Locations, registers and month-to-date performance.</p></div>
    <div class="actions"><button class="btn primary" data-new>${icon('plus', 16)} Add store</button></div>
  </div>
  <div class="grid g-4">
    ${[['Locations', stores.length, 'store'], ['Registers', stores.reduce((a, s) => a + s.registers, 0), 'pos'], ['Staff', stores.reduce((a, s) => a + s.staff, 0), 'users'], ['MTD sales', compact(stores.reduce((a, s) => a + s.sales, 0)), 'dollar']]
      .map(([l, v, i]) => `<div class="card kpi"><div class="kpi-top"><span class="kpi-label">${l}</span><span class="kpi-icon" style="background:var(--brand-50);color:var(--brand)">${icon(i, 18)}</span></div><div class="kpi-value">${v}</div></div>`).join('')}
  </div>
  <div class="grid g-3 mt">${stores.map((s) => { const p = Math.round((s.sales / s.target) * 100); return `<div class="card store-card">
    <div class="hero" style="background:linear-gradient(120deg, color-mix(in srgb, ${s.color} 85%, #000) 0%, ${s.color} 60%, color-mix(in srgb, ${s.color} 50%, #fff) 100%)">
      <div style="position:absolute;inset:auto 16px 12px 16px;color:#fff" class="row between"><div><b style="font-size:16px">${esc(s.name)}</b><div style="font-size:12px;opacity:.85">${icon('map', 12, 'style="vertical-align:-1px"')} ${esc(s.city)} · ${s.code}</div></div><span class="badge" style="background:rgba(255,255,255,.2);color:#fff">${s.status}</span></div></div>
    <div class="card-body">
      <div class="row between" style="margin-bottom:12px"><span class="muted" style="font-size:13px">${esc(s.type)} · ${esc(s.manager)}</span>${delta(s.growth)}</div>
      <div class="stat-mini"><div><small>MTD sales</small><b>${compact(s.sales)}</b></div><div><small>Orders</small><b>${num(s.orders)}</b></div><div><small>Margin</small><b>${s.margin}%</b></div></div>
      <div class="row" style="margin-top:14px"><div class="meter ${p >= 100 ? 'good' : p >= 90 ? '' : 'warn'}" style="flex:1"><span style="width:${Math.min(100, p)}%"></span></div><small class="tnum">${p}% of ${compact(s.target)}</small></div>
      <div class="row" style="margin-top:14px"><span class="subtle" style="font-size:12.5px;flex:1">${s.registers} registers · ${s.staff} staff</span><button class="btn sm" data-view="${s.id}">Manage</button></div>
    </div></div>`; }).join('')}</div>
  <div class="card mt"><div class="card-head"><div><h3>Sales vs target</h3><p>Month to date</p></div><div class="legend"><span><span class="swatch" style="background:var(--s1)"></span>Sales</span><span><span class="swatch" style="background:var(--s4)"></span>Target</span></div></div><div class="card-body"><div data-c></div></div></div>`;

  barChart($('[data-c]', el), { labels: stores.map((s) => s.name), series: [{ name: 'Sales', color: 'var(--s1)', values: stores.map((s) => s.sales) }, { name: 'Target', color: 'var(--s4)', values: stores.map((s) => s.target) }] });
  on(el, 'click', '[data-view]', (e, b) => { const s = stores.find((x) => x.id === b.dataset.view); modal({
    title: esc(s.name), subtitle: `${s.code} · ${esc(s.city)}`,
    body: `<h4 style="font-size:14px;margin-bottom:8px">Registers</h4><ul class="list card" style="box-shadow:none">${Array.from({ length: s.registers }, (_, i) => `<li>${icon('pos', 18)}<div class="grow"><b>Register ${String(i + 1).padStart(2, '0')}</b><small>${i % 3 === 2 ? 'Closed' : 'Open · shift since 08:00'}</small></div>${status(i % 3 === 2 ? 'Off' : 'Open')}</li>`).join('')}</ul>
      <div class="form-grid" style="margin-top:16px"><div class="field"><label>Store manager</label><input class="input" value="${esc(s.manager)}"></div><div class="field"><label>Monthly target (Rs)</label><input class="input" type="number" value="${s.target}"></div></div>`,
    foot: '<button class="btn" data-close>Close</button><button class="btn primary" data-close>Save</button>' }); });
  on(el, 'click', '[data-new]', () => modal({
    title: 'Add store', subtitle: 'Your Business plan includes up to 10 stores (5 used).',
    body: `<div class="form-grid"><div class="field full"><label>Store name</label><input class="input" autofocus></div><div class="field"><label>Code</label><input class="input" placeholder="e.g. LHR-MM"></div><div class="field"><label>City</label><input class="input"></div>
      <div class="field"><label>Type</label><select class="select"><option>Supermarket</option><option>Pharmacy</option><option>Grocery</option><option>Restaurant</option><option>Express</option></select></div><div class="field"><label>Registers</label><input class="input" type="number" value="2"></div></div>`,
    foot: '<button class="btn" data-close>Cancel</button><button class="btn primary" data-ok>Create store</button>',
    onMount: ({ el: m, close }) => on(m, 'click', '[data-ok]', () => { close(); toast('Store created'); }),
  }));
}
