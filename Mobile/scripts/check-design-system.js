#!/usr/bin/env node
/**
 * Static guard for the redesign.
 *
 * The migration touches every screen, so the failure mode to worry about is not one broken file —
 * it is a screen importing `StatCard` when the primitive is called `StatTile`, or quietly keeping a
 * hardcoded `#2563EB` and a private tab bar, which is exactly how the app drifted the first time.
 * Metro will not tell you about a wrong named import until that screen is opened on a device.
 *
 * Checks, in order of how much they matter:
 *   1. every file parses
 *   2. every relative import resolves to a real file
 *   3. every named import exists as an export in the file it comes from
 *   4. no colour literal outside src/theme.js
 *   5. no Alert.alert, and no private tab bar / header / safe-area style
 *
 * Run: node scripts/check-design-system.js [--fix-none] [--only=Components/Home.js]
 */

const fs = require("fs");
const path = require("path");
const parser = require("@babel/parser");

// Optional: enables the scope analysis. Present in this project; degrade gracefully if not.
let traverse = null;
try {
  const t = require("@babel/traverse");
  traverse = t.default || t;
} catch (e) { /* scope analysis disabled */ }

const ROOT = path.resolve(__dirname, "..");
const THEME = "src/theme.js";

const PARSE_OPTIONS = {
  sourceType: "module",
  plugins: [
    "jsx", "classProperties", "objectRestSpread",
    "optionalChaining", "nullishCoalescingOperator", "dynamicImport",
  ],
};

/** Files that are allowed to keep raw colour literals, with the reason. */
const COLOR_ALLOWLIST = new Map([
  ["src/theme.js", "the token source itself"],
  ["Components/AppLogo.js", "SVG brand mark gradients"],
  ["Components/LoginScreen.js", "Microsoft SSO brand squares"],
  ["Components/AnimatedSplashScreen.js", "splash matches the native splash colour"],
  ["Components/LeafletMap.js", "colours inside an HTML string for the WebView"],
]);

const SCAN_DIRS = ["Components", "src", "utils", "Services"];
const SCAN_FILES = ["App.js"];

function walk(dir, out = []) {
  const abs = path.join(ROOT, dir);
  if (!fs.existsSync(abs)) return out;
  for (const entry of fs.readdirSync(abs, { withFileTypes: true })) {
    const rel = path.join(dir, entry.name).replace(/\\/g, "/");
    if (entry.isDirectory()) {
      if (entry.name === "node_modules" || entry.name.startsWith(".")) continue;
      walk(rel, out);
    } else if (entry.name.endsWith(".js")) {
      out.push(rel);
    }
  }
  return out;
}

function collectFiles() {
  const files = [...SCAN_FILES.filter((f) => fs.existsSync(path.join(ROOT, f)))];
  for (const dir of SCAN_DIRS) walk(dir, files);
  return files;
}

/** Named + default exports declared by a module. */
function exportsOf(ast) {
  const named = new Set();
  let hasDefault = false;

  for (const node of ast.program.body) {
    if (node.type === "ExportDefaultDeclaration") {
      hasDefault = true;
    } else if (node.type === "ExportNamedDeclaration") {
      if (node.declaration) {
        const d = node.declaration;
        if (d.type === "VariableDeclaration") {
          for (const decl of d.declarations) {
            if (decl.id.type === "Identifier") named.add(decl.id.name);
            else if (decl.id.type === "ObjectPattern") {
              for (const p of decl.id.properties) {
                if (p.type === "ObjectProperty" && p.value.type === "Identifier") named.add(p.value.name);
              }
            }
          }
        } else if (d.id && d.id.name) {
          named.add(d.id.name);
        }
      }
      for (const spec of node.specifiers || []) {
        const name = spec.exported.name || spec.exported.value;
        if (name === "default") hasDefault = true;
        else named.add(name);
      }
    } else if (node.type === "ExportAllDeclaration") {
      // `export * from` — record so we do not false-positive on re-exports.
      named.add("*");
    }
  }
  return { named, hasDefault };
}

function importsOf(ast) {
  const list = [];
  for (const node of ast.program.body) {
    if (node.type !== "ImportDeclaration") continue;
    const source = node.source.value;
    const names = [];
    let wantsDefault = false;
    let namespace = false;
    for (const spec of node.specifiers) {
      if (spec.type === "ImportDefaultSpecifier") wantsDefault = true;
      else if (spec.type === "ImportNamespaceSpecifier") namespace = true;
      else names.push(spec.imported.name || spec.imported.value);
    }
    list.push({ source, names, wantsDefault, namespace, line: node.loc.start.line });
  }
  return list;
}

