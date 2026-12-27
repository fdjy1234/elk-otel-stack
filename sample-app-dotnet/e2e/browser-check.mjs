// Uses the sample websites in a headless browser, so that there is data to check in Elasticsearch.
//
//   RAZOR_URL, BLAZOR_URL  address of each site; a site whose variable is not set is skipped
//   CHROME_PATH            browser to use
//
// The sites must run outside Development, as they do in docker-compose.dotnet.yml: in Development the developer
// exception page takes the place of the error page that is checked here.
//
// The last line of output holds the trace ids, for example {"razor":{"createOrder":"<id>","findProducts":"<id>"}}
import assert from 'node:assert/strict';
import { chromium } from 'playwright-core';

const signedOut = /^（未登入）$/;

// Both sites have the same element ids. Waiting for the text also covers a page that updates without loading.
const shows = (page, id, text) => page.locator(`#${id}`).filter({ hasText: text }).waitFor();

// Clicks a button and gives the trace id shown with its result
async function act(page, button, result) {
  await page.click(`#${button}`);
  await shows(page, 'result', result);
  const trace = (await page.textContent('#trace-id')).trim();
  assert.match(trace, /^[0-9a-f]{32}$/, `trace id after ${button}`);
  return trace;
}

async function useButtons(page) {
  await shows(page, 'current-user', signedOut);
  await page.click('#sign-in');
  await shows(page, 'current-user', /^demo\.user$/);

  const createOrder = await act(page, 'create-order', /已建立訂單 A\d{4}/);
  await act(page, 'low-stock', /已記錄庫存警告/);
  const findProducts = await act(page, 'find-products', /Laptop/);
  assert.notEqual(createOrder, findProducts, 'each action has its own trace');
  return { createOrder, findProducts };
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

const sites = [
  { name: 'razor', url: process.env.RAZOR_URL, fail: checkErrorPage },
  { name: 'blazor', url: process.env.BLAZOR_URL }, // how its unhandled exception looks is not checked yet
].filter((site) => site.url);
assert.ok(sites.length > 0, 'set RAZOR_URL or BLAZOR_URL');

const browser = await chromium.launch({ executablePath: process.env.CHROME_PATH || undefined });
const traces = {};
try {
  for (const site of sites) {
    const page = await browser.newPage();
    page.setDefaultTimeout(15_000);
    await page.goto(site.url);
    traces[site.name] = await useButtons(page);
    await site.fail?.(page);
    await page.goto(site.url);
    await signOut(page);
    await page.close();
  }
} finally {
  await browser.close();
}
console.log(JSON.stringify(traces));
