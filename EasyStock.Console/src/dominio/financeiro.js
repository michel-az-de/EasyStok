import { ehTrocaDeGaveta } from './caixa.js'

export const STATUS_CONTAS =['Rascunho', 'Aberta', 'ParcialmentePaga', 'Paga', 'Vencida', 'Cancelada']
export const nomeStatusConta = (status) => status === 'ParcialmentePaga' ? 'Parcialmente paga' : status

export function diaFinanceiro(instante = Date.now()) {
  const partes = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Sao_Paulo', year: 'numeric', month: '2-digit', day: '2-digit' }).formatToParts(new Date(instante))
  const valor = (tipo) => partes.find((parte) => parte.type === tipo).value
  return `${valor('year')}-${valor('month')}-${valor('day')}`
}

export const instanteFinanceiro = (dia, fim = false) => new Date(`${dia}T${fim ? '23:59:59.999' : '00:00:00'}-03:00`).toISOString()
export const periodoFinanceiro = () => { const hoje = diaFinanceiro(); return { inicio: hoje.slice(0, 7) + '-01', fim: hoje } }

// Divide em centavos; o dia 31 cai no último dia dos meses menores.
export function parcelasFinanceiras(centavos, quantidade, primeiroDia) {
  if (!Number.isSafeInteger(centavos) || !Number.isInteger(quantidade) || quantidade < 1 || quantidade > 60 || centavos < quantidade || !/^\d{4}-\d{2}-\d{2}$/.test(primeiroDia)) return []
  const [ano, mes, dia] = primeiroDia.split('-').map(Number)
  const base = Math.floor(centavos / quantidade)
  return Array.from({ length: quantidade }, (_, indice) => {
    const ultimo = new Date(Date.UTC(ano, mes + indice, 0))
    const vencimento = new Date(Date.UTC(ultimo.getUTCFullYear(), ultimo.getUTCMonth(), Math.min(dia, ultimo.getUTCDate()))).toISOString().slice(0, 10)
    return { numero: indice + 1, valor: (base + (indice === quantidade - 1 ? centavos % quantidade : 0)) / 100, dataVencimento: instanteFinanceiro(vencimento) }
  })
}

export function extratoFinanceiro(contas, movimentos, inicio, fim) {
  const de = Date.parse(instanteFinanceiro(inicio)), ate = Date.parse(instanteFinanceiro(fim, true))
  const vinculados = new Set()
  const linhas = contas.flatMap(({ lado, conta }) => conta.parcelas.flatMap((parcela) => parcela.pagamentos.map((pagamento) => {
    if (pagamento.movimentoCaixaId) vinculados.add(pagamento.movimentoCaixaId)
    return { id: pagamento.id, em: pagamento.dataPagamento, descricao: conta.descricao, lado, valor: pagamento.valor, metodo: pagamento.metodo, estornado: pagamento.status === 'Estornado', contaId: conta.id }
  })))
  for (const movimento of movimentos) {
    if (vinculados.has(movimento.id) || ['abertura', 'fechamento'].includes(movimento.tipo.toLowerCase())) continue
    // #1769: suprimento e sangria só trocam o dinheiro de lugar. O Caixa do dia já não os conta em
    // "entrou" e "saiu" (#1627); o Extrato somava os dois e os totais das duas telas não batiam.
    linhas.push({ id: movimento.id, em: movimento.dataMovimento, descricao: movimento.descricao || movimento.categoria || movimento.tipo, lado: movimento.tipo.toLowerCase() === 'saida' ? 'pagar' : 'receber', valor: movimento.valor, metodo: movimento.metodo, estornado: Boolean(movimento.estornadoEm), contaId: null, trocaDeGaveta: ehTrocaDeGaveta(movimento) })
  }
  return linhas.filter((linha) => Date.parse(linha.em) >= de && Date.parse(linha.em) <= ate).sort((a, b) => Date.parse(b.em) - Date.parse(a.em))
}

// Entradas, saídas e resultado do Extrato, pelo critério do Caixa do dia: estornado não conta e
// suprimento e sangria também não. As linhas continuam na lista, com a marca de que não contam.
export function totaisDoExtrato(linhas) {
  const soma = (lado) => (linhas ?? []).filter((l) => !l.estornado && !l.trocaDeGaveta && l.lado === lado)
    .reduce((total, l) => total + Math.round(l.valor * 100), 0)
  const entradas = soma('receber'), saidas = soma('pagar')
  return { entradas: entradas / 100, saidas: saidas / 100, resultado: (entradas - saidas) / 100 }
}

// #1769: formulário que só desligava o botão, sem dizer por quê. A frase vai junto do campo.
export const MAXIMO_DE_PARCELAS = 60
export function erroDasParcelas(quantidade) {
  return Number.isInteger(quantidade) && quantidade >= 1 && quantidade <= MAXIMO_DE_PARCELAS
    ? null : `Informe de 1 a ${MAXIMO_DE_PARCELAS} parcelas.`
}
export function erroDoPeriodo({ inicio, fim } = {}) {
  if (!inicio || !fim) return 'Informe as duas datas do período.'
  return fim < inicio ? 'A data final vem antes da inicial. Troque as datas.' : null
}

// Relatório sem nenhum valor não tem o que ampliar nem exportar.
export const relatorioZerado = (linhas) => !(linhas ?? []).some((l) =>
  [l.previstoPagar, l.previstoReceber, l.realizadoPagar, l.realizadoReceber].some((v) => Math.round((Number(v) || 0) * 100) !== 0))
