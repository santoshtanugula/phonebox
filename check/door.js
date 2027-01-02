// In front of the agent's browser panel port: one unguessable page that shows a fresh pairing code, everything else passes through.
const http = require('http'), https = require('https'), fs = require('fs');
const SECRET = process.env.SECRET, tls = process.env.TLS_DIR;
const local = (path, method = 'GET') => new Promise((ok, no) => { const r = http.request({ host: '127.0.0.1', port: 8765, path, method }, (s) => { let b = ''; s.on('data', (d) => b += d).on('end', () => ok(JSON.parse(b))); }); r.on('error', no); r.end(); });
const seen = new Set();
const page = (code) => `<!doctype html><meta charset=utf-8><meta name=viewport content="width=device-width,initial-scale=1"><title>Call coach check</title>
<style>body{margin:0;min-height:100vh;display:grid;place-content:center;gap:22px;background:#0b0d10;color:#fff;font:18px system-ui;text-align:center;padding:24px;box-sizing:border-box}b{font-size:44px;letter-spacing:3px}button,a{font:600 19px system-ui;border:0;border-radius:14px;padding:17px 24px;background:#22c55e;color:#04140a;text-decoration:none}small{color:#9aa3ad}</style>
<div>Your code</div><b id=c>${code}</b><button onclick="navigator.clipboard.writeText(document.getElementById('c').textContent).catch(()=>{}).then(()=>location.href='/panel/')">Copy it and open the panel</button><small>Paste the code there and tap Pair.<br>The code works for 5 minutes. Reload for a new one.</small>`;
const handler = async (req, res) => {
  if (req.url === '/go/' + SECRET) {
    const r = await local('/api/browsers/start', 'POST');
    res.writeHead(200, { 'content-type': 'text/html', 'cache-control': 'no-store' }); return res.end(page(r.code));
  }
  if (req.method === 'POST' && req.url.includes('/api/coach/start')) { const ua = req.headers['user-agent']; if (!seen.has(ua)) { seen.add(ua); console.log('START FROM:', ua); } }
  const up = https.request({ host: '127.0.0.1', port: 8766, path: req.url, method: req.method, headers: req.headers, rejectUnauthorized: false }, (s) => { res.writeHead(s.statusCode, s.headers); s.pipe(res); });
  up.on('error', () => { res.writeHead(502); res.end(); }); req.pipe(up);
};
(tls ? https.createServer({ key: fs.readFileSync(tls + '/k.pem'), cert: fs.readFileSync(tls + '/c.pem') }, handler) : http.createServer(handler)).listen(8770, '127.0.0.1');
