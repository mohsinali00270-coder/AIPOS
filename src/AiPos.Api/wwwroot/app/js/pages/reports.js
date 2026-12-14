import { icon, esc, money, num, compact, $, $$, on, modal, toast, downloadCsv, sum } from '../ui.js';
import { lineChart, barChart, hbars, heatmap } from '../charts.js';
import { daily, monthly, heat, products, categories, stores, transactions } from '../data.js';

const REPORTS = [
  ['Sales summary', 'Revenue, tax, discounts and returns by day', 'chart', 'Sales'], ['Sales by product', 'Units, revenue and margin per SKU', 'box', 'Sales'],
  ['Sales by cashier', 'Performance and voids per employee', 'badge', 'Sales'], ['Payment methods', 'Cash, card and wallet reconciliation', 'card', 'Finance'],
  ['Tax (FBR) report', 'GST collected per invoice for filing', 'receipt', 'Finance'], ['Profit & loss', 'Gross profit after COGS by store', 'wallet', 'Finance'],
  ['Stock valuation', 'On-hand quantity × cost by location', 'layers', 'Inventory'], ['Dead stock', 'Items with no sales in 60+ days', 'alert', 'Inventory'],
  ['Purchase history', 'POs, receipts and supplier spend', 'truck', 'Purchasing'], ['Customer loyalty', 'Points issued, redeemed and liability', 'star', 'Customers'],
  ['Shift & cash variance', 'Opening, closing and variance per register', 'clock', 'Operations'], ['Audit log', 'Every change with user and before/after values', 'shield', 'Operations'],
];

