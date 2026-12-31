import { converterQuantidade, MEDIDA } from '../dominio/decisaoDaReceita'
import { decimalBr } from '../dominio/formato'

// #4129: "1.500" serve a mil e quinhentos e a um e meio, e nenhum dos dois é lido calado. A dúvida só existe com 1 a 3
// dígitos antes do ponto e três depois: "0.125", "1.25" e "1250.500" não são milhar. Valor que já é número não tem dúvida.
const PONTO_EM_DUVIDA = /^0*[1-9]\d{0,2}\.\d{3}$/
const PONTO_DE_MILHAR = /^\d{1,3}(?:\.\d{3})+(?:,\d*)?$/
export const numeroDaReceita = (valor) => {
  const texto = String(valor ?? '').trim()
  if (typeof valor !== 'number' && PONTO_EM_DUVIDA.test(texto)) return NaN
  const numero = /^(?:\d+(?:[.,]\d*)?|[.,]\d+)$/.test(texto) ? Number(texto.replace(',', '.')) : NaN
  return Number.isFinite(numero) && numero <= 1000000 ? numero : NaN
}
// O que dizer no campo quando o ponto ou o tamanho impede a leitura. Vazio, zero e letra ficam com a frase de cada tela.
export function avisoDoNumero(valor) {
  if (!Number.isNaN(numeroDaReceita(valor))) return null
  const texto = String(valor ?? '').trim()
  const semPontos = texto.replace(/\./g, '')
  if (PONTO_EM_DUVIDA.test(texto)) return `É ${Number(semPontos)} ou ${decimalBr(Number(texto))}? Escreva sem o ponto.`
  if (PONTO_DE_MILHAR.test(texto) && numeroDaReceita(semPontos) > 0) return 'Escreva sem ponto de milhar.'
  if (parseInt(semPontos, 10) >= 1000000) return 'O número passa de 1.000.000.'
  // "1,500.00", colado de planilha em inglês: quem tirasse só o ponto gravaria 1,5.
  return /^[\d.,]*\d[\d.,]*$/.test(texto) ? 'Use só vírgula, e apenas nos decimais.' : null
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
    rendimento: sugestao.rendimento == null ? '' : decimalBr(sugestao.rendimento),
    unidadeRendimento: sugestao.unidadeRendimento ?? '',
    linhas: sugestao.linhas.map((linha) => {
      const encontrados = insumos.filter((i) => nomeNormalizado(i.nome) === nomeNormalizado(linha.nome))
      return { insumoId: encontrados.length === 1 ? encontrados[0].id : '', insumo: linha.nome, quantidade: linha.quantidade == null ? '' : decimalBr(linha.quantidade), unidade: linha.unidade ?? '', custo: null }
    }),
  }
}

export { pesquisarReceitaIa, calcularReceita } from '../infra/api/producaoPesquisaApi'
