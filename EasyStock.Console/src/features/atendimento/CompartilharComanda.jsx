import { useState } from 'react'
import { Botao } from '../../componentes/Botao'
import { useAcoes, useAtendimento, useCatalogo } from '../../aplicacao/contextos'
import { textoConviteCardapio } from '../../dominio/cardapioLink'
import { canalDaConversa } from '../../dominio/canal'
import { permissaoDeEscrita } from '../../dominio/janela'
import { conversaEncerrada, estaBloqueada } from '../../dominio/conversa'
import { ModalEnviarCardapio } from './ModalEnviarCardapio'
import { useLinkVigente } from './useLinkVigente'

// O botão da Ficha e o item do menu ⋮ abrem o mesmo modal.
export function CompartilharComanda({ conversa }) {
  const [aberto, setAberto] = useState(false)
  if (conversaEncerrada(conversa) || estaBloqueada(conversa)) return null
  return <>
    <Botao icone="cardapio" variante="secundario" aria-haspopup="dialog"
      onClick={() => setAberto(true)}>Enviar cardápio</Botao>
    {aberto && <ModalCompartilharComanda conversa={conversa} aoFechar={() => setAberto(false)} />}
  </>
}

export function ModalCompartilharComanda({ conversa, aoFechar }) {
  const { obterLinkCardapio, consultarLinkCardapio, enviar } = useAcoes()
  const { agora } = useAtendimento()
  const { canais } = useCatalogo()
  const canal = canalDaConversa(canais, conversa)
  const permissao = permissaoDeEscrita(conversa, agora, canal)
  const consulta = useLinkVigente(conversa.id, consultarLinkCardapio, permissao.pode)
  const convite = (link, numero) => textoConviteCardapio(conversa.nome, link, numero || conversa.numeroComanda)
  async function gerar(opcoes) {
    const resultado = await obterLinkCardapio(conversa.id, opcoes)
    if (!resultado?.url) throw new Error('Não foi possível obter o link do pedido. Tente novamente.')
    const numero = resultado.numeroComanda || conversa.numeroComanda
    return { link: resultado.url, daLoja: resultado.daLoja, numeroComanda: numero,
      reaproveitado: resultado.reaproveitado, texto: convite(resultado.url, numero) }
  }
  // #3509: a chave zera o link preparado quando o painel troca de conversa com o modal aberto.
  return <ModalEnviarCardapio key={conversa.id} nomeCliente={conversa.nome} canalNome={canal.nome}
    numeroComanda={conversa.numeroComanda} aoGerar={gerar} consulta={consulta} convite={convite}
    podeEnviar={permissao.pode} motivoSemEnvio={permissao.motivo} encerrada={conversaEncerrada(conversa)}
    aoEnviar={texto => enviar(conversa.id, texto)} aoFechar={aoFechar} />
}
