/* eslint-disable no-console */
// Prova da #4219: a alergia já dita não some da faixa da conversa. Até aqui a faixa lia as três últimas mensagens da
// cliente: a quarta apagava o aviso, outro aviso tomava o lugar dele e a conversa nova (a da noite é encerrada pela
// rotina) começava sem saber de nada. A faixa é lida no HTML do componente, com a conversa vinda da API. As frases que
// acendem o aviso são da prova-4219-frases-de-restricao.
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
  const motivo = motivoDePrecisar(aberta, AGORA, pausado)
  const outroMotivo = motivo?.chave === 'restricao' ? motivoDePrecisar(aberta, AGORA, pausado, true, [], null, true) : null
  const html = renderToStaticMarkup(createElement(BarraModo, {
    conversa: aberta, anteriores, pausado, agora: AGORA, motivo, outroMotivo,
    acoes: {}, aoAssumir: () => {}, parte: 'aviso',
  }))
  return [...html.matchAll(/<p class="([^"]*)"[^>]*data-aviso-conversa[^>]*>(.*?)<\/p>/g)]
    .map(([, classe, dentro]) => (classe.includes('avisoDeRisco') ? '! ' : '') + dentro.replace(/<svg.*?<\/svg>|<[^>]+>/g, '').trim())
}
const SEM = (itens, dia) => `! Sem ${itens}${dia ? ` (dito em ${dia})` : ''}: confira os ingredientes`
const DITO = (frase, dia = '22/12') => `! Dito em ${dia}: “${frase}”. Confira os ingredientes`
const CAMARAO = SEM('camarão')
const CAMARAO_22 = SEM('camarão', '22/12')
// O que aparece hoje quando a cliente volta com "Oi" depois de dizer isto em 22/12.
const voltou = (...falas) => faixa(['Oi'], { anteriores: antes(falas) })
const DEZ = ['Somos em quatro', '> Anotado!', 'Pode ser para sábado', 'De noite', '> Que horas?', 'Umas 20h', 'No mesmo endereço',
  'Apartamento 12', '> Perfeito', 'Vou pagar no pix', 'Me passa a chave', 'Já vou ver aqui', 'Obrigada viu', '> Eu que agradeço', 'Até sábado']

await caso('"Tenho alergia a camarão" fica na faixa depois de dez mensagens da cliente', () => {
  assert.equal(DEZ.filter((f) => !f.startsWith('> ')).length, 11)
  assert.deepEqual(faixa(['Oi', 'Tenho alergia a camarão', ...DEZ]), [CAMARAO])
  assert.deepEqual(faixa(['Oi', 'Tenho alergia a camarão', ...DEZ], { resumo: { situacao: 'Assumida', assumidaPorUsuarioId: 'u2', assumidaPorNome: 'Thatiane' }, pausado: true }), [CAMARAO])
})

