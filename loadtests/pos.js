// k6 load test for the register path (10: scan-to-line < 200 ms, payment < 2 s, reports < 3 s).
// Run: k6 run -e BASE=https://localhost:5001 -e TENANT=demo -e USER=admin -e PASS=Admin@12345 \
//        -e REGISTER=<registerId> -e BARCODE=<a product barcode> -e VARIANT=<variantId> loadtests/pos.js
import http from 'k6/http';
import { check, sleep } from 'k6';

export const options = {
  scenarios: {
    registers: { executor: 'constant-vus', vus: Number(__ENV.VUS || 50), duration: __ENV.DURATION || '5m' },
  },
  thresholds: {
    'http_req_duration{name:scan}': ['p(95)<200'],
    'http_req_duration{name:calculate}': ['p(95)<500'],
    'http_req_duration{name:dashboard}': ['p(95)<3000'],
    http_req_failed: ['rate<0.01'],
  },
  insecureSkipTLSVerify: true,
};

const BASE = __ENV.BASE || 'https://localhost:5001';

export function setup() {
  const res = http.post(`${BASE}/api/auth/login`, JSON.stringify({ tenantCode: __ENV.TENANT || 'demo', username: __ENV.USER || 'admin', password: __ENV.PASS || 'Admin@12345' }),
    { headers: { 'Content-Type': 'application/json' } });
  check(res, { 'logged in': (r) => r.status === 200 });
  return { token: res.json('accessToken') };
}

export default function (data) {
  const headers = { headers: { Authorization: `Bearer ${data.token}`, 'Content-Type': 'application/json' } };

  const scan = http.get(`${BASE}/api/products/scan/${__ENV.BARCODE}`, Object.assign({ tags: { name: 'scan' } }, headers));
  check(scan, { 'scan ok': (r) => r.status === 200 });

  const body = JSON.stringify({
    registerId: __ENV.REGISTER,
    lines: [{ variantId: __ENV.VARIANT, quantity: 2, discountPercent: 0, discountAmount: 0 }],
    billDiscountPercent: 0, billDiscountAmount: 0,
  });
  const calc = http.post(`${BASE}/api/sales/calculate`, body, Object.assign({ tags: { name: 'calculate' } }, headers));
  check(calc, { 'calculate ok': (r) => r.status === 200 });

  if (Math.random() < 0.05) {
    const dash = http.get(`${BASE}/api/dashboard`, Object.assign({ tags: { name: 'dashboard' } }, headers));
    check(dash, { 'dashboard ok': (r) => r.status === 200 });
  }
  sleep(1);
}
