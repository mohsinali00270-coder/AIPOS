// Demo AI assistant: understands common business questions and answers from the sample data.
// In production, send the question to POST /api/ai/ask and render the returned rows/chart the same way.
import { icon, esc, money, compact, num, $, on, toast } from './ui.js';
import { lineChart } from './charts.js';
import { products, stores, customers, daily, transactions, employees } from './data.js';

export const SUGGESTIONS = [
  'What were sales yesterday vs last week?',
  'Forecast revenue for the next 7 days',
  'Which products will run out this week?',
  'Suggest a reorder for low stock items',
  'Top 5 products by profit this month',
  'Which store is underperforming?',
  'Who are my at-risk customers?',
  'Best cashier this month',
];

const table = (head, rows) => `<table class="tbl"><thead><tr>${head.map((h, i) => `<th class="${i ? 'num' : ''}">${h}</th>`).join('')}</tr></thead>
  <tbody>${rows.map((r) => `<tr>${r.map((c, i) => `<td class="${i ? 'num' : ''}">${c}</td>`).join('')}</tr>`).join('')}</tbody></table>`;

export function answer(qRaw) {
  const q = qRaw.toLowerCase();
  const has = (...w) => w.some((x) => q.includes(x));

  if (has('forecast', 'predict', 'next 7', 'next week', 'next month')) {
    const base = daily.slice(-7).map((d) => d.revenue);
    const fc = base.map((v, i) => Math.round(v * (1.04 + (i % 7 >= 4 ? 0.06 : 0))));
    const total = fc.reduce((a, b) => a + b, 0);
    return {
      text: `Revenue over the next 7 days is forecast at <b>${money(total)}</b> (±6%), up <b>5.8%</b> on the last 7 days. The peak is Saturday, driven by beverages and snacks before the weekend.`,
      chart: { labels: ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'], series: [{ name: 'Last 7 days', color: 'var(--text-3)', values: base }, { name: 'Forecast', color: 'var(--s1)', values: fc, dashed: true, band: [fc.map((v) => v * 0.94), fc.map((v) => v * 1.06)] }] },
      sources: 'Sales history · 365 days · Holt-Winters + weekday seasonality',
      follow: ['Which products drive the forecast?', 'Suggest a reorder for low stock items'],
    };
  }
  if (has('run out', 'stock out', 'stockout', 'out of stock', 'low stock', 'running low')) {
    const risk = products.filter((p) => p.daysCover <= 7).sort((a, b) => a.daysCover - b.daysCover).slice(0, 6);
    return {
      text: `<b>${risk.length} products</b> are expected to run out within 7 days at current sales velocity:`,
      html: table(['Product', 'On hand', 'Daily sales', 'Runs out'], risk.map((p) => [esc(p.name), num(p.stock), (p.sold30 / 30).toFixed(1), p.daysCover === 0 ? '<span class="badge bad">Now</span>' : `${p.daysCover} days`])),
      action: { label: 'Draft purchase orders', go: 'purchases' },
      sources: 'Inventory levels · 30-day sales velocity', follow: ['Suggest a reorder for low stock items'],
    };
  }
  if (has('reorder', 'purchase', 'replenish', 'restock')) {
    const list = products.filter((p) => p.status !== 'In stock').slice(0, 6).map((p) => ({ p, qty: Math.max(24, Math.ceil(((p.sold30 / 30) * 14 - p.stock) / 12) * 12) }));
    const cost = list.reduce((a, { p, qty }) => a + p.cost * qty, 0);
    return {
      text: `Here is a smart reorder covering <b>14 days</b> of forecast demand plus supplier lead time. Estimated cost <b>${money(cost)}</b> across ${new Set(list.map((l) => l.p.supplier)).size} suppliers.`,
      html: table(['Product', 'Supplier', 'Order qty', 'Cost'], list.map(({ p, qty }) => [esc(p.name), esc(p.supplier), num(qty), money(p.cost * qty)])),
      action: { label: 'Create draft POs', go: 'purchases' }, sources: 'Forecast · reorder levels · supplier lead times',
    };
  }
  if (has('top', 'best selling', 'best-selling', 'profit')) {
    const top = [...products].sort((a, b) => (b.price - b.cost) * b.sold30 - (a.price - a.cost) * a.sold30).slice(0, 5);
    return {
      text: 'Top 5 products by gross profit in the last 30 days:',
      html: table(['Product', 'Units', 'Revenue', 'Profit'], top.map((p) => [`${p.emoji} ${esc(p.name)}`, num(p.sold30), compact(p.price * p.sold30), compact((p.price - p.cost) * p.sold30)])),
      sources: 'Sales lines · cost prices', follow: ['Which store is underperforming?'],
    };
  }
  if (has('store', 'branch', 'underperform', 'location')) {
    const rows = [...stores].sort((a, b) => a.sales / a.target - b.sales / b.target);
    const w = rows[0];
    return {
      text: `<b>${esc(w.name)}</b> is furthest behind target at <b>${Math.round((w.sales / w.target) * 100)}%</b> (${w.growth}% vs last month). Footfall is steady; average basket fell 9%, mostly from fewer dairy & bakery add-ons.`,
      html: table(['Store', 'Sales', 'vs target', 'Growth'], rows.map((s) => [esc(s.name), compact(s.sales), `${Math.round((s.sales / s.target) * 100)}%`, `${s.growth > 0 ? '+' : ''}${s.growth}%`])),
      sources: 'Store sales · monthly targets', follow: ['Forecast revenue for the next 7 days'],
    };
  }
  if (has('customer', 'churn', 'at-risk', 'at risk', 'loyal')) {
    const r = customers.filter((c) => c.segment === 'At risk').sort((a, b) => b.spend - a.spend).slice(0, 5);
    return {
      text: `<b>${customers.filter((c) => c.segment === 'At risk').length} customers</b> haven't visited in 60+ days. These five have the highest lifetime value — a 10% win-back voucher typically recovers ~22% of them.`,
      html: table(['Customer', 'Lifetime', 'Last visit'], r.map((c) => [esc(c.name), compact(c.spend), `${c.lastVisit} days ago`])),
      action: { label: 'Enable win-back workflow', go: 'workflows' }, sources: 'Customer purchase history',
    };
  }
  if (has('cashier', 'employee', 'staff')) {
    const e = [...employees].sort((a, b) => b.sales - a.sales).slice(0, 5);
    return {
      text: `<b>${esc(e[0].name)}</b> leads this month with ${compact(e[0].sales)} in sales and an average ticket of ${money(e[0].avgTicket)}.`,
      html: table(['Employee', 'Sales', 'Orders', 'Avg ticket'], e.map((x) => [esc(x.name), compact(x.sales), num(x.orders), money(x.avgTicket)])),
      sources: 'Sales by user · this month',
    };
  }
  if (has('yesterday', 'today', 'sales', 'revenue', 'last week')) {
    const y = daily.at(-2), lw = daily.at(-9);
    const diff = ((y.revenue - lw.revenue) / lw.revenue) * 100;
    return {
      text: `Yesterday (${y.label}) you sold <b>${money(y.revenue)}</b> across <b>${num(y.orders)} orders</b> — ${diff >= 0 ? 'up' : 'down'} <b>${Math.abs(diff).toFixed(1)}%</b> on the same day last week (${money(lw.revenue)}). Gross profit was ${money(y.profit)}.`,
      chart: { labels: daily.slice(-14).map((d) => d.label), series: [{ name: 'Revenue', color: 'var(--s1)', values: daily.slice(-14).map((d) => d.revenue), area: true }] },
      sources: `Sales · ${transactions.length}+ invoices`, follow: ['Forecast revenue for the next 7 days', 'Top 5 products by profit this month'],
    };
  }
  return {
    text: `I can answer questions about <b>sales, products, stock, customers, staff and stores</b>, forecast demand, and recommend reorders. Try one of these:`,
    follow: SUGGESTIONS.slice(0, 4),
  };
}

export function mountChat(host, { ctx, initial, compactMode = false } = {}) {
  host.innerHTML = `<div class="chat">
    <div class="chat-log" aria-live="polite"></div>
    <div class="chat-input">
      <div class="suggest">${SUGGESTIONS.slice(0, compactMode ? 3 : 4).map((s) => `<button type="button" data-q="${esc(s)}">${esc(s)}</button>`).join('')}</div>
      <form><textarea rows="1" placeholder="Ask anything about your business…" aria-label="Ask the assistant"></textarea>
      <button class="btn primary" aria-label="Send" style="width:40px;padding:0">${icon('send', 16)}</button></form>
    </div></div>`;
  const log = $('.chat-log', host), form = $('form', host), ta = $('textarea', host);
  const push = (html, who) => { const d = document.createElement('div'); d.className = `msg ${who}`; d.innerHTML = html; log.append(d); log.scrollTop = log.scrollHeight; return d; };

  push(`<span class="bot-ico">${icon('sparkles', 16)}</span><div class="bubble">Hi! I'm your AiPos assistant. I'm looking at <b>${esc(ctx?.storeName?.() || 'All stores')}</b>. Ask me anything — for example <i>“Which products will run out this week?”</i></div>`, 'bot');

  function ask(q) {
    if (!q.trim()) return;
    push(`<div class="bubble">${esc(q)}</div>`, 'user');
    const typing = push(`<span class="bot-ico">${icon('sparkles', 16)}</span><div class="bubble"><span class="typing"><span></span><span></span><span></span></span></div>`, 'bot');
    setTimeout(() => {
      typing.remove();
      const a = answer(q);
      const id = 'c' + Math.random().toString(36).slice(2, 8);
      const el = push(`<span class="bot-ico">${icon('sparkles', 16)}</span><div class="bubble">
        <div>${a.text}</div>${a.chart ? `<div id="${id}" style="margin-top:10px;background:var(--surface);border-radius:10px;padding:8px;border:1px solid var(--border)"></div>` : ''}
        ${a.html || ''}
        ${a.action ? `<div style="margin-top:10px"><button class="btn sm primary" data-go="${a.action.go}">${icon('zap', 14)} ${a.action.label}</button></div>` : ''}
        ${a.follow ? `<div class="suggest" style="margin:10px 0 0">${a.follow.map((f) => `<button type="button" data-q="${esc(f)}">${esc(f)}</button>`).join('')}</div>` : ''}
        <div class="meta">${a.sources ? `${icon('info', 12)} ${a.sources}` : ''}<span style="flex:1"></span>
          <button class="icon-btn sm" data-fb aria-label="Helpful">${icon('thumbUp', 14)}</button><button class="icon-btn sm" data-copy aria-label="Copy answer">${icon('copy', 14)}</button></div></div>`, 'bot');
      if (a.chart) lineChart($('#' + id, el), { ...a.chart, height: 180 });
    }, 650 + Math.random() * 500);
  }
  form.addEventListener('submit', (e) => { e.preventDefault(); ask(ta.value); ta.value = ''; ta.style.height = ''; });
  ta.addEventListener('keydown', (e) => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); form.requestSubmit(); } });
  ta.addEventListener('input', () => { ta.style.height = 'auto'; ta.style.height = Math.min(120, ta.scrollHeight) + 'px'; });
  on(host, 'click', '[data-q]', (e, b) => ask(b.dataset.q));
  on(host, 'click', '[data-go]', (e, b) => { document.querySelector('.drawer [data-close]')?.click(); ctx?.navigate(b.dataset.go); });
  on(host, 'click', '[data-fb]', (e, b) => { b.style.color = 'var(--good)'; toast('Thanks — feedback recorded'); });
  on(host, 'click', '[data-copy]', (e, b) => { navigator.clipboard?.writeText(b.closest('.bubble').innerText); toast('Answer copied'); });
  if (initial) ask(initial); else if (!compactMode) setTimeout(() => ta.focus({ preventScroll: true }), 100);
  return { ask };
}
