import { ehTrocaDeGaveta, tituloDaLinhaExtra } from './caixa.js'
import { dataIsoNoFuso, somarDiasIso } from './formato.js'

export const STATUS_CONTAS = ['Rascunho', 'Aberta', 'ParcialmentePaga', 'Paga', 'Vencida', 'Cancelada']
// #2095 (C10): conta a receber fala de receber.
export function nomeStatusConta(status, lado = 'pagar') {
  if (status === 'ParcialmentePaga') return lado === 'receber' ? 'Parcialmente recebida' : 'Parcialmente paga'
  if (status === 'Paga') return lado === 'receber' ? 'Recebida' : 'Paga'
  return status
}
// #2095 (C2): a Pilula tem ok, aviso, perigo e neutro; "erro" não existe e apagava o vencido.
export const tomDoStatusConta = (status) => status === 'Vencida' ? 'perigo' : status === 'Paga' ? 'ok' : status === 'ParcialmentePaga' ? 'aviso' : 'neutro'
// #3389 (14): o valor da API continua `Ambas`; só o rótulo diz o que a categoria faz.
export const nomeDoTipoDeCategoria = (tipo) => ({ Ambas: 'Pagar e receber' })[tipo] ?? tipo
export const nomeStatusPagamento = (status) => ({ Confirmado: 'Registrado', Estornado: 'Estornado', Pendente: 'Pendente' })[status] ?? status
// #3193: `emitir` é o `emitirAposCriar` da API: marcado, a conta entra nas contas a pagar (ou a receber), e "Já foi paga" só existe
// com ele marcado; desmarcado, fica Rascunho. O texto não pode dizer "aberta": a conta que já foi paga sai Paga.
const EMITIR = 'Lançar a conta ao salvar'
export const palavrasDoLado = (lado) => lado === 'receber'
  ? { verbo: 'Receber', registro: 'recebimento', registros: 'recebimentos', feito: 'Recebido', forma: 'Forma de recebimento', data: 'Data do recebimento', jaFeito: 'Já foi recebida', emitir: EMITIR, emitirDica: 'Desmarcado, ela fica como rascunho e só aparece em Todas.' }
  : { verbo: 'Pagar', registro: 'pagamento', registros: 'pagamentos', feito: 'Pago', forma: 'Forma de pagamento', data: 'Data do pagamento', jaFeito: 'Já foi paga', emitir: EMITIR, emitirDica: 'Desmarcado, ela fica como rascunho e só aparece em Todas.' }

export const diaFinanceiro = (instante = Date.now()) => dataIsoNoFuso(instante)

export const instanteFinanceiro = (dia, fim = false) => new Date(`${dia}T${fim ? '23:59:59.999' : '00:00:00'}-03:00`).toISOString()
export const periodoFinanceiro = () => { const hoje = diaFinanceiro(); return { inicio: hoje.slice(0, 7) + '-01', fim: hoje } }
// #2095 (C4): o relatório olha o mês inteiro, para o "a pagar" dos próximos dias aparecer.
export function mesFinanceiro(hoje = diaFinanceiro()) {
  const [ano, mes] = hoje.split('-').map(Number)
  return { inicio: hoje.slice(0, 7) + '-01', fim: new Date(Date.UTC(ano, mes, 0)).toISOString().slice(0, 10) }
}

