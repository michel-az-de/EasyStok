// #3627: gerador de planilha Excel (.xlsx) do Console e a planilha do Cardápio.
// Abre o .xlsx gerado como o Excel abriria: lê o ZIP, confere o CRC de cada parte e o XML de cada uma.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'
import { test } from 'node:test'
import { lerZip, xmlBemFormado } from './apoio-3627-ler-xlsx.mjs'

// O `src/` importa sem extensão, como o Vite aceita.
registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})
const { gerarXlsx, letraDaColuna, serialDoExcel } = await import('../src/componentes/planilha/xlsx.js')
const { planilhaDoCardapio } = await import('../src/dominio/planilhaDoCardapio.js')

const SPEC = {
  aba: 'Cardápio',
  titulo: 'Cardápio da Casa',
  subtitulo: 'Exportado em 04/12/2026 12:13 · 3 pratos',
  colunas: [
    { titulo: 'Prato', tipo: 'texto', valor: (l) => l.nome },
    { titulo: 'Preço', tipo: 'moeda', valor: (l) => l.preco },
    { titulo: 'Porções', tipo: 'inteiro', valor: (l) => l.porcoes },
    { titulo: 'Hoje', tipo: 'simNao', valor: (l) => l.hoje },
    { titulo: 'Novidade até', tipo: 'data', valor: (l) => l.ate },
    { titulo: 'Prato', tipo: 'texto', valor: () => '=SOMA(A1)' },
  ],
  linhas: [
    { nome: 'Lasanha & salada <grande>', preco: 49.9, porcoes: 2, hoje: true, ate: '2026-12-25' },
    { nome: 'Caldo\u0007 verde', preco: null, porcoes: 0, hoje: false, ate: null },
    { nome: 'Pudim "da vó"', preco: 12, porcoes: 1, hoje: true, ate: '2026-01-01T15:00:00Z' },
  ],
}

test('o ZIP é válido e traz todas as partes de uma pasta de trabalho com tabela', () => {
  const partes = lerZip(gerarXlsx(SPEC))
  for (const parte of ['[Content_Types].xml', '_rels/.rels', 'xl/workbook.xml', 'xl/_rels/workbook.xml.rels', 'xl/styles.xml',
    'xl/sharedStrings.xml', 'xl/worksheets/sheet1.xml', 'xl/worksheets/_rels/sheet1.xml.rels', 'xl/tables/table1.xml', 'docProps/core.xml', 'docProps/app.xml']) {
    assert.ok(partes.has(parte), `falta ${parte}`)
    xmlBemFormado(parte, partes.get(parte))
  }
  assert.match(partes.get('[Content_Types].xml'), /PartName="\/xl\/tables\/table1.xml" ContentType="application\/vnd.openxmlformats-officedocument.spreadsheetml.table\+xml"/)
})

test('a tabela é uma tabela do Excel com estilo, filtro e cabeçalho único', () => {
  const partes = lerZip(gerarXlsx(SPEC))
  const tabela = partes.get('xl/tables/table1.xml')
  // Título na 1, subtítulo na 2, linha em branco, cabeçalho na 4 e 3 linhas: A4:F7.
  assert.match(tabela, /ref="A4:F7"/)
  assert.match(tabela, /<autoFilter ref="A4:F7"\/>/)
  assert.match(tabela, /<tableStyleInfo name="TableStyleMedium2" showFirstColumn="0" showLastColumn="0" showRowStripes="1" showColumnStripes="0"\/>/)
  assert.match(tabela, /<tableColumns count="6">/)
  const nomes = [...tabela.matchAll(/<tableColumn id="\d+" name="([^"]*)"/g)].map((m) => m[1])
  assert.deepEqual(nomes, ['Prato', 'Preço', 'Porções', 'Hoje', 'Novidade até', 'Prato 2'])
  assert.match(partes.get('xl/worksheets/sheet1.xml'), /<tableParts count="1"><tablePart r:id="rId1"\/><\/tableParts>/)
})

