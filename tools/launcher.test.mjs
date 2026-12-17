import assert from 'node:assert/strict';
import { spawn, spawnSync } from 'node:child_process';
import { once } from 'node:events';
import { mkdtemp, rm } from 'node:fs/promises';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { createInterface } from 'node:readline';
import { test } from 'node:test';

async function freePort() {
  const listener = createServer().listen(0, '127.0.0.1');
  await once(listener, 'listening');
  const port = listener.address().port;
  await new Promise((done) => listener.close(done));
  return String(port);
}

if (process.platform === 'win32') {
  test('Launcher_ShouldReuseOnlyTheMatchingInstance_WhenTheSourceHostIsRunning', async (t) => {
    const directory = await mkdtemp(join(tmpdir(), 'Studio Flow reopen '));
    t.after(() => rm(directory, { recursive: true, force: true }));
    const port = await freePort();
    const url = 'http://127.0.0.1:' + port + '/';
    const env = {
      ...process.env,
      STUDIOFLOW_DATA: join(directory, 'data'),
      STUDIOFLOW_PORT: port,
      Logging__LogLevel__Default: 'Warning',
    };
    const dll = 'src/StudioFlow.Web/bin/Release/net11.0/StudioFlow.Web.dll';
    const options = { env, windowsHide: true, encoding: 'utf8', timeout: 30000 };
    const host = spawn('dotnet', [dll, '--from-source', '--background'], {
      env,
      windowsHide: true,
      stdio: ['ignore', 'pipe', 'inherit'],
      signal: AbortSignal.timeout(60000),
    });
    const closed = once(host, 'close');
    try {
      const output = createInterface({ input: host.stdout });
      let ready = false;
      for await (const line of output) {
        if (line.startsWith('Studio Flow ready') && line.endsWith(url)) {
          ready = true;
          break;
        }
      }
      assert(ready, 'Build the Release solution and check the source host startup error.');

      const reopen = spawnSync(
        process.env.ComSpec,
        ['/d', '/s', '/c', '""Start Studio Flow.cmd" --background"'],
        {
          ...options,
          windowsVerbatimArguments: true,
          input: 'N',
        },
      );
      const different = spawnSync('dotnet', [dll, '--reopen-source', '--background'], {
        ...options,
        env: { ...env, STUDIOFLOW_DATA: join(directory, 'other') },
      });

      assert.deepEqual(
        {
          same: reopen.status,
          reused: reopen.stdout.includes('Studio Flow already open') && reopen.stdout.includes(url),
          other: different.status,
        },
        { same: 0, reused: true, other: 3 },
        reopen.error?.message || reopen.stderr || different.stderr,
      );
    } finally {
      if (host.exitCode === null) host.kill();
      await closed;
    }
  });
}