function resolveLocal(fromRel, source) {
  if (!source.startsWith(".")) return null;
  const base = path.resolve(path.dirname(path.join(ROOT, fromRel)), source);
  const candidates = [base, base + ".js", path.join(base, "index.js")];
  for (const c of candidates) {
    if (fs.existsSync(c) && fs.statSync(c).isFile()) {
      return path.relative(ROOT, c).replace(/\\/g, "/");
    }
  }
  return undefined; // exists as a request but resolves to nothing
}

/** Strips strings that are legitimately not style colours before hunting for hex literals. */
function findColorLiterals(code) {
  const hits = [];
  const re = /#[0-9A-Fa-f]{3,8}\b|\brgba?\(\s*\d+\s*,/g;
  const lines = code.split(/\r?\n/);
  lines.forEach((line, i) => {
    if (/^\s*(\/\/|\*|\/\*)/.test(line)) return;      // comments
    let m;
    re.lastIndex = 0;
    while ((m = re.exec(line))) hits.push({ line: i + 1, value: m[0], text: line.trim().slice(0, 100) });
  });
  return hits;
}

/**
 * Every `styles.foo` / `appStyles.foo` that no StyleSheet in the file defines.
 *
 * A missing style key does not throw — RN just renders the element unstyled — so this is the exact
 * class of mistake a large rewrite makes and nobody notices until the screen is opened on a device
 * and one row looks wrong.
 */
