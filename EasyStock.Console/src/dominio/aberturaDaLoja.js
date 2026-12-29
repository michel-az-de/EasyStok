// Abrir a loja é abrir o caixa (#1443, decisão do Felipe em 07/10): antes de abrir, a tela mostra
// como ficou o caixa de ontem, pede a conferência do saldo inicial e, se ela mudar o valor, o
// motivo da retificação. Fechar a loja dentro do horário pede justificativa (a API recusa sem).
// Puro: o caixa chega já traduzido (`infra/api/caixaApi.js`) e "agora" chega por parâmetro.

import { AVISO_AO_FECHAR_CAIXA, conferenciaDaGaveta, esperadoDoEsquecido, gavetaDoDia } from './caixa.js'
import { horaCurta, moeda } from './formato.js'
import { dentroDoHorario } from './funcionamento.js'

// Mesmo mínimo do DefinirControleExpedienteUseCase: a API recusa abaixo disso.
export const JUSTIFICATIVA_MINIMA = 10

export const justificativaValida = (texto) => (texto ?? '').trim().length >= JUSTIFICATIVA_MINIMA

// "2026-10-04" -> "04/10".
export const diaMes = (iso) => (iso ? `${iso.slice(8, 10)}/${iso.slice(5, 7)}` : '')

// #2258 (auditoria F2): o aviso do modal fala do caixa que está fechando. Caixa esquecido de outro dia
// diz a data dele (não "hoje", que desmentia o resumo ao lado); o de hoje, ou sem data, mantém o texto de sempre.
// Fechar um dia antigo não fecha a loja de hoje: o aviso da loja fica de fora.
export function avisoAoFecharCaixa(abertoDesde, hoje) {
  if (!abertoDesde || abertoDesde.slice(0, 10) === String(hoje ?? '').slice(0, 10)) return AVISO_AO_FECHAR_CAIXA
  const dia = diaMes(abertoDesde)
  return `O caixa de ${dia} não reabre depois de fechado. Os lançamentos de ${dia} não podem mais ser estornados.`
}

// O que a dona precisa saber antes de abrir:
//   esquecido    o caixa de um dia anterior ficou aberto; fecha (conferindo) antes de abrir o de hoje;
//   fechadoHoje  o caixa de hoje já fechou e não reabre (regra da API);
//   aberto       o caixa de hoje já está aberto; a loja abre direto;
//   novo         abre o caixa de hoje; o saldo sugerido é o que ficou na gaveta no último fechamento.
// #1474: `naGaveta` é o que ela confere (só dinheiro, `gavetaDoDia`); `saldoEsperado` é o total do
// dia da API, que soma Pix e cartão e por isso não serve para contar a gaveta.
export function situacaoDoCaixaParaAbrirLoja(dia, ultimoFechamento) {
  if (dia?.esquecidoAberto) {
    return {
      tipo: 'esquecido', desde: dia.abertoDesde, saldoEsperado: dia.saldoEsperado,
      naGaveta: gavetaDoDia(dia).naGaveta, ultimo: ultimoFechamento ?? null,
      // #2113 (D1): o esperado do dia da abertura e, à parte, o que entrou depois (nulo na API antiga).
      esquecido: esperadoDoEsquecido(dia),
    }
  }
  if (dia?.fechado) return { tipo: 'fechadoHoje', fechamento: dia.fechamento }
  if (dia?.aberto) {
    return {
      tipo: 'aberto', saldoInicial: dia.saldoInicial, saldoEsperado: dia.saldoEsperado, naGaveta: gavetaDoDia(dia).naGaveta,
      // #2113 (B1): abriu sozinho no primeiro pagamento; a gerente confirma com a gaveta contada.
      aConfirmar: Boolean(dia.aberturaAConfirmar), ultimo: ultimoFechamento ?? null,
    }
  }
  return { tipo: 'novo', ultimo: ultimoFechamento ?? null, saldoSugerido: gavetaDoFechamento(ultimoFechamento) }
}

// #1776-11: o que ficou na gaveta ao fechar é só dinheiro; `saldoFinal` soma Pix e cartão. #2709: sem o campo
// não há o que sugerir (nulo), e o saldo final não serve de substituto.
export const gavetaDoFechamento = (fechamento) => fechamento?.dinheiroNaGaveta ?? null

const centavos = (valor) => Math.round((Number(valor) || 0) * 100)

