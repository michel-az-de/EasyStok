// #2232 (A2): a faixa de transferência no topo da conversa. Antes era uma pílula "Passou para você" com um
// quadrado de 8 px e a frase escondida; agora a faixa diz quem passou e por quê numa linha só, e a frase
// inteira (com a hora) fica na dica (Tooltip). Puro: a frase longa é de `origemDaPassagem`, só lida.
import { origemDaPassagem } from './passagem.js'

const TITULO = 'A conversa passou para você'

export function faixaDaTransferencia(passagem) {
  const origem = origemDaPassagem(passagem)
  if (!origem) return null
  let titulo = TITULO
  if (passagem.origem === 'chat-site') titulo = 'O chat do site passou para você'
  else if (passagem.origem === 'reabertura') titulo = 'A conversa voltou para você'
  const quem = passagem.origem === 'chat-site' ? 'Passou do chat do site para você'
    : passagem.origem === 'reabertura' ? 'A conversa voltou para você'
      : passagem.origem === 'fila' ? 'A conversa passou para você' : 'A assistente passou para você'
  return {
    // #4070: a linha pequena no fio, no ponto em que aconteceu.
    linha: { texto: passagem.motivo ? `${quem} · ${passagem.motivo}` : quem, em: passagem.em ?? null },
    titulo,
    motivo: origem.motivo,
    texto: `${titulo} · ${origem.motivo}`,
    longo: origem.longo,
    // Só quando a frase longa a traz: é o que a faixa não diz, e por isso a dica abre sem corte (#4026).
    hora: origem.longoComHora ? origem.hora : null,
  }
}
