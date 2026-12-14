// Realistic sample data for the demo tenant. Deterministic (seeded) so screens are stable between reloads.
// Swap these exports for API calls (see api.js) when wiring to the backend.

let seed = 20261214;
const rnd = () => ((seed = (seed * 1664525 + 1013904223) % 4294967296) / 4294967296);
const pick = (a) => a[Math.floor(rnd() * a.length)];
const between = (a, b) => Math.round(a + rnd() * (b - a));

export const tenant = { name: 'Al-Noor Retail Group', code: 'demo', plan: 'Business', currency: 'PKR', industry: 'retail' };
export const me = { name: 'Ayesha Khan', role: 'Owner', email: 'admin@demo' };

export const stores = [
  { id: 'S1', code: 'LHR-GUL', name: 'Gulberg Flagship', city: 'Lahore', manager: 'Bilal Ahmed', registers: 6, staff: 18, type: 'Supermarket', status: 'Open', sales: 4825000, target: 5000000, growth: 12.4, orders: 9840, margin: 22.1, color: '#257de0' },
  { id: 'S2', code: 'LHR-DHA', name: 'DHA Phase 5', city: 'Lahore', manager: 'Sana Riaz', registers: 4, staff: 12, type: 'Supermarket', status: 'Open', sales: 3610000, target: 3500000, growth: 8.9, orders: 7120, margin: 23.4, color: '#f47230' },
  { id: 'S3', code: 'KHI-CLF', name: 'Clifton Block 4', city: 'Karachi', manager: 'Imran Siddiqui', registers: 5, staff: 15, type: 'Supermarket + Pharmacy', status: 'Open', sales: 4140000, target: 4200000, growth: 5.2, orders: 8460, margin: 20.8, color: '#00b894' },
  { id: 'S4', code: 'ISB-F7', name: 'F-7 Markaz', city: 'Islamabad', manager: 'Hira Malik', registers: 3, staff: 9, type: 'Express', status: 'Open', sales: 2280000, target: 2600000, growth: -3.1, orders: 5210, margin: 24.6, color: '#f2a600' },
  { id: 'S5', code: 'LHR-JT', name: 'Johar Town Café', city: 'Lahore', manager: 'Usman Tariq', registers: 2, staff: 11, type: 'Restaurant', status: 'Open', sales: 1365000, target: 1300000, growth: 17.6, orders: 3980, margin: 31.2, color: '#6a4ce2' },
];

export const categories = ['Grocery', 'Beverages', 'Dairy', 'Bakery', 'Personal Care', 'Household', 'Pharmacy', 'Snacks', 'Café'];

