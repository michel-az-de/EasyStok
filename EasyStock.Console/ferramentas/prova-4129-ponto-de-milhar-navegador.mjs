// #4129: na receita e na calculadora, "1.500" pode ser mil e quinhentos ou um e meio. A tela pergunta, em vez de ler 1,5 calada.
// CONSOLE_URL (vale também contra a produção), EVIDENCIAS_UX e SO: ver apoio-telas-api.mjs.
// PLAYWRIGHT_MODULE: o rodar-provas reconhece prova de navegador por esse texto e lhe passa o Vite compartilhado em CONSOLE_URL.
import assert from 'node:assert/strict'
import { C, GERENCIA, gravacoes, item, P, rodar, texto } from './apoio-telas-api.mjs'

const RECEITAS = [
  { cardapioItemId: 'prato-1', produtoId: 'produto-1', nome: 'Lasanha de exemplo 1 kg', rendimentoBase: 4, rendimentoUnidade: 'Un', linhas: 1, custoTotal: 9, custoPorRendimento: 2.25, porcoes: 0 },
  { cardapioItemId: 'prato-2', produtoId: null, nome: 'Lasanha de exemplo 500 g', rendimentoBase: 1, rendimentoUnidade: 'Un', linhas: 0, custoTotal: null, custoPorRendimento: null, porcoes: 0 },
  { cardapioItemId: 'prato-3', produtoId: 'produto-3', nome: 'Molho de exemplo', rendimentoBase: 1.125, rendimentoUnidade: 'Kg', linhas: 1, custoTotal: 9.5, custoPorRendimento: 8.44, porcoes: 0 },
]
const prato = (n, nome, porcao) => ({
  cardapioItemId: `prato-${n}`, nome, preco: 48, porcao, porcoes: 0, linha: 'PrepararEmCasa', categoria: 'Massas', visivel: true, disponivel: true,
  ordem: n, controlaSaldo: false, arquivado: false,
})
const detalhe = (n, quantidade) => {
  const { produtoId, nome, rendimentoBase, rendimentoUnidade } = RECEITAS[n - 1]
  return { produtoId, nome, rendimentoBase, rendimentoUnidade, unidadeMedidaBase: 'Un', custoTotal: 9, custoPorRendimento: 2.25,
    linhas: [{ insumoId: 'insumo-1', insumo: 'Farinha', quantidade, unidade: 'Kg', custo: 9 }] }
}
const gravou = () => ({ json: { data: {}, meta: {} } })
const rotas = {
  [`GET ${P}/receitas`]: RECEITAS,
  [`GET ${C}/gestao`]: [prato(1, 'Lasanha de exemplo 1 kg', '1 kg'), prato(2, 'Lasanha de exemplo 500 g', '500 g'), prato(3, 'Molho de exemplo', '1 kg')],
  [`GET ${P}/insumos`]: [{ produtoId: 'insumo-1', nome: 'Farinha', unidade: 'Kg', saldo: 10, minimo: 0, custo: 4, receitas: 2 }],
  [`GET ${P}/receitas/produto-1`]: detalhe(1, 2.25),
  [`GET ${P}/receitas/produto-3`]: detalhe(3, 2.375),
  'PUT /api/produtos/produto-1/composicao': gravou,
  'PUT /api/produtos/produto-3/composicao': gravou,
}
// O que o leitor de tela lê no campo: a frase ligada a ele, e se ele está marcado como errado.
const lido = (campo) => campo.evaluate((no) => ({
  valor: no.value, errado: no.getAttribute('aria-invalid') === 'true',
  frase: (no.getAttribute('aria-describedby') ?? '').split(' ').map((id) => document.getElementById(id)?.textContent ?? '').join(' ').trim(),
}))
const editar = async (abrir, nome, opcoes) => {
  const tela = await abrir('#/m/producao/receitas', { rotas, ...opcoes })
  await tela.pagina.getByRole('button', { name: new RegExp(`^(Editar|Montar) receita de ${nome}$`) }).click()
  const ficha = tela.pagina.getByRole('form', { name: `Receita de ${nome}` })
  await ficha.waitFor()
  return { ...tela, ficha, rendimento: ficha.getByLabel('Rendimento', { exact: true }), quantidade: ficha.getByLabel('Quantidade', { exact: true }), salvar: ficha.getByRole('button', { name: 'Salvar receita' }) }
}
// Abre a receita e pede a sugestão da IA, que devolve uma linha só.
const sugerir = async (abrir, linha, opcoes) => {
  const sugestao = { rendimento: 1.125, unidadeRendimento: 'Kg', linhas: [linha], observacoes: '',
    fontes: [{ url: 'https://pt.wikibooks.org/', titulo: 'Fonte de exemplo', consultadaEm: '2026-12-31T12:00:00Z' }] }
  const tela = await editar(abrir, 'Lasanha de exemplo 1 kg', { ...opcoes, rotas: { ...rotas, [`POST ${P}/sugerir-receita`]: () => ({ json: { data: sugestao, meta: {} } }) } })
  await tela.pagina.getByRole('button', { name: 'Buscar receita', exact: true }).click()
  const busca = tela.pagina.getByRole('dialog', { name: 'Buscar receita', exact: true })
  await busca.getByRole('button', { name: 'Buscar', exact: true }).click()
  const sugerida = busca.getByRole('region', { name: 'Receita sugerida' })
  await sugerida.waitFor()
  const aplicar = async () => { await busca.getByRole('button', { name: 'Aplicar ao rascunho' }).click(); await busca.waitFor({ state: 'detached' }) }
  return { ...tela, sugerida, aplicar }
}
const topo = (campo) => campo.evaluate((no) => Math.round(no.getBoundingClientRect().top))
const recebeFoco = (campo) => campo.evaluate((no) => new Promise((pronto) => {
  const fim = Date.now() + 3000
  const olhar = () => (document.activeElement === no || Date.now() > fim ? pronto(document.activeElement === no) : setTimeout(olhar, 50))
  olhar()
}))
const composicao = (pedidos) => gravacoes(pedidos).filter((p) => p.metodo === 'PUT').map(({ corpo }) => [corpo.rendimentoBase, corpo.linhas.map((l) => l.quantidade)])

