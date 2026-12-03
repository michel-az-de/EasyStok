import { converterQuantidade, MEDIDA } from '../dominio/decisaoDaReceita'

export const numeroDaReceita = (valor) => {
  const texto = String(valor ?? '').trim()
  const numero = /^(?:\d+(?:[.,]\d*)?|[.,]\d+)$/.test(texto) ? Number(texto.replace(',', '.')) : NaN
  return Number.isFinite(numero) && numero <= 1000000 ? numero : NaN
}
export const quantidadeDaReceita = (valor) => Number(valor).toLocaleString('pt-BR', { maximumSignificantDigits: 12 })

// Remove o ruído binário antes da apresentação monetária, sem arredondar linhas a centavos.
const decimalDoCalculo = (valor) => Number(valor.toPrecision(15))
export function custoDoRascunho({ linhas, rendimento, unidadeRendimento }, insumos) {
  const custos = linhas.map((linha) => {
    const insumo = insumos.find((i) => i.id === linha.insumoId)
    const quantidade = numeroDaReceita(linha.quantidade)
    const convertida = converterQuantidade(quantidade, linha.unidade, insumo?.unidade)
    if (!insumo || insumo.custo == null || !Number.isFinite(insumo.custo) || insumo.custo < 0 || !(quantidade > 0) || convertida == null) return null
    return decimalDoCalculo(convertida * insumo.custo)
  })
  const total = custos.length && custos.every((custo) => custo != null) ? decimalDoCalculo(custos.reduce((soma, custo) => soma + custo, 0)) : null
  return { custos, total, porRendimento: total != null && MEDIDA[unidadeRendimento] && numeroDaReceita(rendimento) > 0 ? decimalDoCalculo(total / numeroDaReceita(rendimento)) : null }
}

const nomeNormalizado = (nome) => nome.normalize('NFD').replace(/[\u0300-\u036f]/g, '').trim().toLocaleLowerCase('pt-BR')
export function rascunhoDaSugestao(sugestao, insumos) {
  return {
    rendimento: sugestao.rendimento == null ? '' : String(sugestao.rendimento),
    unidadeRendimento: sugestao.unidadeRendimento ?? '',
    linhas: sugestao.linhas.map((linha) => {
      const encontrados = insumos.filter((i) => nomeNormalizado(i.nome) === nomeNormalizado(linha.nome))
      return { insumoId: encontrados.length === 1 ? encontrados[0].id : '', insumo: linha.nome, quantidade: linha.quantidade == null ? '' : String(linha.quantidade), unidade: linha.unidade ?? '', custo: null }
    }),
  }
}

export { pesquisarReceitaIa, calcularReceita } from '../infra/api/producaoPesquisaApi'
