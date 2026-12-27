// Uses the sample websites in a headless browser, so that there is data to check in Elasticsearch.
//
//   RAZOR_URL, BLAZOR_URL  address of each site; a site whose variable is not set is skipped
//   CHROME_PATH            browser to use
//
// The sites must run outside Development, as they do in docker-compose.dotnet.yml: in Development the developer
// exception page takes the place of the error page that is checked here.
//
// The last line of output holds the trace ids, for example {"razor":{"createOrder":"<id>","findProducts":"<id>"}}.
// Blazor's also has createOrder2, of a second click on the same page.
import assert from 'node:assert/strict';
import { chromium } from 'playwright-core';

const signedOut = /^（未登入）$/;

// Both sites have the same element ids. Waiting for the text also covers a page that updates without loading.
const shows = (page, id, text) => page.locator(`#${id}`).filter({ hasText: text }).waitFor();

// Clicks a button and gives the trace id shown with its result. Blazor's buttons are disabled until the page is
// interactive, and a click waits for that.
async function act(page, button, result) {
  const shown = page.locator('#trace-id');
  const before = (await shown.count()) > 0 ? await shown.textContent() : null;
  await page.click(`#${button}`);
  if (before) {
    await shown.filter({ hasNotText: before }).waitFor(); // each action has its own trace
  }
  await shows(page, 'result', result);
  const trace = (await page.textContent('#trace-id')).trim();
  assert.match(trace, /^[0-9a-f]{32}$/, `trace id after ${button}`);
  return trace;
}

async function useButtons(page, { twice }) {
  await shows(page, 'current-user', signedOut);
  await page.click('#sign-in');
  await shows(page, 'current-user', /^demo\.user$/);

  const createOrder = await act(page, 'create-order', /已建立訂單 A\d{4}/);
  const second = twice && { createOrder2: await act(page, 'create-order', /已建立訂單 A\d{4}/) };
  await act(page, 'low-stock', /已記錄庫存警告/);
  const findProducts = await act(page, 'find-products', /Laptop/);
  const traces = { createOrder, ...second, findProducts };
  assert.equal(new Set(Object.values(traces)).size, Object.keys(traces).length, 'each action has its own trace');
  return traces;
}

async function signOut(page) {
  await page.click('#sign-out');
  await shows(page, 'current-user', signedOut);
}

// The unhandled exception leads to the error page, which tells nothing about it
async function checkErrorPage(page) {
  await page.click('#fail');
  await page.getByRole('heading', { name: '發生錯誤' }).waitFor();
  assert.match((await page.textContent('#trace-id')).trim(), /^[0-9a-f]{32}$/, 'trace id on the error page');
  assert.doesNotMatch(await page.content(), /Payment gateway|InvalidOperationException/);
}

// A circuit does not go on after an unhandled exception. Its message must not reach the browser.
async function checkErrorBar(page) {
  assert.equal(await page.isVisible('#blazor-error-ui'), false, 'error bar before the error');
  await page.click('#fail');
  await page.locator('#blazor-error-ui').waitFor();
  assert.doesNotMatch(await page.content(), /Payment gateway|InvalidOperationException/);
}

const sites = [
  { name: 'razor', url: process.env.RAZOR_URL, fail: checkErrorPage },
  { name: 'blazor', url: process.env.BLAZOR_URL, twice: true, fail: checkErrorBar },
].filter((site) => site.url);
assert.ok(sites.length > 0, 'set RAZOR_URL or BLAZOR_URL');

const browser = await chromium.launch({ executablePath: process.env.CHROME_PATH || undefined });
const traces = {};
try {
  for (const site of sites) {
    const page = await browser.newPage();
    page.setDefaultTimeout(15_000);
    await page.goto(site.url);
    traces[site.name] = await useButtons(page, site);
    await site.fail(page);
    await page.goto(site.url);
    await signOut(page);
    await page.close();
  }
} finally {
  await browser.close();
}
console.log(JSON.stringify(traces));
