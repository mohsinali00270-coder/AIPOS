import { icon, esc, money, $, $$, on, modal, toast, initials } from '../ui.js';
import { products, categories, customers, me } from '../data.js';

const PAIRS = { Bakery: 'Café', Café: 'Bakery', Dairy: 'Bakery', Grocery: 'Grocery', Beverages: 'Snacks', Snacks: 'Beverages', Pharmacy: 'Pharmacy', 'Personal Care': 'Household', Household: 'Personal Care' };

export default function render(el, ctx) {
  const s = { cat: 'All', q: '', cart: [], customer: null, discount: 0, method: 'Cash', type: 'Walk-in', held: [] };
  const find = (id) => products.find((p) => p.id === id);

  el.innerHTML = `
  <div class="pos">
    <section class="pos-left" aria-label="Products">
      <div class="pos-bar">
        <div class="input-icon">${icon('barcode', 20)}<input class="input" data-search placeholder="Scan barcode or search products (F2)" aria-label="Scan barcode or search products"></div>
        <button class="btn lg" data-held title="Held orders">${icon('pause', 18)} <span class="desktop-only">Held</span> <span class="badge plain" data-heldn>0</span></button>
      </div>
      <div class="chips" role="tablist" aria-label="Categories">${['All', ...categories].map((c) => `<button class="chip ${c === 'All' ? 'on' : ''}" data-cat="${c}">${c}<span class="n">${c === 'All' ? products.length : products.filter((p) => p.category === c).length}</span></button>`).join('')}</div>
      <div class="pos-grid" data-grid></div>
    </section>

    <section class="card cart" aria-label="Current sale">
      <div class="cart-head">
        <div class="row between"><div><b style="font-size:16px">Current sale</b><div class="subtle" style="font-size:12px">${esc(ctx.storeName())} · Register 02 · ${esc(me.name)}</div></div>
          <button class="icon-btn" data-clear aria-label="Clear sale" title="Clear sale">${icon('trash', 18)}</button></div>
        <div class="seg" style="width:100%">${['Walk-in', 'Dine-in', 'Takeaway', 'Delivery'].map((t) => `<button style="flex:1" data-type="${t}" class="${t === 'Walk-in' ? 'on' : ''}">${t}</button>`).join('')}</div>
        <button class="cust-pick" data-customer></button>
      </div>
      <div class="cart-items" data-items></div>
      <div data-upsell></div>
      <div class="totals" data-totals></div>
      <div class="pay-row">${[['Cash', 'cash'], ['Card', 'card'], ['Wallet', 'wallet']].map(([m, i]) => `<button class="pay-btn ${m === 'Cash' ? 'on' : ''}" data-method="${m}">${icon(i, 20)}${m}</button>`).join('')}</div>
      <div style="display:grid;grid-template-columns:auto auto 1fr;gap:8px;padding:12px 16px 16px">
        <button class="btn lg" data-discount title="Discount">${icon('percent', 18)}</button>
        <button class="btn lg" data-hold title="Hold order">${icon('pause', 18)}</button>
        <button class="btn primary lg" data-charge>Charge <span data-chargeamt></span> <kbd style="background:rgba(255,255,255,.15);border-color:transparent;color:#fff">F9</kbd></button>
      </div>
    </section>
  </div>`;

  const grid = $('[data-grid]', el), search = $('[data-search]', el);

  const totals = () => {
    const sub = s.cart.reduce((a, l) => a + find(l.id).price * l.qty, 0);
    const disc = Math.round(sub * s.discount / 100);
    const tax = s.cart.reduce((a, l) => { const p = find(l.id); return a + (p.price * l.qty * (1 - s.discount / 100)) * p.tax / (100 + p.tax); }, 0);
    return { sub, disc, tax: Math.round(tax), total: sub - disc, count: s.cart.reduce((a, l) => a + l.qty, 0) };
  };

  function drawGrid() {
    const q = s.q.toLowerCase();
    const list = products.filter((p) => p.active && (s.cat === 'All' || p.category === s.cat) && (!q || p.name.toLowerCase().includes(q) || p.sku.toLowerCase().includes(q) || p.barcode.includes(q)));
    grid.innerHTML = list.length ? list.map((p) => {
      const inCart = s.cart.find((l) => l.id === p.id);
      return `<button class="pcard" data-add="${p.id}" ${p.stock === 0 ? 'aria-disabled="true" style="opacity:.55"' : ''}>
        ${inCart ? `<span class="count incart" style="background:var(--brand)">${inCart.qty}</span>` : ''}
        <span class="pimg">${p.emoji}</span><b>${esc(p.name)}</b>
        <span class="pp"><span class="price">${money(p.price)}</span><span class="stock ${p.stock <= p.reorder ? 'low' : ''}">${p.stock === 0 ? 'Out' : p.stock + ' left'}</span></span></button>`;
    }).join('') : `<div class="empty" style="grid-column:1/-1">${icon('search', 32)}<div>No products match “${esc(s.q)}”</div></div>`;
  }

  function drawCart() {
    const c = s.customer;
    $('[data-customer]', el).innerHTML = c
      ? `<span class="avatar sm soft">${initials(c.name)}</span><span style="flex:1;min-width:0"><b style="display:block">${esc(c.name)}</b><small class="subtle">${c.tier} · ${c.points.toLocaleString()} pts · ${esc(c.phone)}</small></span>${icon('x', 16)}`
      : `<span class="avatar sm soft">${icon('userPlus', 16)}</span><span style="flex:1"><b style="display:block">Add customer</b><small class="subtle">Earn loyalty points & send e-receipt</small></span>${icon('chevronRight', 16)}`;
    $('[data-items]', el).innerHTML = s.cart.length ? s.cart.map((l) => {
      const p = find(l.id);
      return `<div class="cline"><div><b>${p.emoji} ${esc(p.name)}</b><br><small>${money(p.price)} each${p.tax ? ` · GST ${p.tax}%` : ' · tax exempt'}</small></div>
        <div class="lt">${money(p.price * l.qty)}</div>
        <div class="qty"><button data-dec="${p.id}" aria-label="Decrease">${icon('minus', 14)}</button><span>${l.qty}</span><button data-inc="${p.id}" aria-label="Increase">${icon('plus', 14)}</button></div>
        <div style="text-align:right"><button class="btn sm ghost danger" data-rm="${p.id}">Remove</button></div></div>`;
    }).join('') : `<div class="empty">${icon('cart', 40)}<div><b style="color:var(--text-2)">Cart is empty</b><br>Scan a barcode or tap a product to start.</div></div>`;

    const last = s.cart.at(-1) && find(s.cart.at(-1).id);
    const sug = last ? products.filter((p) => p.category === PAIRS[last.category] && p.id !== last.id && !s.cart.some((l) => l.id === p.id) && p.stock > 0).slice(0, 2) : [];
    $('[data-upsell]', el).innerHTML = sug.length ? `<div style="padding:10px 16px;border-top:1px solid var(--border);background:linear-gradient(90deg,#f4f3ff,#eefaf9)">
      <div class="row" style="font-size:12px;font-weight:600;color:var(--brand-600);margin-bottom:6px">${icon('sparkles', 14)} Frequently bought together</div>
      <div class="row">${sug.map((p) => `<button class="btn sm" data-add="${p.id}" style="flex:1;justify-content:flex-start;overflow:hidden">${p.emoji} <span style="overflow:hidden;text-overflow:ellipsis">${esc(p.name)}</span></button>`).join('')}</div></div>` : '';

    const t = totals();
    $('[data-totals]', el).innerHTML = `<div class="tr"><span>Subtotal (${t.count} items)</span><b>${money(t.sub)}</b></div>
      ${s.discount ? `<div class="tr"><span>Discount (${s.discount}%)</span><b style="color:var(--good)">− ${money(t.disc)}</b></div>` : ''}
      <div class="tr"><span>GST included</span><b>${money(t.tax)}</b></div>
      ${c ? `<div class="tr"><span>Points to earn</span><b>+${Math.floor(t.total / 100)}</b></div>` : ''}
      <div class="tr grand"><span>Total</span><span class="tnum">${money(t.total)}</span></div>`;
    $('[data-chargeamt]', el).textContent = s.cart.length ? money(t.total) : '';
    $('[data-charge]', el).disabled = !s.cart.length;
    $('[data-heldn]', el).textContent = s.held.length;
  }

  const add = (id) => {
    const p = find(id);
    if (!p || p.stock === 0) { toast(`${p ? p.name : 'Item'} is out of stock`, 'err'); return; }
    const l = s.cart.find((x) => x.id === id);
    l ? l.qty++ : s.cart.push({ id, qty: 1 });
    drawCart(); drawGrid();
  };
  const redraw = () => { drawCart(); drawGrid(); };

  on(el, 'click', '[data-add]', (e, b) => add(b.dataset.add));
  on(el, 'click', '[data-inc]', (e, b) => add(b.dataset.inc));
  on(el, 'click', '[data-dec]', (e, b) => { const l = s.cart.find((x) => x.id === b.dataset.dec); if (--l.qty <= 0) s.cart = s.cart.filter((x) => x !== l); redraw(); });
  on(el, 'click', '[data-rm]', (e, b) => { s.cart = s.cart.filter((x) => x.id !== b.dataset.rm); redraw(); });
  on(el, 'click', '[data-cat]', (e, b) => { s.cat = b.dataset.cat; $$('[data-cat]', el).forEach((x) => x.classList.toggle('on', x === b)); drawGrid(); });
  on(el, 'click', '[data-type]', (e, b) => { s.type = b.dataset.type; $$('[data-type]', el).forEach((x) => x.classList.toggle('on', x === b)); });
  on(el, 'click', '[data-method]', (e, b) => { s.method = b.dataset.method; $$('[data-method]', el).forEach((x) => x.classList.toggle('on', x === b)); });
  on(el, 'click', '[data-clear]', () => { if (s.cart.length) { s.cart = []; s.discount = 0; s.customer = null; redraw(); toast('Sale cleared'); } });
  search.addEventListener('input', () => { s.q = search.value; drawGrid(); });
  search.addEventListener('keydown', (e) => {
    if (e.key !== 'Enter') return;
    const v = search.value.trim().toLowerCase();
    const hit = products.find((p) => p.barcode === v || p.sku.toLowerCase() === v) || (s.q && products.filter((p) => p.name.toLowerCase().includes(v)).length === 1 && products.find((p) => p.name.toLowerCase().includes(v)));
    if (hit) { add(hit.id); search.value = ''; s.q = ''; drawGrid(); } else toast('No exact match — pick from the grid', 'err');
  });

  on(el, 'click', '[data-customer]', () => {
    if (s.customer) { s.customer = null; drawCart(); return; }
    modal({
      title: 'Select customer', subtitle: 'Search by name or phone number',
      body: `<div class="input-icon">${icon('search', 18)}<input class="input" data-cq placeholder="e.g. 0300 or Fatima" autofocus></div><ul class="list" data-cl style="margin:12px -20px -20px"></ul>`,
      foot: `<button class="btn" data-close>Cancel</button><button class="btn primary" data-newc>${icon('userPlus', 16)} New customer</button>`,
      onMount: ({ el: m, close }) => {
        const draw = (q = '') => { $('[data-cl]', m).innerHTML = customers.filter((c) => c.name.toLowerCase().includes(q) || c.phone.replace(/\s/g, '').includes(q.replace(/\s/g, ''))).slice(0, 7).map((c) =>
          `<li style="cursor:pointer" data-pick="${c.id}"><span class="avatar sm soft">${initials(c.name)}</span><div class="grow"><b>${esc(c.name)}</b><small>${esc(c.phone)} · ${c.points.toLocaleString()} pts</small></div><span class="badge brand plain">${c.tier}</span></li>`).join(''); };
        draw();
        $('[data-cq]', m).addEventListener('input', (e) => draw(e.target.value.toLowerCase()));
        on(m, 'click', '[data-pick]', (e, li) => { s.customer = customers.find((c) => c.id === li.dataset.pick); close(); drawCart(); toast(`${s.customer.name} added to sale`); });
        on(m, 'click', '[data-newc]', () => { close(); toast('Quick-add customer form opened (demo)'); });
      },
    });
  });

  on(el, 'click', '[data-discount]', () => {
    modal({
      title: 'Apply discount', subtitle: 'Your limit as cashier is 10%. Higher discounts need manager approval.',
      body: `<div class="chips" style="flex-wrap:wrap">${[0, 5, 10, 15, 20, 25].map((d) => `<button class="chip ${s.discount === d ? 'on' : ''}" data-d="${d}">${d ? d + '%' : 'None'}</button>`).join('')}</div>
        <div class="field" style="margin-top:16px"><label>Reason</label><select class="select"><option>Loyalty reward</option><option>Damaged packaging</option><option>Price match</option><option>Staff purchase</option></select></div>`,
      onMount: ({ el: m, close }) => on(m, 'click', '[data-d]', (e, b) => {
        const d = +b.dataset.d; close();
        if (d > 10) { toast(`Approval request sent to manager for ${d}% discount`); setTimeout(() => { s.discount = d; drawCart(); toast('Manager approved the discount'); }, 1600); }
        else { s.discount = d; drawCart(); }
      }),
    });
  });

  on(el, 'click', '[data-hold]', () => {
    if (!s.cart.length) return;
    s.held.push({ cart: s.cart, customer: s.customer, discount: s.discount, at: new Date(), total: totals().total });
    s.cart = []; s.customer = null; s.discount = 0; redraw(); toast('Order held — resume it from “Held”');
  });
  on(el, 'click', '[data-held]', () => {
    modal({
      title: 'Held orders', body: s.held.length ? `<ul class="list" style="margin:-20px">${s.held.map((h, i) => `<li><div class="grow"><b>Order #${i + 1} · ${h.customer ? esc(h.customer.name) : 'Walk-in'}</b><small>${h.cart.length} lines · held at ${h.at.toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' })}</small></div><b>${money(h.total)}</b><button class="btn sm primary" data-resume="${i}">Resume</button></li>`).join('')}</ul>` : '<div class="empty">No held orders.</div>',
      onMount: ({ el: m, close }) => on(m, 'click', '[data-resume]', (e, b) => {
        const h = s.held.splice(+b.dataset.resume, 1)[0];
        if (s.cart.length) s.held.push({ cart: s.cart, customer: s.customer, discount: s.discount, at: new Date(), total: totals().total });
        Object.assign(s, { cart: h.cart, customer: h.customer, discount: h.discount }); close(); redraw();
      }),
    });
  });

  function charge() {
    if (!s.cart.length) return;
    const t = totals();
    let tendered = '';
    modal({
      title: `Charge ${money(t.total)}`, subtitle: `${s.method} payment · ${s.type}`,
      body: s.method === 'Cash' ? `
        <div class="row between" style="margin-bottom:12px"><div><small class="subtle">Tendered</small><div data-tend style="font-size:28px;font-weight:800" class="tnum">Rs 0</div></div>
          <div style="text-align:right"><small class="subtle">Change due</small><div data-change style="font-size:28px;font-weight:800;color:var(--good)" class="tnum">—</div></div></div>
        <div class="chips" style="margin-bottom:12px">${[t.total, Math.ceil(t.total / 500) * 500, Math.ceil(t.total / 1000) * 1000, Math.ceil(t.total / 5000) * 5000].filter((v, i, a) => a.indexOf(v) === i).map((v) => `<button class="chip" data-quick="${v}">${money(v)}</button>`).join('')}</div>
        <div class="keypad">${['1', '2', '3', '4', '5', '6', '7', '8', '9', '00', '0', '⌫'].map((k) => `<button data-k="${k}">${k}</button>`).join('')}</div>`
        : `<div class="empty" style="padding:24px">${icon(s.method === 'Card' ? 'card' : 'wallet', 44)}<div style="font-size:15px;color:var(--text)"><b>${s.method === 'Card' ? 'Tap, insert or swipe card on terminal' : 'Customer scans JazzCash / Easypaisa QR'}</b></div><div>Waiting for confirmation…</div></div>`,
      foot: `<button class="btn" data-close>Back</button><button class="btn success lg" data-complete ${s.method === 'Cash' ? 'disabled' : ''}>${icon('check', 18)} Complete sale</button>`,
      onMount: ({ el: m, close }) => {
        const upd = () => {
          const v = +tendered || 0;
          $('[data-tend]', m).textContent = money(v);
          $('[data-change]', m).textContent = v >= t.total ? money(v - t.total) : '—';
          $('[data-complete]', m).disabled = v < t.total;
        };
        on(m, 'click', '[data-k]', (e, b) => { const k = b.dataset.k; tendered = k === '⌫' ? tendered.slice(0, -1) : (tendered + k).slice(0, 7); upd(); });
        on(m, 'click', '[data-quick]', (e, b) => { tendered = b.dataset.quick; upd(); });
        on(m, 'click', '[data-complete]', () => { close(); receipt(t, +tendered); });
      },
    });
  }
  on(el, 'click', '[data-charge]', charge);

  function receipt(t, tendered) {
    const inv = 'INV-' + (88413 + Math.floor(Math.random() * 50));
    const lines = s.cart.map((l) => ({ p: find(l.id), qty: l.qty }));
    modal({
      title: `${icon('checkCircle', 20, 'style="color:var(--good);vertical-align:-4px"')} Sale completed`, subtitle: `${inv} · FBR invoice reported`,
      body: `<div class="receipt">
        <div style="text-align:center"><b>AL-NOOR RETAIL</b><br>${esc(ctx.storeName())}<br>NTN 1234567-8 · STRN 32-77-8761-234-11</div><hr>
        <div class="rr"><span>${inv}</span><span>${new Date().toLocaleString('en-GB', { dateStyle: 'short', timeStyle: 'short' })}</span></div>
        <div class="rr"><span>Cashier: ${esc(me.name)}</span><span>${s.type}</span></div><hr>
        ${lines.map(({ p, qty }) => `<div class="rr"><span>${esc(p.name)}<br>&nbsp;&nbsp;${qty} × ${p.price.toLocaleString()}</span><span>${(p.price * qty).toLocaleString()}</span></div>`).join('')}<hr>
        <div class="rr"><span>Subtotal</span><span>${t.sub.toLocaleString()}</span></div>
        ${t.disc ? `<div class="rr"><span>Discount</span><span>-${t.disc.toLocaleString()}</span></div>` : ''}
        <div class="rr"><span>GST incl.</span><span>${t.tax.toLocaleString()}</span></div>
        <div class="rr"><b>TOTAL</b><b>Rs ${t.total.toLocaleString()}</b></div>
        <div class="rr"><span>${s.method}</span><span>${(tendered || t.total).toLocaleString()}</span></div>
        ${tendered ? `<div class="rr"><span>Change</span><span>${(tendered - t.total).toLocaleString()}</span></div>` : ''}<hr>
        <div style="text-align:center">FBR POS ID 812345 · FBR-${Math.floor(100000 + Math.random() * 900000)}<br>Thank you for shopping with us!</div></div>`,
      foot: `<button class="btn" data-sms>${icon('send', 16)} ${s.customer ? 'WhatsApp receipt' : 'Send e-receipt'}</button><button class="btn" data-print>${icon('printer', 16)} Print</button><button class="btn primary" data-close>New sale</button>`,
      onMount: ({ el: m }) => {
        on(m, 'click', '[data-print]', () => toast('Sent to receipt printer'));
        on(m, 'click', '[data-sms]', () => toast('Receipt sent'));
      },
      onClose: () => { s.cart = []; s.customer = null; s.discount = 0; redraw(); search.focus(); },
    });
    toast(`Sale ${inv} completed · ${money(t.total)}`);
  }

  const keys = (e) => {
    if (document.querySelector('.modal.show')) return;
    if (e.key === 'F2') { e.preventDefault(); search.focus(); }
    if (e.key === 'F9') { e.preventDefault(); charge(); }
  };
  document.addEventListener('keydown', keys);
  redraw();
  setTimeout(() => search.focus(), 50);
  return () => document.removeEventListener('keydown', keys);
}
