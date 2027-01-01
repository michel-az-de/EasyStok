// #4161: na dúvida, "sem X" acende a restrição alimentar, porque ingrediente não fecha em lista. Estas frases do dia a dia usam "sem" e não
// falam de comida: acesas, pediam para conferir os ingredientes de quem só queria uma resposta. Quem já citou ingrediente ou restrição na
// conversa aberta segue com o aviso: para ela, "Ainda sem resposta?" pode ser a cobrança do "não posso com camarão".
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'
registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
    }
    return proximo(spec, contexto)
  },
})
const { INTENCOES, classificarIntencao } = await import('../src/dominio/sinaisDoCliente.js')
const { restricaoSemResposta, sinalUrgente } = await import('../src/dominio/atencao.js')

const agora = Date.parse('2026-12-30T12:00:00-03:00')
// "> texto" é resposta da casa; "---" é a conversa reaberta.
const conversa = (falas) => ({
  id: 'c1', estado: 'Aberto', cliente: { tags: [] },
  mensagens: falas.map((fala, i) => ({
    id: `m${i}`, dir: fala.startsWith('> ') || fala === '---' ? 'out' : 'in', texto: fala === '---' ? null : fala.replace(/^> /, ''),
    reabertura: fala === '---', em: agora - (falas.length - i) * 60_000,
  })),
})
const aviso = (falas) => {
  const c = conversa(falas)
  const sinal = sinalUrgente(c, agora)
  return sinal?.chave === 'restricao' ? { texto: sinal.texto, tom: sinal.tom, sobe: restricaoSemResposta(c) } : null
}
const juntas = (grupos) => grupos.map((g) => [g].flat())
const erradas = (grupos, esperado) => juntas(grupos).filter((falas) => {
  const naTriagem = classificarIntencao(conversa(falas)).intencao === INTENCOES.RESTRICAO
  return naTriagem !== esperado || (aviso(falas) !== null) !== esperado
}).map((falas) => falas.join(' / '))

const DA_ISSUE = [
  'Ainda sem resposta?', 'Estou sem retorno', 'Sem novidade do meu pedido?', 'Fiquei sem entender', 'Estou sem dinheiro agora', 'Tô sem internet',
  'Estou sem carro, vocês entregam?', 'Sem previsão?', 'Estou sem tempo',
]
assert.deepEqual(erradas([
  ...DA_ISSUE,
  // As parecidas, uma frase por palavra da lista.
  'Estou sem notícias', 'Sem notícia ainda', 'Sem novidades?', 'Sem respostas até agora', 'Ficou sem registro', 'Não achei, sem registros',
  'Sem considerar o frete, quanto fica?', 'Sem prejuízo', 'Sem prejuízos', 'Sem dúvidas', 'Estava sem wi-fi', 'Estou sem wifi', 'Fiquei sem bateria',
  'Estava sem celular', 'Entrega sem frete?', 'Sem desconto?', 'Chega sem atraso?', 'Chega sem demora?', 'Sem estresse', 'Sem stress',
  'Pode mandar sem talher', 'Sem talheres, por favor', 'Não precisa, sem sacola', 'Sem sacolas',
  // Duas na mesma fala: todas precisam ser do dia a dia.
  'Sem pressa, sem estresse', 'Deixa sem troco, sem talher', 'Sem problema, pode vir sem sacola', ['Ainda sem resposta?', 'Estou sem tempo'],
  ['Quero duas lasanhas', '> Anotado', 'É pra hoje', 'Ainda sem resposta?'],
], false), [], 'acenderam sem falar de comida')

assert.deepEqual(erradas([
  'Pode ser sem cebola?', 'Sem lactose', 'Quero a lasanha sem queijo', 'Pode fazer sem xuxu?',
  // A triagem junta as últimas falas: a frase do dia a dia não esconde o ingrediente dito antes ou depois dela.
  ['Ainda sem resposta?', 'Pode ser sem xuxu?'], ['Pode ser sem xuxu?', 'Ainda sem resposta?'], 'Sem pressa, mas sem xuxu', 'Estou sem tempo. Quero sem xuxu',
  // Nem o que foi dito na mesma frase, sem "sem".
  'Fiquei sem entender se a massa leva ovo', 'Perguntei se vai pimenta e fiquei sem resposta', 'Fiquei sem entender por que veio camarão, pedi pra tirar',
  'Sem considerar que não posso com camarão',
  ...['cebola', 'pimentão', 'coentro', 'azeitona', 'salsinha', 'cheiro verde'].map((item) => [`Tem ${item}?`, 'Ainda sem resposta?']),
  // Palavras que ficam fora da lista de propósito: numa frase de verdade, a comida vem junto.
  'Pode ser sem grana padano?', 'Ela fica sem conseguir comer bolo', 'Sem contar que passo mal com queijo', 'Veio queijo sem avisar',
  'Dá pra tirar o queijo sem custo?', 'Tirar o queijo fica sem taxa?', 'Quero sem sinal de queijo, por favor', 'Ainda sem confirmação se vai queijo',
], true), [], 'apagaram um ingrediente')

