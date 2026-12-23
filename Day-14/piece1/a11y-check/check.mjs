// Real-browser checks for the Day-14 Create Quote form.
// Chrome (installed) driven by puppeteer-core; axe-core injected into the page.
// Talks to the real QuotesApi through the Angular dev proxy (localhost:4300 -> 5130).
import puppeteer from 'puppeteer-core';
import axe from 'axe-core';

const APP_URL = 'http://localhost:4300/';
const CHROME = 'C:/Program Files/Google/Chrome/Application/chrome.exe';
const results = [];
const check = (name, ok, detail = '') => {
  results.push({ name, ok, detail });
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? `  -> ${detail}` : ''}`);
};

const browser = await puppeteer.launch({ executablePath: CHROME, headless: true });
const page = await browser.newPage();
await page.setViewport({ width: 1200, height: 900 });

// Request interception: lets a test delay the real POST or replace it with a 500 / 403.
let mode = 'pass'; // 'pass' | 'delay' | '500' | '403'
let postCount = 0;
await page.setRequestInterception(true);
page.on('request', async (req) => {
  const isCreate = req.method() === 'POST' && new URL(req.url()).pathname === '/api/quotes';
  if (isCreate) postCount++;
  if (isCreate && mode === 'delay') {
    await new Promise((r) => setTimeout(r, 1500));
    return req.continue();
  }
  if (isCreate && mode === '500') {
    return req.respond({
      status: 500,
      contentType: 'application/problem+json',
      body: JSON.stringify({ title: 'An unexpected error occurred.', status: 500, detail: 'SqlException: secret' }),
    });
  }
  if (isCreate && mode === '403') {
    return req.respond({ status: 403, body: '' });
  }
  return req.continue();
});

async function runAxe(label) {
  await page.evaluate(axe.source);
  const r = await page.evaluate(async () => {
    const res = await window.axe.run(document, {
      runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'] },
    });
    return {
      violations: res.violations.map((v) => ({ id: v.id, impact: v.impact, nodes: v.nodes.map((n) => n.target.join(' ')) })),
      passes: res.passes.length,
      incomplete: res.incomplete.map((v) => v.id),
    };
  });
  check(
    `axe (${label}): no violations`,
    r.violations.length === 0,
    r.violations.length ? JSON.stringify(r.violations) : `${r.passes} rules passed; needs review: ${r.incomplete.join(', ') || 'none'}`,
  );
}

const active = () =>
  page.evaluate(() => {
    const a = document.activeElement;
    return a ? { id: a.id, tag: a.tagName, text: (a.textContent || '').trim().slice(0, 40), testid: a.getAttribute('data-testid') } : null;
  });

const attrs = (sel) =>
  page.$eval(sel, (e) => ({
    invalid: e.getAttribute('aria-invalid'),
    describedby: e.getAttribute('aria-describedby'),
    resolves: (e.getAttribute('aria-describedby') || '').split(' ').filter(Boolean).every((id) => !!document.getElementById(id)),
  }));

const text = (sel) => page.$eval(sel, (e) => e.textContent.trim()).catch(() => null);

async function tabUntil(predicate, max = 40) {
  for (let i = 0; i < max; i++) {
    await page.keyboard.press('Tab');
    const a = await active();
    if (predicate(a)) return a;
  }
  return null;
}

// ---------------------------------------------------------------- load
await page.goto(APP_URL, { waitUntil: 'networkidle0' });
await page.waitForSelector('#quote-author');
check('page loads with the Add a quote section', !!(await text('#create-quote-heading')));
await runAxe('initial, signed out');

// ---------------------------------------------------------------- labels
const labels = await page.evaluate(() =>
  ['quote-author', 'quote-text', 'signin-email', 'signin-password'].map((id) => {
    const input = document.getElementById(id);
    return { id, labels: input?.labels?.length ?? 0, name: input?.labels?.[0]?.textContent.trim() };
  }),
);
check('every input has exactly one associated <label for>', labels.every((l) => l.labels === 1), JSON.stringify(labels));

// ---------------------------------------------------------------- keyboard order
await page.evaluate(() => document.activeElement?.blur());
const order = [];
for (let i = 0; i < 8; i++) {
  await page.keyboard.press('Tab');
  const a = await active();
  order.push(a.id || a.testid || `${a.tag}:${a.text}`);
}
check(
  'Tab order: email -> password -> Sign in -> author -> text -> Add quote',
  order.slice(0, 6).join(',') === 'signin-email,signin-password,sign-in-submit,quote-author,quote-text,create-submit',
  order.join(' , '),
);
await page.keyboard.down('Shift');
await page.keyboard.press('Tab');
await page.keyboard.up('Shift');
// after 8 tabs we're past Add quote; go back to it explicitly
await page.focus('#quote-text');
await page.keyboard.down('Shift');
await page.keyboard.press('Tab');
await page.keyboard.up('Shift');
check('Shift+Tab moves backwards (text -> author)', (await active()).id === 'quote-author');

// ---------------------------------------------------------------- focus indicator
await page.focus('#quote-text');
await page.keyboard.down('Shift');
await page.keyboard.press('Tab');
await page.keyboard.up('Shift');
const outline = await page.evaluate(() => {
  const s = getComputedStyle(document.activeElement);
  return { style: s.outlineStyle, width: s.outlineWidth, color: s.outlineColor, fv: document.activeElement.matches(':focus-visible') };
});
check('keyboard focus shows a visible outline (:focus-visible)', outline.fv && outline.style === 'solid' && parseFloat(outline.width) >= 2, JSON.stringify(outline));
const tabToButton = await tabUntil((a) => a.testid === 'create-submit');
const btnOutline = await page.evaluate(() => getComputedStyle(document.activeElement).outlineStyle);
check('submit button shows the focus outline too', !!tabToButton && btnOutline === 'solid', btnOutline);

// ---------------------------------------------------------------- empty state via Enter on the button
await page.keyboard.press('Enter');
await page.waitForSelector('[data-testid="author-error"]');
let a = await active();
check('Enter on "Add quote" with empty form: focus moves to Author', a.id === 'quote-author', JSON.stringify(a));
check('Author error text', (await text('[data-testid="author-error"]')) === 'Author is required.');
check('Quote text error text', (await text('[data-testid="text-error"]')) === 'Quote text is required.');
let au = await attrs('#quote-author');
let tx = await attrs('#quote-text');
check('aria-invalid="true" on both fields', au.invalid === 'true' && tx.invalid === 'true');
check('aria-describedby lists error + hint and every id exists', au.describedby === 'quote-author-error quote-author-hint' && au.resolves && tx.resolves, `${au.describedby} | ${tx.describedby}`);
check('no POST was sent for the invalid form', postCount === 0);
await runAxe('empty-submit error state');

// Accessible description as Chrome computes it (what a screen reader gets on focus).
const cdp = await page.createCDPSession();
const { nodes } = await cdp.send('Accessibility.getFullAXTree');
const authorNode = nodes.find((n) => n.name?.value === 'Author' && n.role?.value === 'textbox');
const desc = authorNode?.description?.value ?? '';
const invalidProp = authorNode?.properties?.find((p) => p.name === 'invalid')?.value?.value;
check(
  'Chrome accessibility tree: Author textbox has name "Author", invalid, description starts with the error',
  !!authorNode && desc.startsWith('Author is required.') && invalidProp === 'true',
  `description="${desc}" invalid=${invalidProp}`,
);

// ---------------------------------------------------------------- Space on the button, only text invalid
await page.type('#quote-author', 'Day 14 browser check');
await page.focus('[data-testid="create-submit"]');
await page.keyboard.press('Space');
await new Promise((r) => setTimeout(r, 200));
a = await active();
check('Space on "Add quote" with only text invalid: focus moves to Quote text', a.id === 'quote-text', JSON.stringify(a));
au = await attrs('#quote-author');
check('Author is now aria-invalid="false" and described by its hint only', au.invalid === 'false' && au.describedby === 'quote-author-hint');

// ---------------------------------------------------------------- whitespace / too long
await page.$eval('#quote-author', (e) => (e.value = ''));
await page.type('#quote-author', '    ');
await page.click('[data-testid="create-submit"]');
await new Promise((r) => setTimeout(r, 200));
check('whitespace-only Author -> "Author is required."', (await text('[data-testid="author-error"]')) === 'Author is required.');
await page.$eval('#quote-author', (e) => (e.value = ''));
await page.type('#quote-author', 'a'.repeat(201));
await page.focus('[data-testid="create-submit"]');
await page.keyboard.press('Enter');
await new Promise((r) => setTimeout(r, 200));
check('201-char Author -> exact API length message', (await text('[data-testid="author-error"]')) === 'Author must be between 1 and 200 characters.');
check('still no POST sent', postCount === 0);

// ---------------------------------------------------------------- 401 against the real API (signed out)
await page.$eval('#quote-author', (e) => (e.value = ''));
await page.type('#quote-author', 'Day 14 browser check');
await page.type('#quote-text', 'Accessible forms are usable forms.');
await page.focus('[data-testid="create-submit"]');
await page.keyboard.press('Enter');
await page.waitForSelector('[data-testid="create-error"]');
check('real API 401 (signed out): alert asks to sign in', (await text('[data-testid="create-error"] p'))?.includes('not signed in'), await text('[data-testid="create-error"] p'));
check('alert has role="alert"', (await page.$eval('[data-testid="create-error"]', (e) => e.getAttribute('role'))) === 'alert');
check('typed values are kept after 401', (await page.$eval('#quote-author', (e) => e.value)) === 'Day 14 browser check');
await runAxe('401 error state');

// ---------------------------------------------------------------- sign in with the keyboard (real API)
await page.focus('#signin-email');
await page.keyboard.type('test@example.com');
await page.keyboard.press('Tab');
await page.keyboard.type('TestPassword123!');
await page.keyboard.press('Enter');
await page.waitForSelector('[data-testid="signed-in"]');
a = await active();
check('keyboard sign-in against the real API works; focus moves to the signed-in status', a.testid === 'signed-in', JSON.stringify(a));

// ---------------------------------------------------------------- 500 (simulated) + retry
mode = '500';
await page.focus('[data-testid="create-retry"]');
await page.keyboard.press('Enter');
await page.waitForFunction(() => document.querySelector('[data-testid="create-error"] p')?.textContent.includes('Something went wrong'));
const bodyText = await page.evaluate(() => document.body.innerText);
check('SIMULATED 500: generic message shown, response details hidden', !bodyText.includes('SqlException') && !bodyText.includes('An unexpected error occurred.'));
check('SIMULATED 500: Try again button offered', !!(await page.$('[data-testid="create-retry"]')));

// ---------------------------------------------------------------- 403 (simulated)
mode = '403';
await page.click('[data-testid="create-retry"]');
await page.waitForFunction(() => document.querySelector('[data-testid="create-error"] p')?.textContent.includes('permission'));
check('SIMULATED 403: permission message, no Try again', !(await page.$('[data-testid="create-retry"]')));

// ---------------------------------------------------------------- submitting state (real POST, delayed 1.5s) + success
mode = 'delay';
const before = postCount;
await page.focus('[data-testid="create-submit"]');
await page.keyboard.press('Enter');
await new Promise((r) => setTimeout(r, 300));
const saving = await page.evaluate(() => ({
  label: document.querySelector('[data-testid="create-submit"]').textContent.trim(),
  ariaDisabled: document.querySelector('[data-testid="create-submit"]').getAttribute('aria-disabled'),
  busy: document.querySelector('[data-testid="create-form"]').getAttribute('aria-busy'),
  status: document.querySelector('[data-testid="create-status"]').textContent.trim(),
  focus: document.activeElement.getAttribute('data-testid'),
}));
check('submitting: "Saving…", aria-disabled, aria-busy, status text, focus kept on button',
  saving.label === 'Saving…' && saving.ariaDisabled === 'true' && saving.busy === 'true' && saving.status.includes('Saving your quote') && saving.focus === 'create-submit',
  JSON.stringify(saving));
await page.keyboard.press('Enter'); // try to submit again
await page.keyboard.press('Space');
await page.waitForSelector('[data-testid="create-success"]', { timeout: 10000 });
check('only ONE POST sent despite Enter + Space while saving', postCount - before === 1, `${postCount - before} POSTs`);
const success = await text('[data-testid="create-success"]');
check('real API 201: success message with the new id', /Quote saved: .*\(id \d+\)\./.test(success ?? ''), success);
check('form cleared after success', (await page.$eval('#quote-author', (e) => e.value)) === '' && (await page.$eval('#quote-text', (e) => e.value)) === '');
await runAxe('success state, signed in');
const createdId = Number(/\(id (\d+)\)/.exec(success ?? '')?.[1]);

await browser.close();
console.log(`\n${results.filter((r) => r.ok).length}/${results.length} checks passed`);
console.log(`CREATED_ID=${createdId}`);
process.exit(results.every((r) => r.ok) ? 0 : 1);
