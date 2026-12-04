// #3627: planilha do Excel (.xlsx) de verdade, gerada no navegador, para qualquer lista do Console.
//
// Quem exporta descreve a planilha; este arquivo cuida do formato:
//
//   gerarXlsx({
//     aba: 'Cardápio', titulo: 'Cardápio', subtitulo: 'Exportado em …',
//     colunas: [{ titulo: 'Preço', tipo: 'moeda', valor: (linha) => linha.preco, largura?: 14 }],
//     linhas: [...],
//   })  ->  Uint8Array do .xlsx
//
// Tipos: texto, moeda (R$), inteiro, decimal, data (Date ou 'aaaa-mm-dd…'), dataHora (Date ou ISO, na hora local)
// e simNao (booleano).
// Sai uma tabela do Excel (estilo, filtro e linhas zebradas), título, subtítulo, cabeçalho congelado,
// larguras pelo conteúdo e impressão em A4 paisagem. Texto vai como texto: fórmula digitada não executa.
import { criarZip } from './zip'

const LINHA_DO_CABECALHO = 4
const LARGURA_MINIMA = 8
const LARGURA_MAXIMA = 60
const TEXTO_MAXIMO = 32767

// Índice do estilo (cellXfs em styles.xml) e largura mínima de cada tipo.
const TIPOS = {
  texto: { estilo: 3, largura: 10 },
  moeda: { estilo: 4, largura: 13 },
  inteiro: { estilo: 5, largura: 8 },
  decimal: { estilo: 6, largura: 10 },
  data: { estilo: 7, largura: 12 },
  simNao: { estilo: 8, largura: 8 },
  dataHora: { estilo: 10, largura: 17 },
}
const ESTILO = { titulo: 1, subtitulo: 2, cabecalho: 9 }

export const TIPO_XLSX = 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'

export function letraDaColuna(numero) {
  let letras = ''
  for (let n = numero; n > 0; n = Math.floor((n - 1) / 26)) letras = String.fromCharCode(65 + ((n - 1) % 26)) + letras
  return letras
}

// Dia de série do Excel (1900), sem fuso: a data vale pelo dia escrito, não pelo instante.
export function serialDoExcel(valor) {
  let ano, mes, dia
  if (valor instanceof Date) {
    if (Number.isNaN(valor.getTime())) return null
    ;[ano, mes, dia] = [valor.getFullYear(), valor.getMonth() + 1, valor.getDate()]
  } else {
    const partes = /^(\d{4})-(\d{2})-(\d{2})/.exec(String(valor ?? ''))
    if (!partes) return null
    ;[ano, mes, dia] = partes.slice(1).map(Number)
  }
  return Date.UTC(ano, mes - 1, dia) / 86400000 + 25569
}

// Instante na hora local de quem exporta (a loja), com a fração do dia que o Excel usa para a hora.
export function serialComHora(valor) {
  const quando = valor instanceof Date ? valor : typeof valor === 'string' && valor ? new Date(valor) : null
  if (!quando || Number.isNaN(quando.getTime())) return null
  const minutos = quando.getHours() * 60 + quando.getMinutes()
  return serialDoExcel(quando) + Math.round((minutos / 1440) * 1e6) / 1e6
}

// oxlint-disable-next-line no-control-regex -- é justamente o caractere de controle que o XML recusa.
const PROIBIDOS_NO_XML =/[\u0000-\u0008\u000B\u000C\u000E-\u001F￾￿]/g
const limpar = (texto) => String(texto ?? '').replace(PROIBIDOS_NO_XML, '').slice(0, TEXTO_MAXIMO)
const xml = (texto) => limpar(texto).replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;')
const DECLARACAO = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n'
const NS = 'http://schemas.openxmlformats.org/spreadsheetml/2006/main'
const NS_R = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships'

// O Excel limita o nome da aba a 31 caracteres e recusa : \ / ? * [ ].
const nomeDaAba = (aba) => limpar(aba).replace(/[:\\/?*[\]]/g, ' ').replace(/^'+|'+$/g, '').replace(/\s+/g, ' ').trim().slice(0, 31).trim() || 'Planilha'
const nomeDaTabela = (aba) => `Tabela_${aba.normalize('NFD').replace(/[^A-Za-z0-9_]/g, '')}`.slice(0, 255)

// O cabeçalho é o nome da coluna da tabela: único sem distinguir caixa e nunca vazio.
function nomesUnicos(colunas) {
  const usados = new Set()
  return colunas.map((coluna, i) => {
    const base = limpar(coluna.titulo).replace(/\s+/g, ' ').trim() || `Coluna ${i + 1}`
    let nome = base
    for (let n = 2; usados.has(nome.toLocaleLowerCase('pt-BR')); n++) nome = `${base} ${n}`
    usados.add(nome.toLocaleLowerCase('pt-BR'))
    return nome
  })
}