test('cada tipo sai com o formato certo e o valor como número, não como texto', () => {
  const partes = lerZip(gerarXlsx(SPEC))
  const folha = partes.get('xl/worksheets/sheet1.xml')
  const estilos = partes.get('xl/styles.xml')
  assert.match(estilos, /formatCode="&quot;R\$&quot; #,##0.00"/)
  assert.match(estilos, /formatCode="dd\/mm\/yyyy"/)
  const cellXfs = estilos.match(/<cellXfs[^>]*>(.*?)<\/cellXfs>/)[1]
  const xf = (formato) => [...cellXfs.matchAll(/<xf numFmtId="(\d+)"/g)].findIndex((m) => m[1] === formato)
  // Preço é número com o estilo de moeda; vazio fica sem valor.
  assert.match(folha, new RegExp(`<c r="B5" s="${xf('164')}"><v>49.9</v></c>`))
  assert.match(folha, /<c r="B6" s="\d+"\/>/)
  // Inteiro e Sim/Não.
  assert.match(folha, /<c r="C5" s="\d+"><v>2<\/v><\/c>/)
  const compartilhadas = [...partes.get('xl/sharedStrings.xml').matchAll(/<si><t xml:space="preserve">([^<]*)<\/t><\/si>/g)].map((m) => m[1])
  const texto = (ref) => compartilhadas[Number(folha.match(new RegExp(`<c r="${ref}" s="\\d+" t="s"><v>(\\d+)</v>`))[1])]
  assert.equal(texto('D5'), 'Sim')
  assert.equal(texto('D6'), 'Não')
  // Data vira o número de série do Excel (25/12/2026 = 46381), na data local do texto.
  assert.match(folha, /<c r="E5" s="\d+"><v>46381<\/v><\/c>/)
  assert.match(folha, /<c r="E7" s="\d+"><v>46023<\/v><\/c>/)
  // Texto escapado, sem caractere de controle, e fórmula fica texto.
  assert.equal(texto('A5'), 'Lasanha &amp; salada &lt;grande&gt;')
  assert.equal(texto('A6'), 'Caldo verde')
  assert.equal(texto('F5'), '=SOMA(A1)')
  assert.ok(!/<f>/.test(folha), 'nenhuma fórmula')
})

test('título, painel congelado, larguras e impressão em paisagem', () => {
  const folha = lerZip(gerarXlsx(SPEC)).get('xl/worksheets/sheet1.xml')
  assert.match(folha, /<pane ySplit="4" topLeftCell="A5" activePane="bottomLeft" state="frozen"\/>/)
  assert.match(folha, /<mergeCell ref="A1:F1"\/>/)
  assert.equal([...folha.matchAll(/<col min="(\d+)" max="\1" width="[\d.]+" customWidth="1"\/>/g)].length, 6)
  assert.match(folha, /<pageSetup [^>]*orientation="landscape"/)
})

test('o nome da aba respeita o limite do Excel', () => {
  const livro = lerZip(gerarXlsx({ ...SPEC, aba: 'Pratos: [todos] / cardápio da casa toda' })).get('xl/workbook.xml')
  const nome = livro.match(/<sheet name="([^"]*)"/)[1]
  assert.ok(nome.length <= 31 && !/[:\\/?*[\]]/.test(nome), nome)
})

test('sem linhas, a tabela ainda abre com uma linha vazia', () => {
  const tabela = lerZip(gerarXlsx({ ...SPEC, linhas: [] })).get('xl/tables/table1.xml')
  assert.match(tabela, /ref="A4:F5"/)
})