export default function render(el, ctx) {
  const rev = sum(daily, (d) => d.revenue), prof = sum(daily, (d) => d.profit), ord = sum(daily, (d) => d.orders);
  const pay = ['Cash', 'Card', 'JazzCash', 'Easypaisa'].map((m, i) => ({ label: m, value: Math.round(rev * [0.46, 0.33, 0.13, 0.08][i]), color: `var(--s${i + 1})` }));

  el.innerHTML = `
  <div class="page-head">
    <div><div class="crumb">Intelligence · ${esc(ctx.storeName())}</div><h1>Reports & analytics</h1><p>Understand sales, margin, customers and operations — and export anything.</p></div>
    <div class="actions">
      <div class="seg" role="tablist" aria-label="Date range">${['Today', '7D', '30D', 'QTD', 'YTD'].map((r) => `<button data-r="${r}" class="${r === '30D' ? 'on' : ''}">${r}</button>`).join('')}</div>
      <button class="btn" data-export>${icon('download', 16)} Export</button>
      <button class="btn ai" data-ask>${icon('sparkles', 16)} Ask a question</button>
    </div>
  </div>
  <div class="grid g-4">
    ${[['Net revenue', compact(rev), 8.4], ['Gross profit', compact(prof), 6.1], ['Orders', num(ord), 4.7], ['Avg basket', money(rev / ord), 3.5]]
      .map(([l, v, d]) => `<div class="card kpi"><div class="kpi-label">${l}</div><div class="kpi-value">${v}</div><div class="kpi-foot"><span>vs previous 30 days</span><span class="delta up">${icon('up', 14)}${d}%</span></div></div>`).join('')}
  </div>
  <div class="grid g-main mt">
    <div class="card"><div class="card-head"><div><h3>Revenue by month</h3><p>2026 vs 2025</p></div><div class="legend"><span><span class="swatch" style="background:var(--s1)"></span>2026</span><span><span class="swatch" style="background:var(--s2)"></span>2025</span></div></div>
      <div class="card-body"><div data-c="monthly"></div></div></div>
    <div class="card"><div class="card-head"><div><h3>Payment methods</h3><p>Share of revenue · 30 days</p></div></div>
      <div class="card-body">${hbars(pay)}<div class="subtle" style="font-size:12px;margin-top:10px">Digital wallets grew 31% month-on-month.</div></div></div>
  </div>
  <div class="grid g-2 mt">
    <div class="card"><div class="card-head"><div><h3>Busiest hours</h3><p>Orders by weekday and hour · darker = more orders</p></div></div><div class="card-body">${heatmap(heat.days, heat.hours, heat.matrix)}</div></div>
    <div class="card"><div class="card-head"><div><h3>Revenue by store</h3><p>Month to date</p></div></div><div class="card-body"><div data-c="stores"></div></div></div>
  </div>
  <div class="grid g-2 mt">
    <div class="card"><div class="card-head"><div><h3>Category margin</h3><p>Gross margin % · 30 days</p></div></div>
      <div class="card-body">${hbars(categories.map((c) => { const ps = products.filter((p) => p.category === c); return { label: c, value: sum(ps, (p) => (p.price - p.cost) * p.sold30) / sum(ps, (p) => p.price * p.sold30) * 100 }; }).sort((a, b) => b.value - a.value), { fmt: (v) => v.toFixed(1) + '%', color: 'var(--s3)' })}</div></div>
    <div class="card"><div class="card-head"><div><h3>Orders per day</h3><p>Last 30 days</p></div></div><div class="card-body"><div data-c="orders"></div></div></div>
  </div>

  <div class="row between mt" style="margin-top:28px;margin-bottom:12px"><h2 style="font-size:18px">Report library</h2>
    <div class="input-icon" style="width:280px">${icon('search', 18)}<input class="input" data-rq placeholder="Find a report" aria-label="Find a report"></div></div>
  <div class="grid g-3" data-lib></div>`;

  barChart($('[data-c="monthly"]', el), { labels: monthly.map((m) => m.label), series: [{ name: '2026', color: 'var(--s1)', values: monthly.map((m) => m.revenue) }, { name: '2025', color: 'var(--s2)', values: monthly.map((m) => m.lastYear) }] });
  barChart($('[data-c="stores"]', el), { labels: stores.map((s) => s.name.split(' ')[0]), series: [{ name: 'Sales', color: 'var(--s1)', values: stores.map((s) => s.sales) }], height: 240 });
  lineChart($('[data-c="orders"]', el), { labels: daily.map((d) => d.label), series: [{ name: 'Orders', color: 'var(--s5)', values: daily.map((d) => d.orders), area: true }], fmt: num, height: 240 });

  const lib = $('[data-lib]', el);
  const drawLib = (q = '') => { lib.innerHTML = REPORTS.filter((r) => (r[0] + r[1] + r[3]).toLowerCase().includes(q)).map(([n, d, i, c]) => `<div class="card pad">
    <div class="row" style="align-items:flex-start"><span class="kpi-icon" style="background:var(--brand-50);color:var(--brand)">${icon(i, 18)}</span><div style="flex:1"><b>${n}</b><div class="subtle" style="font-size:12.5px">${d}</div></div><span class="badge plain">${c}</span></div>
    <div class="row" style="margin-top:14px"><button class="btn sm primary" data-run="${n}">Run</button><button class="btn sm" data-csv="${n}">${icon('download', 14)} Excel</button><button class="btn sm ghost" data-sched="${n}">${icon('calendar', 14)} Schedule</button></div></div>`).join(''); };
  drawLib();
  $('[data-rq]', el).addEventListener('input', (e) => drawLib(e.target.value.toLowerCase()));

  on(el, 'click', '[data-r]', (e, b) => { $$('[data-r]', el).forEach((x) => x.classList.toggle('on', x === b)); toast(`Range set to ${b.dataset.r}`); });
  on(el, 'click', '[data-ask]', () => ctx.openAssistant());
  on(el, 'click', '[data-export]', () => toast('Analytics pack exported (PDF)'));
  on(el, 'click', '[data-csv]', (e, b) => downloadCsv(b.dataset.csv.toLowerCase().replace(/\W+/g, '-') + '.csv', transactions, [{ key: 'id', label: 'Invoice' }, { key: 'customer', label: 'Customer' }, { key: 'store', label: 'Store' }, { key: 'method', label: 'Payment' }, { key: 'total', label: 'Total' }, { key: 'status', label: 'Status' }]));
  on(el, 'click', '[data-sched]', (e, b) => modal({
    title: `Schedule “${b.dataset.sched}”`, body: `<div class="form-grid"><div class="field"><label>Frequency</label><select class="select"><option>Daily at 08:00</option><option>Weekly on Monday</option><option>Monthly on the 1st</option></select></div>
      <div class="field"><label>Format</label><select class="select"><option>PDF</option><option>Excel</option></select></div><div class="field full"><label>Send to</label><input class="input" value="owner@alnoor.pk, finance@alnoor.pk"></div></div>`,
    foot: '<button class="btn" data-close>Cancel</button><button class="btn primary" data-ok>Schedule</button>',
    onMount: ({ el: m, close }) => on(m, 'click', '[data-ok]', () => { close(); toast('Report scheduled'); }),
  }));
  on(el, 'click', '[data-run]', (e, b) => modal({
    wide: true, title: b.dataset.run, subtitle: `${ctx.storeName()} · last 30 days`,
    body: `<div class="card" style="box-shadow:none"><div class="table-wrap"><table class="tbl"><thead><tr><th>Date</th><th class="num">Orders</th><th class="num">Revenue</th><th class="num">Gross profit</th><th class="num">Margin</th></tr></thead>
      <tbody>${daily.slice(-10).reverse().map((d) => `<tr><td>${d.label}</td><td class="num">${num(d.orders)}</td><td class="num">${money(d.revenue)}</td><td class="num">${money(d.profit)}</td><td class="num">${(d.profit / d.revenue * 100).toFixed(1)}%</td></tr>`).join('')}</tbody></table></div></div>`,
    foot: `<button class="btn" data-close>Close</button><button class="btn primary" data-close>${icon('download', 16)} Export</button>`,
  }));
}
