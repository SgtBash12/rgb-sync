// Draws src/RgbSync.App/Assets/RgbSync.ico from icon.svg. Needs Node with Playwright: node extras/icon/make-icon.js
// Up to 48 px the slats would blur, so those sizes get fewer of them, on whole pixels, and a stronger fan.
const fs = require('fs'), path = require('path');
const { chromium } = require('playwright');

const full = fs.readFileSync(path.join(__dirname, 'icon.svg'), 'utf8');
const defs = full.match(/<defs>.*<\/defs>/s)[0];
// size: [edge of the opening, slats, slat width, gap]
const small = { 16: [2, 3, 2, 3], 20: [3, 4, 2, 2], 24: [3, 4, 3, 2], 32: [2, 5, 4, 2], 40: [3, 6, 4, 2], 48: [4, 7, 4, 2] };

function svg(size) {
  if (!small[size]) return full;
  const [edge, count, width, gap] = small[size], open = size - 2 * edge, r = size * 0.22;
  const slats = Array.from({ length: count }, (_, i) =>
    `<rect x="${edge + i * (width + gap)}" y="${edge}" width="${width}" height="${open}" fill="url(#w)"/>`).join('');
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${size} ${size}">${defs}
    <rect width="${size}" height="${size}" rx="${r}" fill="url(#wh)"/>
    <g transform="translate(${size / 2} ${size / 2}) scale(${open / 90}) translate(-50 -50)" opacity="${size < 40 ? 0.85 : 0.65}"><use href="#f"/></g>
    ${slats}
    <rect x=".5" y=".5" width="${size - 1}" height="${size - 1}" rx="${r - 0.5}" fill="none" stroke="#8a7a68" stroke-opacity=".5"/></svg>`;
}

// Old parts of Windows only read uncompressed pictures, so everything below 128 px is one.
function dib(size, rgba) {
  const mask = Math.ceil(size / 32) * 4 * size, b = Buffer.alloc(40 + size * size * 4 + mask);
  b.writeUInt32LE(40, 0); b.writeInt32LE(size, 4); b.writeInt32LE(size * 2, 8); b.writeUInt16LE(1, 12); b.writeUInt16LE(32, 14);
  for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) {
    const from = ((size - 1 - y) * size + x) * 4, to = 40 + (y * size + x) * 4;
    b[to] = rgba[from + 2]; b[to + 1] = rgba[from + 1]; b[to + 2] = rgba[from]; b[to + 3] = rgba[from + 3];
  }
  return b;
}

(async () => {
  const browser = await chromium.launch(), page = await browser.newPage(), images = [];
  for (const size of [16, 20, 24, 32, 40, 48, 64, 128, 256]) {
    const { rgba, png } = await page.evaluate(async ([text, size]) => {
      const img = new Image(size, size);
      img.src = 'data:image/svg+xml,' + encodeURIComponent(text.replace('<svg ', `<svg width="${size}" height="${size}" `));
      await img.decode();
      const c = document.createElement('canvas'); c.width = c.height = size;
      const g = c.getContext('2d'); g.drawImage(img, 0, 0, size, size);
      return { rgba: [...g.getImageData(0, 0, size, size).data], png: c.toDataURL('image/png').split(',')[1] };
    }, [svg(size), size]);
    images.push({ size, data: size < 128 ? dib(size, rgba) : Buffer.from(png, 'base64') });
  }
  await browser.close();
  const head = Buffer.alloc(6 + 16 * images.length); let at = head.length;
  head.writeUInt16LE(1, 2); head.writeUInt16LE(images.length, 4);
  images.forEach(({ size, data }, i) => {
    const o = 6 + 16 * i;
    head[o] = head[o + 1] = size % 256; head.writeUInt16LE(1, o + 4); head.writeUInt16LE(32, o + 6);
    head.writeUInt32LE(data.length, o + 8); head.writeUInt32LE(at, o + 12); at += data.length;
  });
  fs.writeFileSync(path.join(__dirname, '../../src/RgbSync.App/Assets/RgbSync.ico'), Buffer.concat([head, ...images.map(x => x.data)]));
})();
