// Day 21: after-cache benchmark. Same endpoint, VUs and duration as baseline.js
// (baseline.js is kept unchanged for the "before" numbers).
//
// setup()    POST /api/dev/quote-cache/reset -> counters zeroed, cache empty,
//            so the run starts cold and the first 20 requests miss together
//            (this is the stampede case).
// teardown() GET /api/dev/quote-cache/stats -> requests vs database reads.
// The dev endpoints exist only when the API runs in Development.
//
//   k6 run cache.js
//   k6 run -e BASE_URL=http://localhost:5199 cache.js
import http from 'k6/http';
import { check } from 'k6';

const BASE_URL = __ENV.BASE_URL || 'http://localhost:5130';

export const options = {
  summaryTrendStats: ['avg', 'min', 'med', 'max', 'p(90)', 'p(95)', 'p(99)'],
  scenarios: {
    cached: {
      executor: 'constant-vus',
      vus: 20,
      duration: '60s',
    },
  },
};

export function setup() {
  const reset = http.post(`${BASE_URL}/api/dev/quote-cache/reset`);
  check(reset, { 'cache reset': (r) => r.status === 200 });
  return { startedAt: Date.now() };
}

export default function () {
  const response = http.get(`${BASE_URL}/api/quotes?page=1&size=10`);

  check(response, {
    'status is 200': (r) => r.status === 200,
    'body is a JSON array': (r) => Array.isArray(r.json()),
  });
}

export function teardown(data) {
  const seconds = (Date.now() - data.startedAt) / 1000;
  const stats = http.get(`${BASE_URL}/api/dev/quote-cache/stats`).json();

  console.log(`cache stats: ${JSON.stringify(stats)}`);
  console.log(`database reads per second: ${(stats.databaseReads / seconds).toFixed(3)}`);
}
