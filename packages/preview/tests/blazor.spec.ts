import { readFile } from 'node:fs/promises';
import { test, expect } from '@playwright/test';

test('Blazor bridge exposes external controls, localized labels and authenticated fetch', async ({ page }) => {
  await page.goto('http://127.0.0.1:5197');
  await page.route('**/previews/demo**', async route => {
    expect(route.request().headers()['authorization']).toBe('Bearer demo');
    const pageNumber = Number(new URL(route.request().url()).pathname.split('/').at(-1));
    const body = pageNumber ? {
      documentId: 'demo', revision: '1', resources: {},
      page: { schemaVersion: 1, unit: 'pt', pageNumber, width: 400, height: 300, commands: [] }
    } : {
      schemaVersion: 1, documentId: 'demo', revision: '1', expiresAt: '2099-01-01T00:00:00Z', pageCount: 2,
      pages: [1, 2].map(pageNumber => ({ pageNumber, width: 400, height: 300 }))
    };
    await route.fulfill({ json: body });
  });
  await page.evaluate(async () => {
    document.documentElement.lang = 'ja';
    const { mountBlazor } = await import('/index.js');
    const events: [string, ...unknown[]][] = [];
    const preview = mountBlazor(document.querySelector('#preview'), '/previews', 'demo', 1, 1,
      { invokeMethodAsync: async (name, ...args) => { events.push([name, ...args]); } },
      'single-page', false, true, false, null, { Authorization: 'Bearer demo' }, 'include');
    (window as any).bridge = { preview, events };
    await preview.ready;
  });
  await expect.poll(() => page.evaluate(() => (window as any).bridge.events.some(e => e[0] === 'OnReady' && e.length === 1))).toBe(true);
  await expect(page.getByRole('button', { name: '拡大', exact: true })).toBeHidden();
  await page.evaluate(async () => { const p = (window as any).bridge.preview; await p.goToPage(2); p.zoomIn(); });
  await expect.poll(() => page.evaluate(() => (window as any).bridge.events.some(e => e[0] === 'OnPageChanged' && e[1] === 2))).toBe(true);
  await expect.poll(() => page.evaluate(() => (window as any).bridge.events.some(e => e[0] === 'OnZoomChanged' && e[1] === 1.25))).toBe(true);
  expect(await page.evaluate(() => (window as any).bridge.events.some(e => e[0] === 'OnPageCountChanged' && e[1] === 2))).toBe(true);
  await page.evaluate(() => (window as any).bridge.preview.destroy());
  await expect(page.locator('canvas')).toHaveCount(0);
});

test('external search controls and optional print request work with the toolbar', async ({ page }) => {
  await page.goto('http://127.0.0.1:5197');
  await page.route('**/previews/demo**', async route => {
    const path = new URL(route.request().url()).pathname;
    const body = path.endsWith('/pages/1') ? {
      documentId: 'demo', revision: '1', resources: {},
      page: { schemaVersion: 1, unit: 'pt', pageNumber: 1, width: 400, height: 300, commands: [] }
    } : {
      schemaVersion: 1, documentId: 'demo', revision: '1', expiresAt: '2099-01-01T00:00:00Z', pageCount: 1,
      pages: [{ pageNumber: 1, width: 400, height: 300 }]
    };
    await route.fulfill({ json: body });
  });
  await page.evaluate(async () => {
    document.documentElement.lang = 'en';
    const { mountBlazor } = await import('/index.js');
    const events: string[] = [];
    const preview = mountBlazor(document.querySelector('#preview'), '/previews', 'demo', 1, 1,
      { invokeMethodAsync: async name => { events.push(name); } }, 'single-page', false, true, true,
      { print: 'Host print' }, undefined, 'same-origin', false, true);
    (window as any).bridge = { preview, events };
    await preview.ready;
  });
  await page.getByRole('button', { name: 'Host print' }).click();
  await expect.poll(() => page.evaluate(() => (window as any).bridge.events.includes('OnPrintRequested'))).toBe(true);
  await page.evaluate(() => (window as any).bridge.preview.openSearch());
  await expect(page.locator('.search-bar')).toBeVisible();
  await page.evaluate(() => (window as any).bridge.preview.closeSearch());
  await expect(page.locator('.search-bar')).toBeHidden();
  await page.evaluate(() => (window as any).bridge.preview.destroy());
});

test('preview module and relative imports load under a path base on a nested route', async ({ page }) => {
  const loaded: string[] = [];
  await page.route('**/pms/report/daily', route => route.fulfill({
    contentType: 'text/html',
    body: '<!doctype html><html><head><base href="/pms/"></head><body></body></html>'
  }));
  await page.route('**/pms/_content/PrintSharp.Preview.Blazor/*.js', async route => {
    const name = new URL(route.request().url()).pathname.split('/').at(-1)!;
    loaded.push(name);
    const body = await readFile(new URL('../../../src/PrintSharp.Preview.Blazor/wwwroot/' + name, import.meta.url), 'utf8');
    await route.fulfill({ contentType: 'text/javascript', body });
  });
  await page.goto('http://127.0.0.1:5197/pms/report/daily');
  const exports = await page.evaluate(async () => {
    const url = new URL('./_content/PrintSharp.Preview.Blazor/preview.js', document.baseURI).href;
    const module = await import(url);
    return typeof module.mountBlazor;
  });
  expect(exports).toBe('function');
  expect(loaded).toEqual(expect.arrayContaining(['preview.js', 'labels.js', 'search.js', 'selection.js', 'thumbnails.js', 'continuous.js']));
});
