/* eslint-disable no-console */
// Prova da leitura do cliente difícil (reembolso, cancelamento, reclamação, ameaça, desconto,
// pedido de falar com gente, restrição dita sem a palavra "alergia"): a conversa recebe o
// sinal certo e sobe na fila "Precisa de você" com o motivo escrito, e o cliente comum não
// vira alarme falso. Importa as MESMAS funções que o Balcão usa:
//
//   node ferramentas/prova-1613-cliente-dificil.mjs

process.env.TZ = 'America/Sao_Paulo'

import { registerHooks } from 'node:module'
import assert from 'node:assert/strict'

registerHooks({
  resolve(especificador, contexto, proximo) {
    try {
      return proximo(especificador, contexto)
    } catch (erro) {
      if (especificador.startsWith('.') && !/\.m?jsx?$/.test(especificador)) {
        return proximo(especificador + '.js', contexto)
      }
      throw erro
    }
  },
})

const { INTENCOES, classificarIntencao, sinalDoCliente } = await import('../src/dominio/sinaisDoCliente.js')
const { motivoDePrecisar } = await import('../src/dominio/atencao.js')

let passou = 0
const confere = (descricao, fn) => { fn(); passou += 1; console.log('ok  ' + descricao) }

const AGORA = new Date('2026-10-11T19:00:00-03:00').getTime()
const ha = (minutos) => new Date(AGORA - minutos * 60000).toISOString()
const cliente = (texto, minutos = 2) => ({ dir: 'in', texto, em: ha(minutos) })
const conversa = (mensagens, extra = {}) => ({
  id: 'c1', nome: 'Joana Teste', estado: 'Aberto', cliente: { tags: [] }, mensagens, ...extra,
})
const fala = (texto, extra = {}) => conversa([cliente(texto)], extra)

const analisa = (c) => ({ leitura: classificarIntencao(c), sinal: sinalDoCliente(c) })
const PAGO = { numero: '2026-0189', estado: 'pago', janela: 'j2', itens: [] }

// --- A dona precisa ver -------------------------------------------------------
const sobe = [
  ['dinheiro de volta', 'Quero meu dinheiro de volta imediatamente', 'devolucao', null],
  ['massa muito cozida', 'O ragu tava ótimo, mas a massa veio muito cozida, quase desmanchando', 'devolucao', null],
  ['faltou item', 'Faltou o molho no pedido', 'devolucao', null],
  ['chegou frio', 'Chegou gelado, que lixo', 'devolucao', null],
  ['atraso já ocorrido', 'Chegou 20h10 e a gente tinha combinado 18h30 às 19h30', 'devolucao', null],
  ['cancelar', 'Cancela meu pedido, demorou demais', 'pede-a-dona', 'Quer cancelar ou mudar o pedido'],
  ['trocar endereço', 'Troca o endereço de entrega, vai ser na casa da minha mãe', 'pede-a-dona', 'Quer cancelar ou mudar o pedido'],
  ['falar com gente', 'Quero falar com o responsável agora', 'pede-a-dona', 'Quer falar com uma pessoa, responda você'],
  ['ameaça', 'Vou reclamar no Procon e no Reclame Aqui', 'pede-a-dona', 'Ameaça reclamar fora (Procon, advogado ou rede social), responda você'],
  ['desconto', 'Faz um desconto que eu compro sempre aqui', 'pede-a-dona', 'Pede desconto ou reclama do valor'],
  ['frete absurdo', 'Esse frete é um absurdo, vocês estão me roubando', 'pede-a-dona', 'Pede desconto ou reclama do valor'],
  ['ligar', 'Moça, posso ligar pra senhora? Não consigo digitar direito', 'pede-a-dona', 'Pede para falar por telefone'],
  ['retirar', 'Posso buscar aí em vez de entregar?', 'pede-a-dona', 'Quer retirar o pedido na loja'],
  ['pressa', 'Preciso disso pra JÁ!! Não tenho o dia todo', 'pede-a-dona', 'Pede pressa, veja se dá para adiantar'],
  ['restrição por verbo', 'Meu neto não pode comer ovo, tem alguma coisa pra ele?', 'restricao', null],
  ['diabética', 'Eu sou diabética, o que posso pedir?', 'restricao', null],
  ['grávida', 'Minha esposa está grávida, tem algo sem risco?', 'restricao', null],
]
for (const [rotulo, texto, paraDona, textoParaDona] of sobe) {
  confere(`sobe para a dona: ${rotulo}`, () => {
    const c = fala(texto)
    const r = analisa(c)
    assert.equal(r.sinal.paraDona, paraDona, 'motivo do sinal')
    if (textoParaDona) assert.equal(r.sinal.textoParaDona, textoParaDona, 'texto do cartão')
    // E o cartão do Balcão acende na hora, sem "?".
    const motivo = motivoDePrecisar(c, AGORA)
    assert.ok(motivo, 'cartão "Precisa de você"')
    assert.equal(motivo.chave === 'devolucao' || motivo.chave === 'restricao' || motivo.chave === 'pede-a-dona', true)
    if (textoParaDona) assert.equal(motivo.texto, textoParaDona)
  })
}

