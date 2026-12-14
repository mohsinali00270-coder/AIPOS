// App shell: sidebar, topbar, hash router, command palette, notifications, AI side panel.
import { icon, esc, $, $$, on, popover, drawer, modal, toast, initials, isOverlayOpen } from './ui.js';
import { me, tenant, stores, notifications, approvals, products } from './data.js';
import { mountChat } from './ai-engine.js';

const NAV = [
  { section: 'Overview' },
  { path: 'dashboard', label: 'Dashboard', icon: 'dashboard' },
  { path: 'pos', label: 'POS & Billing', icon: 'pos' },
  { section: 'Catalog & stock' },
  { path: 'products', label: 'Products', icon: 'box' },
  { path: 'inventory', label: 'Inventory', icon: 'layers', badge: () => products.filter((p) => p.status !== 'In stock').length },
  { path: 'purchases', label: 'Purchases', icon: 'cart' },
  { path: 'suppliers', label: 'Suppliers', icon: 'truck' },
  { section: 'People' },
  { path: 'customers', label: 'Customers', icon: 'users' },
  { path: 'employees', label: 'Employees', icon: 'badge' },
  { section: 'Intelligence' },
  { path: 'reports', label: 'Reports & Analytics', icon: 'chart' },
  { path: 'ai', label: 'AI Insights', icon: 'sparkles', ai: true },
  { path: 'workflows', label: 'Workflow Automation', icon: 'workflow', badge: () => approvals.length },
  { section: 'Business' },
  { path: 'stores', label: 'Stores', icon: 'store' },
  { path: 'settings', label: 'Settings', icon: 'settings' },
];
const PAGES = NAV.filter((n) => n.path);
const loaders = {
  dashboard: () => import('./pages/dashboard.js'), pos: () => import('./pages/pos.js'), products: () => import('./pages/products.js'),
  inventory: () => import('./pages/inventory.js'), purchases: () => import('./pages/purchases.js'), suppliers: () => import('./pages/suppliers.js'),
  customers: () => import('./pages/customers.js'), employees: () => import('./pages/employees.js'), reports: () => import('./pages/reports.js'),
  ai: () => import('./pages/ai.js'), workflows: () => import('./pages/workflows.js'), stores: () => import('./pages/stores.js'), settings: () => import('./pages/settings.js'),
};

const pref = (k, v) => { try { if (v === undefined) return localStorage.getItem('aipos.' + k); localStorage.setItem('aipos.' + k, v); } catch { return null; } };
export const ctx = {
  store: pref('store') || 'all',
  navigate: (p) => { location.hash = '#/' + p; },
  storeName: () => (ctx.store === 'all' ? 'All stores' : stores.find((s) => s.id === ctx.store)?.name),
  openAssistant: (q) => openAssistant(q),
};

const app = document.getElementById('app');
app.innerHTML = `
<div class="shell ${pref('collapsed') === '1' ? 'collapsed' : ''}">
  <aside class="sidebar" aria-label="Main navigation">
    <div class="brand"><div class="brand-mark">${icon('sparkles', 20)}</div><div class="brand-name">AiPos<small>${esc(tenant.name)}</small></div></div>
    <nav class="nav">${NAV.map((n) => n.section ? `<div class="nav-section">${n.section}</div>` :
      `<a href="#/${n.path}" data-path="${n.path}" title="${n.label}">${icon(n.icon, 20)}<span>${n.label}</span>${n.ai ? '<em class="ai-dot">AI</em>' : ''}${n.badge ? `<em class="badge plain warn">${n.badge()}</em>` : ''}</a>`).join('')}</nav>
    <div class="sidebar-foot"><div class="plan-card"><strong>${tenant.plan} plan</strong>20 of 25 registers in use<div class="bar"><span style="width:80%"></span></div><a href="#/settings">Manage plan →</a></div></div>
  </aside>
  <div class="scrim" data-scrim></div>
  <div class="main">
    <header class="topbar">
      <button class="icon-btn mobile-only" data-mobile-menu aria-label="Open menu">${icon('menu')}</button>
      <button class="icon-btn desktop-only" data-collapse aria-label="Collapse sidebar" title="Collapse sidebar">${icon('panel')}</button>
      <button class="search-trigger" data-palette>${icon('search', 18)}<span>Search products, customers, invoices, pages…</span><kbd>Ctrl K</kbd></button>
      <div class="spacer"></div>
      <div class="store-switch desktop-only"><select class="select" data-store aria-label="Store" style="height:38px;min-width:180px">
        <option value="all">All stores (${stores.length})</option>${stores.map((s) => `<option value="${s.id}">${esc(s.name)}</option>`).join('')}</select></div>
      <button class="btn ai sm desktop-only" data-assistant style="height:38px">${icon('sparkles', 16)} Ask AI</button>
      <button class="icon-btn" data-notif aria-label="Notifications">${icon('bell')}<span class="dot"></span></button>
      <button class="user-chip" data-user aria-label="Account menu"><span class="avatar sm">${initials(me.name)}</span><span class="who"><b>${esc(me.name)}</b><small>${me.role}</small></span>${icon('chevronDown', 16, 'class="desktop-only"')}</button>
    </header>
    <main class="content" id="view" tabindex="-1"></main>
  </div>
</div>
<button class="ai-fab" data-assistant aria-label="Open AI assistant">${icon('sparkles', 20)}<span>Ask AiPos</span></button>`;

