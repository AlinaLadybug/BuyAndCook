const { test, expect } = require('@playwright/test');
const { register } = require('./account');
const { recipes } = require('../src/BuyAndCook.Mobile/wwwroot/data/recipes.json');

// Recipe photos come from the recipe sites; nothing else may leave our own address.
const photos = new Set(recipes.map((recipe) => recipe.imageUrl).filter(Boolean));
const ukrainian = 'Ґанок, є, їжа, м’ята, 100 ₴';

test('the fonts come from the site itself', async ({ page, baseURL }) => {
  const outside = [];
  page.on('request', (request) => {
    const url = request.url();
    if (url.startsWith('http') && new URL(url).origin !== new URL(baseURL).origin && !photos.has(url)) outside.push(url);
  });

  await register(page);
  for (const path of ['/', '/calendar', '/login', '/help']) {
    await page.goto(path, { waitUntil: 'networkidle' });
    for (const weight of [300, 400, 600]) {
      const faces = await page.evaluate(async ([font, text]) => (await document.fonts.load(font, text)).map((face) => face.status),
        [`${weight} 16px Geologica`, ukrainian]);
      // Cyrillic, Latin and Latin extended (the hryvnia sign).
      expect(faces.length, `${path}: Geologica ${weight}`).toBe(3);
      expect(faces.every((status) => status === 'loaded')).toBe(true);
    }
  }
  expect(outside).toEqual([]);
});
