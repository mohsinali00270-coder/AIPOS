// Lightweight SVG charts with hover tooltips. No dependencies, redraw on resize.
import { esc, compact, num } from './ui.js';

const NS = 'http://www.w3.org/2000/svg';
const observers = new WeakMap();

function niceMax(v) {
  if (v <= 0) return 1;
  const p = Math.pow(10, Math.floor(Math.log10(v)));
  const n = v / p;
  return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 2.5 ? 2.5 : n <= 5 ? 5 : 10) * p;
}

function mount(host, draw) {
  host.classList.add('chart');
  const run = () => { if (host.isConnected && host.clientWidth) draw(host.clientWidth); };
  observers.get(host)?.disconnect();
  const ro = new ResizeObserver(() => run());
  ro.observe(host);
  observers.set(host, ro);
  run();
}

function tip(host) {
  let t = host.querySelector('.tooltip');
  if (!t) { t = document.createElement('div'); t.className = 'tooltip'; t.setAttribute('role', 'status'); host.append(t); }
  return t;
}
function placeTip(host, t, x, y) {
  const w = t.offsetWidth, hw = host.clientWidth;
  let left = x + 14; if (left + w > hw) left = x - w - 14;
  t.style.left = Math.max(0, left) + 'px';
  t.style.top = Math.max(0, y - 10) + 'px';
}
const rowHtml = (color, label, value, style = '') =>
  `<div class="t-row"><span class="t-key"><span class="swatch ${style}" style="background:${color};border-color:${color}"></span>${esc(label)}</span><span class="t-val">${value}</span></div>`;

/**
 * Line / area chart.
 * series: [{ name, color, values: number[], area?, dashed?, band?: [lo[], hi[]] }]
 */
