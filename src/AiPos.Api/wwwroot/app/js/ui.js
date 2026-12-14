// Shared UI helpers: icons, formatting, overlays, toasts, data tables.

const P = {
  dashboard: '<rect x="3" y="3" width="7" height="9" rx="1.5"/><rect x="14" y="3" width="7" height="5" rx="1.5"/><rect x="14" y="12" width="7" height="9" rx="1.5"/><rect x="3" y="16" width="7" height="5" rx="1.5"/>',
  pos: '<rect x="2" y="4" width="20" height="12" rx="2"/><path d="M8 20h8M12 16v4M6 8h4M6 12h2"/>',
  box: '<path d="M21 8 12 3 3 8v8l9 5 9-5z"/><path d="m3 8 9 5 9-5M12 13v8"/>',
  layers: '<path d="m12 2 10 5-10 5L2 7z"/><path d="m2 17 10 5 10-5M2 12l10 5 10-5"/>',
  cart: '<circle cx="9" cy="20" r="1.5"/><circle cx="18" cy="20" r="1.5"/><path d="M2 3h3l2.7 12.4a2 2 0 0 0 2 1.6h8.6a2 2 0 0 0 2-1.6L22 7H6"/>',
  truck: '<path d="M1 4h14v12H1zM15 9h4l3 3v4h-7"/><circle cx="6" cy="18" r="2"/><circle cx="18" cy="18" r="2"/>',
  users: '<path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M22 21v-2a4 4 0 0 0-3-3.9M16 3.1a4 4 0 0 1 0 7.8"/>',
  badge: '<rect x="3" y="4" width="18" height="16" rx="2"/><circle cx="9" cy="11" r="2.5"/><path d="M5.5 17a3.5 3.5 0 0 1 7 0M15 9h3M15 13h3"/>',
  chart: '<path d="M3 3v18h18"/><path d="M7 15l4-5 3 3 5-6"/>',
  sparkles: '<path d="M12 3l1.9 5.1L19 10l-5.1 1.9L12 17l-1.9-5.1L5 10l5.1-1.9z"/><path d="M19 15l.9 2.1L22 18l-2.1.9L19 21l-.9-2.1L16 18l2.1-.9zM5 2l.6 1.4L7 4l-1.4.6L5 6l-.6-1.4L3 4l1.4-.6z"/>',
  workflow: '<rect x="3" y="3" width="6" height="6" rx="1.5"/><rect x="15" y="15" width="6" height="6" rx="1.5"/><path d="M6 9v4a2 2 0 0 0 2 2h7"/><path d="m12 12 3 3-3 3"/>',
  store: '<path d="M3 9l1.5-5h15L21 9M3 9v11h18V9M3 9a3 3 0 0 0 6 0 3 3 0 0 0 6 0 3 3 0 0 0 6 0"/><path d="M9 20v-6h6v6"/>',
  settings: '<circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 0 1-4 0v-.1A1.7 1.7 0 0 0 9 19.4a1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8 1.7 1.7 0 0 0-1.5-1H3a2 2 0 0 1 0-4h.1A1.7 1.7 0 0 0 4.6 9a1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 0 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 0 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1z"/>',
  search: '<circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/>',
  bell: '<path d="M6 8a6 6 0 0 1 12 0c0 7 3 9 3 9H3s3-2 3-9"/><path d="M10.3 21a1.9 1.9 0 0 0 3.4 0"/>',
  menu: '<path d="M3 6h18M3 12h18M3 18h18"/>',
  panel: '<rect x="3" y="3" width="18" height="18" rx="2"/><path d="M9 3v18"/>',
  plus: '<path d="M12 5v14M5 12h14"/>',
  minus: '<path d="M5 12h14"/>',
  x: '<path d="M18 6 6 18M6 6l12 12"/>',
  check: '<path d="M20 6 9 17l-5-5"/>',
  checkCircle: '<circle cx="12" cy="12" r="9"/><path d="m8 12 3 3 5-6"/>',
  alert: '<path d="M10.3 3.9 1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0z"/><path d="M12 9v4M12 17h.01"/>',
  info: '<circle cx="12" cy="12" r="9"/><path d="M12 16v-4M12 8h.01"/>',
  up: '<path d="m7 14 5-5 5 5"/>',
  down: '<path d="m7 10 5 5 5-5"/>',
  arrowRight: '<path d="M5 12h14M13 6l6 6-6 6"/>',
  chevronDown: '<path d="m6 9 6 6 6-6"/>',
  chevronLeft: '<path d="m15 18-6-6 6-6"/>',
  chevronRight: '<path d="m9 18 6-6-6-6"/>',
  dollar: '<path d="M12 2v20M17 5H9.5a3.5 3.5 0 0 0 0 7h5a3.5 3.5 0 0 1 0 7H6"/>',
  wallet: '<path d="M20 7V5a2 2 0 0 0-2-2H5a2 2 0 0 0 0 4h15v4M20 17v2a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5"/><path d="M22 11h-5a2 2 0 0 0 0 4h5z"/>',
  card: '<rect x="2" y="5" width="20" height="14" rx="2"/><path d="M2 10h20M6 15h4"/>',
  cash: '<rect x="2" y="6" width="20" height="12" rx="2"/><circle cx="12" cy="12" r="2.5"/><path d="M6 12h.01M18 12h.01"/>',
  trend: '<path d="m22 7-8.5 8.5-5-5L2 17"/><path d="M16 7h6v6"/>',
  receipt: '<path d="M4 2v20l3-2 3 2 2-2 2 2 3-2 3 2V2l-3 2-3-2-2 2-2-2-3 2z"/><path d="M8 8h8M8 12h8M8 16h5"/>',
  barcode: '<path d="M3 5v14M7 5v14M11 5v14M14 5v14M17 5v14M21 5v14"/>',
  filter: '<path d="M3 4h18l-7 8.5V19l-4 2v-8.5z"/>',
  download: '<path d="M12 3v12M7 10l5 5 5-5M5 21h14"/>',
  upload: '<path d="M12 21V9M7 14l5-5 5 5M5 3h14"/>',
  edit: '<path d="M12 20h9"/><path d="M16.5 3.5a2.1 2.1 0 1 1 3 3L7 19l-4 1 1-4z"/>',
  trash: '<path d="M3 6h18M8 6V4h8v2M6 6l1 14h10l1-14"/>',
  more: '<circle cx="5" cy="12" r="1.3"/><circle cx="12" cy="12" r="1.3"/><circle cx="19" cy="12" r="1.3"/>',
  send: '<path d="M22 2 11 13M22 2l-7 20-4-9-9-4z"/>',
  clock: '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>',
  pause: '<rect x="6" y="4" width="4" height="16" rx="1"/><rect x="14" y="4" width="4" height="16" rx="1"/>',
  user: '<circle cx="12" cy="8" r="4"/><path d="M4 21a8 8 0 0 1 16 0"/>',
  userPlus: '<circle cx="9" cy="8" r="4"/><path d="M2 21a7 7 0 0 1 14 0M19 8v6M16 11h6"/>',
  percent: '<path d="M19 5 5 19"/><circle cx="6.5" cy="6.5" r="2.5"/><circle cx="17.5" cy="17.5" r="2.5"/>',
  printer: '<path d="M6 9V2h12v7"/><rect x="2" y="9" width="20" height="9" rx="2"/><path d="M6 14h12v8H6z"/>',
  refresh: '<path d="M21 12a9 9 0 0 1-15.5 6.3L3 16M3 12A9 9 0 0 1 18.5 5.7L21 8"/><path d="M21 3v5h-5M3 21v-5h5"/>',
  zap: '<path d="M13 2 3 14h9l-1 8 10-12h-9z"/>',
  map: '<path d="M12 22s7-6.1 7-12a7 7 0 0 0-14 0c0 5.9 7 12 7 12z"/><circle cx="12" cy="10" r="2.5"/>',
  logout: '<path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4M16 17l5-5-5-5M21 12H9"/>',
  shield: '<path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/>',
  plug: '<path d="M9 2v6M15 2v6M6 8h12v4a6 6 0 0 1-12 0zM12 18v4"/>',
  globe: '<circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18"/>',
  calendar: '<rect x="3" y="4" width="18" height="18" rx="2"/><path d="M16 2v4M8 2v4M3 10h18"/>',
  star: '<path d="m12 2 3.1 6.3 6.9 1-5 4.9 1.2 6.8-6.2-3.2-6.2 3.2L7 14.2 2 9.3l6.9-1z"/>',
  phone: '<path d="M22 16.9v3a2 2 0 0 1-2.2 2 19.8 19.8 0 0 1-8.6-3.1 19.5 19.5 0 0 1-6-6A19.8 19.8 0 0 1 2.1 4.2 2 2 0 0 1 4.1 2h3a2 2 0 0 1 2 1.7c.1 1 .4 1.9.7 2.8a2 2 0 0 1-.5 2.1L8 9.9a16 16 0 0 0 6 6l1.3-1.3a2 2 0 0 1 2.1-.4c.9.3 1.8.6 2.8.7a2 2 0 0 1 1.7 2z"/>',
  mail: '<rect x="2" y="4" width="20" height="16" rx="2"/><path d="m22 6-10 7L2 6"/>',
  tag: '<path d="M20.6 13.4 13.4 20.6a2 2 0 0 1-2.8 0L2 12V2h10l8.6 8.6a2 2 0 0 1 0 2.8z"/><circle cx="7" cy="7" r="1.5"/>',
  transfer: '<path d="M17 3l4 4-4 4M21 7H9M7 21l-4-4 4-4M3 17h12"/>',
  clipboard: '<rect x="8" y="2" width="8" height="4" rx="1"/><path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/><path d="m9 14 2 2 4-4"/>',
  brain: '<path d="M9.5 2A2.5 2.5 0 0 0 7 4.5v.5a3 3 0 0 0-3 3 3 3 0 0 0 .8 2A3 3 0 0 0 4 12.5a3 3 0 0 0 2 2.8V16a3 3 0 0 0 3 3h.5V2zM14.5 2A2.5 2.5 0 0 1 17 4.5v.5a3 3 0 0 1 3 3 3 3 0 0 1-.8 2 3 3 0 0 1 .8 2.5 3 3 0 0 1-2 2.8V16a3 3 0 0 1-3 3h-.5V2z"/>',
  thumbUp: '<path d="M7 10v11M2 12v7a2 2 0 0 0 2 2h12.5a2 2 0 0 0 2-1.6l1.4-7A2 2 0 0 0 18 10h-5V5a3 3 0 0 0-3-3L7 10z"/>',
  copy: '<rect x="9" y="9" width="12" height="12" rx="2"/><path d="M5 15V5a2 2 0 0 1 2-2h10"/>',
  eye: '<path d="M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12z"/><circle cx="12" cy="12" r="3"/>',
  grid: '<rect x="3" y="3" width="7" height="7" rx="1"/><rect x="14" y="3" width="7" height="7" rx="1"/><rect x="3" y="14" width="7" height="7" rx="1"/><rect x="14" y="14" width="7" height="7" rx="1"/>',
  list: '<path d="M8 6h13M8 12h13M8 18h13M3 6h.01M3 12h.01M3 18h.01"/>',
};

