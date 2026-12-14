/* eslint-disable no-console */
// Prova da #3767 (F12b, lote 3): primeiroNome e soDigitos numa copia so.
//
//   node ferramentas/prova-3767-lote3.mjs

import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'
import assert from 'node:assert/strict'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})

let passou = 0
const falhas = []
const confere = async (descricao, fn) => {
  try {
    await fn()
    passou += 1
    console.log('ok    ' + descricao)
  } catch (erro) {
    falhas.push(descricao)
    console.log(`FALHA ${descricao}\n      ${String(erro.message).split('\n').filter(Boolean).slice(0, 3).join(' ')}`)
  }
}
const fonte = (caminho) => readFileSync(new URL(`../src/${caminho}`, import.meta.url), 'utf8')

const ENTRADAS = [' Ana Silva', 'Ana  Silva', '  Ana', 'Ana', '', '   ', null, undefined]
await confere('morto-front-6: primeiroNome ignora espaco a esquerda e duplo e aceita nulo', async () => {
  const { primeiroNome } = await import('../src/dominio/mensagem.js')
  assert.deepEqual(ENTRADAS.map(primeiroNome), ['Ana', 'Ana', 'Ana', 'Ana', '', '', '', ''])
})
await confere('morto-front-6: simulacoes, captura e aviso mantem o seu texto de reserva', async () => {
  const { primeiroNome } = await import('../src/dominio/simulacoes.js')
  assert.deepEqual([' Ana Silva', '', null].map(primeiroNome), ['Ana', 'você', 'você'])
  assert.ok(!/const primeiro = .*split/.test(fonte('dominio/captura.js')) && !/const primeiro = .*split/.test(fonte('dominio/aviso.js')))
  for (const arq of ['dominio/usuarios.js', 'dominio/recompra.js']) assert.ok(!/const primeiroNome = /.test(fonte(arq)), arq)
})
await confere('morto-front-6: soDigitos vive em formato.js e as 4 copias iguais sairam', async () => {
  const { soDigitos } = await import('../src/dominio/formato.js')
  assert.deepEqual(['(11) 9 8888-7777', null, 'abc', 12].map(soDigitos), ['11988887777', '', '', '12'])
  for (const arq of ['cadastroDoLead', 'entregasApi', 'fichaCliente', 'validacaoDoCadastro']) {
    assert.ok(!/const digitos = /.test(fonte(`dominio/${arq}.js`)), arq)
  }
})

console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
