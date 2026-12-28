// Recorte dos Itens do cardápio (gestão): disponibilidade, categoria (#1808) e busca, combinados.
import { categoriasComContagem, daCategoria } from './categorias.js'

// #3510: só prato no site e não arquivado entra na fila de alérgenos. "alergenos" ausente: ainda não lido.
export const podeEstarNaFilaDeAlergenos = (item) => item.noSite === true && !item.arquivado
const alergenoAInformar = (item) => podeEstarNaFilaDeAlergenos(item) && item.alergenos?.trim() === ''

export const FILTROS_DO_CARDAPIO = [
  { id: 'todos', rotulo: 'Todos', aceita: () => true },
  { id: 'hoje', rotulo: 'Disponíveis hoje', aceita: (item) => item.hoje && !item.arquivado },
  { id: 'fora', rotulo: 'Fora de hoje', aceita: (item) => !item.hoje || item.arquivado },
  { id: 'sem-foto', rotulo: 'Sem foto', aceita: (item) => !item.foto },
  // #2258 (auditoria C1): é o número "pratos com pendência" da home; o link dela cai neste filtro.
  { id: 'pendencia', rotulo: 'Com pendência', aceita: (item) => !item.arquivado && item.pendencias?.length > 0 },
  // #3510: fila própria, fora das pendências e do alerta do Início.
  { id: 'alergenos', rotulo: 'Alérgenos a informar', curto: 'Alérgenos', aceita: alergenoAInformar },
]

// #2258 (auditoria C1): o filtro vai no terceiro segmento da rota, `#/m/cardapio/itens/pendencia`. O
// roteador lê só módulo e tela; o resto é de quem monta a lista (mesmo desenho do Financeiro).
export const hashDoFiltro = (id) => `#/m/cardapio/itens/${id}`
export function filtroDaHash(hash) {
  const id = String(hash ?? '').split('/')[4]
  return FILTROS_DO_CARDAPIO.some((f) => f.id === id) ? id : null
}

// #2258 (auditoria C4): "massas recheadas" aparece como "Massas recheadas". Só a exibição muda; o
// valor que filtra e que vai à API segue como está.
export function rotuloDaCategoria(categoria) {
  const texto = String(categoria ?? '').trim()
  return texto.charAt(0).toLocaleUpperCase('pt-BR') + texto.slice(1)
}

const normalizar = (texto) => String(texto ?? '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase()
const aceitaDoFiltro = (filtro) => (FILTROS_DO_CARDAPIO.find((f) => f.id === filtro) ?? FILTROS_DO_CARDAPIO[0]).aceita

// A busca olha nome, categoria e porção ("lasanha", "massas" ou "800 g").
function naBusca(itens, busca) {
  const termo = normalizar(String(busca ?? '').trim())
  if (!termo) return itens ?? []
  return (itens ?? []).filter((item) => normalizar(`${item.nome} ${item.categoria ?? ''} ${item.porcao ?? ''}`).includes(termo))
}

export function filtrarCardapio(itens, { filtro = 'todos', categoria = null, busca = '' } = {}) {
  const aceita = aceitaDoFiltro(filtro)
  return naBusca(itens, busca).filter((item) => aceita(item) && daCategoria(item, categoria))
}

// #3510: o número da fila é conferido contra o banco, então ignora busca e categoria; nulo enquanto falta ler.
const totalDaFilaDeAlergenos = (itens) => itens.some((i) => podeEstarNaFilaDeAlergenos(i) && i.alergenos === undefined)
  ? null
  : itens.filter(alergenoAInformar).length

// Cada contagem aplica os outros recortes: o número do chip é o que a lista mostra ao tocá-lo (a fila de
// alérgenos chega lá porque a tela limpa busca e categoria ao abri-la). As categorias vêm da lista inteira,
// para os chips não sumirem nem trocarem de lugar com o recorte.
export function contagensDoCardapio(itens, { filtro = 'todos', categoria = null, busca = '' } = {}) {
  const buscados = naBusca(itens, busca)
  const daCategoriaEscolhida = buscados.filter((item) => daCategoria(item, categoria))
  const doFiltro = buscados.filter(aceitaDoFiltro(filtro))
  const totais = new Map(categoriasComContagem(doFiltro).map((c) => [c.nome, c.total]))
  return {
    filtros: {
      ...Object.fromEntries(FILTROS_DO_CARDAPIO.map((f) => [f.id, daCategoriaEscolhida.filter(f.aceita).length])),
      alergenos: totalDaFilaDeAlergenos(itens ?? []),
    },
    categorias: categoriasComContagem(itens).map(({ nome }) => ({ nome, total: totais.get(nome) ?? 0 })),
    todas: doFiltro.length,
  }
}

// A posição é a lista completa do servidor; ordenar um recorte mudaria vizinhos invisíveis.
export const podeReordenar = ({ filtro = 'todos', categoria = null, busca = '' } = {}) =>
  filtro === 'todos' && !categoria && !String(busca ?? '').trim()
