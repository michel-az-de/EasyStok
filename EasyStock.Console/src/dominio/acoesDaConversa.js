// #2185: o que cada estado da conversa oferece. Uma função só para a barra, o menu ⋮, a Ficha: cada um fazia a sua conta e a mesma conversa
// mostrava ações diferentes.
//
// Puro. `pausado` é o valor CRU de `assumidas`: a marca separa "assumi" de "é de outra pessoa".

import { MODOS, PAUSA_POR_OUTRO, modoDoAtendimento } from './atencao'
import { conversaEncerrada } from './conversa'

// `Assumida` sem responsável na API é a fila humana: ninguém pegou, mesmo sem pendência a mostrar.
export const naFilaSemResponsavel = (conversa) =>
  conversa?.situacaoApi === 'Assumida' && !conversa.assumidaPorUsuarioId

const NENHUMA = Object.freeze({
  assumir: false, confirmarAoAssumir: false, assumirAntesDeEnviar: false, concluir: false,
  enviarCardapio: false, passar: false,
})

export function acoesDaConversa({ conversa, pausado = false, bloqueada = false, permitePassar = false }) {
  if (!conversa) return NENHUMA
  const { chave } = modoDoAtendimento(conversa, pausado, bloqueada)
  // Bloqueio vence no modo; conversa concluída de cliente bloqueado continua concluída.
  const aberta = !conversaEncerrada(conversa)
  const livre = aberta && chave !== MODOS.BLOQUEADO
  const pausada = chave === MODOS.PAUSADO
  const deOutro = pausada && pausado === PAUSA_POR_OUTRO
  const semResponsavel = pausada && naFilaSemResponsavel(conversa)
  return {
    assumir: chave === MODOS.ABERTO || chave === MODOS.COM_VOCE || deOutro || semResponsavel,
    // O botão Assumir na conversa de um colega pede confirmação: é de outra pessoa. Enviar por cima assume
    // sem perguntar (`assumirAntesDeEnviar`, abaixo).
    confirmarAoAssumir: deOutro,
    // Na fila também: duas atendentes enviando juntas, a segunda é avisada antes de a mensagem sair.
    assumirAntesDeEnviar: chave === MODOS.ABERTO || deOutro || (livre && naFilaSemResponsavel(conversa)),
    // Cadastro bloqueado também se conclui: o que trava é o envio, não o fim do atendimento.
    // #3374 (C12): só depois de assumir. Onde ainda há Assumir (fila, colega), concluir
    // fecha a conversa de quem não a pegou; o bloqueado não tem Assumir e segue concluível.
    concluir: aberta && !(chave === MODOS.ABERTO || chave === MODOS.COM_VOCE || deOutro || semResponsavel),
    enviarCardapio: livre,
    passar: livre && permitePassar,
  }
}
