#!/usr/bin/env node
/**
 * Bumps the semantic version in Mobile/package.json and Mobile/app.config.js
 * (both `version` and `runtimeVersion`).
 *
 * Usage:
 *   node scripts/bump-version.js patch   # 1.0.0 -> 1.0.1
 *   node scripts/bump-version.js minor   # 1.0.0 -> 1.1.0
 *   node scripts/bump-version.js major   # 1.0.0 -> 2.0.0
 *   node scripts/bump-version.js 1.2.3   # explicit version
 *
 * Prints the new version to stdout.
 */

const fs = require("fs");
const path = require("path");

const bumpArg = (process.argv[2] || "patch").trim().toLowerCase();
const mobileRoot = path.resolve(__dirname, "..");
const pkgPath = path.join(mobileRoot, "package.json");
const appConfigPath = path.join(mobileRoot, "app.config.js");

const pkg = JSON.parse(fs.readFileSync(pkgPath, "utf8"));
const currentVersion = pkg.version;

if (!/^\d+\.\d+\.\d+$/.test(currentVersion)) {
  console.error(`Invalid current version in package.json: "${currentVersion}"`);
  process.exit(1);
}

let nextVersion;
if (/^\d+\.\d+\.\d+$/.test(bumpArg)) {
  nextVersion = bumpArg;
} else {
  const [major, minor, patch] = currentVersion.split(".").map(Number);
  switch (bumpArg) {
    case "major":
      nextVersion = `${major + 1}.0.0`;
      break;
    case "minor":
      if (minor < 9) {
        nextVersion = `${major}.${minor + 1}.0`;
      } else {
        nextVersion = `${major + 1}.0.0`;
      }
      break;
    case "patch":
      if (patch < 9) {
        nextVersion = `${major}.${minor}.${patch + 1}`;
      } else if (minor < 9) {
        nextVersion = `${major}.${minor + 1}.0`;
      } else {
        nextVersion = `${major + 1}.0.0`;
      }
      break;
    default:
      console.error(`Unsupported bump type "${bumpArg}". Use patch, minor, major, or X.Y.Z.`);
      process.exit(1);
  }
}

// 1. Update Mobile/package.json
pkg.version = nextVersion;
fs.writeFileSync(pkgPath, JSON.stringify(pkg, null, 2) + "\n", "utf8");

// 2. Update Mobile/app.config.js (`version` and `runtimeVersion`)
let appConfig = fs.readFileSync(appConfigPath, "utf8");
const versionRegex = /(version:\s*["'])\d+\.\d+\.\d+(["'])/;
const runtimeRegex = /(runtimeVersion:\s*["'])\d+\.\d+\.\d+(["'])/;

if (!versionRegex.test(appConfig)) {
  console.error("Could not find `version` field in app.config.js");
  process.exit(1);
}

appConfig = appConfig.replace(versionRegex, `$1${nextVersion}$2`);
if (runtimeRegex.test(appConfig)) {
  appConfig = appConfig.replace(runtimeRegex, `$1${nextVersion}$2`);
}

fs.writeFileSync(appConfigPath, appConfig, "utf8");

// Print only the new version so CI scripts can capture it cleanly
process.stdout.write(nextVersion + "\n");