item('receita: 1.500 vira pergunta no rendimento e no insumo, e só o número claro é gravado', async ({ abrir, foto }) => {
  const { pagina, pedidos, ficha, rendimento, quantidade, salvar } = await editar(abrir, 'Lasanha de exemplo 1 kg')
  const alerta = ficha.getByRole('alert').filter({ hasText: 'Não foi possível salvar a receita.' })
  await rendimento.fill('1.500')
  assert.deepEqual(await lido(rendimento), { valor: '1.500', errado: true, frase: 'É 1500 ou 1,5? Escreva sem o ponto.' })
  await quantidade.fill('1.000')
  assert.deepEqual(await lido(quantidade), { valor: '1.000', errado: true, frase: 'É 1000 ou 1? Escreva sem o ponto.' })
  await foto(pagina)
  await salvar.click()
  await alerta.waitFor()
  assert.match(await texto(alerta), /rendimento.*É 1500 ou 1,5\?/, 'o aviso de salvar diz qual campo e o que escrever')
  assert.ok(await recebeFoco(rendimento), 'e o foco vai ao primeiro campo em dúvida')
  await rendimento.fill('1500')
  assert.equal((await lido(rendimento)).errado, false, 'sem o ponto, a pergunta some')
  await salvar.click()
  await alerta.filter({ hasText: 'É 1000 ou 1?' }).waitFor()
  assert.match(await texto(alerta), /quantidade.*insumo/i, 'o aviso diz que é a quantidade do insumo')
  assert.ok(await recebeFoco(quantidade), 'e o foco mostra de qual insumo')
  assert.deepEqual(gravacoes(pedidos), [], 'com a dúvida aberta, nada é gravado')
  await quantidade.fill('1,5')
  await salvar.click()
  await ficha.waitFor({ state: 'detached' })
  assert.deepEqual(composicao(pedidos), [[1500, [1.5]]])
})

