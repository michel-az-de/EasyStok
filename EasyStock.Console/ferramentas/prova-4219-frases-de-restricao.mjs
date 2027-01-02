/* eslint-disable no-console */
// Prova da #4219: a frase com que a cliente diz que não pode, ou não quer, um ingrediente acende o aviso de restrição na fila e na
// conversa; a do dia a dia não. Até aqui passavam sem aviso a recusa ("não posso com camarão"), o sintoma ("camarão me faz mal"), a
// ordem médica ("o médico proibiu queijo"), outras escritas de "sem" ("s/ cebola") e o "sim" à pergunta da loja. O que acontece
// depois que o aviso acende é da prova-4219-alergia-ja-dita.
import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'
import { assert, caso, fim } from './prova-2944-base.mjs'

registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) { try { return proximo(spec + '.js', contexto) } catch { /* já veio com a extensão */ } }
    return proximo(spec, contexto)
  },
  load(url, contexto, proximo) {
    if (url.endsWith('.json')) return { format: 'module', source: 'export default ' + readFileSync(new URL(url), 'utf8'), shortCircuit: true }
    return proximo(url, contexto)
  },
})
const { motivoDePrecisar } = await import('../src/dominio/atencao.js')

const AGORA = Date.parse('2027-01-05T15:00:00-03:00')
// Uma mensagem por minuto; "> " é a loja.
const motivo = (...falas) => motivoDePrecisar({
  id: 'c', estado: 'Aberto', responsavel: null, passagem: null, cliente: { tags: [], notas: [] }, pedido: null,
  mensagens: falas.map((texto, i) => ({
    id: `m${i}`, dir: texto.startsWith('> ') ? 'out' : 'in', texto: texto.replace(/^> /, ''), em: new Date(AGORA - (falas.length - i) * 60_000).toISOString(),
  })),
}, AGORA, false)
const acende = (...falas) => motivo(...falas)?.chave === 'restricao'
// Sozinha e depois do cumprimento.
const sempreAcende = (fala) => acende(fala) && acende('Oi, bom dia', fala)
const nuncaAcende = (fala) => !acende(fala) && !acende('Oi, bom dia', fala)

const ACENDEM = {
  'a recusa': ['Não posso com camarão', 'Não posso mais comer queijo', 'Não posso nada de leite', 'Amendoim não posso', 'Se tiver soja minha filha não pode',
    'Não como porco', 'Meu marido não tolera leite', 'ñ posso c/ camarão', 'Camarão e lula, nada disso', 'Gergelim fora, por favor', 'Cortei o leite', 'Nada de pimenta', 'Tira a cebola, por favor', 'Não coloca cebola',
    'Não quero com cebola', 'Não gosto de azeitona', 'Odeio coentro', 'Ninguém aqui come coentro', 'Como de tudo menos camarão'],
  'a ordem médica': ['O médico proibiu queijo', 'Minha nutri cortou o açúcar', 'Me proibiram de comer fritura', 'A pediatra mandou evitar ovo',
    'Meu endócrino liberou doce só com xilitol'],
  'o sintoma e a doença': ['Passo mal com queijo', 'Camarão me faz mal', 'Amêndoa me dá falta de ar', 'Leite me dá dor de barriga', 'Fui parar no hospital por causa de amendoim',
    'Fico toda empolada com camarão', 'Queijo não me cai bem', 'Sou sensível a glúten', 'Fritura faz mal pra minha mãe', 'Tenho gastrite', 'Minha pressão é alta', 'Camarão não me faz bem', 'Não me dou bem com camarão',
    'Se eu comer camarão eu morro', 'Não posso nem chegar perto de camarão'],
  'a alergia escrita de outro jeito': ['Tenho alegia a camarão', 'Restrição alimentar: camarão', 'Sou alérgica não coloca camarão', 'Não é intolerância, é alergia a leite'],
  'o "sem" de outro jeito': ['Sem nenhum camarão', 'Sem nenhuma cebola, por favor', 'Sem esse queijo por cima', 'Sem mais pimenta', 'sem-cebola', 's/ cebola', 'sem *cebola*',
    'Sem pressa, mas sem xuxu', 'Sem pressa, mas sem jabuticaba', 'zero lactose'],
}
for (const [tipo, frases] of Object.entries(ACENDEM)) {
  await caso(`acende: ${tipo}`, () => assert.deepEqual(frases.filter((fala) => !sempreAcende(fala)), []))
}

await caso('as frases do dia a dia seguem sem acender', () => {
  const frases = ['Ainda sem resposta?', 'Sem pressa', 'Sem pressa nenhuma', 'Estou sem troco', 'Sem problema nenhum', 'Fiquei sem internet', 'Rua das Flores, s/n', 'Casa s/ número',
    'Não posso com essa demora', 'Não posso hoje, só amanhã', 'Não posso receber agora', 'Não veio nada de camarão', 'Quero a de camarão', 'Minha médica adorou a torta',
    'Pode entregar no hospital?', 'Passei mal de tanto rir', 'Não consigo pagar pelo link', 'Adorei o tempero', 'O médico dela liberou a carne', 'Não posso sair com essa chuva', 'Não posso, estou no trabalho',
    'Não posso com cartão, só pix', 'Minha médica amou a torta de frango', 'Essa lasanha de queijo me mata kkkk', 'Assim eu passo mal kkkk que foto linda', 'Tem de frango não?',
    'A reação dele com a lasanha de queijo foi ótima', 'Tô de barriga cheia, a lasanha de queijo tava ótima',
    'O site me deu problema, quero 2 de frango', 'Passei mal de rir com a torta de frango', 'Faz mal se eu buscar mais tarde a de frango?', 'Não faz mal, pode ser a de frango mesmo',
    'Tira uma de queijo, vou querer só 2', 'Veio tudo menos o molho', 'Esse nhoque de queijo me deixou mal acostumada', 'Me dá um bolinho de queijo']
  assert.deepEqual(frases.filter((fala) => !nuncaAcende(fala)), [])
})

