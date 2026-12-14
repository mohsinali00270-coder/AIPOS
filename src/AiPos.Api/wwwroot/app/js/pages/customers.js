import { icon, esc, money, num, compact, status, $, $$, on, drawer, modal, toast, dataTable, debounce, initials, downloadCsv } from '../ui.js';
import { customers, transactions } from '../data.js';
import { hashQuery } from './products.js';

const SEG = { Champions: 'good', Loyal: 'info', 'Needs attention': 'warn', 'At risk': 'bad' };
const TIER = { Platinum: '#6a4ce2', Gold: '#c98a00', Silver: '#7b8496', Bronze: '#b0643a' };

export default function render(el, ctx) {
  const f = { q: hashQuery('q'), tier: '', segment: '' };
  el.innerHTML = `
  <div class="page-head">
    <div><div class="crumb">People</div><h1>Customers</h1><p>Profiles, loyalty, credit accounts and AI-driven segments.</p></div>
    <div class="actions"><button class="btn" data-export>${icon('download', 16)} Export</button><button class="btn primary" data-new>${icon('userPlus', 16)} Add customer</button></div>
  </div>
  <div class="grid g-4">
    ${Object.keys(SEG).map((s) => { const list = customers.filter((c) => c.segment === s); return `<button class="card kpi" style="text-align:left;cursor:pointer" data-seg="${s}">
      <div class="kpi-top"><span class="kpi-label">${s}</span><span class="badge ${SEG[s]}">${Math.round((list.length / customers.length) * 100)}%</span></div>
      <div class="kpi-value">${list.length}</div><div class="kpi-foot">${compact(list.reduce((a, c) => a + c.spend, 0))} lifetime value</div></button>`; }).join('')}
  </div>
  <div class="card mt">
    <div class="toolbar">
      <div class="input-icon">${icon('search', 18)}<input class="input" data-q placeholder="Search name, phone or email" value="${esc(f.q)}" aria-label="Search customers"></div>
      <select class="select" data-f="tier" aria-label="Tier"><option value="">All tiers</option>${Object.keys(TIER).map((t) => `<option>${t}</option>`).join('')}</select>
      <select class="select" data-f="segment" aria-label="Segment"><option value="">All segments</option>${Object.keys(SEG).map((t) => `<option>${t}</option>`).join('')}</select>
      <span class="grow"></span><button class="btn sm ai" data-campaign>${icon('send', 14)} Campaign to filtered</button>
    </div>
    <div data-table></div>
  </div>`;

  const filtered = () => customers.filter((c) => {
    const q = f.q.toLowerCase().replace(/\s/g, '');
    return (!q || c.name.toLowerCase().replace(/\s/g, '').includes(q) || c.phone.replace(/\s/g, '').includes(q) || c.email.includes(q)) && (!f.tier || c.tier === f.tier) && (!f.segment || c.segment === f.segment);
  });
  const table = dataTable($('[data-table]', el), {
    rows: filtered(), selectable: true, onRow: open,
    bulk: `<button class="btn sm" data-bulk>${icon('send', 14)} Send message</button>`,
    columns: [
      { key: 'name', label: 'Customer', sort: true, render: (c) => `<div class="cell-main"><span class="avatar sm soft">${initials(c.name)}</span><div><b>${esc(c.name)}</b><small>${esc(c.phone)}</small></div></div>` },
      { key: 'tier', label: 'Tier', sort: true, render: (c) => `<span class="badge plain" style="background:color-mix(in srgb, ${TIER[c.tier]} 12%, white);color:${TIER[c.tier]}">${icon('star', 12)} ${c.tier}</span>` },
      { key: 'segment', label: 'AI segment', sort: true, render: (c) => `<span class="badge ${SEG[c.segment]}">${c.segment}</span>` },
      { key: 'visits', label: 'Visits', num: true, sort: true },
      { key: 'spend', label: 'Lifetime spend', num: true, sort: true, render: (c) => `<b>${money(c.spend)}</b>` },
      { key: 'points', label: 'Points', num: true, sort: true, render: (c) => num(c.points) },
      { key: 'credit', label: 'Credit due', num: true, sort: true, render: (c) => (c.credit ? `<span style="color:var(--bad);font-weight:600">${money(c.credit)}</span>` : '<span class="subtle">—</span>') },
      { key: 'lastVisit', label: 'Last visit', sort: true, render: (c) => (c.lastVisit === 0 ? 'Today' : `${c.lastVisit}d ago`) },
    ],
  });
  const apply = () => table.setRows(filtered());
  $('[data-q]', el).addEventListener('input', debounce((e) => { f.q = e.target.value; apply(); }));
  on(el, 'change', '[data-f]', (e, s) => { f[s.dataset.f] = s.value; apply(); });
  on(el, 'click', '[data-seg]', (e, b) => { f.segment = f.segment === b.dataset.seg ? '' : b.dataset.seg; $('[data-f="segment"]', el).value = f.segment; apply(); });
  on(el, 'click', '[data-export]', () => downloadCsv('customers.csv', filtered(), [{ key: 'name', label: 'Name' }, { key: 'phone', label: 'Phone' }, { key: 'email', label: 'Email' }, { key: 'tier', label: 'Tier' }, { key: 'spend', label: 'Lifetime spend' }]));
  const campaign = (n) => modal({
    title: 'Send campaign', subtitle: `${n} customers will receive this message`,
    body: `<div class="field"><label>Channel</label><div class="seg"><button class="on">WhatsApp</button><button>SMS</button><button>Email</button></div></div>
      <div class="field" style="margin-top:14px"><label>Message</label><textarea class="input" rows="4">Assalam-o-Alaikum {first_name}! We miss you at Al-Noor. Enjoy 10% off your next visit with code WELCOME10 — valid till 31 Dec.</textarea>
      <span class="hint">${icon('sparkles', 12)} Drafted by AI based on segment “${esc(f.segment || 'All')}”</span></div>`,
    foot: '<button class="btn" data-close>Cancel</button><button class="btn primary" data-ok>Send now</button>',
    onMount: ({ el: m, close }) => on(m, 'click', '[data-ok]', () => { close(); toast(`Campaign queued for ${n} customers`); }),
  });
  on(el, 'click', '[data-campaign]', () => campaign(filtered().length));
  on(el, 'click', '[data-bulk]', () => campaign(table.selected().length));
  on(el, 'click', '[data-new]', () => modal({
    title: 'Add customer', body: `<div class="form-grid"><div class="field full"><label>Full name</label><input class="input" autofocus></div><div class="field"><label>Mobile</label><input class="input" type="tel" placeholder="+92 3xx xxxxxxx"></div>
      <div class="field"><label>Email</label><input class="input" type="email"></div><div class="field"><label>Group</label><select class="select"><option>Retail</option><option>Wholesale</option><option>Staff</option></select></div><div class="field"><label>Credit limit (Rs)</label><input class="input" type="number" value="0"></div></div>`,
    foot: '<button class="btn" data-close>Cancel</button><button class="btn primary" data-ok>Save customer</button>',
    onMount: ({ el: m, close }) => on(m, 'click', '[data-ok]', () => { close(); toast('Customer added'); }),
  }));

  function open(c) {
    const hist = transactions.filter((t) => t.customer === c.name).concat(transactions.slice(5, 9)).slice(0, 5);
    drawer({
      wide: true, title: esc(c.name), subtitle: `${c.id} · ${c.group} · member at ${esc(c.store)}`,
      body: `<div class="row" style="margin-bottom:16px"><span class="avatar" style="width:56px;height:56px;font-size:18px">${initials(c.name)}</span>
          <div><span class="badge plain" style="background:color-mix(in srgb, ${TIER[c.tier]} 12%, white);color:${TIER[c.tier]}">${icon('star', 12)} ${c.tier} member</span> <span class="badge ${SEG[c.segment]}">${c.segment}</span>
          <div class="stack" style="gap:4px;margin-top:8px;font-size:13px"><span class="row">${icon('phone', 14)} ${esc(c.phone)}</span><span class="row">${icon('mail', 14)} ${esc(c.email)}</span></div></div></div>
        <div class="stat-mini"><div><small>Lifetime</small><b>${compact(c.spend)}</b></div><div><small>Visits</small><b>${c.visits}</b></div><div><small>Avg basket</small><b>${compact(c.spend / c.visits)}</b></div></div>
        <div class="ai-banner" style="margin:16px 0"><span class="ai-ico">${icon('sparkles', 18)}</span><div class="txt"><b>Next best action</b><span>${c.segment === 'At risk' ? 'Send a 10% win-back voucher — similar customers return 22% of the time.' : 'Usually buys dairy & bakery on Fridays. Offer a breakfast bundle at checkout.'}</span></div></div>
        <div class="row between" style="padding:12px;border-radius:12px;background:var(--surface-2);margin-bottom:16px"><span>Loyalty points</span><b>${num(c.points)} pts ≈ ${money(c.points * 0.5)}</b></div>
        <h4 style="font-size:14px;margin-bottom:8px">Recent purchases</h4>
        <ul class="list card" style="box-shadow:none">${hist.map((t) => `<li><div class="grow"><b class="mono">${t.id}</b><small>${t.time.toLocaleDateString('en-GB')} · ${t.items} items · ${esc(t.store)}</small></div><b class="tnum">${money(t.total)}</b></li>`).join('')}</ul>`,
      foot: `<button class="btn" data-close>Close</button><button class="btn" data-msg>${icon('send', 16)} Message</button><a class="btn primary" href="#/pos">${icon('pos', 16)} New sale</a>`,
      onMount: ({ el: d }) => on(d, 'click', '[data-msg]', () => toast(`WhatsApp opened for ${c.name}`)),
    });
  }
}
