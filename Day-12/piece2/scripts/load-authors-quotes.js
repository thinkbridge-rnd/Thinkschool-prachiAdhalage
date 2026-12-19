// Day 12: EF Core vs Dapper on GET /api/authors/quotes, end to end.
// Same load as Day 11 (random pages 1-50, 20 authors per page = ~1,000 rows).
// The API is started twice, once per reader (Authors:Reader = Ef | Dapper).
// Run through Docker (no install), from the Day-12/piece2 folder:
//   docker run --rm -i -v "$PWD/profiling:/out" -e VUS=10 -e DURATION=60s grafana/k6 run \
//     --summary-export /out/k6-summary.json - < scripts/load-authors-quotes.js
// Inside the container, the API on the host is host.docker.internal.
import http from 'k6/http';
import { check } from 'k6';

const BASE_URL = __ENV.BASE_URL || 'http://host.docker.internal:5130';
const PAGE_SIZE = __ENV.PAGE_SIZE || '20';   // 20 authors per page
const VUS = Number(__ENV.VUS || 10);
const DURATION = __ENV.DURATION || '60s';

export const options = {
  scenarios: {
    baseline: {
      executor: 'constant-vus',
      vus: VUS,
      duration: DURATION,
    },
  },
  // Report p50 and p99 (k6 shows avg/min/med/max/p90/p95 by default).
  summaryTrendStats: ['avg', 'min', 'med', 'p(50)', 'p(90)', 'p(95)', 'p(99)', 'max'],
};

export default function () {
  // 1,000 authors / 20 per page = 50 pages; spread requests across them.
  const page = Math.floor(Math.random() * 50) + 1;
  const res = http.get(`${BASE_URL}/api/authors/quotes?page=${page}&size=${PAGE_SIZE}`, {
    tags: { name: 'GET /api/authors/quotes' },
    timeout: '120s',
  });
  check(res, { 'status is 200': (r) => r.status === 200 });
}