export function icon(name, size = 18, extra = '') {
  return `<svg width="${size}" height="${size}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" ${extra}>${P[name] || ''}</svg>`;
}

const ESC = { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' };
export const esc = (v) => String(v ?? '').replace(/[&<>"']/g, (c) => ESC[c]);

const nf0 = new Intl.NumberFormat('en-PK', { maximumFractionDigits: 0 });
export const num = (v) => nf0.format(v);
export const money = (v) => 'Rs ' + nf0.format(Math.round(v));
export function compact(v, prefix = 'Rs ') {
  const a = Math.abs(v);
  if (a >= 1e7) return prefix + (v / 1e7).toFixed(2).replace(/\.?0+$/, '') + ' Cr';
  if (a >= 1e5) return prefix + (v / 1e5).toFixed(2).replace(/\.?0+$/, '') + ' L';
  if (a >= 1e3) return prefix + (v / 1e3).toFixed(1).replace(/\.0$/, '') + 'K';
  return prefix + nf0.format(v);
}
export const pct = (v, d = 1) => (v > 0 ? '+' : '') + v.toFixed(d) + '%';
export function delta(v) {
  return `<span class="delta ${v >= 0 ? 'up' : 'down'}">${icon(v >= 0 ? 'up' : 'down', 14)}${Math.abs(v).toFixed(1)}%</span>`;
}
export const initials = (name) => name.split(/\s+/).map((s) => s[0]).slice(0, 2).join('').toUpperCase();

const STATUS = {
  good: ['Completed', 'Paid', 'Active', 'In stock', 'Approved', 'Received', 'Healthy', 'Open', 'On shift', 'Connected', 'Delivered'],
  warn: ['Pending', 'Low stock', 'Pending approval', 'Partially received', 'Draft', 'On break', 'Partial', 'Expiring', 'Held', 'Ordered'],
  bad: ['Refunded', 'Out of stock', 'Rejected', 'Cancelled', 'Overdue', 'Inactive', 'Critical', 'Off', 'Expired', 'Voided'],
  info: ['Sent', 'In transit', 'Scheduled', 'Processing'],
};
export function status(label) {
  const kind = Object.keys(STATUS).find((k) => STATUS[k].includes(label)) || '';
  return `<span class="badge ${kind}">${esc(label)}</span>`;
}

export const $ = (sel, root = document) => root.querySelector(sel);
export const $$ = (sel, root = document) => [...root.querySelectorAll(sel)];
export function on(root, event, selector, handler) {
  root.addEventListener(event, (e) => {
    const t = e.target.closest(selector);
    if (t && root.contains(t)) handler(e, t);
  });
}

// ---------- Toasts ----------
export function toast(text, kind = 'ok') {
  let host = $('.toasts');
  if (!host) { host = document.createElement('div'); host.className = 'toasts'; host.setAttribute('role', 'status'); document.body.append(host); }
  const t = document.createElement('div');
  t.className = 'toast' + (kind === 'err' ? ' err' : '');
  t.innerHTML = icon(kind === 'err' ? 'alert' : 'checkCircle', 18) + `<span>${esc(text)}</span>`;
  host.append(t);
  setTimeout(() => { t.style.opacity = '0'; t.style.transition = 'opacity .3s'; setTimeout(() => t.remove(), 300); }, 2800);
}

// ---------- Modal & drawer ----------
let openCount = 0;
export function overlay({ kind = 'modal', title = '', subtitle = '', body = '', foot = '', wide = false, cls = '', onMount, onClose } = {}) {
  const prevFocus = document.activeElement;
  const ov = document.createElement('div');
  ov.className = 'overlay';
  const box = document.createElement('div');
  box.className = `${kind}${wide ? ' wide' : ''} ${cls}`;
  box.setAttribute('role', 'dialog');
  box.setAttribute('aria-modal', 'true');
  box.innerHTML = (title ? `<div class="ov-head"><div><h3>${title}</h3>${subtitle ? `<p>${subtitle}</p>` : ''}</div>
      <button class="icon-btn" data-close aria-label="Close">${icon('x')}</button></div>` : '') +
    `<div class="ov-body ${title ? '' : 'flush'}">${body}</div>` + (foot ? `<div class="ov-foot">${foot}</div>` : '');
  document.body.append(ov, box);
  openCount++;
  requestAnimationFrame(() => { ov.classList.add('show'); box.classList.add('show'); });
  let closed = false;
  const close = () => {
    if (closed) return; closed = true; onClose?.();
    ov.classList.remove('show'); box.classList.remove('show');
    document.removeEventListener('keydown', onKey);
    setTimeout(() => { ov.remove(); box.remove(); openCount--; prevFocus?.focus?.(); }, 220);
  };
  const onKey = (e) => { if (e.key === 'Escape') close(); };
  document.addEventListener('keydown', onKey);
  ov.addEventListener('click', close);
  on(box, 'click', '[data-close]', close);
  const api = { el: box, close };
  onMount?.(api);
  setTimeout(() => (box.querySelector('[autofocus]') || box.querySelector('input,select,textarea,button:not([data-close])'))?.focus(), 60);
  return api;
}
export const modal = (o) => overlay({ ...o, kind: 'modal' });
export const drawer = (o) => overlay({ ...o, kind: 'drawer' });
export const isOverlayOpen = () => openCount > 0;

export function confirmDialog(title, text, okLabel = 'Confirm', danger = false) {
  return new Promise((resolve) => {
    let ok = false;
    modal({
      title, body: `<p class="muted">${text}</p>`,
      foot: `<button class="btn" data-close>Cancel</button><button class="btn ${danger ? 'danger solid' : 'primary'}" data-ok>${okLabel}</button>`,
      onMount: ({ el, close }) => on(el, 'click', '[data-ok]', () => { ok = true; close(); }),
      onClose: () => resolve(ok),
    });
  });
}

// ---------- Popover menu ----------
export function popover(anchor, html, { align = 'right', width } = {}) {
  closePopovers();
  const m = document.createElement('div');
  m.className = 'menu';
  m.dataset.popover = '1';
  if (width) m.style.width = width + 'px';
  m.innerHTML = html;
  document.body.append(m);
  const r = anchor.getBoundingClientRect();
  const w = m.offsetWidth;
  let left = align === 'right' ? r.right - w : r.left;
  left = Math.max(8, Math.min(left, window.innerWidth - w - 8));
  m.style.left = left + window.scrollX + 'px';
  m.style.top = r.bottom + 6 + window.scrollY + 'px';
  setTimeout(() => document.addEventListener('click', outside), 0);
  function outside(e) { if (!m.contains(e.target)) { closePopovers(); document.removeEventListener('click', outside); } }
  m.addEventListener('click', (e) => { if (e.target.closest('button,a')) setTimeout(closePopovers, 0); });
  return m;
}
export function closePopovers() { $$('[data-popover]').forEach((m) => m.remove()); }

// ---------- Data table ----------
// columns: [{ key, label, num?, sort?: fn|true, render?: (row) => html, width? }]
export function dataTable(host, { columns, rows, pageSize = 10, selectable = false, onRow, empty = 'No records match your filters.', bulk = '' }) {
  const state = { sortKey: null, dir: 1, page: 0, rows, selected: new Set() };
  host.innerHTML = `${selectable ? `<div class="bulkbar">${'<span data-selcount></span>'}<span class="grow"></span>${bulk}</div>` : ''}
    <div class="table-wrap"><table class="tbl"><thead></thead><tbody></tbody></table></div><div class="table-foot"></div>`;
  const thead = $('thead', host), tbody = $('tbody', host), foot = $('.table-foot', host);

  function sorted() {
    if (!state.sortKey) return state.rows;
    const col = columns.find((c) => c.key === state.sortKey);
    const get = typeof col.sort === 'function' ? col.sort : (r) => r[col.key];
    return [...state.rows].sort((a, b) => {
      const x = get(a), y = get(b);
      return (typeof x === 'number' ? x - y : String(x).localeCompare(String(y))) * state.dir;
    });
  }
  function draw() {
    const all = sorted();
    const pages = Math.max(1, Math.ceil(all.length / pageSize));
    state.page = Math.min(state.page, pages - 1);
    const slice = all.slice(state.page * pageSize, state.page * pageSize + pageSize);
    const allOnPage = slice.length && slice.every((r) => state.selected.has(r.id));
    thead.innerHTML = `<tr>${selectable ? `<th class="chk"><input type="checkbox" data-all aria-label="Select all" ${allOnPage ? 'checked' : ''}></th>` : ''}${columns.map((c) =>
      `<th class="${c.num ? 'num' : ''} ${c.sort ? 'sortable' : ''}" ${c.sort ? `data-sort="${c.key}" aria-sort="${state.sortKey === c.key ? (state.dir > 0 ? 'ascending' : 'descending') : 'none'}" tabindex="0"` : ''} ${c.width ? `style="width:${c.width}"` : ''}>${c.label}${state.sortKey === c.key ? `<span class="arrow">${state.dir > 0 ? '↑' : '↓'}</span>` : ''}</th>`).join('')}</tr>`;
    tbody.innerHTML = slice.length ? slice.map((r) => `<tr data-id="${esc(r.id)}" class="${onRow ? 'clickable' : ''}">${selectable ? `<td class="chk"><input type="checkbox" data-sel aria-label="Select row" ${state.selected.has(r.id) ? 'checked' : ''}></td>` : ''}${columns.map((c) =>
      `<td class="${c.num ? 'num' : ''}">${c.render ? c.render(r) : esc(r[c.key])}</td>`).join('')}</tr>`).join('')
      : `<tr><td colspan="${columns.length + (selectable ? 1 : 0)}"><div class="empty">${icon('search', 32)}<div>${empty}</div></div></td></tr>`;
    const from = all.length ? state.page * pageSize + 1 : 0, to = Math.min(all.length, (state.page + 1) * pageSize);
    foot.innerHTML = `<span>Showing <b>${from}–${to}</b> of <b>${num(all.length)}</b></span>
      <div class="pager"><button class="btn sm" data-pg="-1" ${state.page === 0 ? 'disabled' : ''} aria-label="Previous page">${icon('chevronLeft', 16)}</button>
      <button class="btn sm ghost" disabled>Page ${state.page + 1} of ${pages}</button>
      <button class="btn sm" data-pg="1" ${state.page >= pages - 1 ? 'disabled' : ''} aria-label="Next page">${icon('chevronRight', 16)}</button></div>`;
    if (selectable) {
      $('.bulkbar', host).classList.toggle('show', state.selected.size > 0);
      $('[data-selcount]', host).textContent = `${state.selected.size} selected`;
    }
  }
  const sortBy = (k) => { state.dir = state.sortKey === k ? -state.dir : 1; state.sortKey = k; draw(); };
  on(thead, 'click', '[data-sort]', (e, t) => sortBy(t.dataset.sort));
  on(thead, 'keydown', '[data-sort]', (e, t) => { if (e.key === 'Enter') sortBy(t.dataset.sort); });
  on(foot, 'click', '[data-pg]', (e, t) => { state.page += +t.dataset.pg; draw(); });
  on(host, 'change', '[data-all]', (e, t) => {
    const all = sorted().slice(state.page * pageSize, state.page * pageSize + pageSize);
    all.forEach((r) => (t.checked ? state.selected.add(r.id) : state.selected.delete(r.id))); draw();
  });
  on(tbody, 'change', '[data-sel]', (e, t) => {
    const id = t.closest('tr').dataset.id; t.checked ? state.selected.add(id) : state.selected.delete(id); draw();
  });
  on(tbody, 'click', 'tr[data-id]', (e, tr) => {
    if (e.target.closest('input,button,a,[data-stop]')) return;
    onRow?.(state.rows.find((r) => String(r.id) === tr.dataset.id));
  });
  draw();
  return {
    setRows(r) { state.rows = r; state.page = 0; draw(); },
    selected: () => [...state.selected],
    clearSelection() { state.selected.clear(); draw(); },
    redraw: draw,
  };
}

export function debounce(fn, ms = 150) { let t; return (...a) => { clearTimeout(t); t = setTimeout(() => fn(...a), ms); }; }
export const sum = (arr, f = (x) => x) => arr.reduce((a, x) => a + f(x), 0);

export function downloadCsv(filename, rows, columns) {
  const head = columns.map((c) => c.label).join(',');
  const body = rows.map((r) => columns.map((c) => `"${String(c.value ? c.value(r) : r[c.key] ?? '').replace(/"/g, '""')}"`).join(',')).join('\n');
  const url = URL.createObjectURL(new Blob([head + '\n' + body], { type: 'text/csv' }));
  const a = Object.assign(document.createElement('a'), { href: url, download: filename });
  document.body.append(a); a.click(); a.remove(); setTimeout(() => URL.revokeObjectURL(url), 1000);
  toast(`Exported ${rows.length} rows to ${filename}`);
}