// Diferença entre o que ela conferiu na gaveta e o que o último fechamento deixou. Sem fechamento
// anterior, ou sem a gaveta dele, não há contra o que conferir: qualquer valor vale sem motivo.
export function retificacaoDoSaldo(saldoInformado, situacao) {
  const deixou = gavetaDoFechamento(situacao?.ultimo)
  if (situacao?.tipo !== 'novo' || deixou == null) return { diferenca: 0, exigeMotivo: false }
  const diferenca = (centavos(saldoInformado) - centavos(deixou)) / 100
  return { diferenca, exigeMotivo: diferenca !== 0 }
}

// J2 (#1990), item 6: "100" digitado abriu o caixa com R$ 1,00 sem ninguém perceber. Valor muito longe
// do que se espera pede um segundo toque: com a gaveta do fechamento anterior, menos da metade ou mais do dobro do
// que ficou na gaveta (e ao menos R$ 20 de diferença, troco que mudou pouco não pergunta); na primeira
// abertura, valor com cara de centavo (abaixo de R$ 10) ou de zero a mais (R$ 2.000 ou mais).
const DIFERENCA_MINIMA_PARA_CONFIRMAR = 20
const PRIMEIRA_ABERTURA_MINIMA = 10
const PRIMEIRA_ABERTURA_MAXIMA = 2000
export function aberturaPedeConfirmacao(saldoInformado, situacao) {
  if (situacao?.tipo !== 'novo') return false
  const saldo = Number(saldoInformado) || 0
  const sugerido = gavetaDoFechamento(situacao.ultimo)
  if (sugerido == null) return (saldo > 0 && saldo < PRIMEIRA_ABERTURA_MINIMA) || saldo >= PRIMEIRA_ABERTURA_MAXIMA
  if (Math.abs(saldo - sugerido) < DIFERENCA_MINIMA_PARA_CONFIRMAR) return false
  return saldo < sugerido / 2 || saldo > sugerido * 2
}

export function textoDaConfirmacaoDaAbertura(saldoInformado, situacao) {
  const pergunta = `Abrir o caixa com ${moeda(Number(saldoInformado) || 0)}?`
  const ultimo = situacao?.ultimo
  return gavetaDoFechamento(ultimo) != null
    ? `${pergunta} O fechamento de ${diaMes(ultimo.data)} deixou ${moeda(gavetaDoFechamento(ultimo))} na gaveta.`
    : `${pergunta} Confira: o valor é em reais (100 é R$ 100,00).`
}

const comSinal = (valor) => (valor > 0 ? `+${moeda(valor)}` : moeda(valor))

// Vai para `Observacoes` do movimento de abertura: o rastro de contra o que ela conferiu.
export function observacaoDaAbertura({ saldoInformado, situacao, motivo }) {
  const ultimo = situacao?.ultimo
  if (!ultimo) return `Primeira abertura conferida: ${moeda(Number(saldoInformado) || 0)}.`
  if (gavetaDoFechamento(ultimo) == null) {
    return `O fechamento de ${diaMes(ultimo.data)} não informa o dinheiro na gaveta. Abertura conferida: ${moeda(Number(saldoInformado) || 0)}.`
  }
  const base = `Conferido contra o fechamento de ${diaMes(ultimo.data)} (${moeda(gavetaDoFechamento(ultimo))}).`
  const { diferenca } = retificacaoDoSaldo(saldoInformado, situacao)
  if (diferenca === 0) return base
  return `${base} Retificado em ${comSinal(diferenca)}: ${(motivo ?? '').trim()}`
}

// A API não guarda o contado do fechamento; vai nas observações para a conferência ficar registrada.
// #2078 (B20): com as palavras do modal (`conferenciaDaGaveta`): o modal dizia "Faltam R$ 2,60" e o
// fechamento gravava "Diferença: -R$ 2,60".
export function observacaoDoFechamento({ contado, saldoEsperado, nota }) {
  const { texto: diferenca } = conferenciaDaGaveta(centavos(contado), saldoEsperado)
  const texto = `Contado na gaveta: ${moeda(Number(contado) || 0)}. ${diferenca}.`
  const extra = (nota ?? '').trim()
  return extra ? `${texto} ${extra}` : texto
}

// #2113 (B1 da #2084): o caixa abriu sozinho no primeiro pagamento em dinheiro, com a gaveta do último
// fechamento. Diz de onde veio o saldo inicial; a confirmação é da gerente ou da dona (a API dá 403 à operadora).
export const ROTULO_GAVETA_CONTADA_AGORA = 'Quanto há na gaveta agora (todo o dinheiro)'
export function avisoDaAberturaAConfirmar(saldoInicial, ultimoFechamento) {
  const origem = ultimoFechamento ? ` que o fechamento de ${diaMes(ultimoFechamento.data)} deixou na gaveta` : ''
  return `O caixa de hoje abriu sozinho no primeiro pagamento em dinheiro, com ${moeda(Number(saldoInicial) || 0)}${origem}.`
}

