// #3509: o que o modal de enviar o cardápio diz e oferece conforme o link que o cliente já tem
// (`GET .../conversas/{id}/link-cardapio`).

const AVISOS = {
  nao_enviado: 'Existe um link que não saiu pela conversa (foi gerado ou só copiado). Se ele foi passado ao cliente, deixa de valer quando outro for gerado.',
  perto_de_vencer: 'O link que o cliente tem está perto de vencer: faltam menos de 2 horas.',
  outro_dia: 'O link que o cliente tem é de outro dia e não serve para reenviar.',
  janela_fechada: 'A janela de 24 horas do WhatsApp fechou: o texto com o link não pode ser enviado agora.',
  conversa_encerrada: 'A conversa está encerrada. Reabra o atendimento para enviar o cardápio.',
}
const AVISO_SEM_REGRA = 'O link que o cliente tem não pode ser reenviado.'

/**
 * `temLink`: gerar outro invalida um link que existe. `mesmoLink`: o atual segue em uso e é ele que se copia ou
 * reenvia. Motivo que esta tela ainda não conhece não libera reenvio.
 */
export function situacaoDoLink(dados) {
  const motivo = dados?.motivo ?? null
  if (!dados || motivo === 'sem_link') {
    return { temLink: false, mesmoLink: false, encerrada: false, janelaFechada: false, aviso: null }
  }
  return {
    temLink: true,
    mesmoLink: Boolean(dados.url) && (dados.podeReenviar === true || motivo === 'janela_fechada'),
    encerrada: motivo === 'conversa_encerrada',
    janelaFechada: motivo === 'janela_fechada',
    aviso: dados.podeReenviar === true ? null : AVISOS[motivo] ?? AVISO_SEM_REGRA,
  }
}

/**
 * Antes de copiar ou reenviar `url`: por que a leitura nova não deixa seguir; nulo quando deixa. Com a janela
 * fechada dá para copiar, não para enviar.
 */
export function mudancaDoLink(url, dados, envio) {
  const { temLink, mesmoLink, janelaFechada, aviso } = situacaoDoLink(dados)
  if (!temLink) return 'O link que o cliente tinha já foi usado ou venceu.'
  if (dados.url && dados.url !== url) return 'O link do cliente mudou desde que esta janela abriu.'
  return mesmoLink && !(envio && janelaFechada) ? null : aviso
}
