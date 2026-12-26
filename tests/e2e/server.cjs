const { execFileSync, spawn } = require('node:child_process');
const { once } = require('node:events');
const { resolve } = require('node:path');
const { createInterface } = require('node:readline');

const projectDirectory = resolve(__dirname, '../../src/SprintScore');
let serverAssembly;
function getServerAssembly() {
    return execFileSync('dotnet', ['msbuild', '-nologo', '-p:Configuration=Release', '-getProperty:TargetPath'],
        { cwd: projectDirectory, encoding: 'utf8', windowsHide: true }).trim();
}

// Each test owns its in-memory round and a port assigned by Kestrel.
async function startServer(t) {
    if (process.env.SPRINTSCORE_IMAGE) {
        // Each voting scenario needs its own in-memory state.
        const docker = (...args) => execFileSync('docker', args, { encoding: 'utf8' }).trim();
        const id = docker('run', '-d', '-p', '127.0.0.1::8080', process.env.SPRINTSCORE_IMAGE);
        t.after(() => docker('rm', '-f', id));
        const url = 'http://' + docker('port', id, '8080/tcp');
        const deadline = Date.now() + 20000;
        while (Date.now() < deadline) {
            try {
                if ((await fetch(url + '/healthz', { signal: AbortSignal.timeout(1500) })).ok) return url;
            } catch { /* Kestrel is starting. */ }
            await new Promise(resolve => setTimeout(resolve, 200));
        }
        throw new Error('Container did not become ready');
    }
    serverAssembly ??= getServerAssembly();
    const server = spawn('dotnet', [serverAssembly, '--urls', 'http://127.0.0.1:0'],
        { cwd: projectDirectory, windowsHide: true, stdio: ['ignore', 'pipe', 'inherit'] });
    const closed = once(server, 'close');
    t.after(async () => { server.kill(); await closed; });
    const lines = createInterface({ input: server.stdout });
    const timer = setTimeout(() => server.kill(), 20000);
    try {
        for await (const line of lines) {
            const match = line.match(/Now listening on: (http:\/\/127\.0\.0\.1:\d+)/);
            if (match) return match[1];
        }
        throw new Error('Kestrel exited before reporting its listening address');
    } finally {
        clearTimeout(timer);
        lines.close();
        server.stdout.resume();
    }
}

module.exports = { startServer };