await caso('o que ela não come e o "sem" com ingrediente ficam até a conversa ser concluída', () => {
  for (const [fala, item] of [['Aqui a gente não come glúten', 'glúten'], ['Alergia a soja', 'soja'],
    ['Pode fazer sem ovo?', 'ovo'], ['Tem bolo sem lactose?', 'lactose'],
    ['Não posso comer leite', 'leite']]) {
    assert.deepEqual(faixa([fala, ...DEZ]), [SEM(item)], fala)
  }
  assert.deepEqual(faixa(['Já tive choque anafilático com camarão', ...DEZ]), [CAMARAO])
  // Sem nome que a lista conheça, ou com palavra que ela não conhece, vai a frase.
  for (const fala of ['Estou grávida', 'Não posso comer queijo', 'Alergia a soja, pinoli', 'Pode fazer sem cebola?']) {
    assert.deepEqual(faixa([fala, ...DEZ]), [DITO(fala, '05/01')], fala)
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
  // O segundo aviso é o mesmo que a conversa mostraria sem a alergia.
  for (const fala of ['Vou reclamar no procon', 'Quero falar com a dona']) {
    const semAlergia = faixa(['Oi', '> Oi!', fala])
    assert.equal(semAlergia.length, 1, fala)
    assert.deepEqual(faixa(['Tenho alergia a camarão', '> Anotado!', fala]), [CAMARAO, ...semAlergia], fala)
  }
  // As duas ainda sem resposta: o pedido para a dona também aparece.
  assert.deepEqual(faixa(['Tenho alergia a camarão', 'Quero falar com a dona']), [CAMARAO, ...faixa(['Quero falar com a dona'])])
  // Sem outro aviso, só a alergia: a espera o cabeçalho já diz.
  assert.deepEqual(faixa(['Tenho alergia a camarão']), [CAMARAO])
  assert.deepEqual(faixa(conversa(['Tenho alergia a camarão'], { ate: AGORA - 3 * 3_600_000 })), [CAMARAO])
})

await caso('com vários itens, o nome da alergia declarada vem primeiro', () => {
  assert.deepEqual(faixa(['Pode ser sem ovo?', 'E sem leite', 'Sem castanha também', 'Ah, tenho alergia a camarão']), [SEM('camarão, ovo, leite e castanha')])
  assert.deepEqual(faixa(['Têm alguma massa sem leite?', 'É pra minha esposa, ela não pode lactose']), [SEM('lactose e leite')])
  assert.deepEqual(faixa(['Meu filho tem APLV', 'Pode ser sem ovo?']), [SEM('leite e ovo')])
})

await caso('a faixa lista todos os itens, e o que não está na lista fechada sai com a frase dela', () => {
  assert.deepEqual(faixa(['Tenho alergia a camarão, leite e ovo']), [SEM('camarão, leite e ovo')])
  assert.deepEqual(voltou('Tenho alergia a camarão, leite e ovo'), [SEM('camarão, leite e ovo', '22/12')])
  assert.deepEqual(voltou('Sou alérgica a mostarda, gergelim e amêndoa'), [DITO('Sou alérgica a mostarda, gergelim e amêndoa')])
  assert.deepEqual(faixa(['Tenho alergia a tâmara e camarão']), [DITO('Tenho alergia a tâmara e camarão', '05/01')])
  // Três pedidos de hoje não escondem a alergia de outro dia.
  assert.deepEqual(faixa(['Pode ser sem ovo?', 'E sem leite', 'Sem castanha também'], { anteriores: antes(['Tenho alergia a camarão']) }),
    [SEM('ovo, leite e castanha'), CAMARAO_22])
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
  assert.deepEqual(voltou('Oi, tudo bem? Queria um jantar para sábado, já aviso que tenho alergia a corante'), [DITO('Queria um jantar para sábado, já aviso que tenho alergia a corante')])
  // Comprida demais, começa na oração que diz a alergia.
  assert.deepEqual(voltou('Queria um jantar para oito pessoas no sábado de noite aqui em casa, e já aviso logo que tenho alergia a corante'), [DITO('e já aviso logo que tenho alergia a corante')])
})

await caso('o jeito comum de declarar conta: "muita", "a gente", a pergunta junto, o sintoma e a ordem médica', () => {
  for (const fala of ['Tenho muita alergia a camarão', 'Sou alérgica a camarão o nhoque leva?', 'Sou super alérgica a camarão viu', 'Aqui em casa tem alergia a camarão']) {
    assert.deepEqual(voltou(fala), [CAMARAO_22], fala)
  }
  assert.deepEqual(voltou('Sou celíaca a gente queria saber das massas'), [SEM('glúten', '22/12')])
  assert.deepEqual(voltou('Meu filho tem APLV'), [SEM('leite', '22/12')])
  assert.deepEqual(voltou('Já tive choque anafilático com camarão'), [CAMARAO_22])
  for (const fala of ['Não posso comer queijo', 'O médico proibiu queijo', 'Passo mal com queijo', 'Camarão me faz mal',
    'Sou celíaca e diabética']) {
    assert.deepEqual(voltou(fala), [DITO(fala)], fala)
  }
  // O "sim" à loja vale o que ela perguntou; sem nome que a lista conheça, sai com a pergunta.
  assert.deepEqual(voltou('> Alguém tem alergia a camarão?', 'Sim, minha filha'), [CAMARAO_22])
  assert.deepEqual(voltou('> Alguém tem alergia?', 'Sim, minha filha'), [DITO('Alguém tem alergia? Sim, minha filha')])
  assert.deepEqual(voltou('> Alguém tem alergia ou restrição a algum alimento?', 'Não'), [])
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
  for (const depois of ['mentira', 'Era brincadeira', 'brincadeira kkkk', 'to brincando rs', 'já passou', 'Mas já passou 😊',
    'Não tenho mais alergia a camarão', 'não sou mais alérgica a camarão', 'A alergia a camarão já passou', 'Já posso comer camarão', 'O médico liberou o camarão']) {
    assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Tenho alergia a camarão', depois]) }), [], depois)
    assert.deepEqual(faixa(['Tenho alergia a camarão', depois, ...DEZ]), [], `na mesma conversa: ${depois}`)
  }
  for (const hoje of ['Não tenho mais alergia a camarão', 'Oi, boa tarde! Não sou mais alérgica a camarão, graças a Deus']) {
    assert.deepEqual(faixa([hoje, 'Somos em quatro', 'Pode ser sábado', 'De noite'], { anteriores: antes(['Tenho alergia a camarão', '> Anotado!', 'Obrigada']) }), [], hoje)
  }
  assert.deepEqual(voltou('Tenho alergia a camarão', '> Ainda tem alergia?', 'Já passou'), [])
})

await caso('a loja pergunta se ainda é assim, e a resposta tira o aviso', () => {
  const responde = (dita, loja, resposta) => faixa([`> ${loja}`, resposta, 'Somos em quatro', 'Pode ser sábado', 'De noite'], { anteriores: antes([dita, '> Anotado!', 'Obrigada']) })
  for (const [dita, loja, resposta] of [['Tenho alergia a camarão', 'Oi! Você ainda tem alergia a camarão?', 'Não'], ['Tenho alergia a camarão', 'Ainda tem alergia?', 'Não tenho mais'],
    ['Meu filho não pode leite', 'Ele ainda tem a restrição a leite?', 'não, o pediatra liberou mês passado']]) {
    assert.deepEqual(responde(dita, loja, resposta), [], `${loja} ${resposta}`)
  }
  // Ali o "não" quer dizer que continua, ou responde a outra pergunta. Na dúvida fica, mesmo que a resposta pareça liberar.
  for (const [item, dita, loja, resposta] of [['camarão', 'Tenho alergia a camarão', 'Ainda não pode camarão?', 'Não'], ['camarão', 'Tenho alergia a camarão', 'Continua sem camarão?', 'Sim'],
    ['camarão', 'Tenho alergia a camarão', 'Ainda tem alergia a camarão? Vai querer o nhoque?', 'Não'], ['camarão', 'Tenho alergia a camarão', 'Você ainda tem alergia a camarão?', 'Não, piorou'],
    ['camarão', 'Tenho alergia a camarão', 'Você ainda tem alergia a camarão?', 'Não passou'], ['camarão', 'Tenho alergia a camarão', 'Ainda sem camarão hoje, pode ser frango?', 'Pode sim'],
    ['leite', 'Meu filho não pode leite', 'Ele ainda não pode leite?', 'Pode sim'], ['glúten', 'Sou celíaca', 'Continua sem glúten?', 'Não precisa mais']]) {
    assert.ok(responde(dita, loja, resposta).some((linha) => linha.startsWith(`! Sem ${item}`)), `${loja} ${resposta}`)
  }
})

await caso('o que não desmente: risada, passado e "não" de outro assunto', () => {
  for (const depois of ['kkkk adorei', 'kkkkk', 'Era pra entregar hoje', 'Não quero mais a sobremesa', 'O entregador já passou', 'O pix liberou', 'Não é brincadeira não',
    'Não', 'Nunca é demais avisar', 'Não tenho alergia a leite', 'Minha filha não tem alergia', 'Já posso comer camarão?', 'Não tenho alergia, é intolerância a camarão mesmo',
    'Era mentira que vinha com salada?', 'não tenho mais', 'Não tenho alergia a isso', 'Foi engano',
    // Sem o nome do ingrediente, pode ser de outra alergia; com outro assunto junto, pode ser da outra parte.
    'Não tenho mais alergia', 'Não tenho alergia a nada', 'não sou mais alérgica', 'Minha alergia já passou', 'Mentira kkk to brincando, quero 2']) {
    assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Tenho alergia a camarão', depois]) }), [CAMARAO_22], depois)
    assert.deepEqual(faixa(['Tenho alergia a camarão', depois, ...DEZ]).slice(0, 1), [CAMARAO], `na mesma conversa: ${depois}`)
  }
  for (const falas of [['Tenho alergia a camarão', '> O entregador já passou aí?', 'Já passou'], ['Tenho alergia a camarão', 'Somos em quatro', 'mentira'],
    ['Tenho alergia a camarão', '> Tem mais alguma alergia?', 'Não tenho mais não'], ['Tenho alergia a camarão', '> Fica R$ 200', 'mentira!'],
    ['Minha filha tem alergia a camarão', 'Ele não tem alergia'], ['Tenho alergia a camarão', '> O Pix caiu em dobro?', 'Foi engano']]) {
    assert.deepEqual(faixa(['Oi'], { anteriores: antes(falas) }), [CAMARAO_22], falas.join(' / '))
  }
  for (const depois of ['A alergia passou não', 'Ainda não sarei da alergia']) {
    assert.deepEqual(voltou('Tenho alergia a camarão', depois), [CAMARAO_22, DITO(depois)], depois)
  }
  assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Minha filha tem alergia a camarão', 'Eu não tenho alergia']) }), [CAMARAO_22])
  assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Tenho alergia a camarão e leite', 'Não tenho mais alergia a leite']) }), [CAMARAO_22])
  assert.deepEqual(voltou('Tenho intolerância a glúten', 'Não sou celíaca não'), [SEM('glúten', '22/12')])
  // O pedido que veio depois do "não" não toma o lugar da alergia.
  assert.deepEqual(faixa(['Tenho alergia a camarão', '> Tem mais alguma alergia?', 'Não tenho mais não', 'Pode ser sem ovo?']), [SEM('camarão e ovo')])
})

await caso('o "não" desfaz a alergia de quem falou, mesmo depois de "meu nome é", e a do filho quando é dele', () => {
  const depois = (dita, hoje) => faixa([hoje, 'Somos em quatro', 'Pode ser sábado', 'De noite'], { anteriores: antes([dita, '> Anotado!', 'Obrigada']) })
  assert.deepEqual(depois('Oi, meu nome é Ana, tenho alergia a camarão', 'Não tenho mais alergia a camarão'), [])
  assert.deepEqual(depois('Meu filho tem alergia a leite', 'Meu filho já pode tomar leite'), [])
  assert.deepEqual(depois('Meu filho tem alergia a camarão', 'Não tenho mais alergia'), [CAMARAO_22])
})

await caso('alergia fora da lista de itens não some atrás de um item com nome', () => {
  const corante = '! Dito em 05/01: “Tenho alergia a corante”. Confira os ingredientes'
  assert.deepEqual(faixa(['Tenho alergia a corante', 'Pode ser sem ovo?']), ['! Sem ovo: confira os ingredientes', corante])
  assert.deepEqual(faixa(['Tenho alergia a corante', 'Tem leite?']), [corante])
  assert.deepEqual(faixa(['Tenho alergia', '> A quê?', 'É a camarão']), [CAMARAO])
  // A resposta do sabor não vira o nome da alergia.
  assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Tenho alergia a corante', '> Qual sabor?', 'Camarão']) }), [corante.replace('05/01', '22/12')])
  // A mesma alergia dita de outro jeito em cada conversa é uma linha só, a mais nova.
  const repetida = [...antes(['Aviso que tenho alergia a corante'], { id: 'a1', ate: DIA_22 - 5 * 86_400_000 }), ...antes(['Tenho alergia a corante'])]
  assert.deepEqual(faixa(['Oi'], { anteriores: repetida }), [corante.replace('05/01', '22/12')])
})

// Revisão da PR 4222: calar e apagar só com a frase inteira dizendo isso; na dúvida, a faixa traz a frase dela.
await caso('frase parecida com a que desmente não apaga, e a de outra pessoa também não', () => {
  for (const depois of ['n to brincando', 'to brincando não viu', 'não tem mais?', 'já passou?', 'brincadeira?', 'brincadeira, é sério', 'Ela não tem mais alergia', 'não tenho mais nenhuma alergia',
    'não tenho mais alergia, mas evito', 'Agora posso comer chocolate sem leite', 'Ainda não voltei a comer camarão']) {
    assert.deepEqual(voltou('Tenho alergia a camarão', depois), [CAMARAO_22], depois)
  }
  for (const falas of [['Tenho alergia a camarão', '> Vi sua alergia, anotei!', 'passou!'], ['Tenho alergia a camarão', '> Ainda quer o nhoque mesmo com a alergia?', 'não, obrigada'],
    ['Uma convidada tem alergia a camarão', 'Eu não tenho alergia a camarão'], ['Um dos convidados tem alergia a camarão', 'Eu não tenho alergia'], ['Temos alergia a camarão em casa', 'Meu marido não tem alergia'],
    ['Temos alergia a camarão em casa', 'Ela não tem mais alergia'], ['Minha filha tem alergia a camarão', 'Ele não tem mais alergia'], ['Minha filha tem alergia a camarão', 'Minha sogra vem junto, ela não tem alergia'],
    ['Tenho alergia a camarão', '> Tem mais alguma alergia?', 'Não tenho alergia não'], ['Tenho alergia a camarão', '> Você ainda tem alergia a camarão?', 'Obrigada']]) {
    assert.deepEqual(voltou(...falas), [CAMARAO_22], falas.join(' / '))
  }
  // Nem o que foi dito em outra conversa: "já passou", hoje, pode ser do atraso.
  assert.deepEqual(faixa(['já passou'], { anteriores: antes(['Tenho alergia a camarão']) }), [CAMARAO_22])
  for (const fala of ['Tenho alergia a camarão e a tudo do mar', 'Tenho alergia a camarão mas o pior é a lactose que me mata']) {
    assert.deepEqual(voltou(fala, 'Não tenho mais alergia a camarão'), [DITO(fala)], fala)
  }
  for (const falas of [['Minha filha tem alergia a camarão', 'Ela não tem mais alergia a camarão'], ['Minha filha tem alergia a camarão', 'Não tem mais alergia a camarão'], ['Tenho alergia a camarão', 'kkkk', 'mentira'],
    ['Tenho alergia a camarão, mentira kkk'], ['Tenho alergia a camarão, já passou'], ['Camarão me faz mal. Brincadeira!']]) {
    assert.deepEqual(voltou(...falas), [], falas.join(' / '))
  }
  assert.deepEqual(voltou('Tenho alergia a camarão', 'Voltei a comer camarão e passei mal de novo'), [CAMARAO_22, DITO('Voltei a comer camarão e passei mal de novo')])
})

await caso('"não" e "era" perto da palavra não calam a alergia', () => {
  for (const fala of ['ninguem me respondeu sou alergica a camarao o nhoque leva?', 'Não tenho alergia a nada, só camarão', 'Restrição alimentar: camarão', 'Sou superalérgica a camarão', 'Obs: tenho alergia a camarão, favor não colocar',
    'Não é intolerância, é alergia a camarão', 'A Sofia é alérgica a camarão tem problema?', 'Aqui em casa todo mundo tem alergia a camarão']) {
    assert.deepEqual(voltou(fala), [CAMARAO_22], fala)
  }
  for (const fala of ['Descobri que era celíaca ano passado', 'Sou celíaca a gente queria saber das massas']) assert.deepEqual(voltou(fala), [SEM('glúten', '22/12')], fala)
  assert.deepEqual(faixa(['Passei mal com o camarão que comprei, tenho alergia']), [DITO('Passei mal com o camarão que comprei, tenho alergia', '05/01')])
})

await caso('os nomes só aparecem quando dizem tudo; senão, a faixa traz a frase dela', () => {
  for (const fala of ['Sou alérgica a camarão. Minha filha é alérgica a kiwi', 'Minha filha é alérgica a leite e eu a camarão', 'Sou alérgica não coloca camarão', 'Eu não tenho alergia, mas minha filha tem a leite', 'Camarão não me faz bem',
    'Se eu comer camarão eu morro', 'Não posso nem chegar perto de camarão', 'Meu endócrino liberou doce só com xilitol']) {
    assert.deepEqual(voltou(fala), [DITO(fala)], fala)
  }
  for (const [loja, resposta] of [['Alguém tem alergia?', 'sim, camarão e jabuticaba'], ['Você tem alergia a camarão ou lichia?', 'sim'], ['Alguém tem alergia?', 'minha filha de 3 anos'], ['Alguém tem alergia?', 'eu não, mas minha filha tem'],
    ['Alguém tem alergia?', 'Não, só minha filha'], ['Alguém tem alergia?', 'sim, camarão e queria 2 nhoques']]) {
    assert.deepEqual(voltou(`> ${loja}`, resposta), [DITO(`${loja} ${resposta}`)], `${loja} ${resposta}`)
  }
  // O prato e a pergunta de outra coisa não viram o nome da alergia.
  assert.deepEqual(voltou('> Hoje temos nhoque de camarão. Tem alguma alergia?', 'Sim'), [DITO('Tem alguma alergia? Sim')])
  for (const prato of ['peixe', 'peixe com purê']) assert.deepEqual(voltou('Minha filha tem alergia', '> Qual prato?', prato), [DITO('Minha filha tem alergia')], prato)
  assert.deepEqual(voltou('> Alguém tem alergia?', 'boa noite', 'minha filha, camarão'), [CAMARAO_22])
  assert.deepEqual(voltou('Sou alérgica a', '> Oi', 'frutos do mar'), [SEM('frutos do mar', '22/12')])
  for (const falas of [['> Alguém tem alergia?', 'Não, tem camarão?'], ['> Alguém tem alergia?', 'Não, obrigada'], ['> Você quer o nhoque de camarão?', 'não'], ['O médico dela liberou a carne']]) assert.deepEqual(voltou(...falas), [], falas.join(' / '))
})

await caso('duas alergias fora da lista aparecem as duas, numa linha por dia; a repetida, uma vez', () => {
  assert.deepEqual(voltou('Framboesa me dá alergia', 'Amora me dá alergia'), ['! Dito em 22/12: “Amora me dá alergia” e “Framboesa me dá alergia”. Confira os ingredientes'])
  assert.deepEqual(faixa(['Framboesa me dá alergia'], { anteriores: antes(['Amora me dá alergia']) }), [DITO('Framboesa me dá alergia', '05/01'), DITO('Amora me dá alergia')])
  assert.deepEqual(voltou('Tenho alergia', 'Tenho alergia a corante', 'Aviso que tenho alergia a corante'), [DITO('Aviso que tenho alergia a corante')])
  // A fila ainda diz camarão: a linha do outro dia não repete o nome.
  assert.deepEqual(faixa(['Tenho alergia a camarão', 'mentira kkk'], { anteriores: antes(['Tenho alergia a camarão']) }), [CAMARAO])
  // A mesma mensagem nas duas leituras conta uma vez.
  const desmentida = ['Tenho alergia a camarão', 'mentira', ...DEZ]
  assert.deepEqual(faixa(desmentida, { anteriores: antes(desmentida, { id: 'hoje', ate: AGORA }) }), [])
  assert.deepEqual(voltou('Não posso camarão e tenho alergia a corante', 'Tenho alergia a corante'), ['! Dito em 22/12: “Tenho alergia a corante” e “Não posso camarão e tenho alergia a corante”. Confira os ingredientes'])
})

await caso('mensagem enorme e repetida não trava a fila nem a faixa, e a faixa traz só o começo', () => {
  const [linha] = voltou(`Tenho alergia a corante${' e isso vale para tudo que a gente pede'.repeat(20)}`)
  assert.ok(linha.startsWith('! Dito em 22/12: “Tenho alergia a corante e isso') && linha.endsWith('…”. Confira os ingredientes') && linha.length < 260, linha)
  for (const texto of ['não '.repeat(1000), `avisar ${'avisar '.repeat(24)}`, `${'eu '.repeat(1200)}x`, `alergia${' '.repeat(4000)}x`, 'camarão, '.repeat(400)]) {
    const inicio = performance.now()
    faixa([texto, `> ${texto}`, texto], { anteriores: antes([texto]) })
    assert.ok(performance.now() - inicio < 1500, `${texto.slice(0, 20)}: ${Math.round(performance.now() - inicio)} ms`)
  }
})

await caso('conversa longa: o que ficou além das mensagens carregadas continua valendo', () => {
  const comeco = (falas) => antes(falas, { id: 'hoje' }).map((m) => ({ ...m, id: `comeco-${m.id}` }))
  assert.deepEqual(faixa(['Oi'], { anteriores: comeco(['Pode fazer sem ovo?']) }), ['! Sem ovo: confira os ingredientes'])
  assert.deepEqual(faixa(['Oi'], { anteriores: comeco(['Pode fazer sem ovo?', '# Conversa reaberta por Thatiane', 'Oi']) }), [])
  // A mesma mensagem pelas duas leituras conta uma vez.
  assert.deepEqual(faixa(['Tenho alergia a camarão'], { anteriores: antes(['Tenho alergia a camarão'], { id: 'hoje', ate: AGORA }) }), [CAMARAO])
})

await caso('a mesma pessoa: o contato no mesmo canal ou o cadastro; o número que trocou de dono, não', async () => {
  const { conversasDaPessoa } = await import('../src/dominio/restricaoDita.js')
  const de = (id, resto = {}) => ({ ...conversa(['Oi'], { id }), ...resto })
  const hoje = de('hoje', { clienteId: 'ana' })
  const ids = (outras, aberta = hoje) => conversasDaPessoa(aberta, [aberta, ...outras]).map((c) => c.id)
  assert.deepEqual(ids([de('sem-cadastro'), de('mesma', { clienteId: 'ana' })]).sort(), ['mesma', 'sem-cadastro'])
  assert.deepEqual(ids([de('dono-antigo', { clienteId: 'bia' })]), [], 'mesmo número, outro cadastro')
  assert.deepEqual(ids([de('outro-canal', { clienteId: 'ana', canal: 'Site', contato: 'visita-1' })]), ['outro-canal'])
  assert.deepEqual(ids([de('outra-pessoa', { contato: '5511911111111' })]), [])
  assert.deepEqual(ids([], { ...hoje, temAnteriores: true }), ['hoje'], 'a própria, quando a tela não carregou o começo dela')
  // Sem prazo também é sem teto: a vigésima quinta conversa para trás ainda conta.
  const muitas = Array.from({ length: 25 }, (_, i) => de(`c${i}`, { ultimaEm: new Date(DIA_22 - i * 86_400_000).toISOString() }))
  assert.equal(ids(muitas).length, 25)
  assert.equal(ids(muitas)[0], 'c0', 'as mais novas primeiro')
})

await caso('conversa concluída ou de cadastro bloqueado segue sem faixa', () => {
  const anteriores = antes(['Tenho alergia a camarão'])
  assert.deepEqual(faixa(['Tenho alergia a camarão'], { anteriores, resumo: { situacao: 'Encerrada' } }), [])
  assert.deepEqual(faixa(['Tenho alergia a camarão'], { anteriores, extra: { bloqueio: { motivo: 'teste' } } }), [])
})

// Terceira e quarta revisões da PR 4222. Em cada linha, o que a faixa tem de dizer ("nada", ou um trecho dela) e a conversa: "|" separa as mensagens, "||" a
// conversa de 22/12 da de hoje, "> " é a loja e "…" são três mensagens de outro assunto. "= " pede que não haja outra linha.
const semAcento = (texto) => texto.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase()
const erram = (tabela) => tabela.trim().split('\n').filter((linha) => {
  const [quer, dialogo] = linha.split(' :: ')
  const [hoje, antigas] = dialogo.replace('…', '| quero 2 nhoques | qual o valor? | pode ser pra hoje').split(' || ').map((parte) => parte.split(' | ')).reverse()
  const linhas = semAcento(faixa(hoje, { anteriores: antigas ? antes(antigas) : [] }).filter((aviso) => aviso.includes('ingredientes')).join(' / '))
  if (quer === 'nada') return linhas !== ''
  return (quer.startsWith('= ') && linhas.includes(' / ')) || quer.replace(/^= /, '').split(' + ').some((trecho) => !linhas.includes(semAcento(trecho)))
})
const DIALOGOS = {
  'de quem é a alergia, e o que o "não" e o "já passou" desfazem': `
diab :: sou diabética | > Tem alguma alergia? | não tenho alergia || oi
lactose :: tenho intolerância a lactose | > E alergia, tem? | não tenho alergia não || oi
camar :: sou alérgica a camarão | > E a ovo, tem alergia? | não tenho alergia não || oi
camar :: sou alérgica a camarão | > E a ovo, tem alergia? | a ovo não tenho alergia || oi
camar :: camarão me faz mal | não tenho alergia a camarão, só passo mal || oi
camar :: camarão me faz mal | mas não tenho alergia || oi
camar :: sou alérgica a camarão e intolerante a lactose | não tenho mais intolerância || oi
lactose :: sou alérgica a camarão e intolerante a lactose | não tenho mais alergia || oi
gluten :: sou celíaca | > Tem alergia? | não tenho alergia || oi
camar :: Tenho alergia a camarão | não tenho alergia, foi engano meu || oi
camar :: Tenho alergia a camarão | > Anotado! | não tenho alergia a camarão não, era teste || oi
camar :: Tenho alergia a camarão | > Você tem alergia a camarão mesmo? | não tenho alergia || oi
nada :: tenho intolerância a lactose | não tenho mais intolerância a lactose || oi
camar :: camarão me faz mal | agora posso comer camarão || oi
ovo :: alergia a ovo | > É você que tem alergia? | não, eu não tenho alergia, é minha filha || oi
ovo :: alergia a ovo | eu não tenho alergia || oi
nada :: alergia a ovo | não tenho mais alergia a ovo || oi
nada :: alergia a ovo | já passou || oi
camar :: sou alérgica a camarão | minha irmã também era, mas a alergia dela passou || oi
camar :: sou alérgica a camarão | a alergia da Julia passou || oi
camar :: sou alérgica a camarão | a alergia do meu irmão sumiu || oi
ovo :: minha filha é alérgica a ovo | a alergia dela passou || oi
camar :: sou alérgica a camarão | a minha alergia passou || oi
camar :: semana passada comi camarão e me deu alergia, mas já passou || oi
camar :: comi camarão ontem e fiquei toda empolada | mas já passou || oi
camar :: passei mal comendo camarão | já passou || oi
camar :: to com alergia a camarão, to toda vermelha | já passou || oi
camar :: to com alergia a camarão, tá coçando tudo | já passou || oi
camar :: alergia a camarão, to passando mal | já passou || oi
camar :: tive alergia a camarão | já passou || oi
camar :: tive alergia a camarão || oi
nada :: tive alergia a leite quando era bebê || oi
nada :: tinha alergia a leite || oi
nada :: Tenho alergia a camarão | já passou || oi
nada :: Tenho alergia a camarão, mentira kkk || oi
lactose :: alergia não, intolerância a lactose || oi
lactose :: não tenho alergia, intolerância a lactose || oi
nada :: não tenho alergia, intolerância, nada || oi
nada :: não tenho alergia nem intolerância a nada || oi
nada :: não tenho alergia, nem intolerância a lactose || oi
ovo :: eu não tenho alergia mas o Pedro tem a ovo || oi
ovo :: > Alguém tem alergia? | eu não, mas a Julia tem a ovo || oi
camar :: > Alguém tem alergia? | minha nora que tem a camarão || oi
eu :: > Alguém tem alergia? | ninguém, só eu || oi
eu :: aqui ninguém tem alergia, só eu || oi
filha :: > Você tem alergia? | eu não, é minha filha || oi
nada :: > Alguém tem alergia? | eu não, e minha filha também não || oi
nada :: não tenho alergia, e minha filha também não || oi
nada :: não tenho alergia, a entrega é hoje? || oi
nada :: não tenho alergia, a loja tem estacionamento? || oi
nada :: > Alguém tem alergia? | não, ninguém | a Julia tem uma dúvida || oi`,
  'quando os nomes não dizem tudo, a faixa traz a frase dela': `
vem do mar :: sou alérgica a camarão, tudo que vem do mar
frutose :: sou intolerante a lactose, meu marido a frutose
frutose :: intolerância a lactose e frutose
caseina :: sou alérgica a caseína
tudo :: tenho alergia a camarão, tudo que tem casca
lula :: tenho alergia a camarão, lula e essas coisas
Sem camarao :: Tenho alergia a camarão, tudo bem?
Sem camarao :: Tenho alergia a camarão, quero uma lasanha
amendoim :: oi tudo bem então eu queria ver com vocês sobre a encomenda do sábado que vai ser o aniversário do meu pai e a gente vai receber umas vinte pessoas aqui em casa e eu queria saber se dá pra fazer aquela lasanha grande que vocês fizeram no natal porque todo mundo gostou e também avisar que eu tenho alergia a amendoim e meu irmão a castanha
amendoim :: então moça é o seguinte a gente vai fazer uma festa aqui em casa no sábado com umas trinta pessoas da família toda e eu queria encomendar umas lasanhas e uns nhoques e uns molhos também mas preciso que não tenha nada de castanha nem nada parecido porque meu sobrinho pequeno se comer amendoim ele passa muito mal e vai parar no hospital`,
  'recusa, sintoma e doença, e o que só parece': `
Sem camarão :: não poso com camarão || oi
caseína :: não posso com caseína || oi
frutose :: não posso com frutose || oi
do mar :: tenho alergia a camarão, do mar não como || oi
níquel :: não posso com níquel || oi
tartrazina :: tartrazina me dá coceira || oi
não como mais :: passei mal com camarão uma vez daí não como mais || oi
nada :: comi a lasanha de queijo e fiquei de barriga cheia
nada :: comi o fígado acebolado de vocês ontem, adorei
nada :: tô de cama hoje, quero frango assado
nada :: tô com dor de garganta, quero nhoque com queijo
nada :: eu não tenho alergia a camarão não …
casca :: tenho alergia a camarão, nada que tenha casca || oi
pinoli :: tenho alergia a camarão, meu marido não come pinoli || oi
lactose :: passei mal com a lasanha que pedi, tem lactose?
camar :: Já passei mal com camarão. O molho de vocês leva?
camar :: Passei mal com camarão uma vez, daí não como mais
amendoim :: Minha filha já passou mal com amendoim. Os doces que comprei têm amendoim?
camar :: Passei mal com camarão uma vez | Quero a marmita que pedi sexta
leite :: passei mal com a torta que pedi, não tolero leite
vegetariana :: passei mal com a torta que pedi, sou vegetariana
nada :: Passei mal com o camarão de vocês ontem || oi
gluten :: sou celiaca | é brincadeira viu, não posso comer nada || oi
camar :: Tenho alergia a camarão | era brincadeira, não tenho alergia não || oi
leite :: minha filha não se dá bem com leite || oi
castanha :: minha boca coça com castanha || oi
leite :: leite n me faz bem || oi
lactose :: to de dieta sem lactose por ordem médica || oi
camar :: minha filha teve alergia com camarão || oi
nada :: me dá três tortas de frango || oi
nada :: me dá mais uma de frango || oi
nada :: camarão me dá água na boca || oi
camar :: camarão me dá gastura || oi
camar :: camarão me dá um troço || oi
nada :: sem crise, pode ser a de queijo || oi
nada :: to gripada e com dor de garganta, tem caldo de frango? || oi
nada :: to com dor de garganta queria um caldo de frango || oi
leite :: leite me dá dor de barriga || oi
queijo :: toda vez que como queijo fico com dor de cabeça || oi
camar :: comi camarão, fiquei toda empolada || oi
glúten :: sou celiaca | refiz os exames e não sou celiaca || oi
glúten :: sou celiaca | descobri que não sou celiaca || oi
cebola :: tira a cebola por favor
cebola :: não coloca cebola
azeitona :: não gosto de azeitona
nada :: vou retirar a torta de frango às 18h
nada :: não gosto de esperar, quero a de frango
lactose :: tem lactose? pq eu passo mal
camar :: tem camarão? tenho alergia || oi
nada :: não sou vegetariana || oi
funghi :: tenho alergia a dipirona, e tambem a funghi || oi
mar :: sou alérgica a camarão, fruto do mar em geral || oi
marido :: tenho alergia a camarão, meu marido nao pode nada do mar || oi
nada :: assim eu passo mal kkkk que foto linda
nada :: essa lasanha de queijo me mata kkkk
camar :: camarão me mata kkkk || oi
nada :: eu não tenho alergia a camarão não || oi
frutose :: tenho intolerância a frutose || oi
niquel :: tenho alergia a níquel || oi
tartrazina :: sou alérgica a tartrazina || oi
nora :: minha nora é alérgica, o genro também || oi
cebola :: tira a cebola, por favor …
cebola :: não coloca cebola …
azeitona :: não gosto de azeitona …
nada :: não gosto da de frango
nada :: não precisa tirar a cebola
nada :: esqueci de tirar o frango do freezer
nada :: que horas vou retirar o nhoque de camarão?
nada :: retira o frango hoje às 18h
coentro :: ninguém aqui come coentro …
coentro :: odeio coentro …
camar :: como de tudo menos camarão …
cebola :: não quero com cebola …
porco :: porco não …
nada :: tem de frango não?
camar :: não me dou com camarão || oi
amendoim :: amendoim é veneno pra mim || oi
nada :: minha médica amou a torta de frango
nada :: a reação dele com a lasanha de queijo foi ótima
camar :: fui parar no hospital depois do camarão || oi
nada :: to de barriga cheia, a lasanha de queijo tava ótima
gordura :: tenho problema no fígado, não posso gordura || oi
morango :: morango me deixa toda vermelha || oi
castanha :: castanha fecha a minha garganta || oi
kiwi :: kiwi me dá coceira || oi
camar :: sou alrgica a camarão || oi
leite :: restrição aqui em casa: leite || oi
nada :: restrição de horário: só de noite
cancer :: minha mãe trata câncer || oi
imunossuprimida :: sou imunossuprimida || oi
leite :: a aniversariante não pode leite || oi
nada :: não posso com cartão, só pix
nada :: tivemos um problema com a torta de queijo
camar :: tenho problema com camarão || oi
leite :: sou intolerante ao leite, poso com requeijão? || oi
lactose :: tenho entolerancia a lactose || oi
camar :: minha prima tem alergia a camarão, então tudo menos camarão || oi
camar :: tenho alergia a camarão, amor || oi
ovo :: tem ovo? tenho alergia || oi
camar :: então moça é o seguinte a gente vai fazer uma festa aqui em casa no sábado com umas trinta pessoas da família toda e eu queria encomendar umas lasanhas e uns nhoques e uns escondidinhos só que a minha filha tem alergia a camarão || oi
Sem ovo e camarao :: tenho alergia a ovo e camarão || oi`,
  'a resposta à pergunta da loja': `
genro :: > Alguém tem alergia? | meu genro || oi
aniversariante :: > Alguém tem alergia? | a aniversariante || oi
nada :: > Alguém tem alergia? | só o pix || oi
nada :: > Alguém tem alergia? | só o pix
nada :: > Vai retirar o camarão hoje? | sim
nada :: > Quer um bolo de chocolate? | não
nada :: > Quer suco de laranja? | não
nada :: > Quer pizza de queijo? | não
nada :: > Vai com queijo? | não, quero com requeijão
nada :: > Quer com camarão? | não, me vê o de carne
nada :: > Tivemos um problema com a torta de queijo, tudo bem? | sim
nada :: > Tivemos um problema com o queijo, pode ser amanhã? | sim
Sem ovo :: > Alergia a glúten, leite ou ovo? | sim, ovo || oi
nada :: > Com ou sem queijo? | com
Sem leite :: tenho alergia | > Qual seria? | leite || oi
Sem leite :: tenho alergia | > Certo! Qual é a alergia? | a leite || oi
Sem leite :: tenho alergia | > A que ingrediente? | leite || oi
pinoli :: tenho alergia | > Qual seria? | pinoli || oi
nada :: > Quer de queijo ou de frango? | não, quero de carne
nada :: > Hoje estamos sem camarão | sem problema
nada :: > Estamos sem frango hoje, tudo bem? | sim
nada :: > Vai retirar a torta de frango hoje? | sim
nada :: > Quer o molho separado? | não
nada :: > O de camarão acabou, pode ser o de frango? | não
nada :: > Quer evitar fila e pagar agora o nhoque de camarão? | sim
nada :: > Alguma alergia ou restrição? | é aniversário da minha mãe || oi
cebola :: > Posso tirar a cebola? | sim
cebola :: > Quer que eu tire a cebola da torta de frango? | sim
pimenta :: > Vai com pimenta? | não
Sem cebola :: > Com ou sem cebola? | sem
camar + leite :: > Você tem alergia a camarão? | sim, e a leite
ovo :: > Você ou alguém da casa tem alergia? | ovo | > É você? | não, eu não tenho alergia, é meu marido
camar :: sou alergica | > a camarão? | sim …
ovo :: > Você tem alguma alergia? | tenho sim | > A quê? | ovo …
pinoli :: > Você tem alguma alergia? | tenho sim | > A quê? | pinoli …
leite :: > Você tem alergia a leite? | alergia não, intolerância || oi
camar :: > Tem alergia a camarão? | alergia não, mas passo mal || oi
nada :: > Tem alergia a camarão? | não, sem alergia || oi
nada :: > Tem alergia a camarão? | não, nem intolerância || oi
vegan :: > Alguma restrição alimentar? | somos veganos || oi
nada :: > Quer com queijo ou requeijão? | não
nada :: > Você pediu de frango com queijo, certo? | não, pedi de carne
bacon :: > Posso mandar com bacon ou prefere sem? | sem por favor
nada :: > Pra quantas pessoas? Alguém tem alergia? | pra sábado, aniversário da minha filha
nina :: > Alguém tem alergia? | ninguem aqui tem alergia, so a Nina a ovo || oi
creme :: esse molho leva leite? | > Leva sim, creme de leite | ah então não posso …
nada :: > Troco o queijo por requeijão? | não
nada :: > Mais queijo? | não
nada :: > Vai com pimenta? | não entendi
nada :: > Alguém tem alergia? | é na casa da minha mãe || oi
nada :: > Quer o ravioli de queijo? | não
camar :: > Algum problema com camarão? | problema sim moça
nada :: > Vai retirar a torta de frango amanhã? | não, tira a minha dúvida
camar :: > Alguém tem restrição? | tudo menos camarão
joao :: > Alguém tem alergia? | quem tem é o João || oi
nada :: > Alguém tem alergia? | só o pix mesmo || oi
Sem camarao :: > Você tem alergia a quê exatamente? | camarão || oi
Sem camarao :: > Você tem alergia? Alguém da casa? | sim, camarão | não tenho alergia, é meu marido || oi
“Quer que eu tire a cebola :: > Quer que eu tire a cebola da torta de frango? | sim
Sem ovo: :: > Você tem alergia a glúten, leite ou ovo? | sim, ovo`,
  'a loja confere se ainda tem, e "pode pôr"': `
Sem camarão (dito :: sou alérgica a camarão || > Tem mais alguma alergia? | não tenho mais alergia
Sem camarão (dito :: tenho alergia a camarão || sem alergias …
camar :: tenho alergia a camarão | não tenho mais aquela alergia || oi
Sem camarão :: tenho alergia a camarão | pode por camarão || oi
Sem leite :: sou intolerante a leite | não tenho alergia a leite || oi
nada :: sou alergica a camarão || > Ana, você ainda tem alergia a camarão? | não
nada :: sou alergica a camarão || > A alergia a camarão continua? | não
nada :: sou alergica a camarão || > Você ainda tem alergia a camarão? | tenho não
nada :: sou alergica a camarão || > Vi aqui que vc tem alergia a camarão, certo? | não, não tenho
nada :: sou alergica a camarão || > Você tem alergia a camarão, certo? | não tenho mais
nada :: sou alergica a camarão || > Vi que você tem alergia a camarão, ainda tem? | não
nada :: sou alergica a camarão || > Da última vez você disse que tem alergia a camarão. Ainda tem? | não tenho mais
nada :: sou alergica a camarão || > Você ainda tem aquela alergia a camarão? | não tenho mais
nada :: sou alergica a camarão || > Você ainda tem alergia a camarão? | não, pode mandar com camarão
nada :: sou alergica a camarão || > Ainda tem alergia? | melhorei, como de tudo agora
nada :: tenho alergia a camarão || > Ainda tem a alergia? | graças a Deus não
nada :: sou alergica a camarão || > Você ainda tem alergia a camarão? Só pra confirmar | não tenho mais
nada :: sou alergica a camarão || > Ainda tem alergia a camarão, Ana? | não
nada :: sem cebola | pensando bem pode por cebola …
cebola :: sem cebola | pode por cebola? …
camar :: tenho alergia a camarão | pode por camarão
camar :: sou alergica a camarão || > Ainda tem alergia? | melhorei
camar :: sou alergica a camarão || > Ainda tem alergia? | pode mandar
camar :: sou alergica a camarão || > Você tem mais alguma alergia além do camarão? | não
camar :: sou alergica a camarão || > Você tem alergia só a camarão, certo? | não
camar :: minha filha tem alergia a camarão || > Vi aqui que você tem alergia a camarão, certo? | não
camar :: sou alergica a camarão || > Vi que você tem alergia a camarão, ainda tem? | sim
camar :: sou alergica a camarão || > Vi que você tem alergia a camarão, ainda tem? | não sei
nada :: sou alérgica a camarão || > Ainda tem alergia? | não tenho mais, graças a Deus
camar :: sou alérgica a camarão || > Ainda tem alergia? | graças a Deus
camar :: sou alérgica a camarão || > Ainda tem alergia? | não tenho mais? | oi
cebola :: sem cebola e sem alho | pode por alho sim …
camar :: sem camarão por causa da alergia da minha filha | pode por camarão …
cebola :: sem cebola | ainda não pode por cebola …
lactose :: quero a lasanha sem lactose | não pode vir com lactose …
lactose :: quero a lasanha sem lactose | não pode mandar com lactose …
lactose :: quero a lasanha sem lactose | ainda não pode ir com lactose …
camar :: minha filha não come camarão | pode mandar a de camarão …
minha filha :: o da minha filha sem queijo | > E o seu? | pode por queijo sim …
cebola :: uma sem cebola | > E a outra? | pode por cebola …
nada :: sem cebola | pode pôr cebola …
nada :: sem cebola | pode deixar a cebola …
nada :: sem cebola | pode vir com cebola sim …
camar :: sou alérgica a camarão || > Vi que você tem alergia a camarão, ainda tem? | ainda não como de tudo
camar :: sou alérgica a camarão || > Vi que você tem alergia a camarão, ainda tem? | Não, não pode mandar com camarão
camar :: sou alérgica a camarão || > Vi que você tem alergia a camarão, ainda tem? | Pode mandar tudo
nada :: sou alérgica a camarão || > Vi que você tem alergia a camarão, ainda tem? | não, pode mandar com camarão
nada :: sou alérgica a camarão || > Vi que você tem alergia a camarão, ainda tem? | como de tudo agora`,
  'a segunda alergia soma, e a pergunta da loja entra na frase': `
Sem leite e camarão :: > Alguma alergia? | sim, camarão | > Alguém mais? | minha mãe, leite || oi
Sem leite e camarão :: > Alguma alergia? | camarão | > Mais alguma? | leite também || oi
Sem ovo e camarão :: sou alérgica a camarão | > Só camarão? | não, ovo também || oi
Sem amendoim e camarão :: tenho alergia a camarão | > Só camarão mesmo? | isso, e amendoim || oi
Sem amendoim e camarão :: minha filha tem alergia a camarão | e meu filho a amendoim || oi
Sem amendoim e camarão :: minha filha tem alergia a camarão | o pai dela a amendoim || oi
Sem camarão e ovo :: tenho alergia a camarão | esqueci, ovo também || oi
Sem camarão e amendoim :: tenho alergia a camarão | ah, e amendoim || oi
Sem camarão e ovo :: eu já tinha alergia a camarão, agora é a ovo também || oi
mofo e camarão :: tenho alergia a poeira, mofo e camarão || oi
= Sem camarão (dito :: tenho alergia a camarão | > Anotado! Mais alguma coisa? | 2 de queijo || oi
= Sem camarão (dito :: tenho alergia a camarão | > Mais alguma coisa? | sim, queijo || oi
= Sem camarão (dito :: tenho alergia a camarão | > Só isso? | isso, e uma de frango || oi
= Sem camarão (dito :: tenho alergia a camarão | > Mais alguém? | não, só eu || oi
= Sem camarão (dito :: tenho alergia a camarão | > Só camarão? | sim || oi
= Sem camarão (dito :: tenho alergia a camarão || > Mais alguém? | meu marido, queijo
nada :: quero 2 de camarão | > Mais alguém? | meu marido, frango || oi
Sem camarão (dito :: tenho alergia a poeira, mofo, e camarão || oi
faz mal e ovo também :: camarão me faz mal | e ovo também || oi
nada do mar e ovo :: não posso com camarão nem nada do mar | e ovo || oi
= camarão me faz mal” :: camarão me faz mal | e quero uma de frango || oi
Sem camarão (dito :: minha filha tem alergia a camarão | e eu quero a de frango || oi
nada :: sem cebola | e meu filho a de frango || oi
nada :: eu prefiro camarão | e meu filho a frango || oi
A massa leva ovo, tem problema? tem sim :: > A massa leva ovo, tem problema? | tem sim, sou alérgica || oi
Vocês têm alguma alergia? sim, pode :: > Vocês têm alguma alergia? Posso confirmar o pedido? | sim, pode
Sem camarão: :: > Quer com ou sem camarão? | pode ser sem por favor`,
  'a brincadeira, a alergia de outra pessoa e a conversa em volta': `
camar :: sou alérgica a camarão | > E a sobremesa, pode ter amendoim? | pode, não tenho alergia || oi
camar :: sou alérgica a camarão | > Anotado! Mais alguma? | não tenho alergia não || oi
camar :: tenho alergia a camarão | o resto pode, não tenho alergia || oi
camar :: tenho alergia a camarão || > Oi Ana! A de hoje leva queijo, tudo bem? | tudo bem, não tenho alergia
camar :: tenho alergia a camarão | errei, não tenho alergia || oi
camar :: tenho alergia a camarão | fiz o teste, não tenho outra alergia || oi
camar :: tenho alergia a camarão | será que a alergia já passou || oi
nada :: tenho alergia a camarão | mentira, não faz mal || oi
ovo :: > Você ou alguém da casa tem alergia? | ovo | eu não tenho alergia a ovo || oi
ovo :: minha filha tem alergia a ovo | eu não tenho alergia a ovo || oi
camar :: tenho alergia a camarão | tô zoando kkk não tenho alergia || oi
nada :: 😂, brincadeira || oi
nada :: tenho alergia a camarão | 😂, brincadeira || oi
ovo :: minha filha é alérgica a ovo, não esquece senão eu brigo kkk | brincadeira || oi
alérgico :: sou alérgica a camarão, podia ter desconto pra alérgico né kkk | to brincando, quero 2 de frango || oi
comi camarão :: comi camarão ontem e me deu alergia | a alergia já passou || oi
amendoim :: minha filha teve alergia ao amendoim ontem | > E ela tá bem? | tá sim, a alergia passou || oi
= Sem camarão (dito :: tenho alergia a camarão | > Só isso mesmo? | só isso, não tenho alergia a outra coisa || oi
= Sem camarão (dito :: tenho alergia a camarão | não tenho alergia a outra coisa || oi
camar :: tenho alergia a camarão | > Ok! Vai querer sobremesa? | não tenho alergia a nada || oi
camar :: tenho alergia a camarão | confundi, não tenho mais nenhuma alergia || oi
camar :: tenho alergia a camarão | não tenho mais alergia né || oi
camar :: tenho alergia a camarão | tô brincando, não quero camarão || oi
ovo :: alergia a ovo | eu não tenho alergia a ovo || oi
ovo :: minha filha é alérgica a ovo então por favor não pode ir nada com ovo | brincadeira || oi
camar :: tenho alergia a camarão | mentira, vcs são aqui do lado! || oi
camar :: tenho alergia a camarão | > Anotado! | mentira, vcs entregam no morumbi? || oi
lactose :: tenho intolerância a lactose | é brincadeira viu, tudo leva queijo || oi
nada :: tenho alergia a camarão | era brincadeira || oi
camar :: tenho alergia a camarão | Mentira kkk to brincando, quero 2 || oi
camar :: tenho alergia a camarão | era brincadeira, agora falando sério || oi
camar :: tenho alergia a camarão | mentira, não pode mandar com camarão || oi
camar :: tenho alergia a camarão | mentira, pode mandar com camarão || oi
nada :: tenho alergia a camarão | brincadeira! desculpa || oi
camar :: sou alérgica a camarão | a alergia da Ju passou || oi
“tenho alergia” :: tenho alergia | lasanha de frango || oi
“sou alérgica” :: sou alérgica | moro no centro || oi
comer :: não tenho alergia a glúten, mas não posso comer || oi
camar :: minha filha é alérgica a camarão, tá com falta de ar | já passou || oi
camar :: tenho alergia a camarão, tô em crise de alergia | já passou || oi
camar :: sou alérgica a camarão e a garganta tá fechando | passou || oi
camar :: Oi, boa noite! Tenho alergia a camarão | a minha alergia passou || oi
camar :: tenho alergia a camarão | > Anotado! | tô brincando, não manda camarão || oi
nada :: tenho alergia a camarão | > Anotado! | tô brincando || oi
massas e pães :: tenho intolerância a lactose, massas e pães || oi`,
  'o que parece comida que faz mal, e o sintoma com o nome do prato': `
nada :: o site me deu problema, quero 2 de frango
nada :: o cartão me deu problema, pode ser no pix? é a lasanha de queijo
nada :: a de queijo, me deu ruim aqui no pix
nada :: me deu ruim aqui, não vou conseguir buscar a torta de frango
nada :: esse nhoque de queijo me deixou mal acostumada
nada :: me dá um bolinho de queijo
nada :: passei mal de tanto rir com a torta de frango
nada :: fiquei vermelha de vergonha, esqueci de buscar a torta de frango
nada :: faz mal se eu buscar mais tarde a de frango?
nada :: não faz mal, pode ser a torta de frango mesmo
nada :: qual a placa do motoboy da torta de frango?
nada :: proibido estacionar aí, como pego a torta de frango?
nada :: essa lasanha de queijo me destrói a dieta
nada :: não me dou bem com o aplicativo, quero a torta de frango
nada :: minha mãe teve reação de choro com a torta de frango
nada :: ele teve uma reação tão boa com a lasanha de queijo
nada :: a dra mandou evitar sair, pode entregar a torta de frango?
nada :: fui pro hospital visitar minha mãe, quero a torta de frango
nada :: minha médica amou a torta de frango
camar :: não faz mal comer camarão? || oi
leite hoje :: não posso comer nada com leite hoje, tô com alergia || oi
com leite :: não posso comer hoje nada com leite || oi
depois incha :: faz mal pra ela comer queijo, depois incha || oi
depois das 10 :: me faz mal comer ovo depois das 10 || oi
camar :: camarão me deu problema no estômago || oi
na pele :: camarão me dá problema na pele || oi
toda vermelha :: comi camarão e fiquei toda vermelha || oi
me deu azia :: me deu azia o molho de tomate || oi
camar :: me deu um troço quando comi camarão || oi
problema :: leite, queijo, tudo isso me dá problema || oi
inchei :: comi camarão ontem e inchei toda || oi
reação :: minha filha teve reação com a torta de amendoim || oi
hospital :: fui parar no hospital com risoto de camarão || oi
gastro :: minha gastro mandou cortar molho de tomate || oi
queria saber :: já passei mal com camarão e queria saber se o nhoque de vocês leva || oi
passei mal :: passei mal com camarão uma vez quero a lasanha de vcs || oi
passei mal :: passei mal com o camarão de vocês e não posso mais comer || oi
me deu ruim :: comi camarão num restaurante ontem à noite e me deu ruim || oi
respirar :: camarão me dá problema pra respirar || oi
única coisa :: a única coisa que me dá ruim é camarão || oi
leite e ovo :: me dá problema: camarão, leite e ovo || oi
problema sério :: me deu um problema sério com camarão || oi
hospital :: me deu um negócio com a torta de camarão, fui parar no hospital || oi
se tiver :: me dá ruim se tiver camarão || oi
última vez :: camarão, da última vez, me deu ruim || oi
nada :: me dá um negócio de queijo aí
nada :: me deu um problema e não vou conseguir ir, guarda a torta de frango
nada :: queijo não aparece, me dá problema quando clico
quando come ovo :: meu filho fica mal quando come ovo || oi
fico mal :: fico mal com camarão || oi
nada :: fica mal embalado o queijo?
nada :: a torta fica ruim com queijo ou com frango?
nada :: fiquei mal com a entrega atrasada da torta de frango
nada :: o molho de tomate ficou bem vermelhinho, lindo
nada :: o camarão ficou vermelhinho no ponto
vermelho :: o rosto dele ficou vermelho com camarão || oi
nada :: meu marido teve uma reação maravilhosa com a lasanha de queijo
muito forte :: ela teve uma reação muito forte com a torta de amendoim || oi
troca por frango :: camarão me faz mal troca por frango || oi
leite de soja :: leite me faz mal troca por leite de soja || oi
nada :: faz mal trocar a de frango pela de queijo?
nada :: faz mal congelar a lasanha de queijo de novo?
nada :: faz mal comer amanhã a torta de frango?
nada :: passei mal hoje, não vou conseguir buscar a lasanha de queijo
nada :: minha mãe passou mal, cancela a torta de frango por favor
nada :: minha mãe passou mal me cancela a torta de frango por favor
nada :: o médico mandou evitar sair me entrega a lasanha de queijo
nada :: é proibido estacionar aí quando for buscar a torta de frango?
nada :: me manda a placa da moto que vem com a torta de queijo
nada :: fiquei vermelha de vergonha com a torta de frango no chão kkk
nada :: minha barriga tá roncando, manda coxinha de frango
nada :: minha barriga tá roncando, manda 2 de frango
nada :: faz mal comer amanhã o camarão que sobrou?
nada :: fui comprar o camarão e me deu ruim aqui no pix
nada :: queijo me deu problema no site
nada :: to aqui na frente, placa ABC1D23, vim buscar a torta de frango
nada :: vcs fecha todo domingo? queria a torta de frango
nada :: me dá bolinha de queijo também
nada :: o dr Paulo pediu 50 coxinhas de frango
nada :: minha nutri mandou parabéns pela torta de frango
nada :: to com coceira de ansiedade kkk quero a de camarão
nada :: o site da loja me deu problema com a torta de queijo
nada :: comi a torta de frango e deu problema no cartão
proibiu :: minha médica proibiu a torta de queijo || oi
ficar longe :: o médico mandou eu ficar longe de molho de tomate || oi
foi a torta :: passei mal, acho que foi a torta de camarão || oi
empolada :: a lasanha de camarão me deixou empolada || oi
empolada :: me deixou empolada a lasanha de camarão || oi
troço :: me deu um troço quando comi o camarão que pedi aí || oi
deu ruim :: da ultima vez q comi camarão deu ruim rs, melhor de frango || oi
tudo isso :: leite, queijo, tudo isso me dá problema, quero a de frango || oi`,
  'o que parece recusa': `
nada :: a de queijo não pode hoje? só amanhã?
nada :: não consigo ver a de camarão no cardápio
nada :: quanto tempo dura a lasanha de queijo fora da geladeira?
nada :: tira de queijo e coloca de frango
nada :: lembra de tirar a torta de frango do freezer
nada :: pode retirar o queijo amanhã?
nada :: tem frango? sem pressa
nada :: ninguém come tanto queijo assim, me vê a pequena
Restrição alimentar :: a coxinha veio sem catupiry
Restrição alimentar :: a lasanha de queijo chegou sem o molho
Restrição alimentar :: o nhoque vem com molho ou sem molho?
Restrição alimentar :: não posso comer agora, guarda a de queijo pra mim até as 19h
tirar a cebola :: não esquece de tirar a cebola
tirar a azeitona :: lembra de tirar a azeitona da minha pf
retira a cebola :: retira a cebola por favor, é pra hoje 19h
retirar a azeitona :: pode retirar a azeitona?
pra tirar :: a torta de frango vem com azeitona? se vier pede pra tirar pfv
pra tirar :: vem com azeitona? dá pra tirar?
quero sem :: vem com azeitona? quero sem
nada :: tira uma de queijo por favor, vou querer só 2
nada :: pode tirar uma de frango do pedido?
nada :: veio tudo menos o molho
nada :: chegou tudo menos o queijo ralado
nada :: posso tirar o molho do pote e esquentar no microondas?
nada :: não gosto de molho pronto, por isso compro o de vcs
nada :: não coloca o molho na massa, manda separado
nada :: ninguém gosta mais de queijo que eu kkk
nada :: ninguém come tanto queijo quanto eu
embala separado :: não coloca camarão, embala separado
camar :: não gosto de camarão. a salada vem separada?
ninguém come :: aqui ninguém come camarão, acho que a gente vai querer a de frango
nada :: aqui ninguém come mais queijo que a gente
ninguém aqui :: ninguém aqui come mais camarão acho que a gente enjoou
camar :: não manda camarão, por favor
nada :: não manda a de frango hoje
nada :: não manda a torta de camarão, manda a de frango
nada :: não manda ainda a lasanha de queijo, tô saindo
nada :: não coloca o molho, pode vir separado
cebola :: me entrega tudo menos a cebola`,
  'o "sim" com outra palavra, e a pergunta dupla da loja': `
camar :: > Você tem alergia a camarão? | infelizmente sim || oi
camar :: > Você é alérgica a camarão? | infelizmente sou || oi
nada :: > Você tem alergia a camarão? | muito obrigada || oi
camar :: > Você tem alergia a camarão? | com certeza || oi
camar :: > Você tem alergia a camarão? | pior que tenho || oi
camar :: > Você tem alergia a camarão? | eu não, a Ju tem || oi
infelizmente :: > Você tem alergia? | infelizmente || oi
nada :: > Você tem alergia a camarão? | claro que não || oi
camarão e leite :: > Você tem alergia a camarão e leite? | sim, principalmente camarão || oi
nada :: > Alguma alergia ou restrição? | é pro aniversário da minha mãe || oi
nada :: > Alguma alergia? E qual sabor? | frango || oi
nada :: > Alguma alergia? E qual sabor? | 2 de frango e uma de queijo || oi
meu filho :: > Alguma alergia? E qual sabor? | meu filho tem a camarão || oi
camar :: > Alguma alergia? E qual sabor? | sim, camarão || oi
camar :: > Alguma alergia? E qual sabor? | a camarão || oi
lactose :: > Alguma alergia? E qual sabor? | lactose || oi
camar :: > Tem alguma alergia? Se sim, qual? | camarão || oi
camar :: > Alguém tem alergia ou restrição a algum alimento? | > Para quantas pessoas vai ser? Assim eu indico a quantidade certa. | camarão || oi`,
  'o segundo item dito de outro jeito também soma': `
Sem ovo e castanha :: tenho alergia a ovo | > Certo | castanha também não || oi
Sem ovo e castanha :: tenho alergia a ovo | > Certo | ah, e castanha tb não posso || oi
Sem ovo e castanha :: tenho alergia a ovo | > Certo | e evita castanha tbm || oi
Sem ovo e amendoim :: tenho alergia a ovo | > Certo | ja q ta anotando, amendoim tb || oi
Sem ovo e castanha :: tenho alergia a ovo | nem castanha || oi
nem lactose, esqueci de falar :: trigo eu n posso | nem lactose, esqueci de falar || oi
Sem camarão e ovo :: não como camarão | nem ovo | …
= Sem ovo (dito :: tenho alergia a ovo | > Certo | quero uma torta de frango, camarão também || oi
Sem camarão + frango :: minha mãe é alérgica a frango | eu sou a camarão || oi
Sem ovo + frango :: minha mãe é alérgica a frango | e meu filho é a ovo || oi
Sem trigo + milho tb nao da :: sou alergica a trigo | > Temos massa de milho | milho tb nao da, alergia kkk | …
Sem lactose + vai cebola :: tenho intolerancia a lactose | > Certo | vai cebola? n posso, alergia | …
= Sem camarão :: tenho alergia a camarão | quero a torta de frango, lembra que tenho alergia | …
= Sem camarão :: tenho alergia a camarão | tem camarão na torta? tenho alergia | …
Sem peixe + Camarão pode? nao :: alergia a peixe | > Camarão pode? | nao, camarão tb nao | …
= Sem peixe :: alergia a peixe | > Camarão pode? | pode sim | …
nada :: > Acabou a de carne, de frango pode? | não | …`,
  'a recusa com o item na frente, e o que só parece recusa ou sintoma': `
camarão eu não como, ok? :: camarão eu não como, ok? | …
alho nao como de jeito nenhum :: alho nao como de jeito nenhum | …
azeitona aqui a gente não gosta :: azeitona aqui a gente não gosta | …
nada :: camarão eu não como muito | …
nada :: camarão eu não como hoje | …
queijo não, ta? :: queijo não, ta? | …
nada :: queijo não? | …
nada :: queijo não, obrigada | …
amendoim me manda pro hospital :: amendoim me manda pro hospital || oi
nada :: quero mandar pro hospital um pão de queijo || oi
nada :: o preço do camarão ta proibitivo, vou de frango | …`,
  'só a mensagem inteira, com o nome do ingrediente, diz que a alergia acabou': `
camar :: tenho alergia a camarão || > Além do camarão, tem alergia a mais alguma coisa? | não, não tenho alergia | …
camar :: tenho alergia a camarão || > Além do camarão, tem alergia a mais alguma coisa? | não tenho alergia a nada | …
camar :: tenho alergia a camarão | > Anotado! Mais alguma coisa? | não tenho mais alergia a nada | …
camar :: tenho alergia a camarão | > Anotado! | capricha hein, to brincando kkk | …
camar :: tenho alergia a camarão | > Anotado! | quero 50 marmitas, tô brincando kkk | …
leite :: tenho alergia a leite | > Leite de coco pode? | pode, não tenho alergia a leite de coco | …
leite :: tenho alergia a leite || não tenho alergia a leite de soja | …
camar :: sou alérgica a camarão | comi ontem e inchei toda | > Nossa, tá melhor? | tô sim, a alergia já passou | …
leite :: minha filha tem alergia a leite | > E o irmão? | não tem mais alergia | …
leite :: minha filha tem alergia a leite | > E o irmão? | não tem mais alergia a leite | …
camar :: > Tem alguma alergia? | sou alérgica a camarão | > Mais alguma? | não tenho mais alergia a nada | …
camar :: > Tem alguma alergia? | sou alérgica a camarão | > Mais algum ingrediente que você não possa? | não tenho mais alergia a nada | …
camar :: > Tem alguma alergia? | sou alérgica a camarão | > Só camarão? | não tenho mais alergia a nada | …
camar :: tenho alergia a camarão | > E a leite? | fiz o teste, não tenho alergia | …
camar :: tenho alergia a camarão | moça sumiu | …
camar :: meu marido não come camarão | > Ok! E você? | pode mandar com camarão | …
nada :: tenho alergia a camarão | não tenho mais alergia a camarão || oi
nada :: tenho alergia a camarão | Oi, boa tarde! Não tenho mais alergia a camarão, graças a Deus || oi
nada :: tenho alergia a camarão | era brincadeira, desculpa || oi
nada :: tenho alergia a camarão | tô zoando kkk não tenho alergia a camarão || oi
nada :: tenho alergia a camarão | não tenho mais aquela alergia a camarão || oi
nada :: sou alérgica a camarão | refiz os exames e não tenho alergia a camarão || oi
nada :: sou alérgica a camarão | descobri que não tenho alergia a camarão || oi
nada :: sou alérgica a camarão | não tenho mais alergia a camarão, pode mandar com camarão || oi
camar :: sou alérgica a camarão | não tenho mais alergia a camarão né || oi
camar :: sou alérgica a camarão | não tenho mais alergia a camarão? || oi
camar :: sou alérgica a camarão e a leite | não tenho mais alergia a camarão, pode mandar com leite || oi
camar :: sou alérgica a camarão | a alergia a camarão da Ju passou || oi
camar :: sou alérgica a camarão | a alergia a camarão dela passou || oi
camar :: sou alérgica a camarão | ela não tem mais alergia a camarão || oi
camar :: meu marido é alérgico a camarão | ela não tem mais alergia a camarão || oi
camar :: lá em casa a gente tem alergia a camarão | ela não tem mais alergia a camarão || oi
camar :: minha filha é alérgica a camarão | a alergia a camarão da Ju passou || oi
camar :: camarão me deu alergia ontem | a alergia a camarão já passou || oi
camar :: a alergia a camarão voltou | a alergia a camarão já passou || oi
camar :: Tenho alergia a camarão. Já passou. Quero 2 tortas || oi
camar :: sou alérgica a camarão | não tenho mais alergia a camarão, mas pode mandar com camarão não || oi
nada :: tenho alergia a camarão | não tenho mais alergia a camarão, desculpa viu || oi
nada :: tenho alergia a camarão | era brincadeira, não tenho alergia a camarão || oi
camar :: > Você ainda tem alergia a camarão? | não, não pode mandar com camarão | …
camar :: sou alérgica a camarão | > Ainda tem alergia a camarão? | não, não pode mandar com camarão || oi
ovo :: alergia a ovo | eu não tenho alergia a ovo || oi`,
  'a correção, a segunda alergia e a de outra pessoa somam': `
amendoim :: tenho alergia a camarão | não tenho alergia a camarão, na verdade é a amendoim | …
amendoim :: tenho alergia a camarão | não tenho alergia a camarão, mas sim a amendoim | …
amendoim :: tenho alergia a camarão | não tenho alergia a camarão, quis dizer amendoim | …
meu marido :: não tenho alergia a camarão, e sim meu marido | …
camar + amendoim :: tenho alergia a camarão | > Anotado, sem camarão! | não, é amendoim, não camarão | …
= Sem camarão :: tenho alergia a camarão | > Anotado, sem camarão! | não, é frango | …
= Sem amendoim e camarão :: tenho alergia a camarão | era brincadeira, é a amendoim || oi
= Sem leite e camarão :: tenho alergia a camarão | errei, é leite || oi
= Sem camarão (dito :: tenho alergia a camarão, quero 2 de frango | > Só isso? | guaraná e queijo coalho || oi
Sem camarão e ovo :: tenho alergia a camarão | > Anotado! Mais alguma coisa? | e ovo || oi
Sem camarão e ovo :: tenho alergia a camarão | > Anotado! Mais alguma coisa? | sim, e a ovo || oi
Sem camarão e ovo :: tenho alergia a camarão | > Anotado! Mais alguma coisa? | sim, a ovo também || oi
Sem camarão (dito + “frango também” :: tenho alergia a camarão | > Anotado! Mais alguma coisa? | frango também || oi
= Sem leite (dito :: minha filha tem alergia a leite | a outra com camarão || oi
= Sem leite (dito :: quero uma de frango pra minha filha, ela tem alergia a leite | > E você? | camarão || oi
Sem camarão (dito + e minha filha leite :: tenho alergia a camarão | > É pra quem? | e minha filha leite || oi
= Sem leite (dito :: tenho alergia a leite | > Era a torta de camarão? | não, é ovo || oi
Sem camarão e leite :: > Alguém tem alergia? | tenho | > A quê? | camarão | e leite || oi
Sem camarão, leite e ovo :: tenho alergia a camarão | e a leite | e a ovo || oi
Sem camarão e amendoim :: tenho alergia a camarão | > Anotado! Mais alguma coisa? | amendoim tbm || oi
= Sem camarão e ovo (dito :: quero a torta de queijo, tenho alergia a camarão | > Anotado! Mais alguma coisa? | ovo também || oi
frutos do mar + camar :: tenho alergia a camarão | > Só camarão ou frutos do mar em geral? | frutos do mar em geral || oi
Sem leite e camarão :: tenho alergia a camarão | e minha filha leite || oi
Sem ovo e leite :: minha filha tem alergia a leite | a outra a ovo || oi
Sem camarão e leite :: minha filha tem alergia a leite | > E você? | camarão || oi
minha filha q tem :: > Tem alguma alergia? | eu não, minha filha q tem || oi
leite :: meu filho superou a alergia a leite, minha filha ainda tem || oi
Sem leite: + a de camarão :: quero a de frango, sou alérgica a leite | > Anotado! Mais alguma? | sim, a de camarão | …
= Sem camarão :: quero a marmita de frango, sou alérgica a camarão | > Certo! Só arroz ou arroz e feijão? | só arroz | …`,
  'a faixa diz todo nome que a fila diz': `
cebola + Sem lactose :: Da última vez veio sem lactose e deu super certo. Quero igual, só tira a cebola
cebola + Sem glúten :: da outra vez veio sem glúten, quero igual | > Certo! | e sem cebola por favor
molho + Sem glúten :: vem com glúten ou sem glúten? | > Tem glúten | entendi, quero a de frango sem molho
camar + cebola :: Camarão eu não como, obrigada. Quero a de frango sem cebola | …
Sem camarão (dito + cebola :: tenho alergia a camarão || tem leite de soja? sem cebola
Sem glúten e lactose :: não como glúten, lactose pode`,
  'o ingrediente dito em mensagem curta, depois da alergia, soma': `
= Sem leite e camarão (dito :: > Tem alguma alergia? | camarão | > Só camarão? | não, leite também || oi
= Sem glúten e camarão (dito :: > Oi! Alguma restrição alimentar? | sim, camarão | > Somente camarão? | glúten também || oi
= Sem camarão e leite (dito :: tenho alergia | > A camarão? | sim, e a leite || oi
= Sem amendoim e castanha (dito :: tenho alergia a castanhas | > Só castanha? | amendoim || oi
= Sem camarão e amendoim (dito :: sou alérgica a camarão | amendoim || oi
= Sem camarão e amendoim (dito :: sou alérgica a camarão | *amendoim || oi
= Sem camarão e ovo (dito :: tenho alergia a camarão | > E a ovo? | também || oi
= Sem camarão e ovo (dito :: > Tem alguma alergia? | camarão | > Mais alguma coisa? | e ovo || oi
= Sem camarão e leite (dito :: > Tem alguma alergia? | camarão | > E a leite? | sim || oi
= Sem camarão e leite (dito :: > Tem alguma alergia? | camarão | > Leite também? | tenho sim || oi
= Sem camarão e leite (dito :: > Tem alguma alergia? | camarão | > A leite também? | com certeza || oi
= Sem lactose e glúten (dito :: sou celíaca e lactose também || oi
= Sem ovo e leite (dito :: meu bebe tem aplv e ovo || oi
= Sem glúten (dito :: sou celíaca | > Temos de frango e de carne sem glúten | carne || oi
= Sem leite (dito :: tenho alergia | e a leite || oi
= Sem leite (dito :: tenho alergia | > A quê? | leite também || oi
Sem camarão + “leite e derivados” :: sou alérgica a camarão | > Anotado! | leite e derivados || oi
Sem camarão + “ah, esqueci do leite” :: sou alérgica a camarão | > Anotado! | ah, esqueci do leite || oi
Sem camarão + “um pouco de leite também” :: sou alérgica a camarão | > Anotado! | um pouco de leite também || oi
Sem camarão + “leite, ovo” :: sou alérgica a camarão | > Anotado! | leite, ovo || oi
Sem camarão + “e meu marido carne” :: sou alérgica a camarão | e meu marido carne || oi
Restrição alimentar + Sem camarão (dito :: tenho alergia a camarão || leite
Sem camarão (dito + “leite também, tá?” :: tenho alergia a camarão | quero 2 | leite também, tá? || oi
= “tenho alergia: pinoli” :: tenho alergia | pinoli || oi
Sem camarão (dito + “não esquece do leite” :: tenho alergia a camarão | não esquece do leite || oi
Sem camarão (dito + “com certeza leite também” :: tenho alergia a camarão | com certeza leite também || oi
Sem leite (dito + “ah, e ovo” :: tenho alergia a leite | quero 2 | > Só leite? | ah, e ovo || oi
Sem camarão (dito + “leite também não” :: tenho alergia a camarão | quero a torta | leite também não || oi
= Sem camarão e leite (dito :: tenho alergia a camarão | > Vai querer a de frango? | leite || oi
= “meu marido é alérgico e passa mal. camarão também”. Confira :: meu marido é alérgico e passa mal | quero 2 | camarão também || oi
Sem camarão (dito + “leite também” :: tenho alergia a camarão | quero 2 | > Qual sabor? | leite também || oi`,
  'o que ela pede depois da alergia não soma': `
= Sem camarão (dito :: sou alérgica a camarão | > Ok! Vai querer a de frango? | sim, e a de carne também || oi
= Sem camarão (dito :: sou alérgica a camarão | > Ok! Pode ter ovo? | sim, e leite também || oi
= Sem camarão (dito :: sou alérgica a camarão | > E ovo, pode? | ovo pode sim || oi
= Sem camarão (dito :: sou alérgica a camarão | > Ok, anotado! | a massa leva ovo? || oi
= Sem camarão (dito :: sou alérgica a camarão | > Com cebola? | quero, com cebola || oi
= Sem camarão (dito :: sou alérgica a camarão | > Ok! Mais alguma coisa? | um pão de alho || oi
= Sem camarão (dito :: sou alérgica a camarão | > Ok! Mais alguma coisa? | doce de leite || oi
= Sem camarão (dito :: sou alérgica a camarão | > Ok! Mais alguma coisa? | leite ninho || oi
= Sem camarão (dito :: sou alérgica a camarão | > Ok! Mais alguma coisa? | macarrão alho e óleo || oi
= Sem camarão (dito :: sou alérgica a camarão | > Ok! | cebola à parte || oi
= Dito em 22/12: “tenho alergia” :: tenho alergia | quero a de frango || oi
= Dito em 22/12: “tenho alergia” :: tenho alergia | > Ok! Mais alguma coisa? | 2 de queijo || oi
= Dito em 22/12: “tenho alergia” :: > Vai querer a de frango? | tenho alergia || oi
= Sem camarão (dito :: tenho alergia a camarão | > Vai querer? | carne também || oi
= Sem camarão (dito :: tenho alergia a camarão | a leite não || oi
= Sem camarão (dito :: tenho alergia a camarão | ela toma leite || oi
= Sem camarão (dito :: tenho alergia a camarão | pedi ovo também || oi
= Sem camarão (dito :: tenho alergia a camarão | o café com leite || oi
= Sem camarão (dito :: tenho alergia a camarão | > A de frango? | carne também || oi
= Sem camarão (dito :: tenho alergia a camarão | também não tenho alergia a leite || oi
= Sem camarão (dito :: tenho alergia a camarão | oi | quero 2 | pix | apto 12 | leite também || oi`,
  'a alergia dita sem o nome leva o ingrediente que veio antes ou depois': `
= “quero sem ovo. Alergia? é” :: quero sem ovo | > Alergia? | é || oi
= “tem camarão na torta? tenho alergia” :: tem camarão na torta? | > Tem sim | tenho alergia || oi
= “Quer com camarão? não, tenho alergia” :: > Quer com camarão? | não, tenho alergia || oi
= camarão :: camarão | > Alergia? | é || oi
= Queijo à parte? :: > Queijo à parte? | nem à parte, alergia || oi
= Sem camarão (dito :: tenho alergia a camarão | > É alergia mesmo? | é || oi
= “tenho alergia grave. camarão” :: tenho alergia grave | camarão || oi
= camarão :: tenho uma alergia alimentar | a camarão || oi
= canela :: tenho alergia || oi | > Oi! A quê mesmo? | canela
= Sem camarão (dito :: tenho uma restrição | > Qual? | camarão || oi
= Dito em 22/12: “tenho uma restrição” :: tenho uma restrição || oi
nada :: tenho restrição de horário || oi
nada :: sem camarão por favor | > É alergia? | não, só não gosto || oi
= “tenho alergia” :: quero sem cebola || tenho alergia | oi
= “tenho alergia” :: gosto de camarão | tenho alergia || oi
= Sem ovo (dito :: quero sem ovo | > É alergia a ovo? | sim || oi
= “quero sem ovo. É alergia? sim, e a leite” :: quero sem ovo | > É alergia? | sim, e a leite || oi
= “quero sem cebola. Queijo à parte? tenho alergia” :: quero sem cebola | > Queijo à parte? | tenho alergia || oi
= Sem camarão (dito :: quero sem cebola | > Alguém tem alergia? | sim, camarão || oi`,
  'a resposta que não é um "não" à pergunta de alergia acende': `
= Sem soja (dito :: > Algo que não possa? | soja || oi
= “Alguém tem alergia? uma pessoa” :: > Alguém tem alergia? | uma pessoa
nada :: > Alguém tem alergia? | uma pessoa || oi
= Sem leite (dito :: > Alguém tem alergia? | uma pessoa | leite || oi
= Sem leite (dito :: > Alguém tem alergia? | uma pessoa | > A quê? | leite || oi
= Sem leite (dito :: > Alguém tem alergia? | uma pessoa | > Quem? | minha irmã, a leite || oi
= Sem leite (dito :: > Alguém tem alergia? | sim, mas leve | > A quê? | leite || oi
= Sem leite (dito :: > Alguém tem alergia? | vou ver aqui | > Ok! | tem sim, leite || oi
= “Alguém tem alergia? tem sim, a Bia, leite” :: > Alguém tem alergia? | vou ver aqui | tem sim, a Bia, leite || oi
= “Alguém tem alergia? um pouco de leite” :: > Alguém tem alergia? | um pouco de leite || oi
= “nada de camarão” :: > Alguém tem alergia? | nada de camarão || oi
leite :: > Alguém tem alergia? | leite não dá || oi
= “Alguém tem alergia? 👍” :: > Alguém tem alergia? | 👍
nada :: > Alguém tem alergia? | deixa eu perguntar | não
nada :: > Alguém tem alergia? | vou ver aqui | > Ok! | ninguém
nada :: > Alguém tem alergia? | não | > Ótimo! Qual sabor? | camarão
nada :: > Alguém tem alergia? | zero
nada :: > Alguém tem alergia? | não, obrigada
nada :: > Alguém tem alergia? | Ok
nada :: > Alguém tem alergia? | pix
nada :: > Alguém tem alergia? | pra sábado
nada :: > Sem alergias, certo? | certo
nada :: > Ninguém tem alergia, né? | é
nada :: > Sem alergias, certo? | 👍
= Sem camarão (dito :: > Alguém tem alergia a camarão? | acho que sim || oi
nada :: > Alguém tem alergia? | bom
= “Camarão tá liberado? não” :: > Camarão tá liberado? | não
nada :: > Alguém tem alergia? | kkkk
= “Posso mandar camarão? não” :: > Posso mandar camarão? | não
nada :: > Alguém tem alergia? | natal
= “Alguém tem alergia? não sei” :: > Alguém tem alergia? | não sei
nada :: > Alguém tem alergia? | lasanha
nada :: > Alguém tem alergia? | tudo bem
nada :: > Alguém tem alergia? | pode ser
nada :: > Nenhuma alergia, certo? | certo
nada :: > Não tem alergia, certo? | certo
nada :: > Alguém tem alergia? | nunca tive
= “Alguém tem alergia? nunca comi” :: > Alguém tem alergia? | nunca comi
nada :: > Tem algum dia que não pode? | quarta
= Sem camarão (dito :: > Tem alergia a camarão? | é moça || oi
= Restrição alimentar :: > Alguém tem alergia? | leite não tenho
nada :: > Alguém tem alergia? | quero a que tem
nada :: > Alguém tem alergia? | meu aniversário
= Sem camarão (dito :: > Tem alergia a camarão? | é grave || oi
= Sem camarão (dito :: > Tem alergia a camarão? | seríssima || oi
= Sem camarão (dito :: > Você tem alergia a camarão? | também || oi
nada :: > Tem alergia a leite? | nada de leite || oi
= Sem camarão (dito :: > Você tem alergia a camarão, certo? | exato || oi
= Sem camarão (dito :: > Alguém tem alergia a camarão? | lá em casa tem || oi
= Sem camarão (dito :: > Alguém tem alergia a camarão? | claro que tenho || oi
nada :: > Alguém tem alergia? E quantas pessoas são? | umas vinte
= Sem camarão (dito :: > Tem alguma coisa que vocês não podem comer? | camarão || oi
= Sem camarão (dito :: > Alguém tem alergia? | um momento | > ok | sim, camarão || oi
= Sem camarão (dito :: > Alguém tem alergia? | já te falo | > ok | sim, camarão || oi
= “Alguém tem alergia? tem sim” :: > Alguém tem alergia? | quantas pessoas servem? | tem sim || oi
nada :: > Alguém tem alergia? | vou ver aqui | > Vai querer refri? | sim
= Sem camarão (dito :: > Alguém tem alergia? | uma pessoa | > A quê, por favor? | camarão || oi
nada :: > Alguém tem alergia? | quero 2 de frango | > Anotado! | sim, pode mandar
= “Alergia a ovo? alergia mesmo” :: > Alergia a ovo? | alergia mesmo || oi`,
  'a reação grave e a alergia escrita com erro': `
camarão :: fui parar no hospital por causa do camarão || oi
camarão :: camarão me levou pra upa || oi
camarão :: parei no hospital das clínicas por causa do camarão || oi
camarão :: fiquei mal hoje que comi camarão || oi
camarão :: senti mal estar depois do camarão || oi
camarão :: comi camarão e tive que ir no médico || oi
camarão :: assim que como camarão fico mal || oi
camarão :: camarão me dá troço || oi
lactose :: tenho intoleracia a lactose || oi
camar :: sou alegrica a camarao || oi
fruto do mar :: tenho alergia a fruto do mar || oi
= “comi camarão e me senti mal” :: comi camarão e me senti mal
= “logo que como camarão me sinto mal” :: logo que como camarão me sinto mal || oi
= “camarão me faz inchar” :: camarão me faz inchar
= “tem que ser livre de glúten” :: tem que ser livre de glúten
= “camarão é upa na certa” :: camarão é upa na certa || oi
= “minha mãe vetou camarão” :: minha mãe vetou camarão || oi
= “comi camarão e empipoquei toda” :: comi camarão e empipoquei toda
= “leite também eu não posso” :: leite também eu não posso || oi
= “meu ige pra camarão é alto” :: meu ige pra camarão é alto || oi
= “camarão deixa minha boca dormente” :: camarão deixa minha boca dormente || oi
= “comi o camarão, me mandou pra upa” :: comi o camarão, me mandou pra upa || oi
= “quero a torta de frango, azeitona eu não gosto” :: quero a torta de frango, azeitona eu não gosto
= Sem lactose: :: quero a torta zero lactose | quero 2 de frango | rua das flores 10 | pix`,
  'o "sem" separado do verbo, e o "sem" que é de outra coisa': `
Restrição alimentar :: tem camarão no risoto? | quero sem | vcs conseguem?
Restrição alimentar :: a torta tem ovo? | queria sem | vc faz?
Restrição alimentar :: queria sem vc colocar cebola
nada :: Fica sem graça sem vocês kkk`,
  'o que ela volta atrás acende de novo, e o "acho" não apaga': `
Sem leite (dito :: tenho alergia a leite | acho que não tenho mais alergia a leite || oi
Sem leite (dito :: tenho alergia a leite | acho q não tenho mais alergia a leite || oi
Sem leite (dito :: tenho alergia a leite | acho que já posso tomar leite || oi
= Sem camarão :: tenho alergia a camarão || > Você ainda tem alergia a camarão? | não | tenho sim, a camarão
Sem camarão :: tenho alergia a camarão || > Você ainda tem alergia a camarão? | não | ops, tenho sim
Sem camarão :: tenho alergia a camarão || > Você ainda tem alergia a camarão? | não | sim
Sem camarão :: tenho alergia a camarão || > Você ainda tem alergia a camarão? | não | opa, sim
Sem camarão :: tenho alergia a camarão || > Você ainda tem alergia a camarão? | não | > Não tem mais? | tenho
nada :: tenho alergia a camarão || > Você ainda tem alergia a camarão? | não | > Ótimo! Quer fazer o pedido? | sim
nada :: tenho alergia a camarão || > Você ainda tem alergia a camarão? | não | > Ótimo! Tem troco? | tenho
nada :: tenho alergia a camarão || > Você ainda tem alergia a camarão? | não | > Certeza? | sim
Sem camarão (dito :: tenho alergia a camarão | não tenho mais alergia a camarão, mentira kkk || oi
Sem camarão (dito :: tenho alergia a camarão | não tenho mais alergia a camarão | mentira kkk || oi
cogumelo :: alergia a cogumelo | era brincadeira | brincadeira nada, é sério || oi
nada :: tenho alergia a camarão | era brincadeira, não tenho alergia a camarão || oi
leite :: minha filha tem alergia a leite | > E o seu filho? | ele tinha | não tem mais alergia a leite || oi
“Pode vir camarão então? não” :: > Pode vir camarão então? | não
nada :: tenho alergia a camarão | não tenho mais alergia a camarão || sim
nada :: tenho alergia a camarão | brincadeira, não tenho alergia a camarão || oi
= Sem camarão (dito :: tenho alergia a camarão | era brincadeira | brincadeira nada, tenho || oi
= Sem camarão (dito :: tenho alergia a camarão | não tenho mais alergia a camarão | é sério || oi
nada :: tenho alergia a camarão | não tenho alergia a camarão, era brincadeira || oi
nada :: tenho alergia a camarão | não tenho alergia a camarão | era brincadeira || oi
= Sem camarão (dito :: tenho alergia a camarão | não tenho mais alergia a camarão | tenho ainda || oi
= Sem camarão (dito :: tenho alergia a camarão | não tenho mais alergia a camarão | ainda tenho || oi
= Sem camarão (dito :: tenho alergia a camarão | não tenho mais alergia a camarão | > Ok! | mentira, tenho || oi
nada :: tenho alergia a camarão | não tenho mais alergia a camarão | > Fica R$ 200 | brincadeira! || oi
nada :: tenho alergia a camarão | não tenho mais alergia a camarão | > Ok! Já tem o endereço? | não tenho ainda || oi
nada :: alguém aqui tem alergia a leite | > E o seu filho? || não tem mais alergia a leite | quero 2 de frango | rua das flores 10 | pix
Sem camarão (dito :: tenho alergia a camarão | não tenho mais alergia a camarão | > Ok! | quero 2 | ops, tenho sim || oi`,
  'o que só parece sintoma ou recusa não acende, e o sintoma com o nome do prato acende': `
nada :: você me deu troco errado, a torta de frango era 50 | …
nada :: o banco me deu problema, mando o valor da torta de frango já já | …
nada :: meu forno me deu problema, como esquento a lasanha de frango? | …
nada :: meu forno me deu problema com a torta de queijo | …
nada :: me manda pro hospital, quero frango com batata | …
nada :: fui no hospital das clínicas, deixa um frango com arroz na portaria | …
nada :: o queijo que comi ontem ficou ruim | …
nada :: o arroz que comi hoje ficou ruim, meio duro | …
nada :: a torta de camarão eu não gosto | …
nada :: me empolguei com o camarão | …
nada :: passei mal hoje e por isso não busquei a torta de frango | …
nada :: meu filho vomitou a noite toda, tem canja de frango? | …
nada :: um pouco de queijo não faz mal né | …
nada :: passei mal de tanto comer a lasanha de queijo kkk | …
nada :: a torta tava sem camarão | …
camar :: a torta de camarão inchou a boca da minha filha || oi
camar :: pastel de camarão incha minha boca || oi
me deu um troço :: me deu um troço quando comi camarão || oi
camar :: toda vez que como camarão fico mal || oi
amendoim :: amendoim já me mandou pro hospital || oi
nada :: comi o queijo e ficou ruim
nada :: esse camarão me deu um negócio bom
nada :: o motoboy do camarão me deu um troco errado`,
  // Oitava revisão.
  'o que ela recusa na resposta à alergia, e não o que ela solta': `
= “peixe pode, camarão não” :: > Alguém tem alergia? | peixe pode, camarão não || oi
= “Alguém tem alergia? camarão não, peixe pode” :: > Alguém tem alergia? | camarão não, peixe pode || oi
= “pode peixe, camarão não” :: > Alguém tem alergia? | pode peixe, camarão não || oi
= “Alguém tem alergia? camarão não, pode ser a de peixe” :: > Alguém tem alergia? | camarão não, pode ser a de peixe || oi
= “leite pode, ovo não” :: > Alguma restrição alimentar? | leite pode, ovo não || oi
= “peixe pode sim, camarão não pode” :: > Alguém tem alergia? | peixe pode sim, camarão não pode || oi
= “peixe eu como, camarão não” :: > Alguém tem alergia? | peixe eu como, camarão não || oi
= “Pode ter ovo? ovo não, leite sim” :: > Pode ter ovo? | ovo não, leite sim | …
= “ovo pode, leite não” :: > Você tem alergia a ovo? | ovo pode, leite não || oi
= “Pode ter ovo? ovo não, leite pode” :: > Pode ter ovo? | ovo não, leite pode
= “agora camarão não” :: > Alguém tem alergia? | agora camarão não || oi
= “sou alérgica” :: sou alérgica | > Pode ter ovo? | e a camarão || oi
= “Alguém tem alergia? ovo e leite não, peixe pode” :: > Alguém tem alergia? | ovo e leite não, peixe pode || oi
= “sou alérgica a pinoli e a leite” :: sou alérgica a pinoli | > Pode ter ovo? | e a leite || oi
= “Alguém tem alergia? camarão nem pensar, peixe pode” :: > Alguém tem alergia? | camarão nem pensar, peixe pode || oi`,
  'o "não" corrigido depois, e o "não" sobre outra pessoa': `
= Sem leite (dito :: a Bia tem alergia a leite || > O Pedro ainda tem alergia a leite? | não
= Sem leite (dito :: minha filha tem alergia a leite || > O Pedro ainda tem alergia a leite? | não
= Sem leite (dito :: minha filha tem alergia a leite || > A Bia continua com alergia a leite? | não
nada :: a Bia tem alergia a leite || > A Bia ainda tem alergia a leite? | não
nada :: a Ju tem alergia a leite || > A Ju ainda tem alergia a leite? | não
= Sem leite (dito :: a Ju tem alergia a leite || > A Lu ainda tem alergia a leite? | não
nada :: minha filha tem alergia a leite || > Sua filha ainda tem alergia a leite? | não
nada :: tenho alergia a leite || > Você ainda tem alergia a leite? | não
= Sem camarão (dito :: > Alguma alergia? | não | tenho sim, camarão || oi
= Sem camarão (dito :: > Alguém tem alergia? | não | minha filha, camarão || oi
= “Alguém tem alergia? lembrei, minha sogra tem, a camarão” :: > Alguém tem alergia? | não | > Ok! | lembrei, minha sogra tem, a camarão || oi
= “Alguém tem alergia? minha sogra tem a camarão” :: > Alguém tem alergia? | não | > Ok! | minha sogra tem a camarão || oi
= “Alguma alergia? ops, tenho sim, camarão” :: > Alguma alergia? | não | > Certo, anotado! | ops, tenho sim, camarão || oi
= Sem camarão (dito :: > Alguma alergia? | não | ah, tem sim, camarão || oi
= Sem camarão :: tenho alergia a camarão || > Ainda tem alergia a camarão? | não | não, tenho sim
= Sem camarão :: tenho alergia a camarão || > Ainda tem alergia a camarão? | não | não não, tenho sim
nada :: tenho alergia a camarão || > Ainda tem alergia a camarão? | não | não tenho
= Sem camarão (dito :: tenho alergia a camarão | era brincadeira | não é brincadeira, é sério || oi
= Sem camarão (dito :: tenho alergia a camarão | era brincadeira | não era brincadeira não || oi
= Sem camarão (dito :: tenho alergia a camarão | brincadeira | não tô brincando, é sério || oi
Sem camarão (dito + “é, e sou diabética” :: tenho alergia a camarão | > É alergia mesmo? | é, e sou diabética || oi
Sem camarão (dito + “É alergia mesmo? sim, e a pinoli também” :: tenho alergia a camarão | > É alergia mesmo? | sim, e a pinoli também || oi
= Sem camarão (dito :: tenho alergia a camarão | > É alergia mesmo? | é || oi
= Sem camarão (dito :: tenho alergia a camarão | > É alergia mesmo? | sim, é alergia || oi
= Sem camarão e leite (dito :: tenho alergia a camarão | > Pode ter ovo? | e a leite || oi
nada :: tenho alergia a camarão || > Ainda tem alergia a camarão? | não | > Ótimo! Tem troco? | tenho sim
nada :: tenho alergia a camarão || > Ainda tem alergia a camarão? | não | > Ok, anotado! | sim
Sem leite + Sem camarão (dito :: tenho alergia a camarão e leite || > Você ainda tem alergia a leite? | não | ops, tenho sim
Sem camarão (dito + “esqueci de falar, castanha também” :: tenho alergia a camarão | > Anotado! | obrigada | esqueci de falar, castanha também || oi
= Sem camarão (dito :: tenho alergia | > Poxa! Qual ingrediente devo evitar? | camarão || oi
nada :: sou alérgica a camarão || > A alergia a camarão continua? | não
nada :: sou alérgica a camarão || > A alergia ao camarão ainda continua? | não
= “sou alérgica a pinoli” :: sou alérgica a pinoli || > A alergia a pinoli continua? | não
= Sem camarão :: a Bia tem alergia a camarão || > A Bia continua com alergia a camarão? | sim
nada :: a Bia tem alergia a camarão || > A Bia continua com alergia a camarão? | não
nada :: a Bia tem alergia a camarão || > A Bia ainda tem alergia a camarão? | não tem mais
nada :: o Zé tem alergia a camarão || > O Zé ainda tem alergia a camarão? | não
nada :: tenho alergia a leite || > A senhora ainda tem alergia a leite? | não
nada :: tenho alergia a leite || > O senhor ainda tem alergia a leite? | não
= Sem leite (dito :: minha filha tem alergia a leite || > A senhora ainda tem alergia a leite? | não
= Sem leite (dito :: minha filha tem alergia a leite || > Você ainda tem alergia a leite? | não
= Sem leite (dito :: tenho alergia a leite || > Sua filha ainda tem alergia a leite? | não
= Sem leite (dito :: tenho alergia a leite || > A Bia ainda tem alergia a leite? | não
= Sem leite (dito :: eu e minha filha temos alergia a leite || > Você ainda tem alergia a leite? | não
= Sem leite (dito :: a Bia tem alergia a leite || > Você ainda tem alergia a leite? | não
= Sem leite (dito :: a Bia tem alergia a leite || > Sua filha ainda tem alergia a leite? | não
nada :: tenho alergia a leite || > Ainda tem alergia a leite? | não
= Sem leite (dito :: tenho alergia a leite || > Dona Maria, a senhora ainda tem alergia a leite? | não
nada :: tenho alergia a leite || > Maria, você ainda tem alergia a leite? | não
nada :: tenho alergia a leite || > A sra ainda tem alergia a leite? | não
= “Alguém tem alergia? ops, tenho sim” :: > Alguém tem alergia? | não | > ok! | ops, tenho sim || oi
= Sem leite (dito :: > Alguém tem alergia? | não | esqueci de falar, a leite || oi
= “Alguma alergia? na verdade tenho, camarão” :: > Alguma alergia? | não | na verdade tenho, camarão || oi
= Sem camarão (dito :: tenho alergia a camarão | não tenho mais alergia a camarão | > Ok! | não tenho sim || oi
= Sem camarão e leite (dito :: tenho alergia a camarão e a leite | não tenho mais alergia a camarão | ops, tenho sim || oi
= Sem camarão (dito :: > Você tem alergia a ovo? | não | a camarão || oi
= Sem ovo e leite (dito :: > Você tem alergia a ovo? | não come ovo, leite não || oi
= “Alguém tem alergia? não, minha filha também camarão” :: > Alguém tem alergia? | não, minha filha também camarão || oi
= Sem camarão (dito :: tenho alergia a camarão | não tenho mais alergia a camarão | > Ok! | tenho || oi
= Sem camarão (dito :: tenho alergia a camarão | não tenho mais alergia a camarão | mentira, eu tenho || oi
= Sem camarão (dito :: tenho alergia a camarão | não tenho mais alergia a camarão | não sei se ainda tenho || oi
= Sem camarão (dito :: tenho alergia a camarão | não tenho mais alergia a camarão | > Ainda tem? | sim || oi
nada :: tenho alergia a camarão | não tenho mais alergia a camarão | não tenho mesmo, é sério || oi
= Sem camarão e lactose (dito :: tenho alergia a camarão | nem lactose, esqueci de falar || oi
= Sem camarão (dito :: tenho alergia a camarão || > Você ainda tem alergia a camarão? | não | nao nao, eu ainda tenho`,
  'a reação grave, a doença e a alergia escrita de outro jeito': `
= “camarão me faz mt mal” :: camarão me faz mt mal || oi
= “fico mt mal qdo como camarão” :: fico mt mal qdo como camarão || oi
= “passo mto mal com camarão” :: passo mto mal com camarão || oi
= “passo mt mal c camarão” :: passo mt mal c camarão || oi
= “já fui internada por causa de camarão” :: já fui internada por causa de camarão || oi
= “fiquei internada por causa de camarão” :: fiquei internada por causa de camarão || oi
= “desmaiei depois de comer camarão” :: desmaiei depois de comer camarão || oi
= “não consigo respirar quando como camarão” :: não consigo respirar quando como camarão || oi
= “camarão pra mim é veneno” :: camarão pra mim é veneno || oi
= “camarão é um veneno pra mim” :: camarão é um veneno pra mim || oi
= “camarão me dá brotoeja” :: camarão me dá brotoeja || oi
= “tenho pancreatite, qual prato é menos gorduroso?” :: tenho pancreatite, qual prato é menos gorduroso? || oi
= “tenho síndrome do intestino irritável” :: tenho síndrome do intestino irritável || oi
= “tenho hipoglicemia” :: tenho hipoglicemia || oi
= Sem camarão (dito :: tenho alergua a camarão || oi
= “camarão me inxa a boca” :: camarão me inxa a boca || oi
= Sem camarão (dito :: sou halérgica a camarão || oi
= Sem lactose (dito :: sou intorelante a lactose || oi
= Sem camarão (dito :: tenho alegia a camarão || oi
= “tenho anemia” :: tenho anemia || oi
= “sou cardíaco” :: sou cardíaco || oi
= “tenho nefrite” :: tenho nefrite || oi
= “tenho hepatite” :: tenho hepatite || oi
= “tenho arritmia” :: tenho arritmia || oi
= “sou cardiopata” :: sou cardiopata || oi
= “tenho esteatose” :: tenho esteatose || oi
= “tenho retocolite” :: tenho retocolite || oi
= “meu pai teve avc” :: meu pai teve avc || oi
= “tenho frutosemia” :: tenho frutosemia || oi
= “camarão me dá vergões” :: camarão me dá vergões || oi
= “tenho hérnia de hiato” :: tenho hérnia de hiato || oi
= “tenho intestino preso” :: tenho intestino preso || oi
= Sem camarão (dito :: tenho alerga a camarão || oi
= “camarão me deu convulsão” :: camarão me deu convulsão || oi
= Sem lactose (dito :: sou itolerante a lactose || oi
= “camarão me deixa sufocada” :: camarão me deixa sufocada || oi
= “tenho cirrose, algo leve?” :: tenho cirrose, algo leve? || oi
= “sofro de prisão de ventre” :: sofro de prisão de ventre || oi
= “me sufoco se comer camarão” :: me sufoco se comer camarão || oi
= “tenho problema de tireoide” :: tenho problema de tireoide || oi
= “meu filho tem galactosemia” :: meu filho tem galactosemia || oi
= “camarão me enche de calombo” :: camarão me enche de calombo || oi
= “tive um infarto mês passado” :: tive um infarto mês passado || oi
= “tive intoxicação com camarão” :: tive intoxicação com camarão || oi
= “desmaiei por causa do camarão” :: desmaiei por causa do camarão || oi
= “camarão já me deixou internada” :: camarão já me deixou internada || oi
= “fica difícil respirar com camarão” :: fica difícil respirar com camarão || oi
= “tive uma erupção na pele com camarão” :: tive uma erupção na pele com camarão || oi
= “tenho dificuldade de respirar quando como camarão” :: tenho dificuldade de respirar quando como camarão || oi`,
  'o que só parece correção, reação ou recusa': `
nada :: > Alguma alergia? | não | > Ok! | quero 2 de camarão || oi
nada :: > Alguma alergia? | não | tem de camarão? || oi
nada :: > Alguma alergia? | não | minha filha quer o de camarão || oi
nada :: > Alguma alergia? | não | > Ok! Qual sabor? | camarão || oi
nada :: > Alguma alergia? | não | > Ok! | pode ser camarão || oi
nada :: hj tive que ir no médico, pode entregar o camarão amanhã? || oi
nada :: o queijo pode inchar no freezer? || oi
nada :: ontem comi a de camarão e fiquei ruim de tão cheia kkk || oi
nada :: > Posso mandar o camarão hoje? | não, amanhã | …
nada :: > O camarão já tá liberado pra retirada? | não | …
nada :: > Vai de camarão? | camarão não, pode ser frango
nada :: tive que ir no médico hoje, amanhã eu busco o camarão || oi
nada :: > Alguém tem alergia? | não | 👍 || oi
nada :: que sufoco hoje, manda um camarão || oi
nada :: comi camarão sufocada de trabalho || oi
nada :: > Alguma alergia? | não | a camarão || oi
nada :: tive um infarto de susto com o valor || oi
nada :: desmaiei com o tamanho do camarão kkk || oi
nada :: minha mãe está internada e adora camarão || oi
nada :: > Alguma alergia? | não | sou sim a Maria || oi
nada :: quase tive um infarto esperando o camarão || oi
nada :: > Você tem alergia a ovo? | ok, leite não || oi
nada :: quase desmaiei de fome esperando o camarão || oi
nada :: > Alguém tem alergia? | não | hoje não posso || oi
nada :: > Alguém tem alergia? | não | meu pai, camarão ele ama || oi
nada :: > Alguma alergia? | não | > Ok! | tem sim camarão hoje? || oi
nada :: > Alguém tem alergia? | não | na verdade tenho troco pro camarão || oi`,
}
for (const [assunto, tabela] of Object.entries(DIALOGOS)) await caso(`diálogos: ${assunto}`, () => assert.deepEqual(erram(tabela), []))

await caso('a dica da faixa traz a frase inteira: o que ela disse antes e a pergunta da loja', async () => {
  const { lerRestricoes, linhasDeRestricao } = await import('../src/dominio/restricaoDita.js')
  const aberta = conversa(['Quero sem ovo', '> É alergia?', 'É'])
  const linhas = linhasDeRestricao(lerRestricoes(aberta, [], AGORA), motivoDePrecisar(aberta, AGORA, false), AGORA)
  assert.deepEqual(linhas.map((linha) => linha.detalhe), ['“Quero sem ovo” (05/01/2027, 14:58)', '“Quero sem ovo. É alergia? É” (05/01/2027, 15:00)'])
})

await caso('as frases do dia a dia seguem sem acender (#4161)', () => {
  for (const fala of ['Ainda sem resposta?', 'Sem pressa', 'Estou sem troco', 'Oi, bom dia', 'Quanto fica o frete?']) {
    assert.deepEqual(faixa([fala]).filter((l) => l.startsWith('!')), [], fala)
    assert.deepEqual(faixa([fala, ...DEZ]).filter((l) => l.startsWith('!')), [], `${fala} com mais mensagens`)
  }
})

fim()