const P = [
  ['Basmati Rice Super Kernel 5kg', 'Grocery', '🍚', 2450, 1980, 'Matco Foods'],
  ['Dalda Cooking Oil 5L', 'Grocery', '🫒', 3150, 2790, 'Dalda Foods'],
  ['Chakki Atta 10kg', 'Grocery', '🌾', 1680, 1450, 'Sunridge Mills'],
  ['National Biryani Masala', 'Grocery', '🌶️', 140, 98, 'National Foods'],
  ['Tapal Danedar Tea 950g', 'Beverages', '🍵', 1590, 1340, 'Tapal Tea'],
  ['Nestlé Pure Life 1.5L', 'Beverages', '💧', 120, 82, 'Nestlé Pakistan'],
  ['Coca-Cola 1.5L', 'Beverages', '🥤', 220, 168, 'Coca-Cola Icecek'],
  ['Shezan Mango Juice 1L', 'Beverages', '🧃', 330, 255, 'Shezan Intl'],
  ['Olper\'s Full Cream Milk 1L', 'Dairy', '🥛', 310, 268, 'Engro Foods'],
  ['Nurpur Butter 200g', 'Dairy', '🧈', 560, 470, 'Nestlé Pakistan'],
  ['Adams Cheddar Cheese 200g', 'Dairy', '🧀', 890, 720, 'Adams Dairy'],
  ['Farm Eggs (Dozen)', 'Dairy', '🥚', 420, 355, 'Big Bird Foods'],
  ['Dawn Sandwich Bread Large', 'Bakery', '🍞', 230, 182, 'Dawn Foods'],
  ['Butter Croissant', 'Bakery', '🥐', 260, 120, 'In-house Bakery'],
  ['Chocolate Fudge Cake 1lb', 'Bakery', '🎂', 1450, 820, 'In-house Bakery'],
  ['Safeguard Soap 135g', 'Personal Care', '🧼', 165, 128, 'P&G Pakistan'],
  ['Head & Shoulders 360ml', 'Personal Care', '🧴', 1150, 940, 'P&G Pakistan'],
  ['Colgate MaxFresh 150g', 'Personal Care', '🪥', 420, 335, 'Colgate-Palmolive'],
  ['Surf Excel 1kg', 'Household', '🧺', 760, 640, 'Unilever Pakistan'],
  ['Harpic Toilet Cleaner 500ml', 'Household', '🧽', 390, 310, 'Reckitt'],
  ['Rose Petal Tissue Box', 'Household', '🧻', 210, 158, 'Packages Ltd'],
  ['Panadol Extra (20 tabs)', 'Pharmacy', '💊', 95, 72, 'GSK Pakistan'],
  ['Augmentin 625mg (6 tabs)', 'Pharmacy', '💊', 685, 590, 'GSK Pakistan'],
  ['Surbex-Z (30 tabs)', 'Pharmacy', '💊', 720, 610, 'Abbott'],
  ['ORS Sachet Orange', 'Pharmacy', '🩹', 45, 31, 'Searle Pakistan'],
  ['Digital Thermometer', 'Pharmacy', '🌡️', 650, 410, 'Medisure'],
  ['Lay\'s Masala 70g', 'Snacks', '🥔', 100, 76, 'PepsiCo'],
  ['Kurkure Chutney Chaska', 'Snacks', '🌽', 60, 44, 'PepsiCo'],
  ['Peek Freans Sooper 8pk', 'Snacks', '🍪', 260, 205, 'English Biscuit Mfrs'],
  ['Cadbury Dairy Milk 56g', 'Snacks', '🍫', 260, 198, 'Mondelez'],
  ['Cappuccino (Regular)', 'Café', '☕', 520, 140, 'In-house Kitchen'],
  ['Iced Spanish Latte', 'Café', '🧋', 690, 190, 'In-house Kitchen'],
  ['Chicken Club Sandwich', 'Café', '🥪', 850, 360, 'In-house Kitchen'],
  ['Beef Smash Burger', 'Café', '🍔', 1150, 520, 'In-house Kitchen'],
  ['Chicken Tikka Pizza 10"', 'Café', '🍕', 1690, 680, 'In-house Kitchen'],
  ['Fresh Lime Soda', 'Café', '🍋', 350, 70, 'In-house Kitchen'],
];

export const products = P.map(([name, category, emoji, price, cost, supplier], i) => {
  const reorder = between(15, 60);
  let stock = between(0, 260);
  if (i % 7 === 3) stock = between(0, reorder - 4);
  if (i === 21 || i === 9) stock = 0;
  const sold30 = between(40, 900);
  return {
    id: 'P' + String(1001 + i), sku: `${category.slice(0, 3).toUpperCase()}-${String(1001 + i)}`, barcode: '896' + String(1000000000 + i * 7919).slice(0, 10),
    name, category, emoji, price, cost, supplier, stock, reorder, sold30, rating: (3.8 + rnd() * 1.2).toFixed(1),
    margin: Math.round(((price - cost) / price) * 1000) / 10, tax: category === 'Pharmacy' ? 0 : 18,
    status: stock === 0 ? 'Out of stock' : stock <= reorder ? 'Low stock' : 'In stock', active: i !== 25,
    expiry: category === 'Pharmacy' || category === 'Dairy' ? new Date(2026, 11, 14 + between(5, 220)).toISOString().slice(0, 10) : null,
    daysCover: Math.round(stock / Math.max(1, sold30 / 30)),
  };
});