const shell = $('.shell'), view = $('#view');
$('[data-store]').value = ctx.store;

let cleanup = null;
async function route() {
  const path = (location.hash.replace(/^#\/?/, '').split('?')[0] || 'dashboard');
  const page = PAGES.find((p) => p.path === path) ? path : 'dashboard';
  $$('.nav a').forEach((a) => { const active = a.dataset.path === page; a.classList.toggle('active', active); active ? a.setAttribute('aria-current', 'page') : a.removeAttribute('aria-current'); });
  shell.classList.remove('mobile-open');
  $('.ai-fab').style.display = page === 'ai' || page === 'pos' ? 'none' : '';
  document.title = `${PAGES.find((p) => p.path === page).label} · AiPos`;
  try { cleanup?.(); } catch { /* ignore */ }
  cleanup = null;
  view.innerHTML = '<div class="empty">Loading…</div>';
  try {
    const mod = await loaders[page]();
    view.innerHTML = '';
    cleanup = mod.default(view, ctx) || null;
  } catch (err) {
    console.error(err);
    view.innerHTML = `<div class="card pad"><b>Could not load this screen.</b><p class="muted">${esc(err.message)}</p></div>`;
  }
  window.scrollTo(0, 0);
}
window.addEventListener('hashchange', route);
route();

// ---------- Shell interactions ----------
on(document, 'click', '[data-collapse]', () => { shell.classList.toggle('collapsed'); pref('collapsed', shell.classList.contains('collapsed') ? '1' : '0'); });
on(document, 'click', '[data-mobile-menu]', () => shell.classList.add('mobile-open'));
on(document, 'click', '[data-scrim]', () => shell.classList.remove('mobile-open'));
on(document, 'click', '[data-assistant]', () => openAssistant());
on(document, 'click', '[data-palette]', () => openPalette());
$('[data-store]').addEventListener('change', (e) => { ctx.store = e.target.value; pref('store', ctx.store); toast(`Showing ${ctx.storeName()}`); route(); });

on(document, 'click', '[data-notif]', (e, b) => {
  popover(b, `<div class="row between" style="padding:8px 10px"><b>Notifications</b><a href="#/workflows" class="subtle" style="font-size:12px">View all</a></div>
    ${notifications.map((n) => `<div class="notif"><span class="ni" style="background:var(--${n.tone === 'brand' ? 'brand-50' : n.tone + '-bg'});color:var(--${n.tone === 'brand' ? 'brand' : n.tone})">${icon(n.icon, 16)}</span>
      <div style="flex:1;min-width:0"><b>${esc(n.title)}</b><small>${esc(n.sub)}</small></div><small class="subtle">${n.time}</small></div>`).join('')}`, { width: 360 });
});
on(document, 'click', '[data-user]', (e, b) => {
  popover(b, `<div class="m-head">Signed in to <b>${esc(tenant.name)}</b><br>${esc(me.email)}</div><hr>
    <a href="#/settings">${icon('user', 16)} My profile</a><a href="#/settings">${icon('settings', 16)} Business settings</a>
    <button data-shortcuts>${icon('zap', 16)} Keyboard shortcuts</button><hr>
    <button data-logout style="color:var(--bad)">${icon('logout', 16)} Sign out</button>`);
});
on(document, 'click', '[data-logout]', () => toast('Signed out (demo mode)'));
on(document, 'click', '[data-shortcuts]', showShortcuts);

function showShortcuts() {
  const k = [['Ctrl K', 'Search everything'], ['Ctrl J', 'Ask AI assistant'], ['G then D', 'Go to dashboard'], ['G then P', 'Go to POS'], ['F2', 'POS: focus barcode / search'], ['F9', 'POS: charge'], ['Esc', 'Close dialogs']];
  modal({ title: 'Keyboard shortcuts', body: `<div class="stack">${k.map(([a, b]) => `<div class="row between"><span>${b}</span><kbd>${a}</kbd></div>`).join('')}</div>` });
}

let gPressed = 0;
document.addEventListener('keydown', (e) => {
  const typing = /INPUT|TEXTAREA|SELECT/.test(document.activeElement?.tagName);
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); openPalette(); return; }
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'j') { e.preventDefault(); openAssistant(); return; }
  if (typing || isOverlayOpen()) return;
  if (e.key === 'g') { gPressed = Date.now(); return; }
  if (Date.now() - gPressed < 800) {
    const map = { d: 'dashboard', p: 'pos', i: 'inventory', r: 'reports', a: 'ai', c: 'customers', w: 'workflows' };
    if (map[e.key]) ctx.navigate(map[e.key]);
    gPressed = 0;
  }
});