// Na confirmação ela conta a gaveta inteira (o troco herdado e o dinheiro que já entrou hoje): é o
// `saldoInicial` que a API recebe, e ela desconta o dinheiro do dia. Vai nas observações da abertura.
export function observacaoDaConfirmacao(contado, naGaveta) {
  const { texto } = conferenciaDaGaveta(centavos(contado), naGaveta)
  return `Abertura automática conferida: contado ${moeda(Number(contado) || 0)} na gaveta. ${texto}.`
}

// #2078 (D6/B18): sem abertura, o dinheiro que já entrou hoje está na conta do dia e na gaveta. Quem
// contasse a gaveta inteira como saldo inicial contaria esse dinheiro duas vezes.
export function dicaDoSaldoInicial(dia) {
  const deHoje = gavetaDoDia({ ...dia, saldoInicial: 0 }).naGaveta
  return deHoje > 0
    ? `Só o troco que ficou de ontem, sem os ${moeda(deHoje)} em dinheiro que já entraram hoje: eles já estão na conta.`
    : 'O troco que está na gaveta ao abrir o dia.'
}

// #2078 (B9): fechar a loja não fecha o caixa, e o texto diz em que pé o caixa está. Sem a leitura do
// caixa, só o que é sempre verdade.
export function caixaAoFecharLoja(dia) {
  if (!dia) return 'Fechar a loja não fecha o caixa.'
  if (dia.esquecidoAberto) return `O caixa de ${diaMes(dia.abertoDesde)} continua aberto. Para fechar o caixa, use Financeiro › Caixa do dia.`
  if (dia.fechado) return 'O caixa de hoje já está fechado.'
  if (dia.aberto) return 'O caixa continua aberto. Para fechar o caixa, use Financeiro › Caixa do dia.'
  return 'O caixa de hoje não foi aberto.'
}

// Fechar na mão dentro do horário de funcionamento pede gerente e justificativa; fora dele, não.
export const fecharLojaPedeJustificativa = (agora, funcionamento) => dentroDoHorario(agora, funcionamento)

// #4134: a confirmação da abertura não fecha nada, então a diferença grande pede a conta antes de confirmar.
export const DIFERENCA_GRANDE_NA_ABERTURA = 'Diferença grande: conte de novo antes de confirmar.'

// #4134: qual caixa está aberto. No esquecido é o dia em que abriu; nulo quando não há caixa aberto.
export function dataDoCaixaAberto(dia) {
  if (dia?.esquecidoAberto) return dia.abertoDesde?.slice(0, 10) ?? null
  return dia?.aberto && !dia.fechado ? dia.data : null
}

// #4134: a API responde 200 com o fechamento antigo a quem chega depois, sem gravar a contagem nova.
// `enviou`: algum envio desta janela saiu, com ou sem resposta.
export function desfechoDoFechamento({ fechamento, contado, enviou }) {
  if (!enviou) return 'outro'
  if (!fechamento) return 'duvida'
  if (fechamento.valorContado == null) return 'outro'
  return centavos(fechamento.valorContado) === centavos(contado) ? 'meu' : 'outro'
}

export function fraseDoDesfecho(desfecho, { data, hoje, fechamento = null }) {
  const outroDia = data !== hoje
  if (desfecho === 'meu') return `${outroDia ? `Caixa de ${diaMes(data)}` : 'Caixa'} fechado com ${moeda(fechamento.valorContado)} na gaveta.`
  if (desfecho === 'duvida') return `${outroDia ? `O caixa de ${diaMes(data)}` : 'Este caixa'} foi fechado. Confira o valor contado.`
  const quando = fechamento?.fechadoEm ? ` às ${horaCurta(fechamento.fechadoEm)}` : ''
  const quem = fechamento?.fechadoPorNome ? ` por ${fechamento.fechadoPorNome}` : ''
  const com = fechamento?.valorContado != null ? `, com ${moeda(fechamento.valorContado)} na gaveta` : ''
  return `${outroDia ? `O caixa de ${diaMes(data)}` : 'Este caixa'} já foi fechado${quando}${quem}${com}. A sua contagem não foi gravada.`
}
