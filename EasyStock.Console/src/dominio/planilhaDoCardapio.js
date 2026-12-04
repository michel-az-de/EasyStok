// #3627: a planilha do Cardápio. Declara as colunas; o formato do .xlsx é do gerador em componentes/planilha.
// Sai o recorte que a lista mostra (filtro, categoria e busca), na ordem da tela.
import { rotuloDaCategoria } from './filtroDoCardapio'
import { rotuloDasPendencias } from './dicasDoCardapio'
import { carimboDaPlanilha } from './carimboDaPlanilha'

export const ROTULO_DA_LINHA = { servir: 'Para servir', casa: 'Preparar em casa' }

const porcaoDoPrato = (item) => (item.porcoes > 0 ? `${item.porcoes} ${item.porcoes === 1 ? 'porção' : 'porções'}` : item.porcao ?? '')
const situacao = (item) => [item.arquivado && 'Fora do cardápio', item.emValidacao && 'Em validação'].filter(Boolean).join(' · ') || 'No cardápio'

const COLUNAS = [
  { titulo: 'Prato', tipo: 'texto', valor: (i) => i.nome },
  { titulo: 'Categoria', tipo: 'texto', valor: (i) => rotuloDaCategoria(i.categoria) },
  { titulo: 'Linha', tipo: 'texto', valor: (i) => ROTULO_DA_LINHA[i.linha] ?? '' },
  { titulo: 'Porção', tipo: 'texto', valor: porcaoDoPrato },
  { titulo: 'Preço', tipo: 'moeda', valor: (i) => i.preco },
  { titulo: 'Hoje', tipo: 'simNao', valor: (i) => i.hoje },
  { titulo: 'No site', tipo: 'simNao', valor: (i) => i.noSite },
  { titulo: 'Situação', tipo: 'texto', valor: situacao },
  { titulo: 'Novidade até', tipo: 'data', valor: (i) => i.novidadeAte },
  { titulo: 'Pendências', tipo: 'texto', valor: (i) => rotuloDasPendencias(i.pendencias) },
]

export const planilhaDoCardapio = (itens, agora = new Date()) => ({
  ...carimboDaPlanilha('cardapio', agora, { mostrados: itens.length, singular: 'prato', plural: 'pratos' }),
  aba: 'Cardápio',
  titulo: 'Cardápio',
  colunas: COLUNAS,
  linhas: itens,
})
