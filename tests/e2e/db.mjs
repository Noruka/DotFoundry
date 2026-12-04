// Shared psql access for the walkthroughs. psql runs without a shell, so the statement is passed as one argument and
// needs no quoting or escaping, whatever quotes, dollars or backslashes it contains.
import { execFileSync } from 'node:child_process';

export const environmentDb = process.env.DOTFOUNDRY_E2E_DB ?? 'dotfoundry_env_default_production';
export const platformDb = 'dotfoundry';

/** Runs SQL against a database (the default environment's by default) and returns its unaligned output, trimmed. */
export function psql(sql, db = environmentDb) {
  return execFileSync('psql', ['-h', process.env.PGHOST ?? 'localhost', '-U', 'postgres', '-d', db,
    '-v', 'ON_ERROR_STOP=1', '-qAt', '-c', sql], {
    encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'], env: { ...process.env, PGPASSWORD: process.env.PGPASSWORD ?? 'postgres' },
  }).trim();
}
