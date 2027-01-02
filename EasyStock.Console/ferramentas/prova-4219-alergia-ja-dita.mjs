/* eslint-disable no-console */
// Prova da #4219 (parte 1): a alergia já dita não some da faixa da conversa. Até aqui a faixa lia as três últimas
// mensagens da cliente: a quarta apagava o aviso, outro aviso tomava o lugar dele e a conversa nova (a da noite é
// encerrada pela rotina) começava sem saber de nada. A faixa é lida no HTML do componente, com a conversa vinda da API.
import { readFileSync, readdirSync } from 'node:fs'
import { registerHooks } from 'node:module'
import { join } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { transformWithOxc } from 'vite'
import { assert, caso, fim } from './prova-2944-base.mjs'

const raiz = fileURLToPath(new URL('../src/', import.meta.url))
const jsx = new Map()
for (const arquivo of [
  ...readdirSync(join(raiz, 'componentes')).filter((n) => n.endsWith('.jsx')).map((n) => join(raiz, 'componentes', n)),
  join(raiz, 'features/atendimento/BarraModo.jsx'),
]) {
  const codigo = readFileSync(arquivo, 'utf8').replaceAll('import.meta.env.DEV', 'false')
  jsx.set(pathToFileURL(arquivo).href, (await transformWithOxc(codigo, arquivo, { jsx: { runtime: 'automatic' } })).code)
}
registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      for (const ext of ['.js', '.jsx']) { try { return proximo(spec + ext, contexto) } catch { /* próximo formato */ } }
    }
    return proximo(spec, contexto)
  },
  load(url, contexto, proximo) {
    if (jsx.has(url)) return { format: 'module', source: jsx.get(url), shortCircuit: true }
    if (url.endsWith('.css')) return { format: 'module', source: 'export default new Proxy({}, { get: (_, p) => String(p) })', shortCircuit: true }
    if (url.endsWith('.json')) return { format: 'module', source: 'export default ' + readFileSync(new URL(url), 'utf8'), shortCircuit: true }
    return proximo(url, contexto)
  },
})
const { conversaDaApi } = await import('../src/infra/api/traducaoConversas.js')
const { motivoDePrecisar } = await import('../src/dominio/atencao.js')
const { BarraModo } = await import('../src/features/atendimento/BarraModo.jsx')