// 30-day daily sales + 12-month sales history, with weekly seasonality (Fri/Sat/Sun peaks).
const today = new Date(2026, 11, 14);
export const daily = Array.from({ length: 30 }, (_, i) => {
  const d = new Date(today); d.setDate(d.getDate() - (29 - i));
  const wk = [1.18, 0.86, 0.84, 0.9, 0.95, 1.22, 1.31][d.getDay()];
  const trend = 1 + i * 0.006;
  const revenue = Math.round(470000 * wk * trend * (0.92 + rnd() * 0.16));
  return { date: d, label: d.toLocaleDateString('en-GB', { day: 'numeric', month: 'short' }), revenue, profit: Math.round(revenue * (0.21 + rnd() * 0.04)), orders: Math.round(revenue / (1450 + rnd() * 250)) };
});
export const monthly = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'].map((m, i) => {
  const seasonal = [0.92, 0.88, 1.18, 1.02, 0.96, 0.94, 0.98, 1.04, 1.0, 1.06, 1.12, 1.22][i];
  const revenue = Math.round(11200000 * seasonal * (1 + i * 0.012));
  return { label: m, revenue, lastYear: Math.round(revenue * (0.84 + rnd() * 0.08)), profit: Math.round(revenue * 0.222) };
});
export const hourly = Array.from({ length: 24 }, (_, h) => {
  const curve = h < 8 ? 0.05 : h < 11 ? 0.35 : h < 14 ? 0.8 : h < 17 ? 0.6 : h < 22 ? 1 : 0.3;
  return { label: `${String(h).padStart(2, '0')}:00`, today: h <= 15 ? Math.round(52000 * curve * (0.85 + rnd() * 0.3)) : null, avg: Math.round(48000 * curve * (0.92 + rnd() * 0.16)) };
});
export const heat = {
  days: ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'],
  hours: Array.from({ length: 15 }, (_, i) => `${i + 8}h`),
  matrix: [0.86, 0.84, 0.9, 0.95, 1.22, 1.31, 1.18].map((w) => Array.from({ length: 15 }, (_, i) => {
    const h = i + 8, c = h < 11 ? 0.4 : h < 14 ? 0.85 : h < 17 ? 0.6 : h < 22 ? 1 : 0.45;
    return Math.round(120 * w * c * (0.8 + rnd() * 0.4));
  })),
};

const first = ['Ahmed', 'Fatima', 'Ali', 'Zainab', 'Hamza', 'Maryam', 'Omar', 'Aisha', 'Hassan', 'Sara', 'Usman', 'Noor', 'Bilal', 'Hina', 'Faisal', 'Amna', 'Saad', 'Mehwish', 'Kamran', 'Rabia', 'Zeeshan', 'Iqra', 'Asad', 'Mahnoor', 'Danish', 'Sana', 'Junaid', 'Alina', 'Waqas', 'Areeba'];
const last = ['Khan', 'Malik', 'Butt', 'Qureshi', 'Sheikh', 'Chaudhry', 'Raza', 'Hussain', 'Siddiqui', 'Mirza', 'Javed', 'Anwar'];
export const customers = first.map((f, i) => {
  const spend = between(8000, 420000);
  const tier = spend > 250000 ? 'Platinum' : spend > 120000 ? 'Gold' : spend > 40000 ? 'Silver' : 'Bronze';
  const lastDays = between(0, 120);
  return {
    id: 'C' + (2001 + i), name: `${f} ${pick(last)}`, phone: `+92 3${between(0, 4)}${between(0, 9)} ${between(1000000, 9999999)}`,
    email: `${f.toLowerCase()}${between(1, 99)}@mail.pk`, tier, spend, visits: between(3, 140), points: Math.round(spend / 100),
    store: pick(stores).name, lastVisit: lastDays, group: pick(['Retail', 'Retail', 'Retail', 'Wholesale', 'Staff']),
    segment: lastDays > 60 ? 'At risk' : spend > 200000 ? 'Champions' : lastDays < 14 ? 'Loyal' : 'Needs attention', credit: i % 6 === 0 ? between(2000, 40000) : 0,
  };
});

const roles = ['Cashier', 'Cashier', 'Cashier', 'Store Manager', 'Inventory Clerk', 'Barista', 'Pharmacist', 'Supervisor'];
export const employees = ['Bilal Ahmed', 'Sana Riaz', 'Imran Siddiqui', 'Hira Malik', 'Usman Tariq', 'Kashif Nawaz', 'Ayesha Noor', 'Rizwan Haider', 'Nadia Shah', 'Fahad Iqbal', 'Mariam Zafar', 'Talha Saeed', 'Sobia Akram', 'Adeel Rana', 'Hamid Latif', 'Saima Pervaiz']
  .map((name, i) => ({
    id: 'E' + (301 + i), name, role: i < 5 ? 'Store Manager' : pick(roles), store: stores[i < 5 ? i : i % 5].name,
    status: i % 5 === 2 ? 'On break' : i % 4 === 3 ? 'Off' : 'On shift', sales: between(180000, 1450000), orders: between(240, 2100),
    avgTicket: between(980, 2400), rating: (4 + rnd()).toFixed(1), joined: `20${between(19, 25)}-${String(between(1, 12)).padStart(2, '0')}-${String(between(1, 28)).padStart(2, '0')}`,
    phone: `+92 3${between(0, 4)}${between(0, 9)} ${between(1000000, 9999999)}`, shift: pick(['08:00–16:00', '12:00–20:00', '16:00–00:00']),
  }));

