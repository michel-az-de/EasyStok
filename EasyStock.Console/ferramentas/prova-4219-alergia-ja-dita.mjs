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
const GERAL = '! Restrição alimentar, confira os ingredientes antes de responder'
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
  for (const [fala, item] of [['Aqui a gente não come glúten', 'glúten'], ['Alergia a soja, verificar', 'soja'],
    ['Pode fazer sem ovo?', 'ovo'], ['Tem bolo sem lactose?', 'lactose'],
    ['Não posso comer leite', 'leite']]) {
    assert.deepEqual(faixa([fala, ...DEZ]), [SEM(item)], fala)
  }
  assert.deepEqual(faixa(['Já tive choque anafilático com camarão', ...DEZ]), [CAMARAO])
  for (const fala of ['Estou grávida', 'Não posso comer queijo']) {
    assert.deepEqual(faixa([fala, ...DEZ]), [GERAL], fala)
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
  // Sem outro aviso, só a alergia: a espera o cabeçalho já diz.
  assert.deepEqual(faixa(['Tenho alergia a camarão']), [CAMARAO])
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
  assert.deepEqual(faixa(['Tenho alergia a tâmara e camarão']), [CAMARAO, DITO('Tenho alergia a tâmara e camarão', '05/01')])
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
  for (const fala of ['Já tive choque anafilático com camarão', 'Não posso comer queijo', 'O médico proibiu queijo', 'Passo mal com queijo', 'Camarão me faz mal',
    'Sou celíaca e diabética']) {
    assert.deepEqual(voltou(fala), [DITO(fala)], fala)
  }
  // O "sim" à loja sai com a pergunta dela.
  assert.deepEqual(voltou('> Alguém tem alergia a camarão?', 'Sim, minha filha'), [DITO('Alguém tem alergia a camarão? Sim, minha filha')])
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
  for (const depois of ['mentira', 'Era brincadeira', 'brincadeira kkkk', 'to brincando rs', 'Mentira kkk to brincando, quero 2', 'já passou', 'Mas já passou 😊',
    'Não tenho mais alergia', 'não sou mais alérgica', 'Minha alergia já passou', 'A alergia a camarão já passou', 'Já posso comer camarão', 'O médico liberou o camarão']) {
    assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Tenho alergia a camarão', depois]) }), [], depois)
    assert.deepEqual(faixa(['Tenho alergia a camarão', depois, ...DEZ]), [], `na mesma conversa: ${depois}`)
  }
  for (const hoje of ['Não tenho mais alergia, pode mandar o de camarão?', 'Não sou mais alérgica a camarão']) {
    assert.deepEqual(faixa([hoje, 'Somos em quatro', 'Pode ser sábado', 'De noite'], { anteriores: antes(['Tenho alergia a camarão', '> Anotado!', 'Obrigada']) }), [], hoje)
  }
  assert.deepEqual(voltou('Tenho alergia a camarão', '> Ainda tem alergia?', 'Já passou'), [])
})

await caso('a loja pergunta se ainda é assim, e a resposta tira o aviso', () => {
  const responde = (dita, loja, resposta) => faixa([`> ${loja}`, resposta, 'Somos em quatro', 'Pode ser sábado', 'De noite'], { anteriores: antes([dita, '> Anotado!', 'Obrigada']) })
  for (const [dita, loja, resposta] of [['Tenho alergia a camarão', 'Oi! Você ainda tem alergia a camarão?', 'Não'], ['Tenho alergia a camarão', 'Ainda tem alergia?', 'Não tenho mais'],
    ['Meu filho não pode leite', 'Ele ainda tem a restrição a leite?', 'não, o pediatra liberou mês passado'], ['Meu filho não pode leite', 'Ele ainda não pode leite?', 'Pode sim'],
    ['Sou celíaca', 'Continua sem glúten?', 'Não precisa mais']]) {
    assert.deepEqual(responde(dita, loja, resposta), [], `${loja} ${resposta}`)
  }
  // Ali o "não" quer dizer que continua, ou responde a outra pergunta.
  for (const [dita, loja, resposta] of [['Tenho alergia a camarão', 'Ainda não pode camarão?', 'Não'], ['Tenho alergia a camarão', 'Continua sem camarão?', 'Sim'],
    ['Tenho alergia a camarão', 'Ainda tem alergia a camarão? Vai querer o nhoque?', 'Não'], ['Tenho alergia a camarão', 'Você ainda tem alergia a camarão?', 'Não, piorou'],
    ['Tenho alergia a camarão', 'Ainda sem camarão hoje, pode ser frango?', 'Pode sim']]) {
    assert.deepEqual(responde(dita, loja, resposta).slice(0, 1).map((l) => l.replace(' (dito em 22/12)', '')), [CAMARAO], `${loja} ${resposta}`)
  }
})