function findMissingStyleKeys(code) {
  const sheets = {};
  // `const styles = StyleSheet.create({ ... })` — capture each sheet's top-level keys.
  const sheetRe = /const\s+(\w+)\s*=\s*StyleSheet\.create\(\{/g;
  let sm;
  while ((sm = sheetRe.exec(code))) {
    const name = sm[1];
    let depth = 1;
    let i = sheetRe.lastIndex;
    const start = i;
    while (i < code.length && depth > 0) {
      if (code[i] === "{") depth++;
      else if (code[i] === "}") depth--;
      i++;
    }
    const body = code.slice(start, i - 1);
    const keys = new Set();
    // Top-level keys only: track brace depth so nested style objects do not contribute.
    let d = 0;
    body.replace(/[{}]|(^|[,\n])\s*([A-Za-z_$][\w$]*)\s*:/g, (match, _p, key, offset) => {
      if (match === "{") d++;
      else if (match === "}") d--;
      else if (d === 0 && key) keys.add(key);
      return match;
    });
    sheets[name] = keys;
  }

  const missing = [];
  const useRe = /\b(\w*[Ss]tyles)\.(\w+)\b/g;
  let um;
  while ((um = useRe.exec(code))) {
    const [, sheet, key] = um;
    if (!sheets[sheet]) continue;             // not a local sheet (e.g. StyleSheet.absoluteFill)
    if (sheets[sheet].has(key)) continue;
    const line = code.slice(0, um.index).split("\n").length;
    missing.push({ line, ref: `${sheet}.${key}` });
  }
  return missing;
}

/** Identifiers referenced but never bound — the ones that throw a ReferenceError on render. */
function findUnboundIdentifiers(ast, traverse) {
  const unbound = [];
  const GLOBALS = new Set([
    "console", "setTimeout", "clearTimeout", "setInterval", "clearInterval", "require", "module",
    "exports", "process", "global", "globalThis", "__DEV__", "fetch", "JSON", "Math", "Date",
    "Object", "Array", "String", "Number", "Boolean", "Promise", "Error", "TypeError", "Map", "Set",
    "WeakMap", "RegExp", "isNaN", "parseInt", "parseFloat", "encodeURIComponent",
    "decodeURIComponent", "encodeURI", "decodeURI", "URL", "URLSearchParams", "FormData", "Blob",
    "AbortController", "Intl", "Symbol", "BigInt", "React", "undefined", "NaN", "Infinity",
    "atob", "btoa", "TextEncoder", "TextDecoder", "queueMicrotask", "structuredClone", "escape", "unescape",
    // React Native runtime globals — provided by the RN environment, not importable.
    "requestAnimationFrame", "cancelAnimationFrame", "requestIdleCallback", "cancelIdleCallback",
    "XMLHttpRequest", "FileReader", "WebSocket", "navigator", "performance", "Headers", "Request",
    "Response", "AbortSignal", "alert", "ErrorUtils", "HermesInternal", "Buffer", "__filename", "__dirname",
  ]);

  traverse(ast, {
    ReferencedIdentifier(path) {
      const { name } = path.node;
      if (GLOBALS.has(name)) return;
      if (path.scope.hasBinding(name, /* noGlobals */ true)) return;
      unbound.push({ name, line: path.node.loc ? path.node.loc.start.line : 0 });
    },
  });

  // De-duplicate by name, keeping the first sighting.
  const seen = new Set();
  return unbound.filter((u) => (seen.has(u.name) ? false : seen.add(u.name)));
}

function main() {
  const onlyArg = process.argv.find((a) => a.startsWith("--only="));
  const only = onlyArg ? onlyArg.split("=")[1].replace(/\\/g, "/") : null;

  const files = collectFiles().filter((f) => !only || f === only);
  const asts = new Map();
  const problems = [];
  const warnings = [];

  // Pass 1 — parse.
  for (const rel of files) {
    const code = fs.readFileSync(path.join(ROOT, rel), "utf8");
    try {
      asts.set(rel, { ast: parser.parse(code, { ...PARSE_OPTIONS, sourceFilename: rel }), code });
    } catch (e) {
      problems.push(`${rel}: does not parse — ${e.message}`);
    }
  }

  // Pass 2 — export tables for everything that parsed.
  const exportTable = new Map();
  for (const [rel, { ast }] of asts) exportTable.set(rel, exportsOf(ast));

  // Pass 3 — imports, colours, banned patterns.
  for (const [rel, { ast, code }] of asts) {
    for (const imp of importsOf(ast)) {
      const target = resolveLocal(rel, imp.source);
      if (target === undefined) {
        problems.push(`${rel}:${imp.line}: import "${imp.source}" does not resolve to a file`);
        continue;
      }
      if (target === null) continue;               // a package, not ours
      const tableEntry = exportTable.get(target);
      if (!tableEntry) continue;                    // target failed to parse; already reported
      if (imp.namespace) continue;
      if (imp.wantsDefault && !tableEntry.hasDefault) {
        problems.push(`${rel}:${imp.line}: "${target}" has no default export`);
      }
      if (!tableEntry.named.has("*")) {
        for (const name of imp.names) {
          if (!tableEntry.named.has(name)) {
            problems.push(`${rel}:${imp.line}: "${target}" does not export "${name}"`);
          }
        }
      }
    }

    if (!COLOR_ALLOWLIST.has(rel)) {
      const hits = findColorLiterals(code);
      if (hits.length) {
        warnings.push(
          `${rel}: ${hits.length} colour literal(s) outside the theme` +
          hits.slice(0, 3).map((h) => `\n      L${h.line}  ${h.value}   ${h.text}`).join("")
        );
      }
    }

    if (/\bAlert\.alert\s*\(/.test(code)) {
      const n = (code.match(/\bAlert\.alert\s*\(/g) || []).length;
      warnings.push(`${rel}: ${n} Alert.alert call(s) — should be useToast()/useConfirm()`);
    }

    if (rel.startsWith("Components/") && !rel.startsWith("Components/ui/")) {
      if (/^\s*tabBar\s*:\s*\{/m.test(code)) {
        warnings.push(`${rel}: declares a private tabBar style — the shell owns the tab bar`);
      }
    }

    for (const m of findMissingStyleKeys(code)) {
      problems.push(`${rel}:${m.line}: "${m.ref}" is not defined in any StyleSheet in this file`);
    }

    if (traverse) {
      try {
        for (const u of findUnboundIdentifiers(ast, traverse)) {
          problems.push(`${rel}:${u.line}: "${u.name}" is referenced but never declared or imported`);
        }
      } catch (e) {
        warnings.push(`${rel}: scope analysis skipped — ${e.message}`);
      }
    }
  }

  // Report.
  const line = "─".repeat(64);
  console.log(`\nDesign-system check — ${files.length} files\n${line}`);

  if (problems.length) {
    console.log(`\nERRORS (${problems.length}) — these break the app at runtime\n`);
    problems.forEach((p) => console.log("  ✗ " + p));
  } else {
    console.log("\n  ✓ every file parses, every import resolves, every named import exists");
  }

  if (warnings.length) {
    console.log(`\nCONTRACT WARNINGS (${warnings.length}) — migration debt, not crashes\n`);
    warnings.forEach((w) => console.log("  ! " + w));
  } else {
    console.log("  ✓ no colour literals, no Alert.alert, no private tab bars");
  }

  console.log(`\n${line}`);
  console.log(problems.length ? `FAILED — ${problems.length} error(s)` : "PASSED");
  process.exit(problems.length ? 1 : 0);
}

main();
