import { icon, esc, $, $$, on, toast } from '../ui.js';
import { tenant } from '../data.js';

const INDUSTRIES = [
  ['retail', '🛒', 'Retail & supermarket', 'Barcodes, variants, loyalty'], ['pharmacy', '💊', 'Pharmacy', 'Batches, expiry, Rx schedules'],
  ['grocery', '🥬', 'Grocery', 'Weighed items, PLU, fresh'], ['restaurant', '🍽️', 'Restaurant & café', 'Tables, modifiers, KOT'],
];
const SECTIONS = [['business', 'Business profile', 'store'], ['industry', 'Industry mode', 'grid'], ['pos', 'POS & receipts', 'receipt'], ['tax', 'Tax & FBR', 'percent'],
  ['roles', 'Roles & permissions', 'shield'], ['ai', 'AI settings', 'sparkles'], ['integrations', 'Integrations', 'plug'], ['billing', 'Plan & billing', 'card']];

export default function render(el) {
  el.innerHTML = `
  <div class="page-head"><div><div class="crumb">Business</div><h1>Settings</h1><p>Configure your business, registers, taxes, roles and integrations.</p></div></div>
  <div class="settings">
    <nav aria-label="Settings sections">${SECTIONS.map(([k, l, i], n) => `<button data-sec="${k}" class="${n ? '' : 'on'}">${icon(i, 18)} ${l}</button>`).join('')}</nav>
    <div class="card pad" data-pane></div>
  </div>`;
  const pane = $('[data-pane]', el);
  const sw = (label, sub, on_ = true) => `<div class="set-row"><div><b>${label}</b><small>${sub}</small></div><label class="switch"><input type="checkbox" ${on_ ? 'checked' : ''} aria-label="${esc(label)}"><span></span></label></div>`;
  const save = `<div class="row" style="justify-content:flex-end;margin-top:20px"><button class="btn" data-cancel>Cancel</button><button class="btn primary" data-save>Save changes</button></div>`;

  const views = {
    business: () => `<h3 style="margin-bottom:4px">Business profile</h3><p class="muted" style="margin-bottom:20px">Shown on receipts, invoices and purchase orders.</p>
      <div class="form-grid"><div class="field"><label>Business name</label><input class="input" value="${esc(tenant.name)}"></div><div class="field"><label>Business code</label><input class="input mono" value="${tenant.code}" disabled></div>
      <div class="field"><label>NTN</label><input class="input" value="1234567-8"></div><div class="field"><label>STRN</label><input class="input" value="32-77-8761-234-11"></div>
      <div class="field"><label>Currency</label><select class="select"><option>PKR — Pakistani Rupee</option><option>AED — UAE Dirham</option><option>USD — US Dollar</option></select></div>
      <div class="field"><label>Time zone</label><select class="select"><option>(UTC+05:00) Karachi</option><option>(UTC+04:00) Dubai</option></select></div>
      <div class="field full"><label>Head office address</label><input class="input" value="42-B, Main Boulevard, Gulberg III, Lahore"></div></div>${save}`,
    industry: () => `<h3 style="margin-bottom:4px">Industry mode</h3><p class="muted" style="margin-bottom:20px">Applies the matching custom fields, POS layout and reports. You can mix modes per store.</p>
      <div class="industry">${INDUSTRIES.map(([k, e, n, d]) => `<button data-ind="${k}" class="${k === tenant.industry ? 'on' : ''}" aria-pressed="${k === tenant.industry}"><span class="ie">${e}</span><b>${n}</b><small>${d}</small></button>`).join('')}</div>
      <div style="margin-top:20px">${sw('Table service & kitchen tickets', 'Show table map and send orders to kitchen printers', tenant.industry === 'restaurant')}${sw('Batch & expiry tracking', 'Require batch and expiry on receipt of goods', true)}${sw('Weighing scale integration', 'Read weight from connected scales for loose items', false)}</div>${save}`,
    pos: () => `<h3 style="margin-bottom:20px">POS & receipts</h3>
      ${sw('Offline mode', 'Keep selling when internet drops; sync automatically when back')}${sw('Require customer for credit sales', 'Block “pay later” without a customer account')}
      ${sw('Show AI upsell suggestions', 'Frequently-bought-together prompts in the cart')}${sw('Print receipt automatically', 'Otherwise cashier chooses print, SMS or WhatsApp', false)}${sw('Round totals to nearest Rs 5', 'Cash payments only', false)}
      <div class="form-grid" style="margin-top:16px"><div class="field full"><label>Receipt footer</label><textarea class="input">Thank you for shopping with us! Exchange within 7 days with receipt.</textarea></div></div>${save}`,
    tax: () => `<h3 style="margin-bottom:20px">Tax & FBR</h3>
      <div class="card" style="box-shadow:none;margin-bottom:16px"><table class="tbl"><thead><tr><th>Tax group</th><th class="num">Rate</th><th>Applies to</th></tr></thead><tbody>
      <tr><td><b>GST standard</b></td><td class="num">18%</td><td>Most products</td></tr><tr><td><b>Exempt</b></td><td class="num">0%</td><td>Medicines, fresh produce</td></tr><tr><td><b>Reduced</b></td><td class="num">5%</td><td>Selected staples</td></tr><tr><td><b>Restaurant services</b></td><td class="num">16%</td><td>Café (provincial)</td></tr></tbody></table></div>
      ${sw('Report invoices to FBR in real time', 'POS ID 812345 · last sync 2 minutes ago')}${sw('Prices include tax', 'Shelf prices are tax-inclusive')}${save}`,
    roles: () => `<h3 style="margin-bottom:4px">Roles & permissions</h3><p class="muted" style="margin-bottom:20px">114 permissions across 18 modules. Value limits apply at the POS.</p>
      <div class="card" style="box-shadow:none"><div class="table-wrap"><table class="tbl"><thead><tr><th>Role</th><th class="num">Users</th><th class="num">Max discount</th><th class="num">Refund limit</th><th>Cost prices</th><th></th></tr></thead><tbody>
      ${[['Owner', 1, '100%', 'Unlimited', true], ['Area Manager', 2, '40%', 'Rs 100,000', true], ['Store Manager', 5, '30%', 'Rs 50,000', true], ['Cashier', 14, '10%', 'Rs 5,000', false], ['Inventory Clerk', 4, '0%', '—', true]]
        .map(([r, u, d, l, c]) => `<tr><td><b>${r}</b></td><td class="num">${u}</td><td class="num">${d}</td><td class="num">${l}</td><td>${c ? '<span class="badge good">Visible</span>' : '<span class="badge">Hidden</span>'}</td><td class="num"><button class="btn sm ghost">${icon('edit', 14)} Edit</button></td></tr>`).join('')}</tbody></table></div></div>
      <button class="btn mt">${icon('plus', 16)} Create custom role</button>`,
    ai: () => `<h3 style="margin-bottom:20px">AI settings</h3>
      ${sw('Natural-language questions', 'Let staff with Reports access ask the assistant')}${sw('Daily briefing', 'Email the AI summary to owners at 08:00')}${sw('Auto-draft purchase orders', 'AI creates drafts; a person must approve')}${sw('Share anonymised data to improve forecasts', 'Never includes customer names or phone numbers', false)}
      <div class="form-grid" style="margin-top:16px"><div class="field"><label>Monthly AI budget</label><input class="input" value="Rs 15,000"></div><div class="field"><label>Usage this month</label><div class="row" style="height:40px"><div class="meter" style="flex:1"><span style="width:38%"></span></div><small>Rs 5,710</small></div></div></div>${save}`,
    integrations: () => `<h3 style="margin-bottom:20px">Integrations</h3><div class="grid g-2">${[['FBR Digital Invoicing', 'Real-time fiscal reporting', 'Connected'], ['JazzCash', 'Wallet & QR payments', 'Connected'], ['Easypaisa', 'Wallet payments', 'Connected'], ['WhatsApp Business', 'Receipts & campaigns', 'Connected'], ['Shopify', 'Sync online orders & stock', 'Off'], ['QuickBooks', 'Daily journal export', 'Off']]
      .map(([n, d, s]) => `<div class="card pad" style="box-shadow:none"><div class="row between"><b>${n}</b><span class="badge ${s === 'Connected' ? 'good' : ''}">${s}</span></div><p class="muted" style="font-size:13px;margin:4px 0 12px">${d}</p><button class="btn sm">${s === 'Connected' ? 'Configure' : 'Connect'}</button></div>`).join('')}</div>`,
    billing: () => `<h3 style="margin-bottom:20px">Plan & billing</h3>
      <div class="ai-banner"><span class="ai-ico">${icon('star', 20)}</span><div class="txt"><b>${tenant.plan} plan · Rs 24,000 / month</b><span>Renews 1 January 2027 · 10 stores, 25 registers, 60 users</span></div><button class="btn primary sm">Upgrade</button></div>
      ${[['Stores', 5, 10], ['Registers', 20, 25], ['Users', 47, 60], ['Custom fields per entity', 14, 50]].map(([l, u, m]) => `<div class="set-row"><div style="flex:1"><b>${l}</b><div class="meter" style="margin-top:6px"><span style="width:${(u / m) * 100}%"></span></div></div><span class="tnum">${u} / ${m}</span></div>`).join('')}`,
  };
  const show = (k) => { pane.innerHTML = views[k](); $$('[data-sec]', el).forEach((b) => b.classList.toggle('on', b.dataset.sec === k)); };
  show('business');
  on(el, 'click', '[data-sec]', (e, b) => show(b.dataset.sec));
  on(el, 'click', '[data-save]', () => toast('Settings saved'));
  on(el, 'click', '[data-cancel]', () => show($('[data-sec].on', el).dataset.sec));
  on(el, 'click', '[data-ind]', (e, b) => { tenant.industry = b.dataset.ind; show('industry'); toast(`${b.querySelector('b').textContent} mode selected`); });
}
