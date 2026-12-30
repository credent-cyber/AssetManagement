#!/usr/bin/env node
/**
 * Serves the generated design preview over HTTP.
 *
 * The preview has to be a real http:// origin rather than a file:// path for the browser tooling to
 * drive and screenshot it. Deliberately dependency-free — this project's node_modules is a partial
 * install, so anything that needed fetching would not run.
 */

const http = require("http");
const fs = require("fs");
const path = require("path");

const DIR = path.resolve(__dirname, "..", "scratch");
const PORT = Number(process.env.PREVIEW_PORT) || 4173;

const TYPES = {
  ".html": "text/html; charset=utf-8",
  ".json": "application/json; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".js": "text/javascript; charset=utf-8",
  ".svg": "image/svg+xml",
  ".png": "image/png",
};

http
  .createServer((req, res) => {
    const url = decodeURIComponent((req.url || "/").split("?")[0]);
    const rel = url === "/" ? "preview.html" : url.replace(/^\/+/, "");
    const file = path.join(DIR, rel);

    // Never serve outside the scratch directory.
    if (!file.startsWith(DIR)) {
      res.writeHead(403).end("forbidden");
      return;
    }
    fs.readFile(file, (err, buf) => {
      if (err) {
        res.writeHead(404, { "content-type": "text/plain" }).end("not found");
        return;
      }
      res.writeHead(200, {
        "content-type": TYPES[path.extname(file)] || "application/octet-stream",
        "cache-control": "no-store",
      });
      res.end(buf);
    });
  })
  .listen(PORT, () => {
    console.log(`preview server on http://localhost:${PORT}`);
  });