// ------------------------------------------------------------ lista orientada a vencimento (#2095)
const centavosDe = (valor) => Math.round((Number(valor) || 0) * 100)
export const parcelaEmAberto = (parcela) => parcela.saldo > 0 && !['Paga', 'Cancelada'].includes(parcela.status)
export const contaEmAberto = (conta) => !['Rascunho', 'Cancelada', 'Paga'].includes(conta.status) && (conta.parcelas ?? []).some(parcelaEmAberto)
export const STATUS_EM_ABERTO = ['Aberta', 'ParcialmentePaga', 'Vencida']
// Uma regra só para pílula, chip e visão geral: a faixa da parcela pelo dia de Brasília. O servidor usa
// o dia UTC (entre 21h e meia-noite já é amanhã) e só marca Vencida no job; aqui não se confia nisso.
export function faixaDaParcela(parcela, hoje = diaFinanceiro()) {
  if (!parcelaEmAberto(parcela)) return null
  const dia = diaFinanceiro(parcela.dataVencimento)
  if (dia < hoje) return 'vencida'
  if (dia === hoje) return 'hoje'
  return dia <= somarDiasIso(hoje, 7) ? 'semana' : 'depois'
}
export function statusDaConta(conta, hoje = diaFinanceiro()) {
  if (!STATUS_EM_ABERTO.includes(conta.status)) return conta.status
  if ((conta.parcelas ?? []).some((parcela) => faixaDaParcela(parcela, hoje) === 'vencida')) return 'Vencida'
  if (conta.status !== 'Vencida') return conta.status
  return (conta.totalPago ?? conta.totalRecebido ?? 0) > 0 ? 'ParcialmentePaga' : 'Aberta'
}
// Visão geral: cada parcela em aberto na sua faixa, com o próprio saldo (#2105, achado 1).
export function parcelasDoDia(contas, hoje = diaFinanceiro()) {
  const faixas = { vencida: [], hoje: [], semana: [] }
  for (const conta of contas) {
    if (!contaEmAberto(conta)) continue
    for (const parcela of conta.parcelas) { const faixa = faixaDaParcela(parcela, hoje); if (faixas[faixa]) faixas[faixa].push({ conta, parcela }) }
  }
  for (const lista of Object.values(faixas)) lista.sort((a, b) => Date.parse(a.parcela.dataVencimento) - Date.parse(b.parcela.dataVencimento))
  return faixas
}
export const somaSaldos = (itens) => itens.reduce((soma, item) => soma + centavosDe(item.parcela.saldo), 0) / 100
export const proximaParcela = (conta) => (conta.parcelas ?? []).filter(parcelaEmAberto).sort((a, b) => Date.parse(a.dataVencimento) - Date.parse(b.dataVencimento))[0] ?? null
// Conta cancelada zera o total na API; o que foi lançado é a soma das parcelas.
export const valorLancado = (conta) => (conta.parcelas ?? []).reduce((soma, parcela) => soma + centavosDe(parcela.valor), 0) / 100

export function valorDaLinha(conta, lado = 'pagar') {
  if (conta.status === 'Cancelada') return { rotulo: 'Cancelada', valor: valorLancado(conta) }
  if (conta.status === 'Rascunho') return { rotulo: 'Rascunho', valor: valorLancado(conta) }
  if (conta.status === 'Paga' || !(conta.pendente > 0)) return { rotulo: palavrasDoLado(lado).feito, valor: valorLancado(conta) }
  return { rotulo: 'Falta', valor: conta.pendente }
}

// Nos chips de prazo a linha e a soma falam só das parcelas daquele prazo, como a Visão geral.
export const FAIXA_DO_CHIP = { vencidas: 'vencida', hoje: 'hoje', semana: 'semana' }
const parcelasDoPrazo = (conta, chip, hoje) => FAIXA_DO_CHIP[chip]
  ? (conta.parcelas ?? []).filter((parcela) => faixaDaParcela(parcela, hoje) === FAIXA_DO_CHIP[chip]).sort((a, b) => Date.parse(a.dataVencimento) - Date.parse(b.dataVencimento)) : []
export function linhaDaConta(conta, chip, lado = 'pagar', hoje = diaFinanceiro()) {
  const doPrazo = parcelasDoPrazo(conta, chip, hoje)
  const parcela = doPrazo[0] ?? proximaParcela(conta)
  const total = (conta.parcelas ?? []).length
  if (total < 2 || !parcela || ['Cancelada', 'Rascunho', 'Paga'].includes(conta.status)) return { ...valorDaLinha(conta, lado), parcela, faltaNoTotal: null }
  const somadas = doPrazo.length ? doPrazo : [parcela]
  return {
    rotulo: somadas.length === 1 ? `Parcela ${parcela.numero} de ${total}` : `${somadas.length} de ${total} parcelas`,
    valor: somadas.reduce((soma, item) => soma + centavosDe(item.saldo), 0) / 100,
    parcela,
    faltaNoTotal: conta.pendente,
  }
}
export const somaDoPrazo = (contas, chip, hoje = diaFinanceiro()) => somaSaldos(parcelasDoDia(contas, hoje)[FAIXA_DO_CHIP[chip]] ?? [])

