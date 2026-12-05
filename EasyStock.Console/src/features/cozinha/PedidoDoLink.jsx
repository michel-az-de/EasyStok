import { useEffect, useState } from 'react'
import { contextoCadastro } from '../../aplicacao/cadastros'
import { obterPedido } from '../../aplicacao/pedidosCadastro'
import { Botao } from '../../componentes/Botao'
import { Modal } from '../../componentes/Modal'
import { falhaDoPedidoDoLink, motivoForaDaFila } from '../../dominio/pedidoDoLink'

const ABRINDO = { titulo: 'Abrindo o pedido', texto: 'Aguarde um instante.' }
const ENTROU_NA_FILA = 'Este pedido já está na fila da cozinha. Feche para vê-lo no quadro.'

// #3539: pedido do link do aviso que não está no quadro. Lê o pedido e abre o mesmo detalhe de Pedidos (o App
// injeta, sem import entre features) com o motivo; sem pedido para mostrar, diz por quê.
export function PedidoDoLink({ id, naFila, amanha, aoFechar, aoMudar, renderizarPedido }) {
  const [tentativa, setTentativa] = useState(0)
  const [leitura, setLeitura] = useState(null)
  useEffect(() => {
    const controle = new AbortController()
    const publicar = (lida) => { if (!controle.signal.aborted) setLeitura(lida) }
    obterPedido(id, contextoCadastro(), controle.signal)
      .then((dados) => publicar(dados?.pedido ? { dados } : { falha: falhaDoPedidoDoLink({ status: 404 }) }))
      .catch((erro) => publicar({ falha: falhaDoPedidoDoLink(erro) }))
    return () => controle.abort()
  }, [id, tentativa])

  if (leitura?.dados) {
    return renderizarPedido({
      dados: leitura.dados, aoFechar, aoMudar,
      avisoDe: (pedido) => (naFila ? ENTROU_NA_FILA : motivoForaDaFila(pedido, { amanha })),
    })
  }

  const { titulo, texto, repetir } = leitura?.falha ?? ABRINDO
  const rodape = <>
    {repetir && <Botao variante="primario" onClick={() => { setLeitura(null); setTentativa((n) => n + 1) }}>Tentar novamente</Botao>}
    <Botao variante="texto" onClick={aoFechar}>Fechar</Botao>
  </>
  return (
    <Modal titulo={titulo} aoFechar={aoFechar} rodape={rodape}>
      <p role={leitura ? 'alert' : 'status'}>{texto}</p>
    </Modal>
  )
}
