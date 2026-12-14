/* eslint-disable no-console */
// Prova da issue #1606: estorno, restrição alimentar, insistência sobre o
// pedido e "paguei" com cobrança aberta sobem para "Precisa de você" na hora,
// com o motivo escrito, mesmo com a conversa sem responsável e sem "?" no fim.
// Importa as MESMAS funções que o Balcão usa (dominio/atencao.js):
//
//   node ferramentas/prova-1606-triagem-urgente.mjs
//
// Mesmo gancho de resolução de `prova-1427-sla-resposta.mjs`.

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

const { motivoDePrecisar, precisaDeVoce } = await import('../src/dominio/atencao.js')

let passou = 0
const confere = (descricao, fn) => { fn(); passou += 1; console.log('ok  ' + descricao) }

const AGORA = new Date('2026-10-11T11:05:00-03:00').getTime()
const ha = (minutos) => new Date(AGORA - minutos * 60000).toISOString()
const cliente = (texto, minutos) => ({ dir: 'in', texto, em: ha(minutos) })
const casa = (texto, minutos, extra = {}) => ({ dir: 'out', texto, em: ha(minutos), status: 'entregue', ...extra })
const conversa = (mensagens, extra = {}) => ({
  id: 'c1', nome: 'Cliente', estado: 'Aberto', cliente: { tags: [] }, mensagens, ...extra,
})
const cobrancaAberta = { valor: 106, criadaEm: AGORA - 10 * 60000, expiraEm: AGORA + 20 * 60000 }
const cobrancaPaga = { ...cobrancaAberta, pagaEm: AGORA - 5 * 60000, valorPago: 106 }
// Conversa sem responsável (pausado = false) é o caso que escapava: nada aqui passou do SLA de 5 min.
const motivo = (c) => motivoDePrecisar(c, AGORA, false)

confere('estorno pedido sem "?" sobe na hora com motivo próprio', () => {
  const m = motivo(conversa(
    [cliente('Obrigado pela atenção. Pode devolver o valor. A gente pede de novo depois, sem drama', 1)],
    { pedido: { numero: '2026-0183', estado: 'entregue', cobranca: cobrancaPaga } },
  ))
  assert.equal(m?.chave, 'devolucao')
  assert.equal(m.tom, 'perigo')
})

confere('restrição alimentar sem "?" sobe na hora', () => {
  const m = motivo(conversa([
    casa('Oi Marcelo! Em que posso ajudar?', 9, { automatica: true }),
    cliente('É pra minha esposa, ela não pode lactose de jeito nenhum.', 1),
  ]))
  assert.equal(m?.chave, 'restricao')
})

// #3374 (r2, P1-1): a restrição continua valendo para o pedido depois da resposta. Sumia do cartão e do
// cabeçalho porque só as falas sem resposta eram lidas; fica enquanto a conversa estiver aberta.
confere('restrição já respondida continua no motivo enquanto a conversa está aberta', () => {
  const falas = [
    cliente('É pra minha esposa, ela não pode lactose de jeito nenhum.', 9),
    casa('Vou conferir a ficha do prato e já te falo.', 8),
  ]
  assert.equal(motivoDePrecisar(conversa(falas), AGORA, true)?.chave, 'restricao')
  assert.equal(motivo(conversa([...falas, cliente('Obrigada!', 1)]))?.chave, 'restricao')
  assert.equal(precisaDeVoce(conversa(falas, { estado: 'Encerrado' }), AGORA, true), false)
  // Revisão da #3374: a restrição de antes de uma reabertura não volta com a conversa nova (#1600).
  const reaberta = [...falas, { id: 'reab', dir: 'out', texto: 'Conversa reaberta', reabertura: true, em: falas[1].em }, casa('Oi de novo!', 1)]
  assert.equal(motivoDePrecisar(conversa(reaberta), AGORA, true)?.chave === 'restricao', false)
})

confere('"sem querer ser chato" não vira restrição: pedido de desligar avisos sobe como Precisa de você', () => {
  const m = motivo(conversa([
    cliente('Thatiane, sem querer ser chato, dá pra desligar essas mensagens automáticas?', 2),
    cliente('Eu compro de você justamente por não ser igual a aplicativo', 1),
  ], { pedido: { numero: '2026-0188', estado: 'em-preparo', cobranca: cobrancaPaga } }))
  assert.equal(m?.chave, 'pede-a-dona')
})

confere('cliente que insiste sobre pedido em andamento sobe na hora', () => {
  const m = motivo(conversa([
    casa('Seu pedido entrou em preparo.', 90, { automatica: true, regra: 'esteira-preparo' }),
    cliente('E aí, saiu?', 4),
    cliente('Cadê meu pedido? Já tá quase na hora do almoço', 1),
  ], { pedido: { numero: '2026-0187', estado: 'em-preparo', cobranca: cobrancaPaga } }))
  assert.equal(m?.chave, 'insistencia')
  // #3386: o motivo na tela usa o pedido sem o ano, como o resto do Atendimento.
assert.match(m.texto, /pedido 0187\b/)
})

confere('uma pergunta só sobre o pedido ainda espera o SLA (conversa sem responsável)', () => {
  const c = conversa([cliente('Quanto tempo falta?', 1)],
    { pedido: { numero: '2026-0181', estado: 'em-entrega', cobranca: cobrancaPaga } })
  assert.equal(precisaDeVoce(c, AGORA, false), false)
})