const AGORA = Date.parse('2027-01-05T15:00:00-03:00')
const DIA_22 = Date.parse('2026-12-22T20:00:00-03:00')
// Uma mensagem por minuto, a última em `fim`. "> " é a loja e "# " é a conversa reaberta pela equipe.
const conversa = (falas, { id = 'hoje', ate = AGORA, ...resumo } = {}) => conversaDaApi(
  { id, canal: 'WhatsApp', situacao: 'Aberta', contatoIdExterno: '5511900000000', ...resumo },
  falas.map((texto, i) => ({
    id: `${id}-${i}`, tipoConteudo: 'Texto', enviadaEm: new Date(ate - (falas.length - 1 - i) * 60_000).toISOString(),
    texto: texto.replace(/^[>#] /, ''),
    ...(texto.startsWith('# ') ? { direcao: 'Saida', autor: 'Sistema', status: 'Pendente', enviadaPorUsuarioId: 'u1' }
      : texto.startsWith('> ') ? { direcao: 'Saida', autor: 'Atendente', status: 'Entregue' } : { direcao: 'Entrada', autor: 'Cliente' }),
  })), null, AGORA)
const antes = (falas, { ate = DIA_22, id = 'antes', ...resto } = {}) => conversa(falas, { id, ate, ...resto })
  .mensagens.map((m) => ({ ...m, conversaId: id }))

// As linhas à vista na faixa, de cima para baixo; a de risco leva "!".
function faixa(falas, { anteriores = [], resumo = {}, extra = {}, pausado = false } = {}) {
  const aberta = { ...(Array.isArray(falas) ? conversa(falas, resumo) : falas), ...extra }
  const html = renderToStaticMarkup(createElement(BarraModo, {
    conversa: aberta, anteriores, pausado, agora: AGORA, motivo: motivoDePrecisar(aberta, AGORA, pausado),
    acoes: {}, aoAssumir: () => {}, parte: 'aviso',
  }))
  return [...html.matchAll(/<p class="([^"]*)"[^>]*data-aviso-conversa[^>]*>(.*?)<\/p>/g)]
    .map(([, classe, dentro]) => (classe.includes('avisoDeRisco') ? '! ' : '') + dentro.replace(/<svg.*?<\/svg>|<[^>]+>/g, '').trim())
}
const CAMARAO = '! Sem camarão: confira os ingredientes'
const CAMARAO_22 = '! Sem camarão (dito em 22/12): confira os ingredientes'
const DEZ = ['Somos em quatro', '> Anotado!', 'Pode ser para sábado', 'De noite', '> Que horas?', 'Umas 20h', 'No mesmo endereço',
  'Apartamento 12', '> Perfeito', 'Vou pagar no pix', 'Me passa a chave', 'Já vou ver aqui', 'Obrigada viu', '> Eu que agradeço', 'Até sábado']

await caso('"Tenho alergia a camarão" fica na faixa depois de dez mensagens da cliente', () => {
  assert.equal(DEZ.filter((f) => !f.startsWith('> ')).length, 11)
  assert.deepEqual(faixa(['Oi', 'Tenho alergia a camarão', ...DEZ]), [CAMARAO])
  assert.deepEqual(faixa(['Oi', 'Tenho alergia a camarão', ...DEZ], { resumo: { situacao: 'Assumida', assumidaPorUsuarioId: 'u2', assumidaPorNome: 'Thatiane' }, pausado: true }), [CAMARAO])
})

await caso('o que ela não come e o "sem" com ingrediente ficam até a conversa ser concluída', () => {
  for (const [fala, item] of [['Aqui a gente não come glúten', 'glúten'], ['Alergia a soja, verificar', 'soja'],
    ['Pode fazer sem ovo?', 'ovo'], ['Tem bolo sem lactose?', 'lactose'],
    ['Não posso comer leite', 'leite']]) {
    assert.deepEqual(faixa([fala, ...DEZ]), [`! Sem ${item}: confira os ingredientes`], fala)
  }
  for (const fala of ['Estou grávida', 'Um dos convidados tem alergia braba a peixe']) {
    assert.deepEqual(faixa([fala, ...DEZ]), ['! Restrição alimentar, confira os ingredientes antes de responder'], fala)
  }
})

await caso('pergunta de ingrediente segue como hoje: sai na quarta mensagem seguinte', () => {
  assert.equal(faixa(['Tem lactose?']).length, 1)
  for (const fala of ['Tem lactose?', 'Leva leite?', 'Quais os ingredientes?', 'Tem opção vegetariana?', 'Não tenho alergia a nada']) {
    assert.deepEqual(faixa([fala, 'Somos em quatro', 'Pode ser sábado', 'De noite']), [], fala)
  }
})

await caso('com outro aviso aparecem os dois, a alergia em cima', () => {
  const linhas = faixa(['Tenho alergia a camarão', '> Anotado!', 'O meu veio estragado, quero o dinheiro de volta'])
  assert.deepEqual(linhas, [CAMARAO, 'Cliente reclamou do pedido ou pediu o dinheiro de volta'])
  assert.deepEqual(faixa(['O meu veio estragado e eu sou alérgica a camarão']), linhas)
})

await caso('com vários itens, o nome da alergia declarada vem primeiro', () => {
  assert.deepEqual(faixa(['Pode ser sem ovo?', 'E sem leite', 'Sem castanha também', 'Ah, tenho alergia a camarão']), ['! Sem camarão, ovo e mais 2: confira os ingredientes'])
  assert.deepEqual(faixa(['Têm alguma massa sem leite?', 'É pra minha esposa, ela não pode lactose']), ['! Sem lactose e leite: confira os ingredientes'])
})

await caso('na fila da equipe a alergia aparece uma vez só', () => {
  const resumo = { situacao: 'Assumida', motivoEscalada: 'RestricaoAlimentar' }
  assert.deepEqual(faixa(['Tenho alergia a camarão'], { resumo }), [CAMARAO])
  assert.deepEqual(faixa(['Tenho alergia a camarão', ...DEZ], { resumo }), [CAMARAO])
})

await caso('concluída e reaberta: a alergia volta com o dia; o "sem" daquele pedido, não', () => {
  const noDia22 = (falas) => antes(falas, { id: 'hoje' }).map(({ conversaId: _, ...m }) => m)
  const reaberta = (falas) => ({ ...conversa(['Oi']), mensagens: [...noDia22(falas), ...conversa(['# Conversa reaberta por Thatiane', 'Oi, tudo bem?']).mensagens
    .map((m) => ({ ...m, id: `depois-${m.id}` }))] })
  assert.deepEqual(faixa(reaberta(['Tenho alergia a camarão'])), [CAMARAO_22])
  assert.deepEqual(faixa(reaberta(['Pode fazer sem ovo?'])), [])
})

await caso('dita em outra conversa: aparece na de hoje com o dia em que ela disse, sem prazo', () => {
  assert.deepEqual(faixa(['Oi, e aí?'], { anteriores: antes(['Tenho alergia a camarão', '> Anotado!']) }), [CAMARAO_22])
  assert.deepEqual(faixa(['Ainda sem resposta?'], { anteriores: antes(['Minha filha é celíaca']) }), ['! Sem glúten (dito em 22/12): confira os ingredientes'])
  assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Sou alérgica a', 'Camarão']) }), [CAMARAO_22])
  assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Tenho alergia a camarão'], { ate: Date.parse('2025-12-22T20:00:00-03:00') }) }),
    ['! Sem camarão (dito em 22/12/2025): confira os ingredientes'])
  assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Oi, tudo bem? Queria um jantar para sábado, já aviso que tenho alergia a corante']) }),
    ['! Dito em 22/12: “já aviso que tenho alergia a corante”. Confira os ingredientes'])
})

