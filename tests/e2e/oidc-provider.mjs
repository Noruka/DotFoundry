// Proveedor OpenID Connect falso para probar el modo de identidad Oidc (26/11/2026) sin Entra, Google ni Keycloak.
// Publica su configuración, sus claves (JWKS), una pantalla de autorización con un botón por persona, el canje del código
// (con PKCE S256 y secreto), y la salida. El id_token va firmado con RS256 con una clave que se guarda en la carpeta temporal.
// Uso suelto: node oidc-provider.mjs (puerto OIDC_PORT, 5599). oidc.mjs lo arranca solo.
import http from 'node:http';
import crypto from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

export const people = {
  admin: { sub: 'fake-admin', email: 'admin@dotfoundry.local', email_verified: true, name: 'Ada Admin' },
  stranger: { sub: 'fake-stranger', email: 'stranger@example.com', email_verified: true, name: 'Sam Stranger' },
  impostor: { sub: 'fake-impostor', email: 'admin@dotfoundry.local', email_verified: true, name: 'Ivy Impostor' },
};

export function startProvider({ port = Number(process.env.OIDC_PORT ?? 5599), clientId = 'dotfoundry-web', clientSecret = 'fake-secret' } = {}) {
  const issuer = `http://localhost:${port}`;
  // La clave se guarda entre ejecuciones: el host guarda en caché el JWKS y una clave nueva no se validaría hasta que lo renueve.
  const keyFile = path.join(os.tmpdir(), 'dotfoundry-fake-oidc-key.pem');
  if (!fs.existsSync(keyFile))
    fs.writeFileSync(keyFile, crypto.generateKeyPairSync('rsa', { modulusLength: 2048 }).privateKey.export({ type: 'pkcs8', format: 'pem' }));
  const privateKey = crypto.createPrivateKey(fs.readFileSync(keyFile));
  const publicKey = crypto.createPublicKey(privateKey);
  const kid = crypto.createHash('sha256').update(publicKey.export({ type: 'spki', format: 'der' })).digest('base64url').slice(0, 16);
  const jwk = { ...publicKey.export({ format: 'jwk' }), kid, use: 'sig', alg: 'RS256' };
  const codes = new Map();
  const log = [];
  const b64 = (v) => Buffer.from(typeof v === 'string' ? v : JSON.stringify(v)).toString('base64url');
  const sign = (claims) => {
    const body = `${b64({ alg: 'RS256', typ: 'JWT', kid })}.${b64(claims)}`;
    return `${body}.${crypto.sign('RSA-SHA256', Buffer.from(body), privateKey).toString('base64url')}`;
  };
  const html = (res, body) => { res.writeHead(200, { 'content-type': 'text/html; charset=utf-8' }); res.end(`<!doctype html><html><body>${body}</body></html>`); };
  const json = (res, status, body) => { res.writeHead(status, { 'content-type': 'application/json' }); res.end(JSON.stringify(body)); };
  const escape = (s) => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  const readBody = (req) => new Promise(resolve => { let data = ''; req.on('data', c => data += c); req.on('end', () => resolve(new URLSearchParams(data))); });

  const server = http.createServer(async (req, res) => {
    const url = new URL(req.url, issuer);
    log.push(`${req.method} ${url.pathname}`);
    if (url.pathname === '/.well-known/openid-configuration') {
      return json(res, 200, {
        issuer, authorization_endpoint: `${issuer}/authorize`, token_endpoint: `${issuer}/token`, jwks_uri: `${issuer}/jwks`,
        end_session_endpoint: `${issuer}/logout`, response_types_supported: ['code'], subject_types_supported: ['public'],
        id_token_signing_alg_values_supported: ['RS256'], code_challenge_methods_supported: ['S256'], scopes_supported: ['openid', 'profile', 'email'],
      });
    }
    if (url.pathname === '/jwks') return json(res, 200, { keys: [jwk] });
    if (url.pathname === '/authorize') {
      const q = url.searchParams;
      if (q.get('client_id') !== clientId || q.get('response_type') !== 'code' || q.get('code_challenge_method') !== 'S256')
        return json(res, 400, { error: 'invalid_request' });
      const buttons = Object.keys(people).map(name => `<p><a href="/choose?person=${name}&${escape(q.toString())}">Continue as ${name}</a></p>`).join('');
      return html(res, `<h1>Fake provider</h1>${buttons}`);
    }
    if (url.pathname === '/choose') {
      const q = url.searchParams;
      const code = crypto.randomUUID();
      codes.set(code, { person: people[q.get('person')], nonce: q.get('nonce'), challenge: q.get('code_challenge'), redirect: q.get('redirect_uri') });
      // El cliente de ASP.NET Core pide response_mode=form_post: el código vuelve en un formulario que se envía solo.
      const fields = { code, state: q.get('state') ?? '' };
      const inputs = Object.entries(fields).map(([k, v]) => `<input type="hidden" name="${k}" value="${escape(v)}">`).join('');
      if (q.get('response_mode') === 'form_post')
        return html(res, `<form method="post" action="${escape(q.get('redirect_uri'))}">${inputs}</form><script>document.forms[0].submit()</script>`);
      res.writeHead(302, { location: `${q.get('redirect_uri')}?${new URLSearchParams(fields)}` });
      return res.end();
    }
    if (url.pathname === '/token' && req.method === 'POST') {
      const form = await readBody(req);
      const basic = (req.headers.authorization ?? '').startsWith('Basic ') ? Buffer.from(req.headers.authorization.slice(6), 'base64').toString().split(':').map(decodeURIComponent) : [];
      const id = form.get('client_id') ?? basic[0];
      const secret = form.get('client_secret') ?? basic[1];
      if (id !== clientId || secret !== clientSecret) return json(res, 401, { error: 'invalid_client' });
      const grant = codes.get(form.get('code'));
      codes.delete(form.get('code'));
      const verifier = form.get('code_verifier') ?? '';
      if (!grant || grant.redirect !== form.get('redirect_uri') || crypto.createHash('sha256').update(verifier).digest('base64url') !== grant.challenge)
        return json(res, 400, { error: 'invalid_grant' });
      const now = Math.floor(Date.now() / 1000);
      const idToken = sign({ iss: issuer, aud: clientId, iat: now, exp: now + 300, nonce: grant.nonce, ...grant.person });
      return json(res, 200, { access_token: crypto.randomUUID(), token_type: 'Bearer', expires_in: 300, id_token: idToken });
    }
    if (url.pathname === '/logout') {
      const back = url.searchParams.get('post_logout_redirect_uri');
      res.writeHead(302, { location: back ? `${back}${url.searchParams.get('state') ? `?state=${encodeURIComponent(url.searchParams.get('state'))}` : ''}` : '/' });
      return res.end();
    }
    json(res, 404, { error: 'not_found' });
  });
  return new Promise(resolve => server.listen(port, () => resolve({ issuer, log, close: () => new Promise(r => server.close(r)) })));
}

if (import.meta.url === `file://${process.argv[1]}`) {
  const provider = await startProvider();
  console.log(`fake OIDC provider at ${provider.issuer}`);
}