// O servidor grava o movimento como "Pag. parcela 1/1 (travessão) Fulano": na tela o nome vem primeiro e a parcela só quando há mais de uma.
const MOVIMENTO_DE_PARCELA = /^(?:Pag\.|Recb\.|Pix recebido \u2014) parcela (\d+)\/(\d+) \u2014 (.+)$/
export function descricaoDoMovimento(texto) {
  const casou = MOVIMENTO_DE_PARCELA.exec(texto ?? '')
  if (!casou) return { nome: texto, parcela: null }
  const [, numero, total, nome] = casou
  return { nome, parcela: Number(total) > 1 ? `parcela ${numero} de ${total}` : null }
}

// #3393: o número principal da Visão geral: o que entra menos o que sai até 30 dias, contando o que já venceu
// (crítica r5: as vencidas são o dinheiro mais urgente). Pedidos sem conta ficam à parte na tela.
export const aReceberAte30d = (resumo) => (centavosDe(resumo?.totalAVencer30dReceber ?? 0) + centavosDe(resumo?.totalVencidoReceber ?? 0)) / 100
export const aPagarAte30d = (resumo) => (centavosDe(resumo?.totalAVencer30dPagar ?? 0) + centavosDe(resumo?.totalVencidoPagar ?? 0)) / 100
export const saldoPrevisto30d = (resumo) => (centavosDe(aReceberAte30d(resumo)) - centavosDe(aPagarAte30d(resumo))) / 100
// #3393: largura de cada barra em % do maior valor do conjunto; tudo zero fica zero.
export function escalaDasBarras(valores) {
  const maior = Math.max(0, ...valores.map((v) => Math.abs(v)))
  return valores.map((v) => (maior ? (Math.abs(v) / maior) * 100 : 0))
}
// #3393: quanto ainda falta nas contas da lista (rodapé das Contas); cancelada e rascunho não somam.
export const faltaDaLista = (contas) => contas
  .filter((conta) => !['Cancelada', 'Rascunho'].includes(conta.status) && conta.pendente > 0)
  .reduce((soma, conta) => soma + centavosDe(conta.pendente), 0) / 100

export const CHIPS_CONTAS = [
  { id: 'vencidas', rotulo: 'Vencidas' },
  { id: 'hoje', rotulo: 'Vencem hoje' },
  { id: 'semana', rotulo: 'Próximos 7 dias' },
  { id: 'abertas', rotulo: 'Em aberto' },
  { id: 'todas', rotulo: 'Todas' },
]
export const CHIP_PADRAO = 'abertas'

// O que pedir à API e o que conferir aqui. A API filtra por um status só e por qualquer
// parcela no intervalo (inclusive a paga): o recorte fino é feito no cliente, sobre a lista
// inteira daquele filtro, e só "Todas" pagina no servidor.
// `emAberto`: pedir ao servidor só Aberta, Parcialmente paga e Vencida (nunca as pagas fora de "Todas").
export function planoDoChip(chip, hoje = diaFinanceiro()) {
  const naFaixa = (faixa) => (conta) => contaEmAberto(conta) && conta.parcelas.some((parcela) => faixaDaParcela(parcela, hoje) === faixa)
  if (chip === 'vencidas') return { api: {}, emAberto: true, local: naFaixa('vencida') }
  if (chip === 'hoje') return { api: { vencimentoDe: instanteFinanceiro(hoje), vencimentoAte: instanteFinanceiro(hoje, true) }, emAberto: true, local: naFaixa('hoje') }
  if (chip === 'semana') return { api: { vencimentoDe: instanteFinanceiro(somarDiasIso(hoje, 1)), vencimentoAte: instanteFinanceiro(somarDiasIso(hoje, 7), true) }, emAberto: true, local: naFaixa('semana') }
  if (chip === 'abertas') return { api: {}, emAberto: true, local: contaEmAberto }
  return { api: {}, emAberto: false, local: null }
}

// Filtros escritos pela dona (situação e datas) vão como instante: data pura a API recusa (F4).
export function filtrosDaApi({ busca = '', status = '', vencimentoDe = '', vencimentoAte = '' } = {}) {
  return { busca: busca.trim(), status, vencimentoDe: vencimentoDe ? instanteFinanceiro(vencimentoDe) : '', vencimentoAte: vencimentoAte ? instanteFinanceiro(vencimentoAte, true) : '' }
}

