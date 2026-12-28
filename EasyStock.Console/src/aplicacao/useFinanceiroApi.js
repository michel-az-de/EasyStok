import { useCallback, useEffect, useRef, useState } from 'react'
import { semConfirmacao } from '../dominio/falha'
export * from '../infra/api/financeiroApi'
export { obterPedidosPorAnuncio } from '../infra/api/relatoriosApi'

export function useConsultaFinanceira(carregar) {
  const [carga, setCarga] = useState({ dados: null, erro: null, carregando: true })
  const versao = useRef(0)
  const recarregar = useCallback(async () => {
    const atual = ++versao.current
    setCarga((antes) => ({ ...antes, carregando: true, erro: null, falha: null }))
    try {
      const dados = await carregar()
      if (versao.current === atual) setCarga({ dados, erro: null, carregando: false })
    } catch (erro) {
      if (versao.current === atual) setCarga({ dados: null, erro: erro.message, falha: erro, carregando: false })
    }
  }, [carregar])
  useEffect(() => { recarregar(); return () => { versao.current += 1 } }, [recarregar])
  return { ...carga, recarregar }
}

export function useOperacaoFinanceira(aoGravar) {
  const [estado, setEstado] = useState({ ocupado: false, erro: null })
  const emCurso = useRef(false)
  // #4124: sem resposta, a gravação pode ter valido; a recusa da tentativa seguinte ("já existe") não desfaz a dúvida.
  const emDuvida = useRef(false)
  const executar = async (acao) => {
    if (emCurso.current) return false
    emCurso.current = true
    setEstado({ ocupado: true, erro: null })
    try {
      await acao()
      await aoGravar?.()
      emDuvida.current = false
      setEstado({ ocupado: false, erro: null })
      return true
    } catch (erro) {
      if (semConfirmacao(erro)) emDuvida.current = true
      setEstado({ ocupado: false, erro: erro.message, falha: erro })
      return false
    } finally { emCurso.current = false }
  }
  // Ao fechar o formulário, a tela de trás mostra como ficou.
  const aoSair = () => { if (emDuvida.current) aoGravar?.() }
  const limpar = () => setEstado({ ocupado: false, erro: null })
  return { ...estado, executar, aoSair, limpar }
}