// Converte o valor da linha no que a célula guarda: número, texto, ou nada.
function celula(tipo, valor) {
  if (valor == null || valor === '') return null
  if (tipo === 'simNao') return { texto: valor ? 'Sim' : 'Não' }
  if (tipo === 'data' || tipo === 'dataHora') {
    const serial = tipo === 'data' ? serialDoExcel(valor) : serialComHora(valor)
    return serial == null ? null : { numero: serial }
  }
  if (tipo === 'moeda' || tipo === 'inteiro' || tipo === 'decimal') {
    const numero = typeof valor === 'number' ? valor : Number(valor)
    return Number.isFinite(numero) ? { numero } : null
  }
  return { texto: limpar(valor) }
}

const larguraDoValor = (tipo, c) => {
  if (!c) return 0
  if (c.texto != null) return Math.max(...c.texto.split('\n').map((t) => t.length))
  if (tipo === 'moeda') return Math.abs(c.numero).toFixed(2).length + Math.floor(Math.log10(Math.max(Math.abs(c.numero), 1)) / 3) + 4
  if (tipo === 'data') return 10
  if (tipo === 'dataHora') return 16
  return String(c.numero).length + 1
}

const ESTILOS = DECLARACAO + `<styleSheet xmlns="${NS}">`
  + '<numFmts count="5"><numFmt numFmtId="164" formatCode="&quot;R$&quot; #,##0.00"/><numFmt numFmtId="165" formatCode="#,##0"/>'
  + '<numFmt numFmtId="166" formatCode="#,##0.00"/><numFmt numFmtId="167" formatCode="dd/mm/yyyy"/><numFmt numFmtId="168" formatCode="dd/mm/yyyy hh:mm"/></numFmts>'
  + '<fonts count="4"><font><sz val="11"/><color theme="1"/><name val="Calibri"/><family val="2"/><scheme val="minor"/></font>'
  + '<font><b/><sz val="16"/><color rgb="FF1F3A2E"/><name val="Calibri"/><family val="2"/><scheme val="minor"/></font>'
  + '<font><i/><sz val="10"/><color rgb="FF595959"/><name val="Calibri"/><family val="2"/><scheme val="minor"/></font>'
  + '<font><b/><sz val="11"/><color theme="0"/><name val="Calibri"/><family val="2"/><scheme val="minor"/></font></fonts>'
  + '<fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills>'
  + '<borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>'
  + '<cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>'
  + '<cellXfs count="11">'
  + '<xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>'
  + '<xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/>'
  + '<xf numFmtId="0" fontId="2" fillId="0" borderId="0" xfId="0" applyFont="1"/>'
  + '<xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment vertical="center"/></xf>'
  + '<xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1" applyAlignment="1"><alignment vertical="center"/></xf>'
  + '<xf numFmtId="165" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1" applyAlignment="1"><alignment vertical="center"/></xf>'
  + '<xf numFmtId="166" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1" applyAlignment="1"><alignment vertical="center"/></xf>'
  + '<xf numFmtId="167" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1" applyAlignment="1"><alignment horizontal="center" vertical="center"/></xf>'
  + '<xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment horizontal="center" vertical="center"/></xf>'
  + '<xf numFmtId="0" fontId="3" fillId="0" borderId="0" xfId="0" applyFont="1" applyAlignment="1"><alignment vertical="center"/></xf>'
  + '<xf numFmtId="168" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1" applyAlignment="1"><alignment horizontal="center" vertical="center"/></xf>'
  + '</cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>'
  + '<dxfs count="0"/><tableStyles count="0" defaultTableStyle="TableStyleMedium2" defaultPivotStyle="PivotStyleLight16"/></styleSheet>'