for (const largura of [390, 1366]) item(`receita: a pergunta não desalinha os campos da linha (${largura} px)`, async ({ abrir, foto }) => {
  const { pagina, ficha, quantidade } = await editar(abrir, 'Lasanha de exemplo 1 kg', { largura })
  await quantidade.fill('12.500')
  assert.equal((await lido(quantidade)).frase, 'É 12500 ou 12,5? Escreva sem o ponto.')
  await foto(pagina)
  const vizinhos = ['Unidade', ...(largura > 640 ? ['Insumo'] : [])]
  for (const vizinho of vizinhos) assert.equal(await topo(ficha.getByLabel(vizinho, { exact: true })), await topo(quantidade), `${vizinho} segue na linha da Quantidade`)
  assert.ok(await pagina.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'a tela não rola para o lado')
})

item('receita: sem pergunta, o rótulo longo do insumo que veio da IA não desalinha a linha (820 px)', async ({ abrir, foto }) => {
  const nome = 'Queijo muçarela de búfala ralado fino para gratinar'
  const { pagina, ficha, quantidade, aplicar } = await sugerir(abrir, { nome, quantidade: 2.375, unidade: 'Kg' }, { largura: 820 })
  await aplicar()
  await foto(pagina)
  const insumo = ficha.getByLabel(`Insumo para ${nome}`, { exact: true })
  const rotulo = (campo) => campo.evaluate((no) => no.labels[0].getBoundingClientRect().height)
  assert.ok(await rotulo(insumo) > await rotulo(quantidade) * 1.5, 'o rótulo do insumo quebra em duas linhas')
  for (const campo of [insumo, ficha.getByLabel('Unidade', { exact: true })]) assert.equal(await topo(campo), await topo(quantidade), 'os três campos ficam na mesma linha')
})

item('receita gravada com 1,125: abre com vírgula, sem pergunta, e grava o mesmo número', async ({ abrir, foto }) => {
  const { pagina, pedidos, ficha, rendimento, quantidade, salvar } = await editar(abrir, 'Molho de exemplo')
  assert.deepEqual([(await lido(rendimento)).valor, (await lido(quantidade)).valor], ['1,125', '2,375'])
  assert.deepEqual([(await lido(rendimento)).errado, (await lido(quantidade)).errado], [false, false], 'o número que já estava gravado não é questionado')
  assert.match(await texto(ficha.getByRole('region', { name: 'Custo estimado do rascunho' })), /R\$ 9,50/, 'e o custo é calculado')
  await foto(pagina)
  await ficha.getByRole('button', { name: 'Cancelar' }).click()
  await ficha.waitFor({ state: 'detached' })
  await pagina.getByRole('button', { name: 'Editar receita de Molho de exemplo', exact: true }).click()
  await salvar.click()
  await ficha.waitFor({ state: 'detached' })
  assert.deepEqual(composicao(pedidos), [[1.125, [2.375]]])
})

item('sugestão da IA com 1,125: entra com vírgula, sem pergunta, e grava', async ({ abrir, foto }) => {
  const { pagina, pedidos, ficha, rendimento, quantidade, salvar, sugerida, aplicar } = await sugerir(abrir, { nome: 'Farinha', quantidade: 2.375, unidade: 'Kg' })
  await foto(pagina)
  assert.match(await texto(sugerida), /Rendimento: 1,125 Kg .*Farinha · 2,375 Kg/, 'a prévia escreve o número como o campo vai mostrar')
  await aplicar()
  assert.deepEqual([await lido(rendimento), await lido(quantidade)].map(({ valor, errado }) => [valor, errado]), [['1,125', false], ['2,375', false]])
  await salvar.click()
  await ficha.waitFor({ state: 'detached' })
  assert.deepEqual(composicao(pedidos), [[1.125, [2.375]]])
})