await caso('o que vale só para aquele pedido, a pergunta, a brincadeira e a negação não atravessam', () => {
  for (const fala of ['Pode fazer sem ovo?', 'Tem lactose?', 'Alguém tem alergia a glúten?', 'Vocês têm algo pra quem é celíaco?',
    'Não tenho alergia', 'Ela já superou a alergia a leite', 'Tenho alergia de fila, dá pra agendar?', 'Sou intolerante a demora viu',
    'Ainda sem resposta?', 'Tenho alergia a gente chata kkk']) {
    assert.deepEqual(faixa(['Oi'], { anteriores: antes([fala]) }), [], fala)
  }
})

await caso('a de hoje e a de antes: a linha de antes só quando traz algo a mais', () => {
  const anteriores = antes(['Tenho alergia a camarão'])
  assert.deepEqual(faixa(['Sou alérgica a camarão'], { anteriores }), [CAMARAO])
  assert.deepEqual(faixa(['Pode ser sem lactose?'], { anteriores }), ['! Sem lactose: confira os ingredientes', CAMARAO_22])
  assert.deepEqual(faixa(['Oi'], { anteriores: [...antes(['Sou alérgica a ovo'], { id: 'a1', ate: DIA_22 - 5 * 86_400_000 }), ...anteriores,
    ...antes(['Tenho alergia a camarão'], { id: 'a3', ate: DIA_22 + 3 * 86_400_000 })] }),
  ['! Sem camarão (dito em 25/12): confira os ingredientes', '! Sem ovo (dito em 17/12): confira os ingredientes'])
})

await caso('desmentida depois, não volta', () => {
  for (const depois of ['mentira', 'Era brincadeira', 'brincadeira kkkk', 'to brincando rs', 'já passou', 'Mas já passou 😊', 'não tenho mais', 'Não tenho mais alergia',
    'não sou mais alérgica', 'Minha alergia já passou', 'A alergia a camarão já passou', 'Não tenho alergia a nada', 'Já posso comer camarão',
    'O médico liberou o camarão']) {
    assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Tenho alergia a camarão', depois]) }), [], depois)
    assert.deepEqual(faixa(['Tenho alergia a camarão', depois, ...DEZ]), [], `na mesma conversa: ${depois}`)
  }
  for (const hoje of ['Não tenho mais alergia, pode mandar o de camarão?', 'Não sou mais alérgica a camarão']) {
    assert.deepEqual(faixa([hoje, 'Somos em quatro', 'Pode ser sábado', 'De noite'], { anteriores: antes(['Tenho alergia a camarão', '> Anotado!', 'Obrigada']) }), [], hoje)
  }
  assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Tenho alergia a camarão', '> Ainda tem alergia?', 'Já passou']) }), [])
})

