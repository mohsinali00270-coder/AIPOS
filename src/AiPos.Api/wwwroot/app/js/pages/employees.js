import { icon, esc, money, num, compact, status, $, on, drawer, modal, toast, dataTable, debounce, initials } from '../ui.js';
import { employees, stores } from '../data.js';
import { hbars } from '../charts.js';

export default function render(el, ctx) {
  const f = { q: '', store: '', role: '' };
  const onShift = employees.filter((e) => e.status === 'On shift').length;
  const ranked = [...employees].sort((a, b) => b.sales - a.sales);

  el.innerHTML = `
  <div class="page-head">
    <div><div class="crumb">People</div><h1>Employees</h1><p>Staff, roles & permissions, shifts and sales performance.</p></div>
    <div class="actions"><a class="btn" href="#/settings">${icon('shield', 16)} Roles & permissions</a><button class="btn primary" data-new>${icon('userPlus', 16)} Add employee</button></div>
  </div>
  <div class="grid g-4">
    ${[['Total staff', employees.length, 'users', 's1', `${stores.length} stores`], ['On shift now', onShift, 'clock', 's3', `${employees.filter((e) => e.status === 'On break').length} on break`],
      ['Sales this month', compact(employees.reduce((a, e) => a + e.sales, 0)), 'dollar', 's5', 'All employees'], ['Avg ticket', money(employees.reduce((a, e) => a + e.avgTicket, 0) / employees.length), 'receipt', 's2', 'Per transaction']]
      .map(([l, v, i, c, s]) => `<div class="card kpi"><div class="kpi-top"><span class="kpi-label">${l}</span><span class="kpi-icon" style="background:color-mix(in srgb, var(--${c}) 12%, white);color:var(--${c})">${icon(i, 18)}</span></div><div class="kpi-value">${v}</div><div class="kpi-foot">${s}</div></div>`).join('')}
  </div>
  <div class="grid g-main mt">
    <div class="card">
      <div class="toolbar"><div class="input-icon">${icon('search', 18)}<input class="input" data-q placeholder="Search staff" aria-label="Search staff"></div>
        <select class="select" data-f="store" aria-label="Store"><option value="">All stores</option>${stores.map((s) => `<option>${esc(s.name)}</option>`).join('')}</select>
        <select class="select" data-f="role" aria-label="Role"><option value="">All roles</option>${[...new Set(employees.map((e) => e.role))].map((r) => `<option>${r}</option>`).join('')}</select></div>
      <div data-table></div>
    </div>
    <div class="card"><div class="card-head"><div><h3>Leaderboard</h3><p>Sales this month</p></div></div><div class="card-body">${hbars(ranked.slice(0, 8).map((e) => ({ label: e.name, value: e.sales })), { color: 'var(--s5)' })}</div></div>
  </div>`;

  const filtered = () => employees.filter((e) => (!f.q || e.name.toLowerCase().includes(f.q.toLowerCase())) && (!f.store || e.store === f.store) && (!f.role || e.role === f.role));
  const table = dataTable($('[data-table]', el), {
    rows: filtered(), onRow: open, pageSize: 8,
    columns: [
      { key: 'name', label: 'Employee', sort: true, render: (e) => `<div class="cell-main"><span class="avatar sm">${initials(e.name)}</span><div><b>${esc(e.name)}</b><small>${e.id} · ${e.role}</small></div></div>` },
      { key: 'store', label: 'Store', sort: true }, { key: 'shift', label: 'Shift' },
      { key: 'sales', label: 'Sales', num: true, sort: true, render: (e) => compact(e.sales) },
      { key: 'rating', label: 'Rating', num: true, sort: true, render: (e) => `${e.rating} ★` },
      { key: 'status', label: 'Status', sort: true, render: (e) => status(e.status) },
    ],
  });
  $('[data-q]', el).addEventListener('input', debounce((e) => { f.q = e.target.value; table.setRows(filtered()); }));
  on(el, 'change', '[data-f]', (e, s) => { f[s.dataset.f] = s.value; table.setRows(filtered()); });
  on(el, 'click', '[data-new]', () => modal({
    title: 'Add employee', subtitle: 'They will receive login details by SMS',
    body: `<div class="form-grid"><div class="field full"><label>Full name</label><input class="input" autofocus></div><div class="field"><label>Mobile</label><input class="input" type="tel"></div>
      <div class="field"><label>Role</label><select class="select"><option>Cashier</option><option>Store Manager</option><option>Inventory Clerk</option><option>Pharmacist</option><option>Barista</option></select></div>
      <div class="field"><label>Store</label><select class="select">${stores.map((s) => `<option>${esc(s.name)}</option>`).join('')}</select></div><div class="field"><label>POS PIN</label><input class="input" type="password" inputmode="numeric" maxlength="6" placeholder="4–6 digits"></div></div>`,
    foot: '<button class="btn" data-close>Cancel</button><button class="btn primary" data-ok>Create account</button>',
    onMount: ({ el: m, close }) => on(m, 'click', '[data-ok]', () => { close(); toast('Employee account created'); }),
  }));

  function open(e) {
    drawer({
      title: esc(e.name), subtitle: `${e.role} · ${esc(e.store)}`,
      body: `<div class="row" style="margin-bottom:16px"><span class="avatar" style="width:56px;height:56px;font-size:18px">${initials(e.name)}</span><div>${status(e.status)}<div class="subtle" style="font-size:13px;margin-top:6px">Joined ${e.joined} · ${esc(e.phone)}</div></div></div>
        <div class="stat-mini"><div><small>Sales</small><b>${compact(e.sales)}</b></div><div><small>Orders</small><b>${num(e.orders)}</b></div><div><small>Avg ticket</small><b>${compact(e.avgTicket)}</b></div></div>
        <h4 style="font-size:14px;margin:20px 0 8px">Permissions & limits</h4>
        <div class="stack" style="gap:0">${[['Max discount', e.role === 'Cashier' ? '10%' : '30%'], ['Refund limit', e.role === 'Cashier' ? 'Rs 5,000' : 'Rs 50,000'], ['View cost prices', e.role === 'Cashier' ? 'No' : 'Yes'], ['Open cash drawer', 'Yes']]
          .map(([a, b]) => `<div class="set-row"><span>${a}</span><b>${b}</b></div>`).join('')}</div>
        <h4 style="font-size:14px;margin:20px 0 8px">This week</h4>
        <ul class="timeline"><li><span class="tdot good"></span><b>Clocked in 07:56</b><br><small class="subtle">Today · Register 02</small></li><li><span class="tdot good"></span><b>Shift closed — variance Rs 0</b><br><small class="subtle">Yesterday 16:04</small></li><li><span class="tdot warn"></span><b>Discount override approved (15%)</b><br><small class="subtle">12 Dec · by Bilal Ahmed</small></li></ul>`,
      foot: '<button class="btn" data-close>Close</button><button class="btn" data-reset>Reset PIN</button><button class="btn primary" data-close>Edit</button>',
      onMount: ({ el: d }) => on(d, 'click', '[data-reset]', () => toast('PIN reset link sent by SMS')),
    });
  }
}