// A data é a da parcela que a linha mostra (linhaDaConta); sem parcela em aberto vai para o fim, a emissão mais recente antes.
export function ordenarPorVencimento(contas, chip, hoje = diaFinanceiro()) {
  const chave = (conta) => { const parcela = parcelasDoPrazo(conta, chip, hoje)[0] ?? proximaParcela(conta); return parcela ? Date.parse(parcela.dataVencimento) : Infinity }
  return [...contas].sort((a, b) => {
    const ka = chave(a), kb = chave(b)
    if (ka !== kb) return ka < kb ? -1 : 1
    return (Date.parse(b.dataEmissao) || 0) - (Date.parse(a.dataEmissao) || 0)
  })
}

export const TAMANHO_PAGINA = 20
export const paginaDaLista = (itens, pagina, tamanho = TAMANHO_PAGINA) => itens.slice((pagina - 1) * tamanho, pagina * tamanho)
// #2095 (C12): depois de pagar com filtro ligado a página pode esvaziar; volta para a primeira.
export const paginaValida = (pagina, total, tamanho = TAMANHO_PAGINA) => pagina > 1 && (pagina - 1) * tamanho >= total ? 1 : pagina

// A API só edita rascunho (C5) e, desde a #476, registrar pagamento exige gerenciar.
export const podeEditarConta = (conta, podeGerenciar) => podeGerenciar === true && conta?.status === 'Rascunho'
// #2360: Conta.Cancelar preserva as quitadas; Parcela.Cancelar exige estorno das parciais.
export const cancelamentoExigeEstorno = (conta) => (conta?.parcelas ?? []).some((parcela) =>
  !['Paga', 'Cancelada'].includes(parcela.status) && (parcela.valorPago > 0 || parcela.pagamentos?.some((pagamento) => pagamento.status === 'Confirmado')))
export const podeRegistrarNaConta = (conta, podeGerenciar) => podeGerenciar === true && !['Rascunho', 'Cancelada'].includes(conta?.status) && Boolean(proximaParcela(conta ?? {}))

// Visão geral leva à lista já filtrada: `#/m/financeiro/<lado>/<chip>`.
export const hashDoChip = (lado, chip) => `#/m/financeiro/${lado}/${chip}`
export function chipDaHash(hash) {
  const chip = String(hash ?? '').split('/')[4]
  return CHIPS_CONTAS.some((item) => item.id === chip) ? chip : null
}

// Motivo de Salvar desabilitado na conta nova (#2095, C8). Nulo: pode salvar.
export function motivoContaInvalida({ descricao, categoria, centavos, quantidade, emissao, vencimento }) {
  if (!String(descricao ?? '').trim()) return 'Escreva a descrição da conta.'
  if (!categoria) return 'Escolha a categoria financeira.'
  if (!(centavos > 0)) return 'Informe o valor total.'
  if (!Number.isInteger(quantidade) || quantidade < 1 || quantidade > 60) return 'Use de 1 a 60 parcelas.'
  if (centavos < quantidade) return 'Cada parcela precisa de pelo menos R$ 0,01.'
  if (!emissao) return 'Informe a data de emissão.'
  if (!vencimento) return 'Informe o primeiro vencimento.'
  if (vencimento < emissao) return 'O primeiro vencimento não pode ser antes da emissão.'
  return null
}

// #2258 (auditoria F13): a quantidade de parcelas é texto de dígitos, nunca número do campo (o
// <input type=number> aceitava 0 e "-3" virava "03"). Devolve o texto limpo, o número lido e o erro.
export const LIMITE_PARCELAS = 60
export function lerParcelas(texto) {
  const digitos = String(texto ?? '').replace(/\D/g, '').slice(0, 3).replace(/^0+(?=\d)/, '')
  const quantidade = digitos ? Number(digitos) : null
  const erro = !(quantidade >= 1) ? 'Mínimo 1 parcela' : quantidade > LIMITE_PARCELAS ? `Máximo ${LIMITE_PARCELAS} parcelas` : null
  return { texto: digitos, quantidade, erro }
}