await caso('o que não desmente: risada, passado e "não" de outro assunto', () => {
  for (const depois of ['kkkk adorei', 'kkkkk', 'Era pra entregar hoje', 'Não quero mais a sobremesa', 'O entregador já passou', 'O pix liberou', 'Não é brincadeira não',
    'Não', 'Nunca é demais avisar', 'Não tenho alergia a leite', 'Minha filha não tem alergia', 'Já posso comer camarão?', 'Não tenho alergia, é intolerância a camarão mesmo',
    'Era mentira que vinha com salada?']) {
    assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Tenho alergia a camarão', depois]) }), [CAMARAO_22], depois)
    assert.deepEqual(faixa(['Tenho alergia a camarão', depois, ...DEZ]).slice(0, 1), [CAMARAO], `na mesma conversa: ${depois}`)
  }
  for (const falas of [['Tenho alergia a camarão', '> O entregador já passou aí?', 'Já passou'], ['Tenho alergia a camarão', 'Somos em quatro', 'mentira']]) {
    assert.deepEqual(faixa(['Oi'], { anteriores: antes(falas) }), [CAMARAO_22], falas.join(' / '))
  }
  assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Minha filha tem alergia a camarão', 'Eu não tenho alergia']) }), [CAMARAO_22])
  assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Tenho alergia a camarão e leite', 'Não tenho mais alergia a leite']) }), [CAMARAO_22])
})

await caso('o "não" desfaz a alergia de quem falou, mesmo depois de "meu nome é", e a do filho quando é dele', () => {
  const depois = (dita, hoje) => faixa([hoje, 'Somos em quatro', 'Pode ser sábado', 'De noite'], { anteriores: antes([dita, '> Anotado!', 'Obrigada']) })
  assert.deepEqual(depois('Oi, meu nome é Ana, tenho alergia a camarão', 'Não tenho mais alergia'), [])
  assert.deepEqual(depois('Meu filho tem alergia a leite', 'Meu filho já pode tomar leite'), [])
  assert.deepEqual(depois('Meu filho tem alergia a camarão', 'Não tenho mais alergia'), [CAMARAO_22])
})

await caso('alergia fora da lista de itens não some atrás de um item com nome', () => {
  const corante = '! Dito em 05/01: “Tenho alergia a corante”. Confira os ingredientes'
  assert.deepEqual(faixa(['Tenho alergia a corante', 'Pode ser sem ovo?']), ['! Sem ovo: confira os ingredientes', corante])
  assert.deepEqual(faixa(['Tenho alergia a corante', 'Tem leite?']), ['! Restrição alimentar, confira os ingredientes antes de responder'])
  assert.deepEqual(faixa(['Tenho alergia', '> A quê?', 'É a camarão']), [CAMARAO])
  // A resposta do sabor não vira o nome da alergia.
  assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Tenho alergia a corante', '> Qual sabor?', 'Camarão']) }), [corante.replace('05/01', '22/12')])
  // A mesma alergia dita de outro jeito em cada conversa é uma linha só, a mais nova.
  const repetida = [...antes(['Aviso que tenho alergia a corante'], { id: 'a1', ate: DIA_22 - 5 * 86_400_000 }), ...antes(['Tenho alergia a corante'])]
  assert.deepEqual(faixa(['Oi'], { anteriores: repetida }), [corante.replace('05/01', '22/12')])
})

await caso('conversa longa: o que ficou além das mensagens carregadas continua valendo', () => {
  const comeco = (falas) => antes(falas, { id: 'hoje' }).map((m) => ({ ...m, id: `comeco-${m.id}` }))
  assert.deepEqual(faixa(['Oi'], { anteriores: comeco(['Pode fazer sem ovo?']) }), ['! Sem ovo: confira os ingredientes'])
  assert.deepEqual(faixa(['Oi'], { anteriores: comeco(['Pode fazer sem ovo?', '# Conversa reaberta por Thatiane', 'Oi']) }), [])
  // A mesma mensagem pelas duas leituras conta uma vez.
  assert.deepEqual(faixa(['Tenho alergia a camarão'], { anteriores: antes(['Tenho alergia a camarão'], { id: 'hoje', ate: AGORA }) }), [CAMARAO])
})

await caso('conversa concluída ou de cadastro bloqueado segue sem faixa', () => {
  const anteriores = antes(['Tenho alergia a camarão'])
  assert.deepEqual(faixa(['Tenho alergia a camarão'], { anteriores, resumo: { situacao: 'Encerrada' } }), [])
  assert.deepEqual(faixa(['Tenho alergia a camarão'], { anteriores, extra: { bloqueio: { motivo: 'teste' } } }), [])
})

await caso('as frases do dia a dia seguem sem acender (#4161)', () => {
  for (const fala of ['Ainda sem resposta?', 'Sem pressa', 'Estou sem troco', 'Oi, bom dia', 'Quanto fica o frete?']) {
    assert.deepEqual(faixa([fala]).filter((l) => l.startsWith('!')), [], fala)
    assert.deepEqual(faixa([fala, ...DEZ]).filter((l) => l.startsWith('!')), [], `${fala} com mais mensagens`)
  }
})

fim()