item('cópia de outro tamanho: a conta que dá 1,125 entra com vírgula, sem pergunta', async ({ abrir, foto }) => {
  const { pagina, ficha, quantidade } = await editar(abrir, 'Lasanha de exemplo 500 g')
  await ficha.getByRole('button', { name: 'Copiar de 1 kg' }).click()
  await ficha.getByText('Copiado de Lasanha de exemplo 1 kg.').waitFor()
  await foto(pagina)
  const { valor, errado } = await lido(quantidade)
  assert.deepEqual([valor, errado], ['1,125', false])
})

item('calculadora: 1.500 vira pergunta, com o foco no campo, e nada é calculado', async ({ abrir, foto }) => {
  const calculo = ({ corpo }) => ({ json: { data: { produtoFinalNome: 'Molho de exemplo', quantidadeDesejada: corpo.quantidade, unidadeDesejada: corpo.unidade,
    fatorMultiplicador: 1, custoEstimadoTotal: 9.5, tudoDisponivel: true, insumos: [] }, meta: {} } })
  const { pagina, pedidos } = await abrir('#/m/producao/calculadora', { rotas: { ...rotas, [`POST ${P}/calcular`]: calculo } })
  const quantidade = pagina.getByLabel('Quantidade desejada')
  const calcular = pagina.getByRole('button', { name: 'Calcular insumos e custo' })
  await pagina.getByLabel('Receita', { exact: true }).selectOption({ label: 'Molho de exemplo' })
  for (const [escrito, frase] of [
    ['1.500', 'É 1500 ou 1,5? Escreva sem o ponto.'], ['1.000,5', 'Escreva sem ponto de milhar.'], ['2000000', 'O número passa de 1.000.000.'],
    ['1,500.00', 'Use só vírgula, e apenas nos decimais.'], ['0', 'Diga quanto quer produzir, maior que zero.'],
  ]) {
    await quantidade.fill(escrito)
    await calcular.click()
    assert.deepEqual(await lido(quantidade), { valor: escrito, errado: true, frase })
    if (escrito === '1.500') await foto(pagina)
    assert.ok(await recebeFoco(quantidade), `${escrito}: o foco vai ao campo`)
  }
  assert.deepEqual(gravacoes(pedidos), [], 'nada foi calculado')
  for (const [escrito, quanto] of [['1500', 1500], ['1,500', 1.5]]) {
    await quantidade.fill(escrito)
    await calcular.click()
    const calculado = pagina.getByRole('dialog', { name: 'Cálculo de Molho de exemplo' })
    await calculado.waitFor()
    assert.equal(gravacoes(pedidos).at(-1).corpo.quantidade, quanto, escrito)
    await calculado.getByRole('button', { name: 'Fechar cálculo' }).click()
    await calculado.waitFor({ state: 'detached' })
  }
})

item('lista e receita de quem só consulta: o número sai com vírgula', async ({ abrir, foto }) => {
  const { pagina } = await abrir('#/m/producao/receitas', { rotas, acoes: { ...GERENCIA, editarCardapio: false, editarProducao: false } })
  const linha = pagina.getByRole('row').filter({ hasText: 'Molho de exemplo' })
  await linha.waitFor()
  assert.match(await texto(linha), /1,125 kg/)
  await pagina.getByRole('button', { name: 'Ver receita de Molho de exemplo' }).click()
  const leitura = pagina.getByRole('region', { name: 'Receita de Molho de exemplo' })
  await leitura.waitFor()
  await foto(pagina)
  assert.match(await texto(leitura), /Rende 1,125 kg.*Farinha 2,375/)
})

await rodar()
