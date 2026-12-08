// Serves the built Angular app, with unknown paths falling through to
// index.html so the router owns the URL.
//
// A browser password prompt sat in front of this through UAT. UAT is over and
// the prompt is gone; the application's own sign-in is what guards the site
// now, and the API refuses an unauthenticated call whatever the browser did.
// Zero dependencies: Node built-ins only.
const http = require('http');
const fs = require('fs');
const path = require('path');

const PORT = process.env.PORT || 10000;
const ROOT = path.join(__dirname, 'dist', 'procreate-ui', 'browser');

const MIME = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript',
  '.mjs': 'text/javascript',
  '.css': 'text/css',
  '.json': 'application/json',
  '.ico': 'image/x-icon',
  '.png': 'image/png',
  '.jpg': 'image/jpeg',
  '.jpeg': 'image/jpeg',
  '.gif': 'image/gif',
  '.svg': 'image/svg+xml',
  '.webp': 'image/webp',
  '.woff': 'font/woff',
  '.woff2': 'font/woff2',
  '.ttf': 'font/ttf',
  '.map': 'application/json',
  '.txt': 'text/plain; charset=utf-8',
  '.webmanifest': 'application/manifest+json',
};

function sendFile(res, filePath, status = 200) {
  fs.readFile(filePath, (err, data) => {
    if (err) {
      res.writeHead(404);
      res.end('Not found');
      return;
    }
    const ext = path.extname(filePath).toLowerCase();
    res.writeHead(status, { 'Content-Type': MIME[ext] || 'application/octet-stream' });
    res.end(data);
  });
}

const indexHtml = path.join(ROOT, 'index.html');

const server = http.createServer((req, res) => {
  const urlPath = decodeURIComponent((req.url || '/').split('?')[0]);
  let filePath = path.normalize(path.join(ROOT, urlPath));

  // Never serve outside the build directory.
  if (!filePath.startsWith(ROOT)) {
    res.writeHead(403);
    res.end('Forbidden');
    return;
  }

  fs.stat(filePath, (err, stat) => {
    if (!err && stat.isDirectory()) filePath = path.join(filePath, 'index.html');

    fs.access(filePath, fs.constants.R_OK, (missing) => {
      // Unknown path with no file extension → SPA route, serve index.html.
      if (missing) {
        sendFile(res, indexHtml);
        return;
      }
      sendFile(res, filePath);
    });
  });
});

server.listen(PORT, () => {
  console.log(`Pro-Create UI on :${PORT}`);
});