export const suppliers = [...new Set(products.map((p) => p.supplier))].filter((s) => !s.startsWith('In-house')).map((name, i) => ({
  id: 'V' + (501 + i), name, contact: `${pick(first)} ${pick(last)}`, phone: `+92 42 ${between(3000000, 3999999)}`, city: pick(['Lahore', 'Karachi', 'Islamabad', 'Faisalabad']),
  products: products.filter((p) => p.supplier === name).length, openPOs: between(0, 4), spend: between(400000, 9800000), leadTime: between(2, 9),
  onTime: between(78, 99), terms: pick(['Net 15', 'Net 30', 'Net 45', 'COD']), rating: (3.6 + rnd() * 1.4).toFixed(1), status: i === 9 ? 'Inactive' : 'Active', balance: between(0, 1200000),
}));

const poStatus = ['Draft', 'Pending approval', 'Approved', 'Sent', 'Partially received', 'Received', 'Received', 'Cancelled'];
export const purchaseOrders = Array.from({ length: 16 }, (_, i) => {
  const sup = suppliers[i % suppliers.length];
  const d = new Date(today); d.setDate(d.getDate() - between(0, 40));
  const items = between(3, 24);
  const status = i < 2 ? 'Pending approval' : poStatus[i % poStatus.length];
  return {
    id: 'PO-' + (24120 + i), supplier: sup.name, store: stores[i % 4].name, date: d.toISOString().slice(0, 10), items, total: between(85000, 1650000),
    status, received: status === 'Received' ? 100 : status === 'Partially received' ? between(30, 80) : 0, by: pick(employees.slice(0, 5)).name,
    expected: new Date(d.getTime() + sup.leadTime * 864e5).toISOString().slice(0, 10), ai: i % 5 === 0,
  };
}).sort((a, b) => b.date.localeCompare(a.date));

const payMethods = ['Cash', 'Card', 'JazzCash', 'Easypaisa', 'Cash', 'Card'];
export const transactions = Array.from({ length: 64 }, (_, i) => {
  const d = new Date(2026, 11, 14, 15, 42); d.setMinutes(d.getMinutes() - i * between(3, 22));
  const itemsN = between(1, 14);
  const total = Math.round(between(180, 9800) / 10) * 10;
  const st = i === 4 ? 'Refunded' : i === 11 ? 'Held' : i === 23 ? 'Voided' : 'Completed';
  return {
    id: 'INV-' + (88412 - i), time: d, customer: i % 3 === 0 ? 'Walk-in customer' : pick(customers).name, items: itemsN, total, method: pick(payMethods),
    store: stores[i % 5].name, cashier: pick(employees).name, status: st, fbr: st === 'Completed' ? `FBR-${between(100000, 999999)}` : '—',
  };
});

