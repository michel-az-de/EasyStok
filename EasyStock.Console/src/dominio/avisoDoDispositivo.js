// #2393: som bloqueado pelo navegador. #4069: a notificação negada saiu do rodapé e mora no painel do sino.
// #3005: texto curto (a faixa é de uma linha); o passo a passo fica no `detalhe`, que vira dica da faixa.
export function avisosDoDispositivo({ audioBloqueado }) {
  return audioBloqueado ? [{ id: 'som', texto: 'Som bloqueado pelo navegador.', curto: 'Som bloqueado', detalhe: 'O som está bloqueado pelo navegador. Clique ou toque em qualquer parte da tela para ligar.' }] : []
}

export function resumoDoAviso([aviso]) {
  return aviso ? { chave: aviso.id, texto: aviso.texto, curto: aviso.curto, detalhe: aviso.detalhe, icone: 'volume-x', acao: 'som', rotuloDaAcao: 'Ligar som' } : null
}