export function lineChart(host, { labels, series, height = 280, fmt = (v) => compact(v), yTicks = 4, xEvery }) {
  mount(host, (W) => {
    const m = { t: 12, r: 12, b: 28, l: 56 };
    const H = height, iw = W - m.l - m.r, ih = H - m.t - m.b;
    const all = series.flatMap((s) => [...s.values.filter((v) => v != null), ...(s.band ? s.band[1].filter((v) => v != null) : [])]);
    const max = niceMax(Math.max(...all) * 1.05);
    const n = labels.length;
    const x = (i) => m.l + (n === 1 ? iw / 2 : (i * iw) / (n - 1));
    const y = (v) => m.t + ih - (v / max) * ih;
    const every = xEvery || Math.ceil(n / Math.max(2, Math.floor(iw / 70)));

    let g = '';
    for (let i = 0; i <= yTicks; i++) {
      const v = (max / yTicks) * i, yy = y(v);
      g += `<line class="${i === 0 ? 'baseline' : 'gridline'}" x1="${m.l}" x2="${W - m.r}" y1="${yy}" y2="${yy}"/>`;
      g += `<text x="${m.l - 10}" y="${yy + 4}" text-anchor="end">${fmt(v)}</text>`;
    }
    labels.forEach((l, i) => { if (i % every === 0 || i === n - 1 && n < 14) g += `<text x="${x(i)}" y="${H - 8}" text-anchor="middle">${esc(l)}</text>`; });

    const path = (vals) => {
      let d = '', pen = false;
      vals.forEach((v, i) => { if (v == null) { pen = false; return; } d += `${pen ? 'L' : 'M'}${x(i).toFixed(1)},${y(v).toFixed(1)}`; pen = true; });
      return d;
    };
    let marks = '';
    series.forEach((s, si) => {
      const gid = `grad-${Math.random().toString(36).slice(2, 8)}`;
      if (s.band) {
        const idx = s.band[0].map((v, i) => (v == null ? null : i)).filter((i) => i != null);
        const top = idx.map((i) => `${x(i)},${y(s.band[1][i])}`).join(' L');
        const bot = idx.reverse().map((i) => `${x(i)},${y(s.band[0][i])}`).join(' L');
        marks += `<path d="M${top} L${bot} Z" fill="${s.color}" opacity=".12"/>`;
      }
      if (s.area) {
        const idx = s.values.map((v, i) => (v == null ? null : i)).filter((i) => i != null);
        marks += `<defs><linearGradient id="${gid}" x1="0" x2="0" y1="0" y2="1"><stop offset="0" stop-color="${s.color}" stop-opacity=".22"/><stop offset="1" stop-color="${s.color}" stop-opacity="0"/></linearGradient></defs>`;
        marks += `<path d="${path(s.values)} L${x(idx.at(-1))},${y(0)} L${x(idx[0])},${y(0)} Z" fill="url(#${gid})"/>`;
      }
      marks += `<path d="${path(s.values)}" fill="none" stroke="${s.color}" stroke-width="2" stroke-linejoin="round" stroke-linecap="round" ${s.dashed ? 'stroke-dasharray="5 4"' : ''} data-si="${si}"/>`;
    });

    host.innerHTML = `<svg viewBox="0 0 ${W} ${H}" height="${H}" role="img" aria-label="${esc(series.map((s) => s.name).join(', '))} chart">
      <g class="axis">${g}</g>${marks}
      <line class="xhair" x1="0" x2="0" y1="${m.t}" y2="${m.t + ih}" stroke="var(--text-3)" stroke-width="1" stroke-dasharray="3 3" opacity="0"/>
      <g class="dots"></g>
      <rect class="hit" x="${m.l}" y="${m.t}" width="${iw}" height="${ih}"/></svg>`;
    const svg = host.querySelector('svg'), t = tip(host), xh = svg.querySelector('.xhair'), dots = svg.querySelector('.dots');
    const hit = svg.querySelector('.hit');
    const move = (clientX) => {
      const r = svg.getBoundingClientRect();
      const px = ((clientX - r.left) / r.width) * W;
      const i = Math.max(0, Math.min(n - 1, Math.round(((px - m.l) / iw) * (n - 1))));
      xh.setAttribute('x1', x(i)); xh.setAttribute('x2', x(i)); xh.setAttribute('opacity', '1');
      dots.innerHTML = series.map((s) => (s.values[i] == null ? '' : `<circle cx="${x(i)}" cy="${y(s.values[i])}" r="4.5" fill="${s.color}" stroke="#fff" stroke-width="2"/>`)).join('');
      t.innerHTML = `<div class="t-head">${esc(labels[i])}</div>` + series.filter((s) => s.values[i] != null)
        .map((s) => rowHtml(s.color, s.name, fmt(s.values[i]), s.dashed ? 'dash' : 'line')
          + (s.band && s.band[0][i] != null ? `<div class="t-row"><span class="t-key subtle">Range</span><span class="subtle">${fmt(s.band[0][i])} – ${fmt(s.band[1][i])}</span></div>` : '')).join('');
      t.classList.add('show');
      placeTip(host, t, (x(i) / W) * r.width, (m.t / H) * r.height + 20);
    };
    hit.addEventListener('pointermove', (e) => move(e.clientX));
    hit.addEventListener('pointerleave', () => { t.classList.remove('show'); xh.setAttribute('opacity', '0'); dots.innerHTML = ''; });
  });
}

/**
 * Vertical bar chart (one or more series, grouped).
 * series: [{ name, color, values }]
 */
