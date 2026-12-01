// #3545: regras puras do formulário do desconto de primeiro pedido, sem navegador. O percentual é validado
// pelo TEXTO digitado (só dígitos, até 2 casas), a data não pode ter passado e o corpo sai exato.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})
const { corpoDesconto, erroDoFormularioDesconto, formularioDoDesconto } = await import('../src/dominio/entregasApi.js')

const HOJE = '2026-11-30'
const FUTURA = '2026-12-20'
const MENSAGEM_NUMERO = 'Use um número como 10 ou 7,5, com no máximo 2 casas.'
const erro = (percentual, ate = '') => erroDoFormularioDesconto({ percentual, ate }, HOJE)

// Formulário a partir do que a API devolveu.
assert.deepEqual(formularioDoDesconto(null), { percentual: '', ate: '' })
assert.deepEqual(formularioDoDesconto({ percentual: 7.5, ate: '2026-12-20T00:00:00' }), { percentual: '7,5', ate: FUTURA })

// Desligar: vazio ou 0, com ou sem data.
assert.equal(erro(''), null)
assert.equal(erro('   '), null)
assert.equal(erro('0'), null)
assert.deepEqual(corpoDesconto({ percentual: '', ate: '' }), { descontoPrimeiroPedidoPercentual: 0, descontoPrimeiroPedidoAte: null })
assert.deepEqual(corpoDesconto({ percentual: '0', ate: FUTURA }), { descontoPrimeiroPedidoPercentual: 0, descontoPrimeiroPedidoAte: null })

// Válidos.
assert.equal(erro('10', FUTURA), null)
assert.equal(erro('7,5', FUTURA), null)
assert.equal(erro('7.50', HOJE), null)
assert.equal(erro('100', FUTURA), null)
assert.deepEqual(corpoDesconto({ percentual: '10', ate: FUTURA }), { descontoPrimeiroPedidoPercentual: 10, descontoPrimeiroPedidoAte: FUTURA })
assert.deepEqual(corpoDesconto({ percentual: ' 7,5 ', ate: FUTURA }), { descontoPrimeiroPedidoPercentual: 7.5, descontoPrimeiroPedidoAte: FUTURA })

// Ligado exige data.
assert.equal(erro('10'), 'Informe até que data vale o desconto.')

// Texto que o Number aceitaria por engano.
for (const texto of ['0,001', '1.000', '0x10', '1,2,3', '1e1', '-5', '10%', ',5']) {
  assert.equal(erro(texto, FUTURA), MENSAGEM_NUMERO, `"${texto}" deve ser recusado como número`)
}

// Faixa.
assert.equal(erro('101', FUTURA), 'O percentual deve ficar entre 0 e 100.')

// Data que já passou.
assert.equal(erro('10', '2026-11-29'), 'Essa data já passou.')

console.log('OK: desconto do formulário (vazio, 0, 10, 7,5, 0,001, 1.000, 0x10, 1,2,3, 101, data passada e corpo exato).')
