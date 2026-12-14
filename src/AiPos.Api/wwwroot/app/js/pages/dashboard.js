import { icon, esc, money, compact, num, delta, status, $, on, sum, toast } from '../ui.js';
import { lineChart, barChart, sparkline, hbars } from '../charts.js';
import { daily, monthly, hourly, products, transactions, stores, aiInsights, categories, me } from '../data.js';

export default function render(el, ctx) {
  const last7 = daily.slice(-7), prev7 = daily.slice(-14, -7);
  const ch = (f) => ((sum(last7, f) - sum(prev7, f)) / sum(prev7, f)) * 100;
  const todayRev = daily.at(-1).revenue * 0.68;
  const low = products.filter((p) => p.status !== 'In stock');
  const hour = 15;
  const greet = hour < 12 ? 'Good morning' : hour < 17 ? 'Good afternoon' : 'Good evening';

  const kpis = [
    { label: 'Total Sales (today)', value: money(todayRev), d: 9.6, icon: 'dollar', tone: 's1', spark: hourly.slice(8, 16).map((h) => h.today), sub: 'vs Rs 3.10L same time last Mon' },
    { label: 'Revenue (7 days)', value: compact(sum(last7, (d) => d.revenue)), d: ch((d) => d.revenue), icon: 'trend', tone: 's3', spark: last7.map((d) => d.revenue), sub: 'Net of returns & discounts' },
    { label: 'Gross Profit (7 days)', value: compact(sum(last7, (d) => d.profit)), d: ch((d) => d.profit), icon: 'wallet', tone: 's5', spark: last7.map((d) => d.profit), sub: `Margin ${(sum(last7, (d) => d.profit) / sum(last7, (d) => d.revenue) * 100).toFixed(1)}%` },
    { label: 'Orders (7 days)', value: num(sum(last7, (d) => d.orders)), d: ch((d) => d.orders), icon: 'receipt', tone: 's2', spark: last7.map((d) => d.orders), sub: `Avg basket ${money(sum(last7, (d) => d.revenue) / sum(last7, (d) => d.orders))}` },
    { label: 'Low Stock Items', value: low.length, d: null, icon: 'alert', tone: 'bad', sub: `${low.filter((p) => p.stock === 0).length} out of stock · ${products.length} SKUs`, link: 'inventory' },
  ];

  const catSales = categories.map((c) => ({ label: c, value: sum(products.filter((p) => p.category === c), (p) => p.price * p.sold30) })).sort((a, b) => b.value - a.value);
  const top = [...products].sort((a, b) => b.price * b.sold30 - a.price * a.sold30).slice(0, 6);

  el.innerHTML = `
  <div class="page-head">
    <div><div class="crumb">${esc(ctx.storeName())} · Monday, 14 December 2026</div><h1>${greet}, ${esc(me.name.split(' ')[0])}</h1><p>Here's what's happening across your business right now.</p></div>
    <div class="actions"><span class="live" style="align-self:center;margin-right:6px">Live</span>
      <button class="btn" data-export>${icon('download', 16)} Export</button>
      <a class="btn primary" href="#/pos">${icon('plus', 16)} New sale</a></div>
  </div>

  <div class="ai-banner">
    <span class="ai-ico">${icon('sparkles', 20)}</span>
    <div class="txt"><b>AI daily briefing</b><span>Sales are pacing <b>9.6% ahead</b> of last Monday. 3 SKUs at Gulberg will stock out before Thursday, and Beverages demand is forecast <b>+28%</b> this weekend.</span></div>
    <button class="btn ai sm" data-ask="Which products will run out this week?">${icon('sparkles', 14)} Ask follow-up</button>
  </div>

  <div class="grid g-kpi">${kpis.map((k) => `
    <div class="card kpi" ${k.link ? `role="link" tabindex="0" data-link="${k.link}" style="cursor:pointer"` : ''}>
      <div class="kpi-top"><span class="kpi-label">${k.label}</span>
        <span class="kpi-icon" style="background:${k.tone === 'bad' ? 'var(--bad-bg)' : `color-mix(in srgb, var(--${k.tone}) 12%, white)`};color:${k.tone === 'bad' ? 'var(--bad)' : `var(--${k.tone})`}">${icon(k.icon, 18)}</span></div>
      <div class="kpi-value">${k.value}</div>
      ${k.spark ? sparkline(k.spark, `var(--${k.tone})`) : `<div style="height:32px;display:flex;align-items:flex-end;gap:6px">${status('Out of stock')} ${status('Low stock')}</div>`}
      <div class="kpi-foot"><span>${k.sub}</span>${k.d != null ? delta(k.d) : ''}</div>
    </div>`).join('')}
  </div>

  <div class="grid g-main mt">
    <div class="card">
      <div class="card-head"><div><h3>Sales performance</h3><p data-sub>Revenue and gross profit · last 30 days</p></div>
        <div class="seg" role="tablist"><button data-range="today">Today</button><button data-range="30d" class="on">30 days</button><button data-range="12m">12 months</button></div></div>
      <div class="card-body"><div class="legend" data-legend style="margin-bottom:8px"></div><div data-chart="sales"></div></div>
    </div>
    <div class="card">
      <div class="card-head"><div><h3>Sales by category</h3><p>Last 30 days</p></div><a href="#/reports" class="btn sm ghost">Details ${icon('arrowRight', 14)}</a></div>
      <div class="card-body">${hbars(catSales)}</div>
    </div>
  </div>

  <div class="grid g-main mt">
    <div class="card">
      <div class="card-head"><div><h3>Recent transactions</h3><p>Updated live from all registers</p></div><a href="#/reports" class="btn sm ghost">View all ${icon('arrowRight', 14)}</a></div>
      <div class="card-body flush" style="margin-top:12px"><div class="table-wrap"><table class="tbl">
        <thead><tr><th>Invoice</th><th>Customer</th><th class="desktop-only">Store</th><th>Payment</th><th>Status</th><th class="num">Amount</th></tr></thead>
        <tbody>${transactions.slice(0, 7).map((t) => `<tr><td><b class="mono">${t.id}</b><br><small class="subtle">${t.time.toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' })} · ${t.items} items</small></td>
          <td>${esc(t.customer)}</td><td class="desktop-only">${esc(t.store)}</td><td>${esc(t.method)}</td><td>${status(t.status)}</td><td class="num"><b>${money(t.total)}</b></td></tr>`).join('')}</tbody></table></div></div>
    </div>
    <div class="card">
      <div class="card-head"><div><h3>Top-selling products</h3><p>By revenue · 30 days</p></div></div>
      <ul class="list" style="margin-top:8px">${top.map((p, i) => `<li><span class="rank">${i + 1}</span><span class="thumb" style="width:36px;height:36px;font-size:18px">${p.emoji}</span>
        <div class="grow"><b>${esc(p.name)}</b><small>${num(p.sold30)} sold · ${p.margin}% margin</small></div><b class="tnum">${compact(p.price * p.sold30)}</b></li>`).join('')}</ul>
    </div>
  </div>

  <div class="grid g-3 mt">
    <div class="card">
      <div class="card-head"><div><h3>Stock alerts</h3><p>${low.length} items need attention</p></div><a href="#/inventory" class="btn sm ghost">Inventory ${icon('arrowRight', 14)}</a></div>
      <ul class="list" style="margin-top:8px">${low.slice(0, 5).map((p) => `<li><span class="thumb" style="width:36px;height:36px;font-size:18px">${p.emoji}</span>
        <div class="grow"><b>${esc(p.name)}</b><small>${p.stock} left · reorder at ${p.reorder}</small></div>${status(p.status)}</li>`).join('')}</ul>
      <div style="padding:0 20px 16px"><button class="btn block" data-reorder>${icon('sparkles', 16)} AI reorder suggestion</button></div>
    </div>
    <div class="card">
      <div class="card-head"><div><h3>Branch performance</h3><p>Month to date vs target</p></div><a href="#/stores" class="btn sm ghost">Stores ${icon('arrowRight', 14)}</a></div>
      <ul class="list" style="margin-top:8px">${stores.map((s) => { const p = Math.round((s.sales / s.target) * 100); return `<li>
        <div class="grow"><div class="row between"><b>${esc(s.name)}</b><span class="tnum" style="font-weight:600">${compact(s.sales)}</span></div>
        <div class="row" style="margin-top:6px"><div class="meter ${p >= 100 ? 'good' : p >= 90 ? '' : 'warn'}" style="flex:1"><span style="width:${Math.min(100, p)}%"></span></div><small class="tnum" style="width:84px;text-align:right">${p}% of target</small></div></div></li>`; }).join('')}</ul>
    </div>
    <div class="card">
      <div class="card-head"><div><h3>AI insights</h3><p>Generated 14 min ago</p></div><a href="#/ai" class="btn sm ghost">All ${icon('arrowRight', 14)}</a></div>
      <ul class="list" style="margin-top:8px">${aiInsights.map((a) => `<li style="align-items:flex-start">
        <span class="kpi-icon" style="background:var(--${a.tone}-bg);color:var(--${a.tone})">${icon(a.icon, 16)}</span>
        <div class="grow"><b>${esc(a.title)}</b><small style="display:block;white-space:normal">${esc(a.text)}</small></div></li>`).join('')}</ul>
    </div>
  </div>`;

  const chartEl = $('[data-chart="sales"]', el), legend = $('[data-legend]', el), sub = $('[data-sub]', el);
  const ranges = {
    '30d': () => { sub.textContent = 'Revenue and gross profit · last 30 days'; legend.innerHTML = lg([['var(--s1)', 'Revenue'], ['var(--s3)', 'Gross profit']]);
      lineChart(chartEl, { labels: daily.map((d) => d.label), series: [{ name: 'Revenue', color: 'var(--s1)', values: daily.map((d) => d.revenue), area: true }, { name: 'Gross profit', color: 'var(--s3)', values: daily.map((d) => d.profit) }] }); },
    today: () => { sub.textContent = 'Hourly revenue · today vs 4-week average'; legend.innerHTML = lg([['var(--s1)', 'Today'], ['var(--text-3)', 'Avg same weekday', true]]);
      lineChart(chartEl, { labels: hourly.map((h) => h.label), series: [{ name: 'Today', color: 'var(--s1)', values: hourly.map((h) => h.today), area: true }, { name: 'Avg same weekday', color: 'var(--text-3)', values: hourly.map((h) => h.avg), dashed: true }] }); },
    '12m': () => { sub.textContent = 'Monthly revenue · 2026 vs 2025'; legend.innerHTML = lg([['var(--s1)', '2026'], ['var(--s2)', '2025']], 'bar');
      barChart(chartEl, { labels: monthly.map((m) => m.label), series: [{ name: '2026', color: 'var(--s1)', values: monthly.map((m) => m.revenue) }, { name: '2025', color: 'var(--s2)', values: monthly.map((m) => m.lastYear) }] }); },
  };
  function lg(items, kind = 'line') { return items.map(([c, n, dash]) => `<span><span class="swatch ${kind === 'bar' ? '' : dash ? 'dash' : 'line'}" style="background:${c};border-color:${c}"></span>${n}</span>`).join(''); }
  ranges['30d']();
  on(el, 'click', '[data-range]', (e, b) => { el.querySelectorAll('[data-range]').forEach((x) => x.classList.toggle('on', x === b)); chartEl.innerHTML = ''; ranges[b.dataset.range](); });
  on(el, 'click', '[data-ask]', (e, b) => ctx.openAssistant(b.dataset.ask));
  on(el, 'click', '[data-reorder]', () => ctx.openAssistant('Suggest a reorder for low stock items'));
  on(el, 'click', '[data-link]', (e, b) => ctx.navigate(b.dataset.link));
  on(el, 'click', '[data-export]', () => toast('Dashboard exported to PDF'));

  // Simulated live feed: bump today's sales every few seconds.
  const kv = el.querySelector('.kpi-value');
  let live = todayRev;
  const timer = setInterval(() => { live += Math.round(800 + Math.random() * 4200); kv.textContent = money(live); }, 6000);
  return () => clearInterval(timer);
}