export function barChart(host, { labels, series, height = 260, fmt = (v) => compact(v), yTicks = 4 }) {
  mount(host, (W) => {
    const m = { t: 12, r: 8, b: 28, l: 52 };
    const H = height, iw = W - m.l - m.r, ih = H - m.t - m.b;
    const max = niceMax(Math.max(...series.flatMap((s) => s.values)) * 1.05);
    const n = labels.length, slot = iw / n, gap = 2;
    const bw = Math.min(28, (slot * 0.7 - gap * (series.length - 1)) / series.length);
    const y = (v) => m.t + ih - (v / max) * ih;
    let g = '';
    for (let i = 0; i <= yTicks; i++) {
      const v = (max / yTicks) * i, yy = y(v);
      g += `<line class="${i === 0 ? 'baseline' : 'gridline'}" x1="${m.l}" x2="${W - m.r}" y1="${yy}" y2="${yy}"/><text x="${m.l - 10}" y="${yy + 4}" text-anchor="end">${fmt(v)}</text>`;
    }
    const every = Math.ceil(n / Math.max(2, Math.floor(iw / 48)));
    let bars = '';
    labels.forEach((l, i) => {
      const gx = m.l + slot * i + (slot - (bw * series.length + gap * (series.length - 1))) / 2;
      if (i % every === 0) g += `<text x="${m.l + slot * i + slot / 2}" y="${H - 8}" text-anchor="middle">${esc(l)}</text>`;
      series.forEach((s, si) => {
        const v = s.values[i], bx = gx + si * (bw + gap), by = y(v), bh = Math.max(0, y(0) - by), r = Math.min(4, bw / 2, bh);
        bars += `<path class="bar" data-i="${i}" fill="${s.color}" d="M${bx},${y(0)} V${by + r} Q${bx},${by} ${bx + r},${by} H${bx + bw - r} Q${bx + bw},${by} ${bx + bw},${by + r} V${y(0)} Z"/>`;
      });
      bars += `<rect class="hit" data-i="${i}" x="${m.l + slot * i}" y="${m.t}" width="${slot}" height="${ih}"/>`;
    });
    host.innerHTML = `<svg viewBox="0 0 ${W} ${H}" height="${H}" role="img" aria-label="${esc(series.map((s) => s.name).join(', '))} bar chart"><g class="axis">${g}</g>${bars}</svg>`;
    const svg = host.querySelector('svg'), t = tip(host);
    svg.querySelectorAll('.hit').forEach((h) => {
      h.addEventListener('pointerenter', () => {
        const i = +h.dataset.i;
        host.classList.add('hovering');
        svg.querySelectorAll('.bar').forEach((b) => b.classList.toggle('hl', +b.dataset.i === i));
        t.innerHTML = `<div class="t-head">${esc(labels[i])}</div>` + series.map((s) => rowHtml(s.color, s.name, fmt(s.values[i]))).join('');
        t.classList.add('show');
        const r = svg.getBoundingClientRect();
        placeTip(host, t, ((m.l + slot * i + slot / 2) / W) * r.width, (y(Math.max(...series.map((s) => s.values[i]))) / H) * r.height);
      });
    });
    svg.addEventListener('pointerleave', () => { host.classList.remove('hovering'); t.classList.remove('show'); });
  });
}

/** Sparkline for KPI tiles. */
export function sparkline(values, color = 'var(--s1)', w = 120, h = 32) {
  const max = Math.max(...values), min = Math.min(...values), span = max - min || 1;
  const pts = values.map((v, i) => `${((i / (values.length - 1)) * (w - 4) + 2).toFixed(1)},${(h - 3 - ((v - min) / span) * (h - 6)).toFixed(1)}`);
  return `<svg class="spark" width="100%" height="${h}" viewBox="0 0 ${w} ${h}" preserveAspectRatio="none" aria-hidden="true">
    <polyline points="${pts.join(' ')}" fill="none" stroke="${color}" stroke-width="2" stroke-linejoin="round" stroke-linecap="round" vector-effect="non-scaling-stroke"/></svg>`;
}

/** Horizontal bars as HTML (labels stay crisp, wraps well on mobile). */
export function hbars(items, { fmt = (v) => compact(v), color = 'var(--s1)' } = {}) {
  const max = Math.max(...items.map((i) => i.value));
  return items.map((it) => `<div class="hbar-row" title="${esc(it.label)}: ${fmt(it.value)}">
      <span class="lbl">${esc(it.label)}</span>
      <div class="track"><div class="fill" style="width:${(it.value / max) * 100}%;background:${it.color || color}"></div></div>
      <span class="v">${fmt(it.value)}</span></div>`).join('');
}

/** Day × hour heatmap — sequential single hue. */
export function heatmap(rowsLabels, colLabels, matrix, { fmt = num } = {}) {
  const max = Math.max(...matrix.flat());
  const cols = `52px repeat(${colLabels.length}, minmax(0,1fr))`;
  let h = `<div class="heat" style="grid-template-columns:${cols}"><span></span>${colLabels.map((c, i) => `<span class="lab" style="justify-content:center">${i % 2 === 0 ? esc(c) : ''}</span>`).join('')}`;
  rowsLabels.forEach((r, ri) => {
    h += `<span class="lab">${esc(r)}</span>`;
    matrix[ri].forEach((v, ci) => {
      const a = 0.06 + (v / max) * 0.94;
      h += `<span class="c" style="background:rgba(37,125,224,${a.toFixed(2)})" title="${esc(r)} ${esc(colLabels[ci])}: ${fmt(v)} orders"></span>`;
    });
  });
  return h + '</div>';
}
