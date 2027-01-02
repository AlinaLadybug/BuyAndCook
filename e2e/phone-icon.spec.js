const { test, expect } = require('@playwright/test');

// A PNG starts with its signature, then the IHDR block: width, height, depth and colour type.
async function png(request, url) {
  const response = await request.get(url);
  expect(response.status(), url).toBe(200);
  expect(response.headers()['content-type'], url).toBe('image/png');
  const body = await response.body();
  return { size: `${body.readUInt32BE(16)}x${body.readUInt32BE(20)}`, colorType: body[25] };
}

test('a visitor can add the site to the home screen with its name and icon', async ({ page, request }) => {
  await page.goto('/');
  await expect(page.locator('meta[name="theme-color"]')).toHaveAttribute('content', '#f4f3e7');

  const response = await request.get(await page.locator('link[rel="manifest"]').getAttribute('href'));
  expect(response.status()).toBe(200);
  expect(response.headers()['content-type']).toBe('application/manifest+json');
  const manifest = await response.json();
  expect(manifest).toMatchObject({
    name: 'BuyAndCook', short_name: 'BuyAndCook', lang: 'uk', start_url: '/', scope: '/',
    display: 'standalone', background_color: '#f4f3e7', theme_color: '#f4f3e7',
  });
  expect(manifest.icons.map((icon) => `${icon.sizes} ${icon.purpose || 'any'}`))
    .toEqual(['192x192 any', '512x512 any', '512x512 maskable']);
  for (const icon of manifest.icons) {
    expect((await png(request, icon.src)).size, icon.src).toBe(icon.sizes);
  }

  const touch = await png(request, await page.locator('link[rel="apple-touch-icon"]').getAttribute('href'));
  // Colour type 2 is RGB: iOS paints transparent parts black.
  expect(touch).toEqual({ size: '180x180', colorType: 2 });
});