await caso('o que não desmente: risada, passado e "não" de outro assunto', () => {
  for (const depois of ['kkkk adorei', 'kkkkk', 'Era pra entregar hoje', 'Não quero mais a sobremesa', 'O entregador já passou', 'O pix liberou', 'Não é brincadeira não',
    'Não', 'Nunca é demais avisar', 'Não tenho alergia a leite', 'Minha filha não tem alergia', 'Já posso comer camarão?', 'Não tenho alergia, é intolerância a camarão mesmo',
    'Era mentira que vinha com salada?', 'não tenho mais', 'Não tenho alergia a nada', 'Não tenho alergia a isso', 'Foi engano']) {
    assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Tenho alergia a camarão', depois]) }), [CAMARAO_22], depois)
    assert.deepEqual(faixa(['Tenho alergia a camarão', depois, ...DEZ]).slice(0, 1), [CAMARAO], `na mesma conversa: ${depois}`)
  }
  for (const falas of [['Tenho alergia a camarão', '> O entregador já passou aí?', 'Já passou'], ['Tenho alergia a camarão', 'Somos em quatro', 'mentira'],
    ['Tenho alergia a camarão', '> Tem mais alguma alergia?', 'Não tenho mais não'], ['Tenho alergia a camarão', '> Fica R$ 200', 'mentira!'],
    ['Minha filha tem alergia a camarão', 'Ele não tem alergia'], ['Tenho alergia a camarão', '> O Pix caiu em dobro?', 'Foi engano']]) {
    assert.deepEqual(faixa(['Oi'], { anteriores: antes(falas) }), [CAMARAO_22], falas.join(' / '))
  }
  assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Minha filha tem alergia a camarão', 'Eu não tenho alergia']) }), [CAMARAO_22])
  assert.deepEqual(faixa(['Oi'], { anteriores: antes(['Tenho alergia a camarão e leite', 'Não tenho mais alergia a leite']) }), [CAMARAO_22])
  assert.deepEqual(voltou('Tenho intolerância a glúten', 'Não sou celíaca não'), [SEM('glúten', '22/12')])
  // O pedido que veio depois do "não" não toma o lugar da alergia.
  assert.deepEqual(faixa(['Tenho alergia a camarão', '> Tem mais alguma alergia?', 'Não tenho mais não', 'Pode ser sem ovo?']), [SEM('camarão e ovo')])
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

await caso('a mesma pessoa: o contato no mesmo canal ou o cadastro; o número que trocou de dono, não', async () => {
  const { conversasDaPessoa } = await import('../src/dominio/restricaoDita.js')
  const de = (id, resto = {}) => ({ ...conversa(['Oi'], { id }), ...resto })
  const hoje = de('hoje', { clienteId: 'ana' })
  const ids = (outras, aberta = hoje) => conversasDaPessoa(aberta, [aberta, ...outras]).map((c) => c.id)
  assert.deepEqual(ids([de('sem-cadastro'), de('mesma', { clienteId: 'ana' })]).sort(), ['mesma', 'sem-cadastro'])
  assert.deepEqual(ids([de('dono-antigo', { clienteId: 'bia' })]), [], 'mesmo número, outro cadastro')
  assert.deepEqual(ids([de('outro-canal', { clienteId: 'ana', canal: 'Site', contato: 'visita-1' })]), ['outro-canal'])
  assert.deepEqual(ids([de('outra-pessoa', { contato: '5511911111111' })]), [])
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

await caso('as frases do dia a dia seguem sem acender (#4161)', () => {
  for (const fala of ['Ainda sem resposta?', 'Sem pressa', 'Estou sem troco', 'Oi, bom dia', 'Quanto fica o frete?']) {
    assert.deepEqual(faixa([fala]).filter((l) => l.startsWith('!')), [], fala)
    assert.deepEqual(faixa([fala, ...DEZ]).filter((l) => l.startsWith('!')), [], `${fala} com mais mensagens`)
  }
})

fim()
