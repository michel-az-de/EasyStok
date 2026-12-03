import { gramasDaPorcao, mililitrosDoTexto } from './porcoes'

// #3555: o que a lista de Receitas calcula para a decisão. Puro. O preço e o tamanho vêm da gestão do cardápio; o
// rendimento e o custo, das receitas. A margem é só de insumos. Sem dado seguro, o valor é null com o motivo.
export const temReceita = (r) => (r?.linhas ?? 0) > 0

// O tamanho do prato na base: gramas (massa) ou mililitros (volume).
export function tamanhoDoTexto(texto) {
  const gramas = gramasDaPorcao({ peso: texto })
  if (gramas != null) return { valor: gramas, grandeza: 'massa' }
  const ml = mililitrosDoTexto(texto)
  return ml == null ? null : { valor: ml, grandeza: 'volume' }
}

const RENDIMENTO = { G: ['massa', 1], Kg: ['massa', 1000], Ml: ['volume', 1], L: ['volume', 1000] }
const positivo = (valor) => (Number(valor) > 0 ? Number(valor) : null)
const semValor = (motivo) => ({ custo: null, motivo })

// O custo da unidade vendida: em porções, o custo por porção do EasyStok; em peso ou volume, o custo total (e não o
// por kg, que vem arredondado) na proporção do tamanho do prato.
function custoDaUnidade(receita, prato, tamanho, tamanhos) {
  if (receita.unidadeRendimento === 'Un') {
    return receita.custoPorRendimento == null ? semValor(null) : { custo: Number(receita.custoPorRendimento), motivo: null }
  }
  if (receita.custoTotal == null) return semValor(null)
  const medida = RENDIMENTO[receita.unidadeRendimento]
  const rendimento = positivo(receita.rendimento)
  if (!medida || !rendimento) return semValor('confira o rendimento')
  if (!prato) return semValor('sem os dados do cardápio')
  if (tamanhos > 1) return semValor('vários tamanhos')
  // Com porção cadastrada, o texto do tamanho que chega é o do item, que pode não ser o dela.
  if (tamanhos === 1) return semValor('informe o rendimento em porções')
  if (!tamanho) return semValor('tamanho do prato não lido')
  const [grandeza, fator] = medida
  if (tamanho.grandeza !== grandeza) {
    return semValor(tamanho.grandeza === 'volume' ? 'prato em ml, receita em peso' : 'prato em peso, receita em volume')
  }
  return { custo: Number(receita.custoTotal) / (rendimento * fator) * tamanho.valor, motivo: null }
}

function analisarPrato(receita, prato) {
  // O preço da gestão é o menor entre os tamanhos: com mais de um, não há margem. Preço por kg ou litro só sem porção,
  // porque o tamanho é o do item.
  const tamanhos = Math.max(Number(receita.porcoes) || 0, Number(prato?.porcoes) || 0)
  const variosTamanhos = tamanhos > 1
  const preco = positivo(prato?.preco)
  const tamanho = tamanhoDoTexto(prato?.porcao)
  const precoPorBase = preco != null && tamanho && tamanhos === 0
    ? { valor: preco * 1000 / tamanho.valor, unidade: tamanho.grandeza === 'massa' ? 'kg' : 'L' }
    : null
  const com = temReceita(receita)
  const { custo, motivo: motivoDoCusto } = com ? custoDaUnidade(receita, prato, tamanho, tamanhos) : semValor(null)
  const custoIncompleto = com && (receita.unidadeRendimento === 'Un' ? receita.custoPorRendimento : receita.custoTotal) == null
  const motivoDaMargem = custo == null ? null : !prato ? 'sem os dados do cardápio' : variosTamanhos ? 'vários tamanhos' : preco == null ? 'sem preço' : null
  const margem = custo != null && motivoDaMargem == null ? preco - custo : null
  return {
    receita, sku: receita.sku, nome: receita.nome, temReceita: com, tamanhos, variosTamanhos, preco, precoPorBase, custo, custoIncompleto,
    margem, margemPct: margem == null ? null : margem / preco * 100,
    peloPeso: custo != null && receita.unidadeRendimento !== 'Un',
    grandeza: tamanho?.grandeza ?? null,
    situacao: !com ? 'semReceita' : custo == null ? 'incompleta' : 'comCusto',
    motivo: motivoDoCusto ?? motivoDaMargem,
  }
}

export function analisarReceitas(receitas = [], pratos = []) {
  const porSku = new Map(pratos.map((p) => [p.sku, p]))
  return receitas.map((r) => analisarPrato(r, porSku.get(r.sku) ?? null))
}

const semAcento = (texto) => String(texto ?? '').normalize('NFD').replace(/[̀-ͯ]/g, '').toLocaleLowerCase('pt-BR').trim()
const MEDIDA_NO_NOME = /\d+(?:[.,]\d+)?\s*(?:kg|g|gr|ml|l|litros?)(?![a-z])/g
export const nomeSemTamanho = (nome) => semAcento(nome).replace(MEDIDA_NO_NOME, ' ').replace(/[\s()·\-–,]+/g, ' ').trim()

export function resumoDasReceitas(analises = []) {
  const comReceita = analises.filter((a) => a.temReceita).length
  const custoFechado = analises.filter((a) => a.situacao === 'comCusto').length
  const comMargem = analises.filter((a) => a.margemPct != null)
  const menor = ordenarAnalises(comMargem, 'menorMargem')[0]
  return {
    total: analises.length,
    comReceita,
    custoFechado,
    incompletos: comReceita - custoFechado,
    margemMedia: comMargem.length ? comMargem.reduce((soma, a) => soma + a.margemPct, 0) / comMargem.length : null,
    menorMargem: menor ? { nome: menor.nome, pct: menor.margemPct } : null,
    receitasBase: new Set(analises.map((a) => nomeSemTamanho(a.nome))).size,
  }
}

export const VISTA_INICIAL = { filtro: 'todas', busca: '', ordem: 'cardapio' }

export function filtrarAnalises(analises, { filtro = 'todas', busca = '' } = {}) {
  const termo = semAcento(busca)
  return analises.filter((a) => (filtro === 'todas' || a.situacao === filtro) && semAcento(a.nome).includes(termo))
}

// Quem não tem o valor vai para o fim, na ordem do cardápio.
const CHAVES = { menorMargem: (a) => a.margemPct, maiorPreco: (a) => (a.preco == null ? null : -a.preco) }
export function ordenarAnalises(analises, ordem = 'cardapio') {
  const chave = CHAVES[ordem]
  if (!chave) return analises
  return [...analises].sort((a, b) => (chave(a) ?? Infinity) === (chave(b) ?? Infinity) ? 0 : (chave(a) ?? Infinity) - (chave(b) ?? Infinity))
}
