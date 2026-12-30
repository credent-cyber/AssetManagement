#!/usr/bin/env node
/**
 * Evaluates src/theme.js outside React Native and prints the resolved tokens as JSON.
 *
 * The point is fidelity: a preview hand-copied from the token file drifts from it the moment either
 * changes, and then it is verifying itself rather than the app. This runs the real module — the same
 * `scale()` and `vs()`, the same palette, the same layout constants — with `Dimensions` stubbed to a
 * chosen handset, so whatever the preview draws is what the device would compute.
 *
 * Usage: node scripts/dump-tokens.js [width] [height]
 */

const fs = require("fs");
const path = require("path");
const vm = require("vm");
const babel = require("@babel/core");

const WIDTH = Number(process.argv[2]) || 375;
const HEIGHT = Number(process.argv[3]) || 812;

const themePath = path.resolve(__dirname, "..", "src", "theme.js");
const source = fs.readFileSync(themePath, "utf8");

// Swap the one native import for a stub. Everything else in the file is plain JavaScript.
const stubbed = source.replace(
  /import\s*\{\s*Dimensions\s*,\s*Platform\s*\}\s*from\s*["']react-native["'];?/,
  `const Dimensions = { get: () => ({ width: ${WIDTH}, height: ${HEIGHT} }) };
   const Platform = { OS: "android", select: (o) => (o.android !== undefined ? o.android : o.default) };`
);

const { code } = babel.transformSync(stubbed, {
  babelrc: false,
  configFile: false,
  plugins: [require.resolve("@babel/plugin-transform-modules-commonjs")],
  filename: themePath,
});

const module_ = { exports: {} };
vm.runInNewContext(code, { module: module_, exports: module_.exports, require, console });

const t = module_.exports;
const out = {
  viewport: { width: WIDTH, height: HEIGHT },
  colors: t.colors,
  space: t.space,
  radius: t.radius,
  layout: t.layout,
  type: t.type,
  gradients: t.gradients,
  status: t.status,
  blue: t.blue,
  slate: t.slate,
};

process.stdout.write(JSON.stringify(out, null, 2));
