#!/usr/bin/env node
// Strip secrets and dev-only settings out of the appsettings.json that ships inside a release.
//
//   node scripts/sanitize-appsettings.js <path-to-published-appsettings.json>
//
// Everything blanked here is supplied at runtime from /etc/credent/credenthr.env. Program.cs
// re-asserts the environment configuration provider last, so an env value always beats the file —
// blanking is therefore safe, and it keeps credentials out of the release directory and out of
// every backup that copies it.
//
// Blank rather than delete: the shape of the file stays recognisable to anyone reading it on the
// server, so a missing value looks deliberate instead of looking like a merge accident.
//
// Used by both azure-pipelines.yml and any manual publish. Keep it the only implementation — a
// second copy is how one of them quietly stops stripping something.
'use strict';

const fs = require('fs');

const path = process.argv[2];
if (!path) {
  console.error('usage: node scripts/sanitize-appsettings.js <appsettings.json>');
  process.exit(2);
}

const config = JSON.parse(fs.readFileSync(path, 'utf8'));

// --- credentials, all supplied by the systemd EnvironmentFile in production -------------------
const blanked = [];
function blank(container, key, label) {
  if (container && typeof container === 'object' && key in container && container[key] !== '') {
    container[key] = '';
    blanked.push(label);
  }
}

blank(config.ConnectionStrings, 'MySqlConnection', 'ConnectionStrings:MySqlConnection');
blank(config.ConnectionStrings, 'MySqlAuthDbConnection', 'ConnectionStrings:MySqlAuthDbConnection');
blank(config.ExternalApi && config.ExternalApi.Jwt, 'Key', 'ExternalApi:Jwt:Key');
blank(config.ExternalApi, 'DefaultApiKey', 'ExternalApi:DefaultApiKey');
blank(config.AzureAD, 'ClientSecret', 'AzureAD:ClientSecret');
blank(config.MailSettings, 'Password', 'MailSettings:Password');
blank(config.Authentication && config.Authentication.Microsoft, 'ClientSecret',
  'Authentication:Microsoft:ClientSecret');

// --- database provider ------------------------------------------------------------------------
// Production is MySQL. Also set in the env file; stated here too so a release can never fall back
// to a SQLite file inside a release directory that the systemd sandbox mounts read-only.
config.UseSqlLite = false;

// The SQLite connection strings are unreachable with UseSqlLite=false, but leaving
// "Data Source=./Data/Asset-db.db" in a deployed file invites someone to flip the flag during an
// incident and quietly bring up an empty database.
delete config.SqlLiteAuthConnectionString;
delete config.SqlLiteAssetConnectionString;

fs.writeFileSync(path, JSON.stringify(config, null, 2) + '\n');

console.log(`sanitised ${path}`);
console.log(`  blanked: ${blanked.length ? blanked.join(', ') : '(nothing was set)'}`);
console.log('  UseSqlLite=false, SqlLite* connection strings removed');
