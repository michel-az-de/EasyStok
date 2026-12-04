// #3627: grava um .xlsx do Cardápio com dados de exemplo para abrir no Excel de verdade ou passar no
// validador do Open XML SDK. Não é prova do gate: depende de Excel ou .NET na máquina.
//
//   node ferramentas/apoio-3627-gerar-xlsx.mjs [saida.xlsx]
import { mkdirSync, writeFileSync } from 'node:fs'
import { dirname, resolve } from 'node:path'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})
const { gerarXlsx } = await import('../src/componentes/planilha/xlsx.js')
const { planilhaDoCardapio } = await import('../src/dominio/planilhaDoCardapio.js')

const prato = (nome, categoria, preco, extra = {}) => ({ sku: nome, nome, categoria, linha: 'servir', porcao: '', porcoes: 0, preco, hoje: true, noSite: true, arquivado: false, emValidacao: false, novidadeAte: null, pendencias: [], ...extra })
const itens = [
  prato('Lasanha à bolonhesa', 'massas', 58.9, { porcao: '500 g' }),
  prato('Nhoque ao sugo', 'massas', 42, { porcoes: 2 }),
  prato('Escondidinho de carne seca', 'pratos', 54.5, { linha: 'casa', novidadeAte: '2026-12-24' }),
  prato('Caldo verde', 'caldos', 28, { hoje: false, pendencias: ['SemFoto', 'DescricaoCurta'] }),
  prato('Torta "da vó" & creme', null, 1234.56, { noSite: false, emValidacao: true, pendencias: ['SemCategoria'] }),
  prato('=HYPERLINK("x")', 'sobremesas', 9.9, { arquivado: true }),
]
const saida = resolve(process.argv[2] ?? '.build/3627/cardapio.xlsx')
mkdirSync(dirname(saida), { recursive: true })
writeFileSync(saida, gerarXlsx(planilhaDoCardapio(itens, new Date(2026, 11, 4, 12, 13))))
console.log(saida)