// #2258 (auditoria F12): categoria criada na própria escolha da conta; o tipo vem do lado da conta.
export const corpoDaNovaCategoria = (nome, lado) => ({ nome: String(nome ?? '').trim(), tipo: lado === 'receber' ? 'Receita' : 'Despesa' })
export const motivoDaNovaCategoria = (nome) => (String(nome ?? '').trim() ? null : 'Escreva o nome da categoria.')

// Mensagem técnica do servidor (Npgsql, exceção, stack) nunca vai crua para a tela (F4).
const TECNICA = /Cannot write|Kind=|Npgsql|Exception|System\.|PostgreSQL|SQLSTATE|stack trace|\bat [A-Z][\w.]+\(|Object reference/i
const TRADUCOES = [
  [/^S[oó] [eé] poss[ií]vel atualizar conta em Rascunho\.?$/i, 'Só dá para editar uma conta em rascunho.'],
  [/^Conta a (pagar|receber) nao encontrada\.?$/i, 'Esta conta não foi encontrada. Atualize a lista.'],
]
export function mensagemFinanceira(texto) {
  if (!texto) return texto
  const mensagem = String(texto)
  if (TECNICA.test(mensagem)) return 'O servidor não conseguiu atender a este pedido. Revise os filtros e tente de novo; se continuar, avise o suporte.'
  return TRADUCOES.find(([padrao]) => padrao.test(mensagem.trim()))?.[1] ?? mensagem
}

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

// #2262: /api/caixa/linhas não pagina e aceita até 366 dias por consulta. O período do Extrato é livre, então
// vira janelas de até 366 dias; período invertido não tem janela (nada a consultar).
export function janelasDoPeriodo(inicio, fim, dias = 366) {
  const janelas = []
  for (let de = inicio; de <= fim; de = somarDiasIso(de, dias)) {
    const ate = somarDiasIso(de, dias - 1)
    janelas.push({ inicio: de, fim: ate < fim ? ate : fim })
  }
  return janelas
}

// #2262: `linhasDoCaixa` são as linhas que o Caixa soma fora dos movimentos (pagamento de pedido, venda e
// estorno de venda), na forma de /api/caixa/linhas. Sem elas, o Pix do Mercado Pago ficava fora do Extrato.
export function extratoFinanceiro(contas, movimentos, inicio, fim, linhasDoCaixa = []) {
  const de = Date.parse(instanteFinanceiro(inicio)), ate = Date.parse(instanteFinanceiro(fim, true))
  const vinculados = new Set()
  const linhas = contas.flatMap(({ lado, conta }) => conta.parcelas.flatMap((parcela) => parcela.pagamentos.map((pagamento) => {
    if (pagamento.movimentoCaixaId) vinculados.add(pagamento.movimentoCaixaId)
    return { id: pagamento.id, em: pagamento.dataPagamento, descricao: conta.descricao, lado, valor: pagamento.valor, metodo: pagamento.metodo, estornado: pagamento.status === 'Estornado', contaId: conta.id }
  })))
  for (const movimento of movimentos) {
    if (vinculados.has(movimento.id) || ['abertura', 'fechamento'].includes(movimento.tipo.toLowerCase())) continue
    linhas.push({ id: movimento.id, em: movimento.dataMovimento, descricao: movimento.descricao || movimento.categoria || movimento.tipo, lado: movimento.tipo.toLowerCase() === 'saida' ? 'pagar' : 'receber', valor: movimento.valor, metodo: movimento.metodo, estornado: Boolean(movimento.estornadoEm), contaId: null, trocaDeGaveta: ehTrocaDeGaveta(movimento) })
  }
  linhasDoCaixa.forEach((linha, indice) => linhas.push({
    id: `caixa:${linha.tipo}:${linha.hora}:${indice}`, em: linha.hora, descricao: tituloDaLinhaExtra(linha),
    lado: linha.valor < 0 ? 'pagar' : 'receber', valor: Math.abs(linha.valor), metodo: linha.metodo ?? null, estornado: false, contaId: null,
  }))
  return linhas.filter((linha) => Date.parse(linha.em) >= de && Date.parse(linha.em) <= ate).sort((a, b) => Date.parse(b.em) - Date.parse(a.em))
}