confere('acrescentar item em pedido já pago sobe; sem pedido é conversa normal', () => {
  const comPedido = analisa(fala('Thati, dá pra acrescentar uma lasanha clássica no mesmo pedido?', { pedido: PAGO }))
  assert.equal(comPedido.sinal.textoParaDona, 'Quer acrescentar ou mexer no pedido que já está andando')
  const semPedido = analisa(fala('Pode adicionar parmesão extra?'))
  assert.equal(semPedido.sinal.paraDona, null)
})

// --- Não pode virar alarme falso ----------------------------------------------
const naoSobe = [
  'Quero 2 lasanhas pra janta',
  'Oi dona Thati, tudo bem? Tem lasanha hoje?',
  'Tem refrigerante gelado?',
  'Meu telefone é (11) 99999-0000, pode salvar',
  'Pode adicionar parmesão extra?',
  'Não posso receber antes das 18h, pode ser depois?',
]
for (const texto of naoSobe) {
  confere(`não vira alarme falso: "${texto}"`, () => {
    const c = fala(texto)
    const r = analisa(c)
    assert.notEqual(r.leitura.intencao.chave, INTENCOES.PEDIDO_ESPECIAL.chave)
    assert.equal(r.sinal.paraDona, null)
  })
}

// --- Intenção de pagamento ----------------------------------------------------
confere('pergunta de pagamento é lida como pagamento', () => {
  for (const texto of ['Como eu faço pra pagar? não sei mexer nisso', 'Pode mandar o pix', 'Quero pagar no Pix']) {
    assert.equal(analisa(fala(texto)).leitura.intencao.chave, INTENCOES.PAGAMENTO.chave, texto)
  }
})

// --- Precedência e cortesia ---------------------------------------------------
confere('restrição com pista própria ganha de pedido especial na mesma fala', () => {
  for (const texto of ['Sou celíaca, posso retirar aí na loja?', 'Tenho alergia a amendoim, quero falar com o responsável']) {
    const r = analisa(fala(texto))
    assert.equal(r.leitura.intencao.chave, INTENCOES.RESTRICAO.chave, texto)
    assert.equal(r.sinal.paraDona, 'restricao', texto)
  }
})

confere('"como tinha combinado" é cortesia, não reclamação', () => {
  const r = analisa(fala('Como tinha combinado, quero a lasanha clássica de sempre'))
  assert.equal(r.sinal.paraDona, null)
})

confere('pedido com a forma de pagamento no meio é lido como pagamento', () => {
  const r = analisa(fala('Quero a lasanha clássica e vou pagar no pix'))
  assert.equal(r.leitura.intencao.chave, INTENCOES.PAGAMENTO.chave)
})

console.log(`\n${passou} verificações ok`)
