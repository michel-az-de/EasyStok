// Origem do "Passou para você" (rodada 12, issue #16). Pergunta da Thatiane no
// áudio de 26/09/2026: o cartão da Beatriz dizia "Passou para você" e não
// dizia QUEM passou, POR QUÊ nem QUANDO. A resposta é uma frase só, a mesma
// no cartão do Balcão, na barra da conversa e no lembrete, para as três
// telas nunca contarem histórias diferentes.
//
// Arquivo próprio porque `atencao.js` e `lembrete.js` precisam dele.
//
// Puro. A hora sai de `passagem.em`, gravada quando a conversa passou para a equipe.

import { horaCurta } from './formato'
import { rotuloCurtoDoMotivo } from './motivoDeEscalada'
import { pedidoEncerrado } from './pedido'
import { ultimaFala } from './mensagem'

export const MOTIVO_PADRAO = 'A conversa passou para a equipe'
export const AGUARDANDO_EQUIPE = 'Aguardando equipe'

// #1804: reabrir a conversa de um pedido já entregue ou cancelado não cria pendência. Ela só
// volta a "Precisa de você" quando a última fala é do cliente; antes disso, é só encerrar. Sem
// mensagens carregadas (conversa fora da tela no modo API), vale o número de não lidas.
export function passagemPendente(conversa) {
  const passagem = conversa?.passagem
  if (!passagem || passagem.assumida) return false
  if (passagem.origem !== 'reabertura' || !pedidoEncerrado(conversa.pedido)) return true
  if (!conversa.mensagens?.length) return Number(conversa.naoLidas) > 0
  return ultimaFala(conversa)?.dir === 'in'
}

const minuscula = (texto) => texto.charAt(0).toLowerCase() + texto.slice(1)

// #2232 (banca UX, L9): o cartão do Balcão leva só o assunto do motivo, em chip curto ("Restrição
// alimentar"). A frase inteira fica na barra da conversa (`longo`). Corta na primeira vírgula ou
// ponto e, se ainda passar de 28 letras, na última palavra que cabe.
const LIMITE_DO_CHIP = 28
export function chipDoMotivo(motivo) {
  const conhecido = rotuloCurtoDoMotivo(motivo)
  if (conhecido) return conhecido
  const assunto = String(motivo ?? '').split(/[,.;:(]/)[0].trim()
  if (!assunto) return null
  const inicial = assunto.charAt(0).toUpperCase() + assunto.slice(1)
  if (inicial.length <= LIMITE_DO_CHIP) return inicial
  const corte = inicial.slice(0, LIMITE_DO_CHIP + 1).replace(/\s+\S*$/, '')
  return `${corte || inicial.slice(0, LIMITE_DO_CHIP)}…`
}

export function origemDaPassagem(passagem) {
  if (!passagem) return null
  const motivo = passagem.motivo ?? MOTIVO_PADRAO
  const hora = passagem.em ? horaCurta(passagem.em) : null
  if (passagem.origem === 'chat-site') return { motivo, hora, curto: 'Chat do site', longo: motivo, chip: null }
  // #2185: na fila ninguém "não soube responder": a conversa é da equipe desde o início.
  if (passagem.origem === 'fila') return { motivo, hora, curto: AGUARDANDO_EQUIPE, longo: motivo, chip: null }
  if (passagem.origem === 'reabertura') return { motivo, hora, curto: motivo, longo: motivo, chip: chipDoMotivo(motivo) }
  return {
    motivo,
    hora,
    chip: chipDoMotivo(motivo),
    // Só este retorno leva a hora na frase longa (#4026): quem lê `longo` não compara strings para saber.
    longoComHora: Boolean(hora),
    curto: `Passou para você${hora ? ` (${hora})` : ''}: ${minuscula(motivo)}`,
    // Barra da conversa: a frase inteira, com espaço para ler.
    longo: `A conversa passou para você${hora ? ` às ${hora}` : ''}. Motivo: ${minuscula(motivo)}.`,
  }
}
