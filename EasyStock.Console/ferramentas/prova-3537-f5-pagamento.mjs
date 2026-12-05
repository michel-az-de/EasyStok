// #3537 F5: Pago agora. Cada tentativa relê o pedido antes de lançar; a baixa já feita (resposta perdida) não repete;
// a repetição usa a mesma chave de idempotência, com uma só instância do registro; falha de pagamento não gera pedido.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
    }
    return proximo(spec, contexto)
  },
})

const raiz = resolve(import.meta.dirname, '../src')
const tela = readFileSync(resolve(raiz, 'app/NovoPedidoJanela.jsx'), 'utf8')

const dominio = await import('../src/dominio/novoPedido.js')
const { criarRegistroDePagamento } = await import('../src/aplicacao/pagamentoDoPedido.js')
const avisos = await import('../src/aplicacao/novoPedidoAvisos.js')

const pedido = (extra = {}) => ({ pedidoId: 'p1', totalApi: 30, alocadoApi: 0, statusApi: 'aberto', statusDesconhecido: false, ...extra })

// 1. Pago agora nasce na entrega, com a maquininha como meio; sem ele, o meio escolhido vale.
assert.equal(dominio.meioDoPedido('pix-direto', true), 'maquininha', 'pago agora grava na maquininha')
assert.equal(dominio.meioDoPedido('pix-direto', false), 'pix-direto', 'sem pago agora o meio segue o escolhido')

// 2. Leitura que falhou não lança: a tela diz o que ficou pendente e nada é registrado.
{
  const chamadas = []
  const registrar = async () => { chamadas.push(1); return { ok: true } }
  const r = await avisos.receberAgora({ pedidoId: 'p1', lerPedido: async () => null, registrar, metodo: 'maquininha' })
  assert.equal(r.estado, 'pendente', 'sem leitura, o pagamento fica pendente')
  assert.match(r.mensagem, /Não deu para conferir/, 'a mensagem diz que não deu para conferir')
  assert.equal(chamadas.length, 0, 'sem leitura, nada é lançado')
}

// 3. Resposta perdida: a baixa já entrou, a releitura mostra saldo zero e nada é lançado de novo.
{
  const chamadas = []
  const registrar = async () => { chamadas.push(1); return { ok: true } }
  const r = await avisos.receberAgora({ pedidoId: 'p1', lerPedido: async () => pedido({ alocadoApi: 30 }), registrar, metodo: 'maquininha' })
  assert.equal(r.estado, 'pago', 'saldo zero na releitura é pago')
  assert.equal(chamadas.length, 0, 'baixa já feita não repete')
}

// 4. Pedido cancelado para: nada é lançado e a tela diz por quê.
{
  const chamadas = []
  const r = await avisos.receberAgora({ pedidoId: 'p1', lerPedido: async () => pedido({ statusApi: 'cancelado' }),
    registrar: async () => { chamadas.push(1); return { ok: true } }, metodo: 'maquininha' })
  assert.equal(r.estado, 'parado', 'cancelado para')
  assert.equal(chamadas.length, 0, 'cancelado não recebe')
}

// 5. Saldo: lança o valor do saldo, com o meio pedido, e confirma.
{
  const usados = []
  const r = await avisos.receberAgora({ pedidoId: 'p1', lerPedido: async () => pedido(),
    registrar: async (args) => { usados.push(args); return { ok: true } }, metodo: 'maquininha' })
  assert.equal(r.estado, 'pago', 'com o registro confirmado, pago')
  assert.equal(usados[0].valor, 30, 'lança o saldo do pedido')
  assert.equal(usados[0].metodo, 'maquininha', 'lança no meio do pago agora')
}

// 6. Falha sem confirmação (rede) e repetição: a segunda tentativa usa a MESMA chave, com uma só instância do registro.
{
  const chaves = []
  let vez = 0
  const registro = criarRegistroDePagamento({
    registrar: async (pedidoId, valor, metodo, chave) => {
      chaves.push(chave)
      vez += 1
      if (vez === 1) throw Object.assign(new Error('rede caiu'), { status: 0 })
      return { ok: true }
    },
  })
  const primeira = await avisos.receberAgora({ pedidoId: 'p1', lerPedido: async () => pedido(), registrar: registro, metodo: 'maquininha' })
  assert.equal(primeira.estado, 'pendente', 'falha de rede deixa pendente')
  assert.match(primeira.mensagem, /Não foi possível confirmar/, 'a falha de rede diz que não foi confirmado')
  const segunda = await avisos.receberAgora({ pedidoId: 'p1', lerPedido: async () => pedido(), registrar: registro, metodo: 'maquininha' })
  assert.equal(segunda.estado, 'pago', 'a repetição confirma')
  assert.equal(chaves.length, 2, 'duas tentativas de POST')
  assert.equal(chaves[0], chaves[1], 'a repetição usa a mesma chave de idempotência')
}

// 7. Recusa de negócio (pedido já pago) mostra a mensagem da API e fica pendente sem repetir sozinho.
{
  const registro = criarRegistroDePagamento({
    registrar: async () => { throw Object.assign(new Error('Pedido já está pago.'), { status: 409, codigo: 'pedido_ja_pago' }) },
  })
  const r = await avisos.receberAgora({ pedidoId: 'p1', lerPedido: async () => pedido(), registrar: registro, metodo: 'maquininha' })
  assert.equal(r.estado, 'pendente', 'recusa deixa pendente')
  assert.match(r.mensagem, /Pedido já está pago/, 'mostra a mensagem da API')
}

// 8. Uma só instância na tela: o registro é criado uma vez, por useRef, e repetido por ela.
assert.equal((tela.match(/criarRegistroDePagamento\(\)/g) ?? []).length, 1, 'uma só criação do registro na tela')
assert.match(tela, /pagamentoRef\s*=\s*useRef\(null\)/, 'o registro vive em useRef')

console.log('ok pagamento F5: 8 blocos (Pago agora, releitura, chave repetida, recusa)')