// ---------- Command palette ----------
async function openPalette() {
  const { customers, transactions } = await import('./data.js');
  modal({
    cls: 'palette',
    body: `<div class="p-search">${icon('search', 20)}<input placeholder="Type a page, product, customer or invoice…" aria-label="Search" autofocus><kbd>Esc</kbd></div><div class="p-list" role="listbox"></div>`,
    onMount: ({ el, close }) => {
      const input = $('input', el), list = $('.p-list', el);
      let items = [], idx = 0;
      const draw = () => {
        const q = input.value.trim().toLowerCase();
        const m = (s) => s.toLowerCase().includes(q);
        const groups = [
          ['Pages', PAGES.filter((p) => !q || m(p.label)).map((p) => ({ icon: p.icon, label: p.label, hint: 'Page', go: () => ctx.navigate(p.path) }))],
          ['Ask AI', q ? [{ icon: 'sparkles', label: `Ask AI: “${input.value.trim()}”`, hint: 'Ctrl J', go: () => openAssistant(input.value.trim()) }] : []],
          ['Products', q ? products.filter((p) => m(p.name) || m(p.sku) || p.barcode.includes(q)).slice(0, 5).map((p) => ({ icon: 'box', label: `${p.emoji} ${p.name}`, hint: p.sku, go: () => ctx.navigate('products?q=' + encodeURIComponent(p.name)) })) : []],
          ['Customers', q ? customers.filter((c) => m(c.name) || c.phone.replace(/\s/g, '').includes(q.replace(/\s/g, ''))).slice(0, 4).map((c) => ({ icon: 'user', label: c.name, hint: c.phone, go: () => ctx.navigate('customers?q=' + encodeURIComponent(c.name)) })) : []],
          ['Invoices', q ? transactions.filter((t) => m(t.id)).slice(0, 4).map((t) => ({ icon: 'receipt', label: t.id, hint: t.customer, go: () => ctx.navigate('dashboard') })) : []],
        ].filter(([, a]) => a.length);
        items = groups.flatMap(([, a]) => a); idx = Math.min(idx, items.length - 1);
        let k = 0;
        list.innerHTML = groups.length ? groups.map(([g, a]) => `<div class="p-group">${g}</div>${a.map((it) => `<button class="p-item ${k === idx ? 'on' : ''}" data-k="${k++}" role="option">${icon(it.icon, 18)}<span>${esc(it.label)}</span><small>${esc(it.hint)}</small></button>`).join('')}`).join('')
          : `<div class="empty">No results for “${esc(input.value)}”</div>`;
      };
      input.addEventListener('input', () => { idx = 0; draw(); });
      input.addEventListener('keydown', (e) => {
        if (e.key === 'ArrowDown') { idx = Math.min(items.length - 1, idx + 1); draw(); e.preventDefault(); }
        if (e.key === 'ArrowUp') { idx = Math.max(0, idx - 1); draw(); e.preventDefault(); }
        if (e.key === 'Enter' && items[idx]) { close(); items[idx].go(); }
      });
      on(list, 'click', '[data-k]', (e, b) => { close(); items[+b.dataset.k].go(); });
      draw();
    },
  });
}

// ---------- AI side panel ----------
function openAssistant(question) {
  drawer({
    wide: true,
    title: `<span class="row">${icon('sparkles', 18, 'style="color:var(--brand)"')} <span class="gradient-text">AiPos Assistant</span></span>`,
    subtitle: 'Ask about sales, stock, customers or forecasts in plain language.',
    body: '<div data-chat style="height:100%"></div>',
    onMount: ({ el }) => {
      $('.ov-body', el).style.padding = '0';
      mountChat($('[data-chat]', el), { ctx, initial: question });
    },
  });
}