export const approvals = [
  { id: 'AP-781', type: 'Purchase order', title: 'PO-24120 · Matco Foods', detail: '18 items · Rs 1,284,500 — exceeds Rs 1M store limit', by: 'Bilal Ahmed', store: 'Gulberg Flagship', when: '12 min ago', amount: 1284500, priority: 'High', step: 2, steps: 3 },
  { id: 'AP-780', type: 'Discount override', title: '25% discount on INV-88407', detail: 'Cashier limit is 10%. Reason: "Damaged packaging, customer complaint"', by: 'Kashif Nawaz', store: 'DHA Phase 5', when: '26 min ago', amount: 3450, priority: 'Medium', step: 1, steps: 2 },
  { id: 'AP-779', type: 'Refund', title: 'Refund INV-88408 · Rs 7,820', detail: 'Over Rs 5,000 refund limit · original payment by Card', by: 'Nadia Shah', store: 'Clifton Block 4', when: '41 min ago', amount: 7820, priority: 'High', step: 1, steps: 2 },
  { id: 'AP-778', type: 'Stock adjustment', title: 'Write-off 46 units · Dairy', detail: 'Expired stock, Olper\'s Milk 1L & Nurpur Butter', by: 'Talha Saeed', store: 'F-7 Markaz', when: '1 h ago', amount: 16540, priority: 'Low', step: 1, steps: 1 },
  { id: 'AP-777', type: 'Price change', title: 'Price update · 12 products', detail: 'Supplier cost increase from Dalda Foods (avg +6.2%)', by: 'Sana Riaz', store: 'All stores', when: '2 h ago', amount: 0, priority: 'Medium', step: 1, steps: 2 },
  { id: 'AP-776', type: 'Stock transfer', title: 'TR-3391 · Gulberg → F-7 Markaz', detail: '9 SKUs, 240 units — balancing low stock', by: 'Hira Malik', store: 'F-7 Markaz', when: '3 h ago', amount: 92400, priority: 'Low', step: 1, steps: 1 },
];

export const workflows = [
  { id: 'W1', name: 'Large purchase order approval', trigger: 'PO submitted', condition: 'Total > Rs 1,000,000', action: 'Require Area Manager + Owner approval', runs: 42, active: true, category: 'Approvals' },
  { id: 'W2', name: 'Discount over cashier limit', trigger: 'Discount applied at POS', condition: 'Discount > role limit', action: 'Ask manager PIN or remote approval', runs: 318, active: true, category: 'Approvals' },
  { id: 'W3', name: 'Auto-reorder fast movers', trigger: 'Stock below reorder level', condition: 'AI forecast cover < lead time', action: 'Draft PO to preferred supplier', runs: 87, active: true, category: 'Inventory', ai: true },
  { id: 'W4', name: 'Expiry alert (pharmacy & dairy)', trigger: 'Daily at 07:00', condition: 'Batch expires within 30 days', action: 'Notify store manager + suggest markdown', runs: 31, active: true, category: 'Inventory' },
  { id: 'W5', name: 'Win-back at-risk customers', trigger: 'Customer inactive 60 days', condition: 'Lifetime spend > Rs 40,000', action: 'Send WhatsApp voucher (10% off)', runs: 126, active: false, category: 'Marketing', ai: true },
  { id: 'W6', name: 'End-of-day sales digest', trigger: 'Store closes register', condition: 'All stores', action: 'Email PDF summary to owners', runs: 365, active: true, category: 'Reports' },
  { id: 'W7', name: 'Cash variance alert', trigger: 'Shift closed', condition: 'Variance > Rs 500', action: 'Flag shift + notify supervisor', runs: 9, active: true, category: 'Security' },
];

export const notifications = [
  { icon: 'alert', tone: 'bad', title: '2 products are out of stock', sub: 'Panadol Extra, Nurpur Butter · Gulberg', time: '5m' },
  { icon: 'workflow', tone: 'warn', title: '6 approvals waiting for you', sub: 'Oldest: PO-24120 (12 min)', time: '12m' },
  { icon: 'sparkles', tone: 'brand', title: 'AI: weekend demand spike expected', sub: 'Beverages +28% forecast for Fri–Sun', time: '1h' },
  { icon: 'truck', tone: 'info', title: 'PO-24127 delivered', sub: 'Tapal Tea · 12 items received at DHA', time: '3h' },
];

export const aiInsights = [
  { tone: 'warn', icon: 'alert', title: 'Stock-out risk in 3 days', text: 'Olper\'s Milk 1L at Gulberg will run out by Thu at current velocity (42/day). Reorder 320 units.', action: 'Create PO' },
  { tone: 'good', icon: 'trend', title: 'Cappuccino demand up 34%', text: 'Johar Town Café morning sales rose 34% week-on-week. Consider a breakfast combo with croissants.', action: 'View trend' },
  { tone: 'info', icon: 'tag', title: 'Pricing opportunity', text: 'Shezan Mango Juice is priced 8% below the area average with stable demand. +Rs 25 adds ~Rs 61K/month.', action: 'Review price' },
  { tone: 'bad', icon: 'dollar', title: 'Margin dip at F-7 Markaz', text: 'Gross margin fell 2.3 pts this week, driven by discount overrides (14 vs avg 4).', action: 'Investigate' },
];
