import { icon, esc, money, num, compact, status, $, $$, on, toast, dataTable } from '../ui.js';
import { lineChart } from '../charts.js';
import { daily, products, aiInsights, purchaseOrders } from '../data.js';
import { mountChat } from '../ai-engine.js';

export default function render(el, ctx) {
  el.innerHTML = `
  <div class="page-head">
    <div><div class="crumb">Intelligence</div><h1><span class="gradient-text">AI Insights</span></h1><p>Ask questions in plain language, see forecasts, and act on smart recommendations.</p></div>
    <div class="actions"><span class="badge good">Model healthy · last trained 03:00</span><button class="btn" data-scan>${icon('refresh', 16)} Re-scan now</button></div>
  </div>
  <div class="grid" style="grid-template-columns:minmax(0,1.55fr) minmax(320px,1fr);align-items:start" data-layout>
    <div>
      <div class="tabs">${[['overview', 'Insights', 'sparkles'], ['forecast', 'Sales forecast', 'trend'], ['predict', 'Inventory predictions', 'layers'], ['reorder', 'Smart reorder', 'cart']].map(([k, l, i], n) => `<button data-tab="${k}" class="${n ? '' : 'on'}">${icon(i, 16)} ${l}</button>`).join('')}</div>
      <div data-pane></div>
    </div>
    <div class="card" style="position:sticky;top:calc(var(--topbar-h) + 16px);height:calc(100vh - var(--topbar-h) - 48px);min-height:520px;display:flex;flex-direction:column;overflow:hidden">
      <div class="card-head" style="padding-bottom:14px;border-bottom:1px solid var(--border)"><div class="row"><span class="kpi-icon" style="background:linear-gradient(135deg,#6366f1,#0ea5a0);color:#fff">${icon('sparkles', 18)}</span><div><h3>Ask AiPos</h3><p>Natural-language business queries</p></div></div></div>
      <div data-chat style="flex:1;min-height:0"></div>
    </div>
  </div>`;
  if (window.matchMedia('(max-width: 1100px)').matches) $('[data-layout]', el).style.gridTemplateColumns = '1fr';

  mountChat($('[data-chat]', el), { ctx, compactMode: true });
  let pane = $('[data-pane]', el);
  // Fresh pane per tab so delegated listeners never stack up.
  const fresh = () => { const n = pane.cloneNode(false); pane.replaceWith(n); pane = n; };

  const risk = products.map((p) => {
    const rate = p.sold30 / 30 * (p.category === 'Beverages' || p.category === 'Snacks' ? 1.18 : 1.04);
    const days = Math.floor(p.stock / rate);
    return { ...p, rate, days, out: new Date(2026, 11, 14 + days), conf: 78 + ((p.sold30 * 7) % 19), qty: Math.max(24, Math.ceil((rate * 14 + p.reorder - p.stock) / 12) * 12) };
  }).sort((a, b) => a.days - b.days);

  const tabs = {
    overview() {
      pane.innerHTML = `<div class="grid g-2">${aiInsights.map((a) => `<div class="card pad">
          <div class="row" style="align-items:flex-start"><span class="kpi-icon" style="background:var(--${a.tone}-bg);color:var(--${a.tone})">${icon(a.icon, 18)}</span>
          <div style="flex:1"><b>${esc(a.title)}</b><p class="muted" style="font-size:13px;margin-top:4px">${esc(a.text)}</p></div></div>
          <div class="row" style="margin-top:14px"><button class="btn sm primary" data-insight="${esc(a.action)}">${esc(a.action)}</button><button class="btn sm ghost" data-dismiss>Dismiss</button></div></div>`).join('')}</div>
        <div class="card mt"><div class="card-head"><div><h3>Customer segments</h3><p>Clustered weekly from purchase behaviour (RFM)</p></div></div>
          <div class="card-body grid g-4">${[['Champions', 'Buy often, spend most', 'good', 412], ['Loyal', 'Regular weekly shoppers', 'info', 1288], ['Needs attention', 'Visits dropping', 'warn', 634], ['At risk', 'No visit in 60+ days', 'bad', 291]]
            .map(([n, d, t, c]) => `<div style="padding:14px;border-radius:12px;background:var(--${t}-bg)"><b style="color:var(--${t})">${n}</b><div class="kpi-value" style="margin-top:4px;font-size:22px">${num(c)}</div><small class="muted">${d}</small></div>`).join('')}</div></div>
        <div class="card mt"><div class="card-head"><div><h3>Frequently bought together</h3><p>Basket analysis · used for POS upsell suggestions</p></div></div>
          <ul class="list" style="margin-top:8px">${[['☕ Cappuccino', '🥐 Butter Croissant', 41], ['🍞 Dawn Bread', '🥚 Farm Eggs', 36], ['🥤 Coca-Cola 1.5L', '🥔 Lay\'s Masala', 29], ['💊 Panadol Extra', '🩹 ORS Sachet', 22]]
            .map(([a, b, l]) => `<li><div class="grow"><b>${a} + ${b}</b><small>Bought together in ${l}% of baskets containing the first item</small></div><span class="badge brand plain">Lift ${(l / 10).toFixed(1)}×</span></li>`).join('')}</ul></div>`;
    },
    forecast() {
      pane.innerHTML = `<div class="card"><div class="card-head"><div><h3>Revenue forecast</h3><p>Shaded band = 80% confidence interval</p></div>
          <div class="seg">${[7, 14, 30].map((h) => `<button data-h="${h}" class="${h === 14 ? 'on' : ''}">${h} days</button>`).join('')}</div></div>
        <div class="card-body"><div class="legend" style="margin-bottom:8px"><span><span class="swatch line" style="background:var(--s1)"></span>Actual</span><span><span class="swatch dash" style="border-color:var(--s5)"></span>Forecast</span></div><div data-fc></div></div></div>
        <div class="grid g-3 mt" data-fcstats></div>
        <div class="card mt"><div class="card-head"><div><h3>What's driving the forecast</h3></div></div><ul class="list" style="margin-top:8px">
          <li><span class="kpi-icon" style="background:var(--good-bg);color:var(--good)">${icon('calendar', 16)}</span><div class="grow"><b>Weekend & payday effect</b><small>Fri–Sun average +24%; salary week (1st–5th) +11%</small></div></li>
          <li><span class="kpi-icon" style="background:var(--info-bg);color:var(--info)">${icon('trend', 16)}</span><div class="grow"><b>Underlying growth</b><small>+0.6% per day trend over the last 90 days</small></div></li>
          <li><span class="kpi-icon" style="background:var(--warn-bg);color:var(--warn)">${icon('globe', 16)}</span><div class="grow"><b>Seasonality: winter</b><small>Tea, dry fruit and soups up; cold beverages down 9%</small></div></li></ul></div>`;
      const draw = (h) => {
        const hist = daily.slice(-21);
        const labels = hist.map((d) => d.label);
        const fc = [];
        for (let i = 1; i <= h; i++) {
          const d = new Date(2026, 11, 14 + i);
          labels.push(d.toLocaleDateString('en-GB', { day: 'numeric', month: 'short' }));
          const wk = [1.18, 0.86, 0.84, 0.9, 0.95, 1.22, 1.31][d.getDay()];
          fc.push(Math.round(492000 * wk * (1 + i * 0.004)));
        }
        const pad = Array(hist.length - 1).fill(null);
        const last = hist.at(-1).revenue;
        const fcv = [...pad, last, ...fc];
        const spread = (i) => 0.04 + i * 0.004;
        lineChart($('[data-fc]', pane), { labels, series: [
          { name: 'Actual', color: 'var(--s1)', values: [...hist.map((d) => d.revenue), ...Array(h).fill(null)], area: true },
          { name: 'Forecast', color: 'var(--s5)', values: fcv, dashed: true, band: [[...pad, last, ...fc.map((v, i) => Math.round(v * (1 - spread(i))))], [...pad, last, ...fc.map((v, i) => Math.round(v * (1 + spread(i))))]] },
        ], height: 300 });
        const tot = fc.reduce((a, b) => a + b, 0);
        $('[data-fcstats]', pane).innerHTML = [['Forecast revenue', compact(tot), `next ${h} days`], ['Forecast profit', compact(tot * 0.224), 'at current margin'], ['Peak day', labels[hist.length + fc.indexOf(Math.max(...fc))], compact(Math.max(...fc))]]
          .map(([l, v, s]) => `<div class="card kpi"><div class="kpi-label">${l}</div><div class="kpi-value">${v}</div><div class="kpi-foot">${s}</div></div>`).join('');
      };
      draw(14);
      on(pane, 'click', '[data-h]', (e, b) => { $$('[data-h]', pane).forEach((x) => x.classList.toggle('on', x === b)); draw(+b.dataset.h); });
    },
    predict() {
      pane.innerHTML = `<div class="card"><div class="card-head" style="padding-bottom:12px"><div><h3>Predicted stock-outs</h3><p>Demand forecast vs on-hand stock, all stores</p></div></div><div data-t></div></div>`;
      dataTable($('[data-t]', pane), { rows: risk, pageSize: 10, columns: [
        { key: 'name', label: 'Product', sort: true, render: (p) => `<div class="cell-main"><span class="thumb">${p.emoji}</span><div><b>${esc(p.name)}</b><small>${p.category}</small></div></div>` },
        { key: 'stock', label: 'On hand', num: true, sort: true },
        { key: 'rate', label: 'Forecast / day', num: true, sort: true, render: (p) => p.rate.toFixed(1) },
        { key: 'days', label: 'Stock-out', sort: true, render: (p) => p.days === 0 ? status('Out of stock') : `<b style="color:${p.days <= 7 ? 'var(--bad)' : p.days <= 14 ? 'var(--warn)' : 'inherit'}">${p.out.toLocaleDateString('en-GB', { day: 'numeric', month: 'short' })}</b> <small class="subtle">in ${p.days}d</small>` },
        { key: 'conf', label: 'Confidence', sort: true, render: (p) => `<div class="row"><div class="meter" style="width:60px"><span style="width:${p.conf}%"></span></div><span class="tnum" style="font-size:12.5px">${p.conf}%</span></div>` },
      ] });
    },
    reorder() {
      const recs = risk.filter((p) => p.days <= 14);
      const cost = recs.reduce((a, p) => a + p.cost * p.qty, 0);
      pane.innerHTML = `<div class="ai-banner" style="margin-bottom:16px"><span class="ai-ico">${icon('cart', 20)}</span><div class="txt"><b>${recs.length} items recommended · ${money(cost)}</b><span>Covers 14 days of forecast demand + reorder buffer, grouped by preferred supplier.</span></div>
          <button class="btn ai" data-createpo>${icon('zap', 16)} Create ${new Set(recs.map((r) => r.supplier)).size} draft POs</button></div>
        <div class="card"><div data-t></div></div>`;
      const t = dataTable($('[data-t]', pane), { rows: recs, pageSize: 12, selectable: true, columns: [
        { key: 'name', label: 'Product', render: (p) => `<div class="cell-main"><span class="thumb">${p.emoji}</span><div><b>${esc(p.name)}</b><small>${esc(p.supplier)}</small></div></div>` },
        { key: 'stock', label: 'On hand', num: true }, { key: 'days', label: 'Cover', num: true, render: (p) => `${p.days}d` },
        { key: 'qty', label: 'Suggested qty', num: true, render: (p) => `<b>${num(p.qty)}</b>` }, { key: 'c', label: 'Est. cost', num: true, render: (p) => money(p.cost * p.qty) },
        { key: 'why', label: 'Why', render: (p) => `<small class="muted">${p.days === 0 ? 'Out of stock — losing sales' : `Runs out in ${p.days}d, lead time ${3 + (p.sold30 % 5)}d`}</small>` },
      ] });
      on(pane, 'click', '[data-createpo]', () => {
        const n = new Set(recs.map((r) => r.supplier)).size;
        purchaseOrders.unshift({ id: 'PO-' + (24140 + purchaseOrders.length), supplier: recs[0].supplier, store: 'Gulberg Flagship', date: '2026-12-14', expected: '2026-12-18', items: recs.length, total: cost, status: 'Draft', received: 0, by: 'AiPos AI', ai: true });
        toast(`${n} draft purchase orders created`); t.clearSelection(); ctx.navigate('purchases');
      });
    },
  };
  tabs.overview();
  on(el, 'click', '[data-tab]', (e, b) => { $$('[data-tab]', el).forEach((x) => x.classList.toggle('on', x === b)); fresh(); tabs[b.dataset.tab](); });
  on(el, 'click', '[data-dismiss]', (e, b) => { b.closest('.card').remove(); toast('Insight dismissed'); });
  on(el, 'click', '[data-insight]', (e, b) => { const a = b.dataset.insight; if (a === 'Create PO') $('[data-tab="reorder"]', el).click(); else if (a === 'View trend') $('[data-tab="forecast"]', el).click(); else ctx.openAssistant(a === 'Investigate' ? 'Which store is underperforming?' : 'Top 5 products by profit this month'); });
  on(el, 'click', '[data-scan]', () => toast('AI scan started — new insights in ~1 minute'));
}