await caso('a resposta curta vale com a pergunta da loja', () => {
  const ALGUEM = '> Alguém tem alergia ou restrição a algum alimento?'
  const sim = [['> Quer sem cebola?', 'Sim'], ['> Quer sem cebola?', 'Pode ser'], [ALGUEM, 'Sim'], [ALGUEM, 'Minha filha'], [ALGUEM, 'Camarão'], [ALGUEM, 'Oi', 'Só camarão'],
    ['> Tem algo que eu deva tirar?', 'A cebola'], ['> Vai com pimenta?', 'Não'], ['> Vai com pimenta?', 'Melhor não'], ['> Com cebola?', 'Sem, por favor'], ['> Ele pode comer glúten?', 'Não pode'],
    ['> O molho leva amendoim, algum problema?', 'Problema sim'], ['> Posso usar caldo com glutamato?', 'Melhor evitar'],
    ['> Pode ser com caldo de camarão?', 'Melhor evitar'], ['> Ele quer o nhoque de camarão?', 'Ele não pode']]
  assert.deepEqual(sim.filter((falas) => !acende(...falas)), [])
  const nao = [['> Quer sem cebola?', 'Não'], [ALGUEM, 'Não'], ['> Alguém tem alergia a camarão ou leite?', 'Não'], ['> Alguém tem problema com glúten?', 'Não, pode mandar'],
    ['> Vai com pimenta?', 'Sim'], ['> Vai com pimenta?', 'Sem problema'], ['> Quer bebida?', 'Não'],
    ['> Quer sobremesa?', 'Sim'], [ALGUEM, 'Não', '> Mais alguma coisa?', 'Sim'], [ALGUEM, 'Não, tem camarão?'], [ALGUEM, 'Não, é pra minha mãe'],
    ['> Você quer o nhoque de camarão?', 'Não'], ['> Pode receber a torta de frango às 19h?', 'Não posso'],
    ['> Quer de queijo ou de frango?', 'Não, quero de carne'], ['> Quer com queijo ou requeijão?', 'Não'], ['> Troco o queijo por requeijão?', 'Não'], ['> Vai com pimenta?', 'Não entendi'],
    ['> Hoje estamos sem camarão', 'Sem problema'], ['> Estamos sem frango hoje, tudo bem?', 'Sim'], ['> Quer o molho separado?', 'Não'], ['> Vai retirar a torta de frango hoje?', 'Sim'],
    ['> O de camarão acabou, pode ser o de frango?', 'Não'], ['> Você pediu de frango com queijo, certo?', 'Não, pedi de carne'],
    ['> Pra quantas pessoas? Alguém tem alergia?', 'Pra sábado, aniversário da minha filha']]
  assert.deepEqual(nao.filter((falas) => acende(...falas)), [])
})

await caso('o aviso diz o ingrediente quando a frase não deixa dúvida', () => {
  for (const [fala, item] of [['Camarão me faz mal', 'camarão'], ['Não posso com camarão', 'camarão'], ['Passo mal com leite', 'leite'], ['Meu filho tem APLV', 'leite'], ['Sem nenhum camarão', 'camarão']]) {
    assert.equal(motivo(fala).texto, `Sem ${item}: confira os ingredientes`, fala)
  }
  assert.equal(motivo('> Alguém tem alergia a camarão?', 'Sim').texto, 'Sem camarão: confira os ingredientes')
  // Fora da lista fechada, ou com um pedido na mesma frase, o aviso geral: o ingrediente errado seria pior.
  for (const fala of ['O médico proibiu queijo', 'Quero a de camarão, queijo me faz mal', 'Passo mal com camarão e queijo']) {
    assert.equal(motivo(fala).texto, 'Restrição alimentar, confira os ingredientes antes de responder', fala)
  }
})

await caso('vermelho segue só para a alergia declarada; as frases novas entram no tom das de hoje', () => {
  const tom = motivo('Pode ser sem ovo?').tom
  assert.notEqual(motivo('Tenho alergia a camarão').tom, tom)
  for (const fala of ['Camarão me faz mal', 'O médico proibiu queijo', 's/ cebola', 'Tenho gastrite']) assert.equal(motivo(fala).tom, tom, fala)
})

await caso('quem passou mal com o pedido entregue reclama: o aviso é de problema no pedido', () => {
  for (const fala of ['Passei mal com o camarão de vocês ontem', 'Passamos mal com o camarão que pedi']) assert.equal(motivo(fala).chave, 'devolucao', fala)
  // Quem também diz o que não pode comer, ou pergunta do ingrediente, não fica só com a reclamação.
  const risco = [['Passei mal com o camarão que comprei, tenho alergia'], ['Passei mal com a torta que pedi, não tolero leite'], ['Passei mal com a torta que pedi, sou vegetariana'],
    ['Passei mal com a lasanha que pedi, tem lactose?'], ['Já passei mal com camarão. O molho de vocês leva?'], ['Passei mal com camarão uma vez, daí não como mais'],
    ['Minha filha já passou mal com amendoim. Os doces que comprei têm amendoim?'], ['Passei mal com camarão uma vez', 'Quero a marmita que pedi sexta']]
  assert.deepEqual(risco.filter((falas) => !acende(...falas)), [])
})

fim()
