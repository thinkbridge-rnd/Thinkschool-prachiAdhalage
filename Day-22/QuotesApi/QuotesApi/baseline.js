
import http from 'k6/http';
import { check } from 'k6';

export const options = {
  summaryTrendStats: [
  'avg',
  'min',
  'med',
  'max',
  'p(90)',
  'p(95)',
  'p(99)'
],
  scenarios: {
    baseline: {
      executor: 'constant-vus',
      vus: 20,
      duration: '60s',
    },
  },
};

export default function () {
  const response = http.get(
    'http://localhost:5130/api/quotes?page=1&size=10'
  );

  check(response, {
    'status is 200': (r) => r.status === 200,
  });
}
