// Una galería NuGet v3 mínima para los recorridos (03/12/2026): sirve los .nupkg de una carpeta con índice de servicios,
// búsqueda, registro (con las dependencias de cada nuspec) y descarga. Con FEED_PASSWORD pide autenticación básica, como
// un feed privado de Azure DevOps con un token.
//   node fake-feed.mjs <carpeta> [puerto]        FEED_PASSWORD=secreto node fake-feed.mjs pkgs 8098
import { execFileSync } from 'node:child_process';
import { createServer } from 'node:http';
import { readFileSync, readdirSync } from 'node:fs';
import { join, resolve } from 'node:path';

const folder = resolve(process.argv[2] ?? '.');
const port = Number(process.argv[3] ?? 8098);
const password = process.env.FEED_PASSWORD;
const base = `http://localhost:${port}`;

// Lee la carpeta en cada petición: publicar una versión nueva es copiar su .nupkg.
function packages() {
  return readdirSync(folder).filter(f => f.endsWith('.nupkg')).map(file => {
    const nuspec = execFileSync('unzip', ['-p', join(folder, file), '*.nuspec'], { encoding: 'utf8' });
    const tag = (name) => nuspec.match(new RegExp(`<${name}>([^<]*)</${name}>`))?.[1];
    const groups = [...nuspec.matchAll(/<group targetFramework="([^"]*)"\s*(?:\/>|>([\s\S]*?)<\/group>)/g)].map(g => ({
      targetFramework: g[1],
      dependencies: [...(g[2] ?? '').matchAll(/<dependency id="([^"]*)" version="([^"]*)"/g)].map(d => ({ id: d[1], range: /^[\[(]/.test(d[2]) ? d[2] : `[${d[2]}, )` })),
    }));
    return { file, id: tag('id'), version: tag('version'), description: tag('description'), authors: tag('authors'), tags: tag('tags') ?? '', groups };
  });
}

const json = (res, value) => { res.writeHead(200, { 'content-type': 'application/json' }); res.end(JSON.stringify(value)); };

createServer((req, res) => {
  const url = new URL(req.url, base);
  if (password) {
    const given = Buffer.from((req.headers.authorization ?? '').replace(/^Basic /, ''), 'base64').toString().split(':').slice(1).join(':');
    if (given !== password) { res.writeHead(401, { 'www-authenticate': 'Basic realm="feed"' }); return res.end(); }
  }
  const all = packages();
  if (url.pathname === '/v3/index.json')
    return json(res, { version: '3.0.0', resources: [
      { '@id': `${base}/query`, '@type': 'SearchQueryService' },
      { '@id': `${base}/registration/`, '@type': 'RegistrationsBaseUrl/3.6.0' },
      { '@id': `${base}/flat/`, '@type': 'PackageBaseAddress/3.0.0' },
    ] });
  if (url.pathname === '/query') {
    const q = (url.searchParams.get('q') ?? '').toLowerCase();
    const ids = [...new Set(all.filter(p => !q || (q.startsWith('tags:') ? p.tags.split(/\s+/).includes(q.slice(5)) : p.id.toLowerCase().includes(q))).map(p => p.id))];
    return json(res, { totalHits: ids.length, data: ids.map(id => { const p = all.filter(x => x.id === id).pop(); return { id, version: p.version, title: id, description: p.description, authors: [p.authors], totalDownloads: 0, tags: p.tags.split(/\s+/) }; }) });
  }
  const registration = url.pathname.match(/^\/registration\/([^/]+)\/index\.json$/);
  if (registration) {
    const versions = all.filter(p => p.id.toLowerCase() === registration[1]);
    if (!versions.length) { res.writeHead(404); return res.end(); }
    return json(res, { items: [{ items: versions.map(p => ({ catalogEntry: { id: p.id, version: p.version, listed: true, published: new Date().toISOString(), description: p.description, authors: p.authors, dependencyGroups: p.groups } })) }] });
  }
  const flat = url.pathname.match(/^\/flat\/([^/]+)\/([^/]+)\/[^/]+\.nupkg$/);
  const found = flat && all.find(p => p.id.toLowerCase() === flat[1] && p.version.toLowerCase() === flat[2]);
  if (found) { res.writeHead(200, { 'content-type': 'application/octet-stream' }); return res.end(readFileSync(join(folder, found.file))); }
  res.writeHead(404); res.end();
}).listen(port, () => console.log(`fake NuGet feed on ${base}/v3/index.json (${folder})`));