export function gerarXlsx({ aba, titulo, subtitulo, colunas, linhas, criadoEm = new Date() }) {
  if (!colunas?.length) throw new Error('A planilha precisa de pelo menos uma coluna.')
  const nomeAba = nomeDaAba(aba ?? titulo)
  const nomes = nomesUnicos(colunas)
  const tipos = colunas.map((c) => (TIPOS[c.tipo] ? c.tipo : 'texto'))
  const ultima = letraDaColuna(colunas.length)

  // Textos repetidos (Sim, Não, categorias) vão uma vez só em sharedStrings.
  const textos = []
  const indiceDoTexto = new Map()
  let usosDeTexto = 0
  const textoCompartilhado = (texto) => {
    usosDeTexto++
    if (!indiceDoTexto.has(texto)) { indiceDoTexto.set(texto, textos.length); textos.push(texto) }
    return indiceDoTexto.get(texto)
  }
  const celulaXml = (ref, estilo, c) => {
    if (!c) return `<c r="${ref}" s="${estilo}"/>`
    if (c.texto != null) return `<c r="${ref}" s="${estilo}" t="s"><v>${textoCompartilhado(c.texto)}</v></c>`
    return `<c r="${ref}" s="${estilo}"><v>${c.numero}</v></c>`
  }

  const larguras = nomes.map((nome, i) => colunas[i].largura ?? Math.max(TIPOS[tipos[i]].largura, nome.length + 4))
  const corpo = (linhas ?? []).map((linha, l) => {
    const r = LINHA_DO_CABECALHO + 1 + l
    const celulas = colunas.map((coluna, i) => {
      const c = celula(tipos[i], coluna.valor(linha))
      if (coluna.largura == null) larguras[i] = Math.max(larguras[i], larguraDoValor(tipos[i], c) + 2)
      return celulaXml(`${letraDaColuna(i + 1)}${r}`, TIPOS[tipos[i]].estilo, c)
    })
    return `<row r="${r}">${celulas.join('')}</row>`
  })
  // Tabela do Excel sem linha de dados pede reparo: sem linhas, vai uma em branco.
  const fimDaTabela = LINHA_DO_CABECALHO + Math.max(corpo.length, 1)
  const refTabela = `A${LINHA_DO_CABECALHO}:${ultima}${fimDaTabela}`

  const linhasDoTopo = [
    `<row r="1" ht="24" customHeight="1"><c r="A1" s="${ESTILO.titulo}" t="s"><v>${textoCompartilhado(limpar(titulo ?? nomeAba))}</v></c></row>`,
    subtitulo ? `<row r="2"><c r="A2" s="${ESTILO.subtitulo}" t="s"><v>${textoCompartilhado(limpar(subtitulo))}</v></c></row>` : '',
    `<row r="${LINHA_DO_CABECALHO}" ht="20" customHeight="1">${nomes.map((nome, i) => `<c r="${letraDaColuna(i + 1)}${LINHA_DO_CABECALHO}" s="${ESTILO.cabecalho}" t="s"><v>${textoCompartilhado(nome)}</v></c>`).join('')}</row>`,
  ]
  const folha = DECLARACAO + `<worksheet xmlns="${NS}" xmlns:r="${NS_R}">`
    + '<sheetPr><pageSetUpPr fitToPage="1"/></sheetPr>'
    + `<dimension ref="A1:${ultima}${fimDaTabela}"/>`
    + `<sheetViews><sheetView showGridLines="0" tabSelected="1" workbookViewId="0"><pane ySplit="${LINHA_DO_CABECALHO}" topLeftCell="A${LINHA_DO_CABECALHO + 1}" activePane="bottomLeft" state="frozen"/>`
    + `<selection pane="bottomLeft" activeCell="A${LINHA_DO_CABECALHO + 1}" sqref="A${LINHA_DO_CABECALHO + 1}"/></sheetView></sheetViews>`
    + '<sheetFormatPr defaultRowHeight="15"/>'
    + `<cols>${larguras.map((w, i) => `<col min="${i + 1}" max="${i + 1}" width="${Math.min(LARGURA_MAXIMA, Math.max(LARGURA_MINIMA, w))}" customWidth="1"/>`).join('')}</cols>`
    + `<sheetData>${linhasDoTopo.join('')}${corpo.join('')}</sheetData>`
    // Com uma coluna só não há o que mesclar: `A1:A1` faz o Excel pedir reparo.
    + (ultima === 'A' ? '' : `<mergeCells count="${subtitulo ? 2 : 1}"><mergeCell ref="A1:${ultima}1"/>${subtitulo ? `<mergeCell ref="A2:${ultima}2"/>` : ''}</mergeCells>`)
    + '<printOptions horizontalCentered="1"/>'
    + '<pageMargins left="0.4" right="0.4" top="0.6" bottom="0.6" header="0.3" footer="0.3"/>'
    + '<pageSetup paperSize="9" orientation="landscape" fitToWidth="1" fitToHeight="0"/>'
    + '<tableParts count="1"><tablePart r:id="rId1"/></tableParts></worksheet>'

  const nomeTabela = nomeDaTabela(nomeAba)
  const tabela = DECLARACAO + `<table xmlns="${NS}" id="1" name="${nomeTabela}" displayName="${nomeTabela}" ref="${refTabela}" totalsRowShown="0">`
    + `<autoFilter ref="${refTabela}"/><tableColumns count="${nomes.length}">${nomes.map((nome, i) => `<tableColumn id="${i + 1}" name="${xml(nome)}"/>`).join('')}</tableColumns>`
    + '<tableStyleInfo name="TableStyleMedium2" showFirstColumn="0" showLastColumn="0" showRowStripes="1" showColumnStripes="0"/></table>'

  const compartilhadas = DECLARACAO + `<sst xmlns="${NS}" count="${usosDeTexto}" uniqueCount="${textos.length}">`
    + textos.map((t) => `<si><t xml:space="preserve">${xml(t)}</t></si>`).join('') + '</sst>'

  const abaNaFormula = `'${nomeAba.replaceAll("'", "''")}'`
  const livro = DECLARACAO + `<workbook xmlns="${NS}" xmlns:r="${NS_R}"><bookViews><workbookView/></bookViews>`
    + `<sheets><sheet name="${xml(nomeAba)}" sheetId="1" r:id="rId1"/></sheets>`
    + `<definedNames><definedName name="_xlnm.Print_Titles" localSheetId="0">${xml(abaNaFormula)}!$${LINHA_DO_CABECALHO}:$${LINHA_DO_CABECALHO}</definedName></definedNames></workbook>`

  const quando = (criadoEm instanceof Date && !Number.isNaN(criadoEm.getTime()) ? criadoEm : new Date()).toISOString().replace(/\.\d{3}Z$/, 'Z')
  const nucleo = DECLARACAO + '<cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">'
    + `<dc:title>${xml(titulo ?? nomeAba)}</dc:title><dc:creator>EasyStok</dc:creator>`
    + `<dcterms:created xsi:type="dcterms:W3CDTF">${quando}</dcterms:created><dcterms:modified xsi:type="dcterms:W3CDTF">${quando}</dcterms:modified></cp:coreProperties>`
  const aplicativo = DECLARACAO + '<Properties xmlns="http://schemas.openxmlformats.org/officeDocument/2006/extended-properties"><Application>EasyStok</Application></Properties>'

  const tipoOffice = 'application/vnd.openxmlformats-officedocument'
  const rel = (id, tipo, alvo) => `<Relationship Id="${id}" Type="${tipo}" Target="${alvo}"/>`
  const rels = (...itens) => DECLARACAO + `<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">${itens.join('')}</Relationships>`
  const TIPO_REL = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships'

  return criarZip([
    { nome: '[Content_Types].xml', conteudo: DECLARACAO + '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">'
      + '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/>'
      + `<Override PartName="/xl/workbook.xml" ContentType="${tipoOffice}.spreadsheetml.sheet.main+xml"/>`
      + `<Override PartName="/xl/worksheets/sheet1.xml" ContentType="${tipoOffice}.spreadsheetml.worksheet+xml"/>`
      + `<Override PartName="/xl/styles.xml" ContentType="${tipoOffice}.spreadsheetml.styles+xml"/>`
      + `<Override PartName="/xl/sharedStrings.xml" ContentType="${tipoOffice}.spreadsheetml.sharedStrings+xml"/>`
      + `<Override PartName="/xl/tables/table1.xml" ContentType="${tipoOffice}.spreadsheetml.table+xml"/>`
      + '<Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/>'
      + `<Override PartName="/docProps/app.xml" ContentType="${tipoOffice}.extended-properties+xml"/></Types>` },
    { nome: '_rels/.rels', conteudo: rels(rel('rId1', `${TIPO_REL}/officeDocument`, 'xl/workbook.xml'),
      rel('rId2', 'http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties', 'docProps/core.xml'),
      rel('rId3', `${TIPO_REL}/extended-properties`, 'docProps/app.xml')) },
    { nome: 'docProps/core.xml', conteudo: nucleo },
    { nome: 'docProps/app.xml', conteudo: aplicativo },
    { nome: 'xl/workbook.xml', conteudo: livro },
    { nome: 'xl/_rels/workbook.xml.rels', conteudo: rels(rel('rId1', `${TIPO_REL}/worksheet`, 'worksheets/sheet1.xml'),
      rel('rId2', `${TIPO_REL}/styles`, 'styles.xml'), rel('rId3', `${TIPO_REL}/sharedStrings`, 'sharedStrings.xml')) },
    { nome: 'xl/styles.xml', conteudo: ESTILOS },
    { nome: 'xl/sharedStrings.xml', conteudo: compartilhadas },
    { nome: 'xl/worksheets/sheet1.xml', conteudo: folha },
    { nome: 'xl/worksheets/_rels/sheet1.xml.rels', conteudo: rels(rel('rId1', `${TIPO_REL}/table`, '../tables/table1.xml')) },
    { nome: 'xl/tables/table1.xml', conteudo: tabela },
  ])
}
