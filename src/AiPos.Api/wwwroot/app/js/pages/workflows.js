import { icon, esc, money, status, $, $$, on, modal, toast, initials } from '../ui.js';
import { approvals, workflows } from '../data.js';

const TYPE_ICON = { 'Purchase order': 'cart', 'Discount override': 'percent', Refund: 'receipt', 'Stock adjustment': 'layers', 'Price change': 'tag', 'Stock transfer': 'transfer' };
const PRI = { High: 'bad', Medium: 'warn', Low: 'info' };

export default function render(el, ctx) {
  const done = [];
  el.innerHTML = `
  <div class="page-head">
    <div><div class="crumb">Intelligence</div><h1>Workflow automation</h1><p>Approvals inbox, automated rules and AI-drafted workflows.</p></div>
    <div class="actions"><button class="btn ai" data-aibuild>${icon('sparkles', 16)} Describe a workflow</button><button class="btn primary" data-build>${icon('plus', 16)} New workflow</button></div>
  </div>
  <div class="tabs">
    <button data-tab="inbox" class="on">${icon('clipboard', 16)} Approvals <span class="count" data-n>${approvals.length}</span></button>
    <button data-tab="rules">${icon('workflow', 16)} Automations</button>
    <button data-tab="history">${icon('clock', 16)} History</button>
  </div>
  <div data-pane></div>`;
  let pane = $('[data-pane]', el);
  // Fresh pane per tab so delegated listeners never stack up.
  const fresh = () => { const n = pane.cloneNode(false); pane.replaceWith(n); pane = n; };

  const tabs = {
    inbox() {
      const types = ['All', ...new Set(approvals.map((a) => a.type))];
      pane.innerHTML = `<div class="chips" style="margin-bottom:14px">${types.map((t, i) => `<button class="chip ${i ? '' : 'on'}" data-type="${t}">${t}</button>`).join('')}</div><div class="stack" data-list></div>`;
      const draw = (type = 'All') => {
        const list = approvals.filter((a) => type === 'All' || a.type === type);
        $('[data-list]', pane).innerHTML = list.length ? list.map((a) => `<div class="card" style="padding:16px 18px" data-ap="${a.id}">
          <div class="row wrap" style="align-items:flex-start;gap:14px">
            <span class="kpi-icon" style="width:42px;height:42px;background:var(--brand-50);color:var(--brand)">${icon(TYPE_ICON[a.type] || 'workflow', 20)}</span>
            <div style="flex:1;min-width:220px">
              <div class="row wrap" style="gap:8px"><b style="font-size:14.5px">${esc(a.title)}</b><span class="badge ${PRI[a.priority]}">${a.priority}</span><span class="badge plain">${a.type}</span></div>
              <p class="muted" style="font-size:13px;margin-top:4px">${esc(a.detail)}</p>
              <div class="row subtle" style="font-size:12px;margin-top:8px;gap:14px"><span class="row" style="gap:6px"><span class="avatar sm soft" style="width:22px;height:22px;font-size:9px">${initials(a.by)}</span>${esc(a.by)}</span><span>${icon('store', 13, 'style="vertical-align:-2px"')} ${esc(a.store)}</span><span>${icon('clock', 13, 'style="vertical-align:-2px"')} ${a.when}</span><span>Step ${a.step} of ${a.steps}</span></div>
            </div>
            <div class="row" style="align-self:center">${a.amount ? `<b class="tnum" style="margin-right:8px">${money(a.amount)}</b>` : ''}
              <button class="btn sm" data-dec="reject">${icon('x', 14)} Reject</button><button class="btn sm success" data-dec="approve">${icon('check', 14)} Approve</button></div>
          </div></div>`).join('')
          : `<div class="card empty">${icon('checkCircle', 40)}<div><b style="color:var(--text)">You're all caught up</b><br>No approvals waiting.</div></div>`;
      };
      draw();
      on(pane, 'click', '[data-type]', (e, b) => { $$('[data-type]', pane).forEach((x) => x.classList.toggle('on', x === b)); draw(b.dataset.type); });
      on(pane, 'click', '[data-dec]', (e, b) => {
        const card = b.closest('[data-ap]'), id = card.dataset.ap, a = approvals.find((x) => x.id === id);
        const go = (note) => {
          approvals.splice(approvals.indexOf(a), 1); done.unshift({ ...a, result: b.dataset.dec === 'approve' ? 'Approved' : 'Rejected', note });
          card.style.transition = 'opacity .2s, transform .2s'; card.style.opacity = '0'; card.style.transform = 'translateX(16px)';
          setTimeout(() => { draw($('.chip.on', pane)?.dataset.type); $('[data-n]', el).textContent = approvals.length; }, 200);
          toast(`${a.title.split(' · ')[0]} ${b.dataset.dec === 'approve' ? 'approved' : 'rejected'}`);
        };
        if (b.dataset.dec === 'reject') modal({ title: 'Reject request', body: '<div class="field"><label>Reason (sent to requester)</label><textarea class="input" autofocus placeholder="e.g. Please split the order across two deliveries"></textarea></div>',
          foot: '<button class="btn" data-close>Cancel</button><button class="btn danger solid" data-ok>Reject</button>', onMount: ({ el: m, close }) => on(m, 'click', '[data-ok]', () => { go($('textarea', m).value); close(); }) });
        else go('');
      });
    },
    rules() {
      pane.innerHTML = `<div class="stack">${workflows.map((w) => `<div class="card" style="padding:16px 18px">
        <div class="row between wrap" style="margin-bottom:14px"><div class="row"><b style="font-size:14.5px">${esc(w.name)}</b><span class="badge plain">${w.category}</span>${w.ai ? `<span class="badge brand plain">${icon('sparkles', 12)} AI</span>` : ''}</div>
          <div class="row"><small class="subtle">${w.runs} runs · 30 days</small><button class="btn sm ghost" data-edit="${w.id}">${icon('edit', 14)} Edit</button><label class="switch" title="Enable"><input type="checkbox" data-toggle="${w.id}" ${w.active ? 'checked' : ''} aria-label="Enable ${esc(w.name)}"><span></span></label></div></div>
        <div class="flow">${[['When', w.trigger, 'var(--s1)', 'zap'], ['If', w.condition, 'var(--s4)', 'filter'], ['Then', w.action, 'var(--s3)', 'check']].map(([k, v, c, i], n) =>
          `${n ? `<div class="flow-arrow">${icon('arrowRight', 18)}</div>` : ''}<div class="flow-node" style="border-left:3px solid ${c}"><span class="k" style="color:${c}">${icon(i, 12, 'style="vertical-align:-1px"')} ${k}</span><b>${esc(v)}</b></div>`).join('')}</div></div>`).join('')}</div>`;
      on(pane, 'change', '[data-toggle]', (e, t) => { const w = workflows.find((x) => x.id === t.dataset.toggle); w.active = t.checked; toast(`${w.name} ${t.checked ? 'enabled' : 'paused'}`); });
      on(pane, 'click', '[data-edit]', (e, b) => builder(workflows.find((w) => w.id === b.dataset.edit)));
    },
    history() {
      const rows = [...done, ...[['AP-775', 'Refund INV-88391 · Rs 6,200', 'Refund', 'Approved', 'Bilal Ahmed', 'Today 11:02'], ['AP-774', 'PO-24117 · Tapal Tea', 'Purchase order', 'Approved', 'Ayesha Khan', 'Today 09:40'], ['AP-773', '30% discount on INV-88350', 'Discount override', 'Rejected', 'Sana Riaz', 'Yesterday 19:12'], ['AP-772', 'Price update · 4 products', 'Price change', 'Approved', 'Ayesha Khan', 'Yesterday 14:30']]
        .map(([id, title, type, result, by, when]) => ({ id, title, type, result, by, when }))];
      pane.innerHTML = `<div class="card"><div class="table-wrap"><table class="tbl"><thead><tr><th>Request</th><th>Type</th><th>Decision</th><th>Decided by</th><th>When</th></tr></thead>
        <tbody>${rows.map((r) => `<tr><td><b>${esc(r.title)}</b><br><small class="subtle mono">${r.id}</small></td><td>${r.type}</td><td>${status(r.result)}</td><td>${esc(r.result && done.includes(r) ? 'Ayesha Khan' : r.by)}</td><td>${done.includes(r) ? 'Just now' : r.when}</td></tr>`).join('')}</tbody></table></div></div>`;
    },
  };
  tabs.inbox();
  on(el, 'click', '[data-tab]', (e, b) => { $$('[data-tab]', el).forEach((x) => x.classList.toggle('on', x === b)); fresh(); tabs[b.dataset.tab](); });
  on(el, 'click', '[data-build]', () => builder());
  on(el, 'click', '[data-aibuild]', () => modal({
    title: `${icon('sparkles', 18, 'style="color:var(--brand);vertical-align:-3px"')} Describe a workflow`, subtitle: 'AI turns your sentence into a draft rule you can review before enabling.',
    body: `<textarea class="input" rows="3" autofocus data-desc>When a refund is over Rs 10,000, ask the store manager and then the owner to approve it, and notify finance on WhatsApp.</textarea>
      <div class="suggest" style="margin-top:10px">${['Alert me when cash variance exceeds Rs 1,000', 'Reorder milk when stock covers less than 2 days', 'Send a birthday voucher to Gold members'].map((s) => `<button data-s="${esc(s)}">${esc(s)}</button>`).join('')}</div>`,
    foot: `<button class="btn" data-close>Cancel</button><button class="btn ai" data-draft>${icon('sparkles', 16)} Draft workflow</button>`,
    onMount: ({ el: m, close }) => {
      on(m, 'click', '[data-s]', (e, b) => { $('[data-desc]', m).value = b.dataset.s; });
      on(m, 'click', '[data-draft]', (e, b) => {
        b.innerHTML = '<span class="typing"><span></span><span></span><span></span></span> Drafting…';
        setTimeout(() => { close(); builder({ name: 'Large refund approval', trigger: 'Refund requested', condition: 'Amount > Rs 10,000', action: 'Store Manager → Owner approval, then WhatsApp finance', category: 'Approvals', ai: true }, true); }, 900);
      });
    },
  }));

  function builder(w, fromAi) {
    const isNew = !w || fromAi;
    w = w || { name: '', trigger: 'Sale completed', condition: '', action: '', category: 'Approvals' };
    modal({
      wide: true, title: isNew ? (fromAi ? 'Review AI draft' : 'New workflow') : `Edit: ${esc(w.name)}`, subtitle: fromAi ? 'Check each step, then save. Nothing runs until you enable it.' : 'Pick a trigger, add conditions, then choose what happens.',
      body: `<div class="field" style="margin-bottom:16px"><label>Name</label><input class="input" value="${esc(w.name)}" placeholder="e.g. Large refund approval"></div>
        <div class="stack">
          ${[['When', 'Trigger', 'zap', 'var(--s1)', ['Sale completed', 'Refund requested', 'PO submitted', 'Discount applied at POS', 'Stock below reorder level', 'Shift closed', 'Daily at 07:00', 'Customer inactive 60 days'], w.trigger],
            ['If', 'Condition', 'filter', 'var(--s4)', null, w.condition], ['Then', 'Action', 'check', 'var(--s3)', null, w.action]]
            .map(([k, l, i, c, opts, v]) => `<div class="flow-node" style="border-left:3px solid ${c}"><span class="k" style="color:${c}">${icon(i, 12, 'style="vertical-align:-1px"')} ${k} · ${l}</span>
              <div style="margin-top:8px">${opts ? `<select class="select">${opts.map((o) => `<option ${o === v ? 'selected' : ''}>${o}</option>`).join('')}</select>` : `<input class="input" value="${esc(v)}" placeholder="${k === 'If' ? 'e.g. Amount > Rs 10,000 AND store = Gulberg' : 'e.g. Require Store Manager approval'}">`}</div></div>`).join(`<div style="text-align:center;color:var(--text-3)">${icon('down', 18)}</div>`)}
        </div>`,
      foot: `<button class="btn" data-close>Cancel</button><button class="btn" data-test>${icon('zap', 16)} Test run</button><button class="btn primary" data-save>Save workflow</button>`,
      onMount: ({ el: m, close }) => {
        on(m, 'click', '[data-test]', () => toast('Test passed — 3 of last 50 events would have matched'));
        on(m, 'click', '[data-save]', () => {
          if (isNew) workflows.unshift({ ...w, id: 'W' + Date.now(), name: $('input', m).value || 'Untitled workflow', runs: 0, active: false });
          close(); toast('Workflow saved (paused until you enable it)'); $('[data-tab="rules"]', el).click();
        });
      },
    });
  }
}
