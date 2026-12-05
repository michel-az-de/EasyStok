import { useCallback, useEffect, useRef, useState } from 'react'
import { perguntarSobreOCliente } from './assistenteDoCliente'
import { combinarSinais } from './sinais'
import { mensagemDaAssistente, perguntaDaCasa } from '../dominio/radarDoHall'

// #3435: o Assistente da casa na Mesa do dia. Só pergunta no clique ou no Enter, sem conversa, pelo mesmo caminho
// da Ficha (teto de 15 s). A resposta é só texto: nada é enviado a clientes e nenhuma ação roda daqui.
// fase: ocioso | pensando | pronto | erro
const PRAZO_MS = 15_000
const OCIOSO = { fase: 'ocioso', rotulo: '', resposta: '', erro: '' }

export function useAssistenteDaCasa() {
  const [estado, setEstado] = useState(OCIOSO)
  const controle = useRef(null)
  const ultima = useRef(null)
  useEffect(() => () => controle.current?.abort(), [])

  // `retrato` é montado por quem chama no instante do clique, para levar os números que estão na tela.
  const perguntar = useCallback(async (rotulo, pedido, retrato) => {
    const pergunta = perguntaDaCasa(pedido, retrato)
    if (!pergunta) return
    controle.current?.abort()
    const meu = new AbortController()
    const prazo = AbortSignal.timeout(PRAZO_MS)
    controle.current = meu
    ultima.current = { rotulo, pedido, retrato }
    setEstado({ ...OCIOSO, fase: 'pensando', rotulo })
    try {
      const resposta = await perguntarSobreOCliente(pergunta, { sinal: combinarSinais([meu.signal, prazo]) })
      if (controle.current === meu) setEstado({ ...OCIOSO, fase: 'pronto', rotulo, resposta })
    } catch (erro) {
      if (controle.current !== meu || meu.signal.aborted) return
      setEstado({ ...OCIOSO, fase: 'erro', rotulo, erro: mensagemDaAssistente(erro, { demorou: prazo.aborted }) })
    } finally {
      if (controle.current === meu) controle.current = null
    }
  }, [])

  const cancelar = useCallback(() => {
    controle.current?.abort()
    controle.current = null
    setEstado(OCIOSO)
  }, [])
  // De novo com o mesmo pedido e o retrato de agora (os números podem ter mudado desde a falha).
  const tentarDeNovo = useCallback((retrato) => {
    if (ultima.current) perguntar(ultima.current.rotulo, ultima.current.pedido, retrato ?? ultima.current.retrato)
  }, [perguntar])

  return { ...estado, perguntar, cancelar, limpar: cancelar, tentarDeNovo }
}
