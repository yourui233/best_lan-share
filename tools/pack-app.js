// tools/pack-app.js — 把引擎 exe 压成 gzip，供桌面应用壳内嵌。
//
//   node tools/pack-app.js <engine.exe> <outDir>
//
// 产出：
//   <outDir>/engine.gz        gzip 后的引擎（写进 exe 资源）
//   <outDir>/engine.sha256    原始引擎的 SHA-256（发布说明对账用）
//   <outDir>/engine.size      原始引擎字节数

'use strict';

const fs = require('fs');
const path = require('path');
const zlib = require('zlib');
const crypto = require('crypto');

const [, , engineArg, outDirArg] = process.argv;
if (!engineArg || !outDirArg) {
  console.error('usage: node tools/pack-app.js <engine.exe> <outDir>');
  process.exit(2);
}

const engine = path.resolve(engineArg);
const outDir = path.resolve(outDirArg);
if (!fs.existsSync(engine)) {
  console.error('engine not found: ' + engine);
  process.exit(2);
}

fs.mkdirSync(outDir, { recursive: true });

const gzPath = path.join(outDir, 'engine.gz');
const hash = crypto.createHash('sha256');
let rawSize = 0;

const input = fs.createReadStream(engine);
const gzip = zlib.createGzip({ level: 6 });
const output = fs.createWriteStream(gzPath);

input.on('data', (chunk) => {
  rawSize += chunk.length;
  hash.update(chunk);
});
input.on('error', (e) => { console.error('read failed: ' + e.message); process.exit(1); });
gzip.on('error', (e) => { console.error('gzip failed: ' + e.message); process.exit(1); });
output.on('error', (e) => { console.error('write failed: ' + e.message); process.exit(1); });
output.on('finish', () => {
  const sha = hash.digest('hex');
  const gzSize = fs.statSync(gzPath).size;
  fs.writeFileSync(path.join(outDir, 'engine.sha256'), sha + '\n', 'utf8');
  fs.writeFileSync(path.join(outDir, 'engine.size'), String(rawSize), 'utf8');
  console.log('[pack] engine : ' + engine);
  console.log('[pack] raw    : ' + rawSize + ' bytes');
  console.log('[pack] gzip   : ' + gzSize + ' bytes (' + (gzSize * 100 / rawSize).toFixed(1) + '%)');
  console.log('[pack] sha256 : ' + sha);
});

input.pipe(gzip).pipe(output);