test('o que costuma fazer o Excel pedir reparo não aparece (#3627, banca)', () => {
  const partes = lerZip(gerarXlsx({
    ...SPEC,
    colunas: [
      { titulo: 'Valor', tipo: 'decimal', valor: (l) => l.v },
      { titulo: 'VALOR', tipo: 'texto', valor: () => 'x' },
      { titulo: '  ', tipo: 'texto', valor: () => 'y' },
    ],
    linhas: [{ v: Number.NaN }, { v: Infinity }, { v: 1.5 }],
  }))
  const folha = partes.get('xl/worksheets/sheet1.xml')
  const tabela = partes.get('xl/tables/table1.xml')
  // NaN e Infinity viram célula vazia.
  assert.match(folha, /<c r="A5" s="\d+"\/>/)
  assert.match(folha, /<c r="A6" s="\d+"\/>/)
  assert.match(folha, /<c r="A7" s="\d+"><v>1.5<\/v><\/c>/)
  // Nome de coluna único sem distinguir caixa e nunca vazio; o cabeçalho da folha diz o mesmo.
  const nomes = [...tabela.matchAll(/<tableColumn id="\d+" name="([^"]*)"/g)].map((m) => m[1])
  assert.deepEqual(nomes, ['Valor', 'VALOR 2', 'Coluna 3'])
  const compartilhadas = [...partes.get('xl/sharedStrings.xml').matchAll(/<t xml:space="preserve">([^<]*)<\/t>/g)].map((m) => m[1])
  for (const nome of nomes) assert.ok(compartilhadas.includes(nome), `cabeçalho ${nome} na folha`)
  // displayName sem espaço e começando por letra; autoFiltro só na tabela.
  assert.match(tabela, /displayName="[A-Za-z_][A-Za-z0-9_]*"/)
  assert.ok(!folha.includes('<autoFilter'), 'autoFilter repetido na folha')
  // Ordem dos filhos de <worksheet> exigida pelo esquema.
  const ordem = ['sheetPr', 'dimension', 'sheetViews', 'sheetFormatPr', 'cols', 'sheetData', 'mergeCells', 'printOptions', 'pageMargins', 'pageSetup', 'tableParts']
  const posicoes = ordem.map((t) => folha.indexOf(`<${t}`)).filter((i) => i >= 0)
  assert.deepEqual(posicoes, [...posicoes].sort((a, b) => a - b))
  // Os dois primeiros preenchimentos são os reservados pelo Excel.
  assert.match(partes.get('xl/styles.xml'), /<fills count="\d+"><fill><patternFill patternType="none"\/><\/fill><fill><patternFill patternType="gray125"\/><\/fill>/)
})

test('auxiliares: letra da coluna e série da data', () => {
  assert.deepEqual([1, 26, 27, 52, 703].map(letraDaColuna), ['A', 'Z', 'AA', 'AZ', 'AAA'])
  assert.equal(serialDoExcel('1900-03-01'), 61)
  assert.equal(serialDoExcel(''), null)
})

test('a planilha do Cardápio leva o recorte da tela com as colunas da lista', () => {
  const itens = [
    { sku: 'a', nome: 'Lasanha', categoria: 'massas', linha: 'servir', porcao: '500 g', porcoes: 0, preco: 49.9, hoje: true, noSite: true, arquivado: false, emValidacao: false, novidadeAte: null, pendencias: [] },
    { sku: 'b', nome: 'Torta', categoria: null, linha: 'casa', porcao: '', porcoes: 3, preco: 30, hoje: false, noSite: false, arquivado: true, emValidacao: true, novidadeAte: '2026-12-20', pendencias: ['SemFoto'] },
  ]
  const spec = planilhaDoCardapio(itens, new Date(2026, 11, 4, 12, 13))
  assert.equal(spec.nome, 'cardapio-2026-12-04.xlsx')
  assert.equal(spec.subtitulo, 'Exportado em 04/12/2026 12:13 · 2 pratos')
  const titulos = spec.colunas.map((c) => c.titulo)
  assert.deepEqual(titulos, ['Prato', 'Categoria', 'Linha', 'Porção', 'Preço', 'Hoje', 'No site', 'Situação', 'Novidade até', 'Pendências'])
  const linha = (item) => spec.colunas.map((c) => c.valor(item))
  assert.deepEqual(linha(itens[0]), ['Lasanha', 'Massas', 'Para servir', '500 g', 49.9, true, true, 'No cardápio', null, ''])
  assert.deepEqual(linha(itens[1]), ['Torta', '', 'Preparar em casa', '3 porções', 30, false, false, 'Fora do cardápio · Em validação', '2026-12-20', 'Sem foto'])
  assert.equal(planilhaDoCardapio([itens[0]], new Date(2026, 11, 4)).subtitulo.endsWith('1 prato'), true)
  // A spec vira um arquivo de verdade.
  assert.ok(lerZip(gerarXlsx(spec)).get('xl/tables/table1.xml').includes('ref="A4:J6"'))
})

// ── Pedidos e Clientes (#3627, pedido do Felipe em 04/12) ─────────────────────────────────────────────
const { colherPaginas } = await import('../src/aplicacao/colherPaginas.js')
const { planilhaDePedidos } = await import('../src/dominio/planilhaDePedidos.js')
const { planilhaDeClientes } = await import('../src/dominio/planilhaDeClientes.js')
const linhaDa = (spec, item) => spec.colunas.map((c) => c.valor(item))

