import { useEffect, useRef, useState, useSyncExternalStore } from 'react'
import { descartarRascunhoDaAssistente, lerRascunhoDaAssistente } from '../infra/api/conversasApi'
import { criarRascunhoDaAssistente, rascunhoVisivel } from './rascunhoDaAssistente'
import { EVENTO_VOLTA_DO_LACO } from './cicloDeSincronizacao'
import { enviarPendentesAoSair } from './envioComDesfazer'

// #3900: o rascunho da assistente na conversa aberta. Sem timer próprio: lê quando a conversa abre, quando a última
// mensagem dela muda (o ciclo de sincronização que já roda traz a mensagem nova) e quando a aba volta a ficar visível.
// O que a loja guarda é por conversa; aqui só sai o da conversa aberta, então o cartão não passa para a seguinte.
export function useRascunhoDaAssistente({ conversaId, ultimaMensagemId, ultimaDoCliente = false, ativo }) {
  const [loja] = useState(() => criarRascunhoDaAssistente({
    ler: lerRascunhoDaAssistente, descartar: descartarRascunhoDaAssistente,
  }))
  const estado = useSyncExternalStore(loja.assinar, loja.ver)
  const doClienteRef = useRef(ultimaDoCliente)
  useEffect(() => { doClienteRef.current = ultimaDoCliente })

  // A assistente grava de 10 a 60 s depois da mensagem do cliente: a cada volta do ciclo que o console já roda, relê
  // enquanto a última mensagem é do cliente e nada chegou (a loja decide).
  useEffect(() => {
    if (!ativo || !conversaId) return undefined
    const aoVoltar = () => loja.voltaDoCiclo(conversaId, { ultimaDoCliente: doClienteRef.current })
    globalThis.addEventListener(EVENTO_VOLTA_DO_LACO, aoVoltar)
    return () => globalThis.removeEventListener(EVENTO_VOLTA_DO_LACO, aoVoltar)
  }, [loja, ativo, conversaId])

  useEffect(() => {
    if (ativo && conversaId) loja.carregar(conversaId)
  }, [loja, ativo, conversaId, ultimaMensagemId])

  useEffect(() => {
    if (!ativo || !conversaId) return undefined
    const aoVoltar = () => { if (document.visibilityState === 'visible') loja.carregar(conversaId) }
    document.addEventListener('visibilitychange', aoVoltar)
    return () => document.removeEventListener('visibilitychange', aoVoltar)
  }, [loja, ativo, conversaId])

  // Descarte com Desfazer pendente: ao fechar a aba ou sair da tela o DELETE sai na hora, a atendente já decidiu.
  useEffect(() => {
    const desligar = enviarPendentesAoSair(loja.pendentes)
    return () => { desligar(); loja.descarregar() }
  }, [loja])

  return { rascunho: conversaId ? rascunhoVisivel(estado, conversaId) : null, loja }
}
