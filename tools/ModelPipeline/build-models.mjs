#!/usr/bin/env node
// Converts a folder of game Pokémon models into the files the app loads.
//
//   node build-models.mjs <input folder> [output folder] [--skip-existing]
//
// The input folder holds one sub-folder per model, named like pm0004_00_Rig (pm + Pokédex number + form number),
// each with the .fbx and its PNG textures. The output folder (default: src/PKForge.App/Resources/Models3D)
// receives pm0004_00.glb for every model plus index.json (what exists, which clips it has) and report.txt
// (models that look incomplete). Models are converted at full quality: nothing is stripped or compressed.
import { spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, readdirSync, readFileSync, statSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const args = process.argv.slice(2).filter(a => !a.startsWith('--'));
const skipExisting = process.argv.includes('--skip-existing');
if (args.length < 1) {
  console.error('Usage: node build-models.mjs <input folder> [output folder] [--skip-existing]');
  process.exit(2);
}
const input = path.resolve(args[0]);
const output = path.resolve(args[1] ?? path.join(here, '..', '..', 'src', 'PKForge.App', 'Resources', 'Models3D'));
if (!existsSync(input)) { console.error(`Input folder not found: ${input}`); process.exit(2); }
mkdirSync(output, { recursive: true });

function findConverter() {
  const require = createRequire(import.meta.url);
  let root;
  try { root = path.dirname(require.resolve('fbx2gltf/package.json')); }
  catch { console.error('FBX2glTF is not installed. Run "npm install" in tools/ModelPipeline first.'); process.exit(2); }
  const platform = os.type(); // Linux, Darwin or Windows_NT
  const exe = path.join(root, 'bin', platform, platform === 'Windows_NT' ? 'FBX2glTF.exe' : 'FBX2glTF');
  if (!existsSync(exe)) { console.error(`No FBX2glTF binary for ${platform}: ${exe}`); process.exit(2); }
  return exe;
}

/** Reads the JSON part of a .glb. */
function readGlbJson(file) {
  const b = readFileSync(file);
  if (b.readUInt32LE(0) !== 0x46546c67) throw new Error('not a glb');
  const len = b.readUInt32LE(12);
  return JSON.parse(b.subarray(20, 20 + len).toString('utf8'));
}

function describe(file) {
  const g = readGlbJson(file);
  const acc = g.accessors ?? [];
  let triangles = 0;
  for (const m of g.meshes ?? []) for (const p of m.primitives) if (p.indices !== undefined) triangles += acc[p.indices].count / 3;
  const imageNames = (g.images ?? []).map(i => i.name ?? '');
  const clips = (g.animations ?? []).map(a => a.name);
  const bare = n => n.replace(/^[a-z]{2}\d{2}_/i, '');
  const warnings = [];
  if (clips.length === 0) warnings.push('no animations');
  else if (!clips.some(c => bare(c).toLowerCase() === 'waita01')) warnings.push('no idle clip (waitA01)');
  const hasEyeLayer = imageNames.some(n => /eye/i.test(n));
  if (!hasEyeLayer) warnings.push('no separate eye layer (eyes may be missing)');
  if ((g.meshes ?? []).length === 0) warnings.push('no mesh');
  return {
    bytes: statSync(file).size,
    triangles: Math.round(triangles),
    joints: Math.max(0, ...(g.skins ?? []).map(s => s.joints.length)),
    clips,
    hasEyeLayer,
    hasFlame: imageNames.some(n => /fire/i.test(n)),
    warnings,
  };
}

const converter = findConverter();
const folders = readdirSync(input, { withFileTypes: true })
  .filter(d => d.isDirectory() && /^pm\d{4}_\d{2}/i.test(d.name))
  .map(d => d.name)
  .sort();
console.log(`Found ${folders.length} model folders in ${input}`);

const models = [];
const failed = [];
let n = 0;
for (const folder of folders) {
  n++;
  const m = /^pm(\d{4})_(\d{2})/i.exec(folder);
  const stem = `pm${m[1]}_${m[2]}`;
  const dir = path.join(input, folder);
  const fbx = readdirSync(dir).find(f => /\.fbx$/i.test(f));
  const glb = path.join(output, `${stem}.glb`);
  if (!fbx) { failed.push(`${folder}: no .fbx file`); continue; }
  if (!(skipExisting && existsSync(glb))) {
    const r = spawnSync(converter, ['--binary', '--input', path.join(dir, fbx), '--output', path.join(output, stem)], { encoding: 'utf8' });
    if (r.status !== 0 || !existsSync(glb)) { failed.push(`${folder}: converter failed ${(r.stderr || r.stdout || '').trim().split('\n').pop()}`); continue; }
  }
  try {
    const info = describe(glb);
    models.push({ file: `${stem}.glb`, dex: Number(m[1]), form: Number(m[2]), ...info });
    process.stdout.write(`\r[${n}/${folders.length}] ${stem}   `);
  } catch (e) { failed.push(`${folder}: ${e.message}`); }
}
process.stdout.write('\n');

writeFileSync(path.join(output, 'index.json'), JSON.stringify({ version: 1, models }, null, 1));

const lines = [];
lines.push(`Converted ${models.length} of ${folders.length} models.`);
const totalBytes = models.reduce((s, x) => s + x.bytes, 0);
lines.push(`Total size: ${(totalBytes / 1048576).toFixed(1)} MB (average ${(totalBytes / Math.max(models.length, 1) / 1024).toFixed(0)} KB).`);
const incomplete = models.filter(x => x.warnings.length);
lines.push('', `Models with warnings (${incomplete.length}):`);
for (const x of incomplete) lines.push(`  ${x.file}: ${x.warnings.join('; ')}`);
lines.push('', `Failed (${failed.length}):`);
for (const f of failed) lines.push(`  ${f}`);
writeFileSync(path.join(output, 'report.txt'), lines.join('\n') + '\n');
console.log(lines.join('\n'));