// O que a cliente disse antes continua valendo quando ela cobra, mesmo fora das três últimas falas e mesmo já respondido.
const camarao = 'Sem camarão: confira os ingredientes'
const ANTES = [
  ['Sou alérgica a camarão', { texto: camarao, tom: 'perigo', sobe: true }],
  ['Sou celíaca', { texto: 'Sem glúten: confira os ingredientes', tom: 'perigo', sobe: true }],
  ['Não posso com camarão', { texto: camarao, tom: 'aviso', sobe: false }],
  ['Minha filha não pode ovo', { texto: 'Sem ovo: confira os ingredientes', tom: 'aviso', sobe: false }],
  ['Tira o camarão por favor', { tom: 'aviso', sobe: false }],
  ['Pode ser sem xuxu?', { tom: 'aviso', sobe: false }],
  ['A lasanha leva cogumelo?', { tom: 'aviso', sobe: false }],
]
for (const [fala, esperado] of ANTES) {
  for (const cobranca of DA_ISSUE) {
    for (const meio of [[], ['Queria uma lasanha', 'É pra hoje'], ['> Vou ver e já respondo'], ['> Vou ver', 'Queria uma lasanha', '> Certo', 'É pra hoje']]) {
      const falas = [fala, ...meio, cobranca]
      const visto = aviso(falas)
      assert.ok(visto, `a cobrança apagou a restrição: ${falas.join(' / ')}`)
      assert.deepEqual({ ...visto, ...(esperado.texto ? {} : { texto: undefined }) }, { texto: undefined, ...esperado }, falas.join(' / '))
    }
  }
}
// Comida fora de qualquer lista: vale o jeito de falar. Uma fala por jeito, ou a cobrança cala quem não pode comer.
const COM_QUALQUER_COMIDA = [
  'Tenho restrição a queijo', 'Tenho reação com queijo', 'Cuidado com a contaminação por queijo', 'Estou de dieta, queijo nem pensar',
  'Não posso com queijo', 'Não posso açúcar', 'Ela não pode ter queijo', 'Não quero queijo', 'Não coloca queijo', 'Não coloque queijo', 'Não ponha queijo',
  'Não põe queijo', 'Não bota queijo', 'Não gosto de queijo', 'Nada de queijo', 'Passo mal com queijo', 'Queijo me faz muito mal', 'Queijo já me fez mal',
  'Queijo me cai mal', 'Tira o queijo por favor', 'Retira o queijo por favor', 'Troca o queijo por molho', 'Evito queijo', 'Cortei queijo', 'Odeio queijo',
  'Detesto queijo', 'Parei com queijo', 'Queria saber se a massa leva queijo', 'Queria saber se as massas levam queijo', 'Queria saber o que contém', 'A massa possui queijo', 'Veio queijo',
  'O molho vem com queijo', 'A massa é feita com queijo', 'Tem queijo na lasanha?', 'Tem queijo dentro?', 'Tem queijo junto?', 'Vai queijo?',
  'Vai grão de bico?', 'Fiquei sem entender se é de queijo',
]
const MEIOS = [[], ['Queria uma lasanha', 'É pra hoje'], ['Pedi na semana passada e adorei', '> Que bom!'], ['> Anotado', 'Chegou fria ontem', '> Desculpe']]
const cobrancas = (falas, meios = MEIOS) => falas.flatMap((fala) => meios.flatMap((meio) => DA_ISSUE.map((cobranca) => [fala, ...meio, cobranca])))
const caladas = (falas, tom, sobe) => cobrancas(falas).filter((c) => { const visto = aviso(c); return visto?.tom !== tom || visto.sobe !== sobe }).map((c) => c.join(' / '))
assert.deepEqual(caladas(COM_QUALQUER_COMIDA, 'aviso', false), [], 'a cobrança calou a restrição a uma comida de fora da lista')
assert.deepEqual(caladas(['Mostarda me dá choque anafilático', 'Sou alérgica a camarão'], 'perigo', true), [], 'a cobrança tirou a alergia do topo da fila')
// E o jeito de falar não pega a conversa comum de pedido, que é onde o aviso sobrava.
assert.deepEqual(cobrancas([
  'Quero duas lasanhas de queijo', 'Um frango com bacon', 'Tem nhoque?', 'Tem entrega no Centro?', 'Tem desconto na primeira compra?', 'Tem vaga na entrega das 12h?',
  'Posso retirar na loja?', 'Vou retirar o pedido às 18h', 'Queria tirar uma dúvida', 'Não consigo pagar', 'Não posso esperar muito', 'Não quero mais', 'Vai demorar?',
  'Vai hoje?', 'A entrega vai até que horas?', 'Nada de resposta', 'Nada de retorno', 'Queria trocar a forma de pagamento',
], [[], ['É pra hoje', 'Meu nome é Ana']]).filter((c) => aviso(c)).map((c) => c.join(' / ')), [], 'a conversa comum acendeu')

// O pedido passado não conta: a conversa foi reaberta depois dele (#1600).
assert.deepEqual(DA_ISSUE.filter((cobranca) => aviso(['Sou alérgica a camarão', '> Anotado', '---', cobranca])), [], 'a conversa anterior acendeu')

console.log('prova-4161-frase-com-sem: ok')
