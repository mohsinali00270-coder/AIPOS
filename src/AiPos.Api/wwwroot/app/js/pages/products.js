import { icon, esc, money, num, compact, status, $, on, drawer, modal, toast, dataTable, debounce, downloadCsv, confirmDialog } from '../ui.js';
import { products, categories } from '../data.js';

export const hashQuery = (k) => new URLSearchParams(location.hash.split('?')[1] || '').get(k) || '';

export default function render(el, ctx) {
  const f = { q: hashQuery('q'), cat: '', status: '', supplier: '' };
  const suppliers = [...new Set(products.map((p) => p.supplier))].sort();
  const val = products.reduce((a, p) => a + p.cost * p.stock, 0);

  el.innerHTML = `
  <div class="page-head">
    <div><div class="crumb">Catalog</div><h1>Products</h1><p>Manage items, prices, barcodes and custom fields across all stores.</p></div>
    <div class="actions">
      <button class="btn" data-import>${icon('upload', 16)} Import</button>
      <button class="btn" data-export>${icon('download', 16)} Export</button>
      <button class="btn primary" data-new>${icon('plus', 16)} Add product</button>
    </div>
  </div>
  <div class="grid g-4">
    ${[['Total products', num(products.length), 'box', 's1', `${categories.length} categories`], ['Active', num(products.filter((p) => p.active).length), 'checkCircle', 's3', '1 archived'],
      ['Inventory value (cost)', compact(val), 'wallet', 's5', 'Across all stores'], ['Avg gross margin', (products.reduce((a, p) => a + p.margin, 0) / products.length).toFixed(1) + '%', 'percent', 's2', 'Weighted by SKU']]
      .map(([l, v, i, c, s]) => `<div class="card kpi"><div class="kpi-top"><span class="kpi-label">${l}</span><span class="kpi-icon" style="background:color-mix(in srgb, var(--${c}) 12%, white);color:var(--${c})">${icon(i, 18)}</span></div><div class="kpi-value">${v}</div><div class="kpi-foot">${s}</div></div>`).join('')}
  </div>
  <div class="card mt">
    <div class="toolbar">
      <div class="input-icon">${icon('search', 18)}<input class="input" data-q placeholder="Search name, SKU or barcode" value="${esc(f.q)}" aria-label="Search products"></div>
      <select class="select" data-f="cat" aria-label="Category"><option value="">All categories</option>${categories.map((c) => `<option>${c}</option>`).join('')}</select>
      <select class="select" data-f="status" aria-label="Stock status"><option value="">Any stock status</option><option>In stock</option><option>Low stock</option><option>Out of stock</option></select>
      <select class="select" data-f="supplier" aria-label="Supplier"><option value="">All suppliers</option>${suppliers.map((c) => `<option>${esc(c)}</option>`).join('')}</select>
      <span class="grow"></span>
      <button class="btn ghost sm" data-reset>Reset filters</button>
    </div>
    <div data-table></div>
  </div>`;

  const columns = [
    { key: 'name', label: 'Product', sort: true, render: (p) => `<div class="cell-main"><span class="thumb">${p.emoji}</span><div><b>${esc(p.name)}</b><small class="mono">${p.sku} · ${p.barcode}</small></div></div>` },
    { key: 'category', label: 'Category', sort: true, render: (p) => `<span class="badge plain">${p.category}</span>` },
    { key: 'price', label: 'Price', num: true, sort: true, render: (p) => `<b>${money(p.price)}</b>` },
    { key: 'cost', label: 'Cost', num: true, sort: true, render: (p) => money(p.cost) },
    { key: 'margin', label: 'Margin', num: true, sort: true, render: (p) => `${p.margin}%` },
    { key: 'stock', label: 'Stock', num: true, sort: true, render: (p) => num(p.stock) },
    { key: 'status', label: 'Status', sort: true, render: (p) => p.active ? status(p.status) : status('Inactive') },
    { key: 'act', label: '', render: (p) => `<button class="icon-btn sm" data-edit="${p.id}" aria-label="Edit ${esc(p.name)}">${icon('edit', 16)}</button>` },
  ];
  const table = dataTable($('[data-table]', el), {
    columns, rows: [], selectable: true, onRow: openProduct,
    bulk: `<button class="btn sm" data-bulk="price">${icon('tag', 14)} Update prices</button><button class="btn sm" data-bulk="export">${icon('download', 14)} Export</button><button class="btn sm danger" data-bulk="archive">${icon('trash', 14)} Archive</button>`,
  });
  const filtered = () => products.filter((p) => {
    const q = f.q.toLowerCase();
    return (!q || p.name.toLowerCase().includes(q) || p.sku.toLowerCase().includes(q) || p.barcode.includes(q))
      && (!f.cat || p.category === f.cat) && (!f.status || p.status === f.status) && (!f.supplier || p.supplier === f.supplier);
  });
  const apply = () => table.setRows(filtered());
  apply();

  $('[data-q]', el).addEventListener('input', debounce((e) => { f.q = e.target.value; apply(); }));
  on(el, 'change', '[data-f]', (e, s) => { f[s.dataset.f] = s.value; apply(); });
  on(el, 'click', '[data-reset]', () => { Object.assign(f, { q: '', cat: '', status: '', supplier: '' }); el.querySelectorAll('[data-f]').forEach((s) => (s.value = '')); $('[data-q]', el).value = ''; apply(); });
  on(el, 'click', '[data-edit]', (e, b) => openProduct(products.find((p) => p.id === b.dataset.edit)));
  on(el, 'click', '[data-new]', () => openProduct(null));
  const csvCols = [{ key: 'sku', label: 'SKU' }, { key: 'barcode', label: 'Barcode' }, { key: 'name', label: 'Name' }, { key: 'category', label: 'Category' }, { key: 'price', label: 'Price' }, { key: 'cost', label: 'Cost' }, { key: 'stock', label: 'Stock' }];
  on(el, 'click', '[data-export]', () => downloadCsv('products.csv', filtered(), csvCols));
  on(el, 'click', '[data-bulk]', async (e, b) => {
    const ids = table.selected();
    if (b.dataset.bulk === 'export') downloadCsv('products-selected.csv', products.filter((p) => ids.includes(p.id)), csvCols);
    if (b.dataset.bulk === 'price') toast(`Price update request for ${ids.length} products sent for approval`);
    if (b.dataset.bulk === 'archive' && await confirmDialog('Archive products?', `${ids.length} products will be hidden from POS. Sales history is kept.`, 'Archive', true)) {
      products.forEach((p) => { if (ids.includes(p.id)) p.active = false; }); table.clearSelection(); apply(); toast(`${ids.length} products archived`);
    }
  });
  on(el, 'click', '[data-import]', () => modal({
    title: 'Import products', subtitle: 'Upload an Excel file using the AiPos template. Rows are validated before anything is saved.',
    body: `<label class="empty" style="display:block;border:2px dashed var(--border-strong);border-radius:14px;cursor:pointer">${icon('upload', 36)}<div><b style="color:var(--text)">Drop .xlsx file here or click to browse</b><br>Up to 10,000 rows · categories & brands are created automatically</div><input type="file" accept=".xlsx,.csv" class="sr-only"></label>
      <div class="row" style="margin-top:12px"><a href="#" data-tpl>${icon('download', 14)} Download template</a></div>`,
    foot: '<button class="btn" data-close>Cancel</button><button class="btn primary" data-close>Validate file</button>',
  }));

  function openProduct(p) {
    const isNew = !p;
    p = p || { name: '', sku: '', barcode: '', category: categories[0], price: '', cost: '', tax: 18, reorder: 20, supplier: suppliers[0], emoji: '📦', stock: 0, active: true };
    drawer({
      wide: true, title: isNew ? 'Add product' : esc(p.name), subtitle: isNew ? 'Create a new item for all stores' : `${p.sku} · last updated 2 days ago`,
      body: `
        ${isNew ? '' : `<div class="stat-mini" style="margin-bottom:20px"><div><small>Sold (30d)</small><b>${num(p.sold30)}</b></div><div><small>Revenue (30d)</small><b>${compact(p.price * p.sold30)}</b></div><div><small>Days of cover</small><b>${p.daysCover}</b></div></div>`}
        <div class="form-grid">
          <div class="field full"><label for="pn">Product name</label><input id="pn" class="input" value="${esc(p.name)}" placeholder="e.g. Olper's Milk 1L" required></div>
          <div class="field"><label>SKU</label><input class="input mono" value="${esc(p.sku)}" placeholder="Auto-generated"></div>
          <div class="field"><label>Barcode</label><div class="input-icon">${icon('barcode', 18)}<input class="input mono" value="${esc(p.barcode)}" placeholder="Scan or type"></div></div>
          <div class="field"><label>Category</label><select class="select">${categories.map((c) => `<option ${c === p.category ? 'selected' : ''}>${c}</option>`).join('')}</select></div>
          <div class="field"><label>Supplier</label><select class="select">${suppliers.map((c) => `<option ${c === p.supplier ? 'selected' : ''}>${esc(c)}</option>`).join('')}</select></div>
          <div class="field"><label>Sale price (Rs)</label><input class="input" type="number" data-price value="${p.price}"></div>
          <div class="field"><label>Cost price (Rs)</label><input class="input" type="number" data-cost value="${p.cost}"></div>
          <div class="field"><label>Tax group</label><select class="select"><option ${p.tax === 18 ? 'selected' : ''}>GST 18%</option><option ${p.tax === 0 ? 'selected' : ''}>Exempt (0%)</option><option>Reduced 5%</option></select></div>
          <div class="field"><label>Reorder level</label><input class="input" type="number" value="${p.reorder}"></div>
          <div class="field full"><div class="row between" style="padding:12px;border-radius:12px;background:var(--surface-2)"><span>Calculated margin</span><b data-margin></b></div></div>
        </div>
        <h4 style="margin:24px 0 12px;font-size:14px">Custom fields <span class="badge plain brand">Pharmacy template</span></h4>
        <div class="form-grid">
          <div class="field"><label>Batch number</label><input class="input" placeholder="e.g. B-2026-118"></div>
          <div class="field"><label>Expiry date</label><input class="input" type="date" value="${p.expiry || ''}"></div>
          <div class="field"><label>Drug schedule</label><select class="select"><option>Not applicable</option><option>OTC</option><option>Schedule G (Rx)</option></select></div>
          <div class="field"><label>Storage</label><select class="select"><option>Room temperature</option><option>Refrigerated (2–8°C)</option><option>Frozen</option></select></div>
        </div>
        <div class="set-row" style="margin-top:20px"><div><b>Available at POS</b><small>Show this product on registers</small></div><label class="switch"><input type="checkbox" ${p.active ? 'checked' : ''} aria-label="Available at POS"><span></span></label></div>`,
      foot: `${isNew ? '' : `<button class="btn danger" data-close style="margin-right:auto">${icon('trash', 16)} Archive</button>`}<button class="btn" data-close>Cancel</button><button class="btn primary" data-save>${isNew ? 'Create product' : 'Save changes'}</button>`,
      onMount: ({ el: d, close }) => {
        const m = () => { const pr = +$('[data-price]', d).value, c = +$('[data-cost]', d).value; $('[data-margin]', d).textContent = pr ? `${(((pr - c) / pr) * 100).toFixed(1)}% · ${money(pr - c)} per unit` : '—'; };
        d.addEventListener('input', m); m();
        on(d, 'click', '[data-save]', () => { if (!$('#pn', d).value.trim()) { $('#pn', d).focus(); toast('Product name is required', 'err'); return; } close(); toast(isNew ? 'Product created' : 'Changes saved'); });
      },
    });
  }
}
