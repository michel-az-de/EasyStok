import { spawn } from 'node:child_process';

// Alvo SSH: entrada do ~/.ssh/config da pessoa que usa a chave RESTRITA ao gate.sh (usuario baba-mcp).
// Nunca o alias de deploy "hostinger". Ver README.
export const ALVO = process.env.BABA_SSH_TARGET || 'baba-mcp';

const NEGADOS = new Set(['hostinger']);

/** Monta o argv do ssh. Exportado para teste. */
export function argvSsh(comando, alvo = ALVO) {
  if (NEGADOS.has(alvo)) throw new Error('BABA_SSH_TARGET nao pode ser a chave de deploy (hostinger).');
  if (!/^[A-Za-z0-9._@][A-Za-z0-9._@-]*$/.test(alvo)) throw new Error('BABA_SSH_TARGET invalido.');
  if (!/^[a-z_]+(?: [A-Za-z0-9-]+)*$/.test(comando)) throw new Error('comando remoto invalido.');
  return ['-o', 'BatchMode=yes', '-o', 'ConnectTimeout=10', '-T', alvo, comando];
}

/** `ssh` e `argv` existem para teste (#3444): o padrao e sempre argvSsh(comando). */
export function executarRemoto(comando, { timeoutMs = 30_000, ssh = 'ssh', stdin = null, argv = argvSsh(comando), maxSaida = 4_000_000 } = {}) {
  return new Promise((resolve, reject) => {
    const p = spawn(ssh, argv, { stdio: [stdin == null ? 'ignore' : 'pipe', 'pipe', 'pipe'], windowsHide: true });
    // ssh que sai antes de ler (chave recusada, host fora) da EPIPE no stdin; o 'close' ja rejeita com o codigo (#3078)
    if (stdin != null) { p.stdin.on('error', () => {}); p.stdin.end(stdin); }
    let out = '', err = '', cortado = false;
    const t = setTimeout(() => { p.kill(); reject(new Error(`timeout de ${timeoutMs} ms`)); }, timeoutMs);
    // decodifica na fronteira certa: caractere UTF-8 dividido entre pedacos nao vira lixo (#3444)
    p.stdout.setEncoding('utf8'); p.stderr.setEncoding('utf8');
    // passou do teto: guarda so o fim (o mais recente em log), sem matar o ssh (#3444)
    p.stdout.on('data', d => { out += d; if (out.length > maxSaida) { out = out.slice(-maxSaida); cortado = true; } });
    p.stderr.on('data', d => { if (err.length < 10_000) err += d; });
    p.on('error', e => { clearTimeout(t); reject(e); });
    p.on('close', code => {
      clearTimeout(t);
      // cortado: descarta a 1a linha parcial, senao um valor sem a chave escapa da redacao (review #3445)
      code === 0 ? resolve(cortado ? `[SAIDA-CORTADA]\n${out.includes('\n') ? out.slice(out.indexOf('\n') + 1) : ''}` : out) : reject(new Error(`ssh saiu com ${code}: ${err.trim().slice(0, 300)}`));
    });
  });
}