confere('"paguei" com cobrança ainda aberta sobe na hora', () => {
  const m = motivo(conversa([cliente('Paguei pelo pix, confere aí?', 1)],
    { pedido: { numero: '2026-0191', estado: 'aguardando-pagamento', cobranca: cobrancaAberta } }))
  assert.equal(m?.chave, 'diz-que-pagou')
})

confere('"paguei" com pagamento já reconhecido não sobe', () => {
  const c = conversa([cliente('Paguei agora.', 1)],
    { pedido: { numero: '2026-0184', estado: 'pago', cobranca: cobrancaPaga } })
  assert.equal(precisaDeVoce(c, AGORA, false), false)
})

confere('mensagem já respondida de verdade não sobe', () => {
  const c = conversa([
    cliente('Pode devolver o valor.', 10),
    casa('Claro, já devolvo agora.', 8),
  ])
  assert.equal(precisaDeVoce(c, AGORA, false), false)
})

confere('conversa encerrada não sobe', () => {
  const c = conversa([cliente('Pode devolver o valor.', 1)], { estado: 'Encerrado' })
  assert.equal(precisaDeVoce(c, AGORA, false), false)
})

confere('passagem gravada continua mandando no motivo', () => {
  const m = motivo(conversa([cliente('Pode devolver o valor.', 1)],
    { passagem: { assumida: false, motivo: 'Motivo da passagem' } }))
  assert.equal(m?.chave, 'passagem')
})

confere('conversa comum segue fora de "Precisa de você"', () => {
  const c = conversa([cliente('Show. Se der, quero um ravióli de abóbora hoje', 1)])
  assert.equal(precisaDeVoce(c, AGORA, false), false)
})

// #1989 (item 3, laboratório de 23/10): atendimento normal virava "Cliente perguntou 2 vezes do
// pedido". Contava toda mensagem sem resposta; só conta pergunta, e o assunto do pedido vem dela.
confere('#1989-3 endereço e mais um pedido sem resposta não são "Cobrando o pedido"', () => {
  const m = motivo(conversa([
    casa('Oi! Anotei o ravióli de abóbora.', 8),
    cliente('Rua Harmonia, 300, Vila Madalena, Sao Paulo, CEP 05416-000', 3),
    cliente('Pode ser duas lasanhas para entrega às 19h', 1),
  ], { pedido: { numero: '2026-0190', estado: 'aguardando', itens: [{ sku: 'X', qtd: 1 }] } }))
  assert.notEqual(m?.chave, 'insistencia', m?.texto)
})

confere('#1989-3 uma pergunta do pedido e um recado não são insistência', () => {
  const m = motivo(conversa([
    cliente('Cadê meu pedido?', 3),
    cliente('Vou estar no portão, é a casa azul', 1),
  ], { pedido: { numero: '2026-0191', estado: 'em-preparo', cobranca: cobrancaPaga } }))
  assert.notEqual(m?.chave, 'insistencia', m?.texto)
})

confere('#1989-3 pergunta respondida não conta: depois da resposta só vale a pergunta nova', () => {
  const m = motivo(conversa([
    cliente('Cadê meu pedido?', 20),
    casa('Saiu agora, chega em 15 min!', 18),
    cliente('Já saiu mesmo?', 1),
  ], { pedido: { numero: '2026-0192', estado: 'em-entrega', cobranca: cobrancaPaga } }))
  assert.notEqual(m?.chave, 'insistencia', m?.texto)
})

confere('#1989-3 duas perguntas do pedido sem resposta seguem subindo, com a contagem das perguntas', () => {
  const m = motivo(conversa([
    cliente('Cadê meu pedido?', 6),
    cliente('Obrigada', 4),
    cliente('Quanto tempo ainda demora?', 1),
  ], { pedido: { numero: '2026-0193', estado: 'em-preparo', cobranca: cobrancaPaga } }))
  assert.equal(m?.chave, 'insistencia')
  assert.match(m.texto, /perguntou 2 vezes do pedido 0193/)
})

// Achados da revisão da PR #1997: "demora" sem pergunta e pergunta de área no meio da venda não
// cobram o pedido; pergunta de chegada sem "?" cobra.
confere('#1989-3 "pode demorar, sem pressa" e pergunta de área não são insistência', () => {
  const m = motivo(conversa([
    cliente('Pode demorar, sem pressa', 3),
    cliente('Vocês entregam no Butantã?', 1),
  ], { pedido: { numero: '2026-0194', estado: 'em-preparo', cobranca: cobrancaPaga } }))
  assert.notEqual(m?.chave, 'insistencia', m?.texto)
})

confere('#1989-3 duas perguntas de venda com a comanda em montagem não são insistência', () => {
  const m = motivo(conversa([
    cliente('Tem lasanha hoje?', 3),
    cliente('Vocês entregam na Vila Madalena?', 1),
  ], { pedido: { numero: '2026-0195', estado: 'aguardando', itens: [{ sku: 'X', qtd: 1 }] } }))
  assert.notEqual(m?.chave, 'insistencia', m?.texto)
})

confere('#1989-3 "que horas chega" e "já saiu" sem "?" seguem sendo insistência', () => {
  const m = motivo(conversa([
    cliente('que horas chega', 3),
    cliente('ja saiu', 1),
  ], { pedido: { numero: '2026-0196', estado: 'em-preparo', cobranca: cobrancaPaga } }))
  assert.equal(m?.chave, 'insistencia', m?.texto)
})

console.log(`\n${passou} verificações passaram`)
