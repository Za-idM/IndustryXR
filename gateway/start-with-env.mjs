// Thin launcher: loads gateway\.env into process.env (without overriding real env), then starts the gateway.
// Keeps server.js itself dependency-free and unmodified; the key never leaves this process.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createRequire } from 'node:module';

import { DEFAULT_AGNES_MODEL } from './coach.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const envPath = path.join(here, '.env');
if (fs.existsSync(envPath)) {
  for (const line of fs.readFileSync(envPath, 'utf8').split(/\r?\n/)) {
    const t = line.trim();
    if (!t || t.startsWith('#')) continue;
    const eq = t.indexOf('=');
    if (eq < 1) continue;
    const k = t.slice(0, eq).trim();
    let v = t.slice(eq + 1).trim();
    if ((v.startsWith('"') && v.endsWith('"')) || (v.startsWith("'") && v.endsWith("'"))) v = v.slice(1, -1);
    if (process.env[k] === undefined) process.env[k] = v;
  }
}

// server.js only listens when it is the main module; require it and start explicitly.
const require = createRequire(import.meta.url);
const { makeGatewayServer } = require('./server.js');
const port = Number(process.env.PORT || 8787);
const srv = makeGatewayServer();
srv.listen(port, () => {
  console.log('IndustryXR gateway (env-loaded) listening on http://localhost:' + port);
  console.log('  Agnes: ' + (process.env.AGNES_API_KEY ? 'configured (' + (process.env.AGNES_MODEL || DEFAULT_AGNES_MODEL) + ')' : 'not configured'));
});