test('data e hora vira série com fração e formato de data e hora', () => {
  const partes = lerZip(gerarXlsx({ aba: 'x', titulo: 'x', colunas: [{ titulo: 'Quando', tipo: 'dataHora', valor: (l) => l.q }],
    linhas: [{ q: new Date(2026, 11, 25, 18, 0) }, { q: 'lixo' }] }))
  assert.match(partes.get('xl/styles.xml'), /formatCode="dd\/mm\/yyyy hh:mm"/)
  const folha = partes.get('xl/worksheets/sheet1.xml')
  assert.match(folha, /<c r="A5" s="\d+"><v>46381.75<\/v><\/c>/)
  assert.match(folha, /<c r="A6" s="\d+"\/>/)
})

test('colher páginas junta o filtro inteiro, para no total e respeita o limite', async () => {
  const banco = Array.from({ length: 450 }, (_, i) => i + 1)
  const pedidas = []
  const buscar = async (pagina, tamanho) => { pedidas.push([pagina, tamanho]); return { itens: banco.slice((pagina - 1) * tamanho, pagina * tamanho), total: banco.length } }
  const tudo = await colherPaginas(buscar, { tamanhoPagina: 200 })
  assert.deepEqual([tudo.itens.length, tudo.total, tudo.cortado], [450, 450, false])
  assert.deepEqual(pedidas, [[1, 200], [2, 200], [3, 200]])
  const cortado = await colherPaginas(buscar, { tamanhoPagina: 200, limite: 300 })
  assert.deepEqual([cortado.itens.length, cortado.total, cortado.cortado], [300, 450, true])
  // Página vazia antes do total (lista mudou no meio) encerra sem laço infinito.
  const curto = await colherPaginas(async (p) => ({ itens: p === 1 ? [1, 2] : [], total: 99 }), { tamanhoPagina: 2 })
  assert.deepEqual(curto.itens, [1, 2])
})

test('com uma coluna só, o título não vira mescla de uma célula (revisão #3634)', () => {
  const partes = lerZip(gerarXlsx({ ...SPEC, colunas: [SPEC.colunas[0]] }))
  assert.doesNotMatch(partes.get('xl/worksheets/sheet1.xml'), /<mergeCell/)
})

test('colher páginas tira o repetido quando a lista anda entre uma página e outra (revisão #3634)', async () => {
  const paginas = [[{ id: 'a' }, { id: 'b' }], [{ id: 'b' }, { id: 'c' }], [{ id: 'd' }]]
  const { itens, cortado } = await colherPaginas(async (p) => ({ itens: paginas[p - 1] ?? [], total: 5 }), { tamanhoPagina: 2 })
  assert.deepEqual(itens.map((i) => i.id), ['a', 'b', 'c', 'd'])
  // A lista que andou não é o limite da planilha: o subtítulo não pode dizer que cortou.
  assert.equal(cortado, false)
})

test('a data do cliente sai no dia de quem exporta, não no dia UTC (revisão #3634)', () => {
  const fuso = process.env.TZ
  process.env.TZ = 'America/Sao_Paulo'
  try {
    // 22h de 20/11 em Brasília é 01h de 21/11 em UTC.
    const spec = planilhaDeClientes([{ id: 'c1', nome: 'Ana', relacao: { ultimaCompraEm: '2026-11-21T01:00:00Z', criadoEm: '2026-03-01T02:30:00Z' } }], { total: 1, cortado: false })
    const coluna = (titulo) => spec.colunas.find((c) => c.titulo === titulo).valor(spec.linhas[0])
    assert.equal(serialDoExcel(coluna('Última compra')), serialDoExcel('2026-11-20'))
    assert.equal(serialDoExcel(coluna('Cliente desde')), serialDoExcel('2026-02-28'))
  } finally {
    if (fuso === undefined) delete process.env.TZ; else process.env.TZ = fuso
  }
})

test('a planilha de Pedidos leva número, cliente, itens, situação, entrega e total', () => {
  const pedido = { id: 'p1', numeroDoDia: 7, dataNumero: '2026-12-04', criadoEm: '2026-12-04T15:10:00Z', origem: 'whatsapp', clienteNome: 'Ana', clienteTelefone: '5511988887777',
    clienteApt: '42', itensResumo: [{ nome: 'Lasanha', quantidade: 2 }], itensCount: 3, status: 'em_preparo', atrasado: true, agendadoParaEm: '2026-12-05T21:00:00Z', total: 120, totalPago: 100 }
  const spec = planilhaDePedidos([pedido], { total: 1, cortado: false }, new Date(2026, 11, 4, 12, 13))
  assert.equal(spec.nome, 'pedidos-2026-12-04.xlsx')
  assert.equal(spec.subtitulo, 'Exportado em 04/12/2026 12:13 · 1 pedido')
  assert.deepEqual(spec.colunas.map((c) => c.titulo), ['Pedido', 'Feito em', 'Canal', 'Cliente', 'Telefone', 'Apto', 'Itens', 'Situação', 'Atrasado', 'Entrega agendada', 'Total', 'Pagamento'])
  const [numero, feito, canal, cliente, tel, apto, itens, situacao, atrasado, entrega, total, pagamento] = linhaDa(spec, pedido)
  assert.equal(numero, 'Nº 007 de 04/12')
  assert.ok(feito instanceof Date && feito.toISOString() === '2026-12-04T15:10:00.000Z')
  assert.deepEqual([canal, cliente, apto, atrasado, total], ['WhatsApp', 'Ana', '42', true, 120])
  assert.match(tel, /\(11\) 98888-7777/)
  assert.equal(itens, '2× Lasanha +2 itens')
  assert.equal(typeof situacao, 'string'); assert.ok(situacao.length > 0)
  assert.ok(entrega instanceof Date)
  assert.equal(pagamento.replace(/\s/g, ' '), 'Falta R$ 20,00')
  const semAgenda = linhaDa(spec, { ...pedido, agendadoParaEm: null, clienteNome: '' })
  assert.deepEqual([semAgenda[3], semAgenda[9]], ['Cliente sem nome', null])
  assert.equal(planilhaDePedidos([pedido], { total: 9000, cortado: true }, new Date(2026, 11, 4, 12, 13)).subtitulo, 'Exportado em 04/12/2026 12:13 · 1 de 9000 pedidos (limite da planilha)')
  assert.ok(lerZip(gerarXlsx(spec)).get('xl/tables/table1.xml').includes('ref="A4:L5"'))
})

test('a planilha de Clientes leva contato, situação e o relacionamento com a loja', () => {
  const cliente = { id: 'c1', nome: 'Bia Souza', telefone: '5511977776666', email: 'bia@exemplo.com', ativo: true, orderCount: 4,
    relacao: { estagio: 'recorrente', emRisco: true, compras: 4, gastoTotal: 480.5, ticketMedio: 120.13, ultimaCompraEm: '2026-11-20T18:00:00Z', criadoEm: '2025-03-02T10:00:00Z', tags: ['vip_natal'] } }
  const spec = planilhaDeClientes([cliente], { total: 1, cortado: false }, new Date(2026, 11, 4, 12, 13))
  assert.equal(spec.nome, 'clientes-2026-12-04.xlsx')
  assert.deepEqual(spec.colunas.map((c) => c.titulo), ['Nome', 'Telefone', 'E-mail', 'Situação', 'Estágio', 'Em risco', 'Compras', 'Gasto total', 'Ticket médio', 'Última compra', 'Cliente desde', 'Tags'])
  const linha = linhaDa(spec, cliente)
  assert.deepEqual([linha[0], linha[2], linha[3], linha[5], linha[6], linha[7], linha[8], linha[9], linha[10], linha[11]],
    ['Bia Souza', 'bia@exemplo.com', 'Cliente', true, 4, 480.5, 120.13, new Date('2026-11-20T18:00:00Z'), new Date('2025-03-02T10:00:00Z'), 'vip natal'])
  assert.match(linha[1], /\(11\) 97777-6666/)
  const lead = linhaDa(spec, { id: 'c2', nome: '', telefone: '5511900001111', orderCount: 0, ativo: false, relacao: {} })
  assert.equal(lead[3], 'Inativo')
  assert.deepEqual([lead[4], lead[5], lead[6], lead[7], lead[11]], ['', false, null, null, ''])
  assert.equal(linhaDa(spec, { id: 'c3', nome: 'Caio', orderCount: 0, relacao: {} })[3], 'Sem pedido ainda')
})
