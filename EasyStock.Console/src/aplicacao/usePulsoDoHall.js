import { useEffect, useState } from 'react'
import { lerCaixaDoHub, lerCardapioDoHub, lerInboxDoHub, lerPedidosDoHub } from '../infra/api/hubApi'
import { obterVencidos } from '../infra/api/producaoApi'
import { combinarSinais } from '../infra/api/sinais'
import { contextoCadastro } from '../infra/api/cadastrosApi'
import { lerPedidosParados } from '../infra/api/pedidosCadastroApi'
import { consultaDePedidosParados } from '../dominio/radarDoHall'

// #2258 (P1): a Produção é medida pelos lotes vencidos; sem essa leitura o cartão não afirma nada.
const lerProducaoDoHub = async () => ({ vencidos: (await obterVencidos()) ?? [] })
// #3435: o Radar da Mesa do dia lê no mesmo ciclo (pausa com a aba oculta); o "ontem" é calculado a cada leitura.
const lerParadosDoHub = (sinal) => lerPedidosParados(consultaDePedidosParados(Date.now()), contextoCadastro(), sinal)

export function usePulsoDoHall({ ativo, atendimento, pedidos, financeiro, cardapio = false, producao = false, parados = false }) {
  const [fontes, setFontes] = useState({})
  const [tentativa, setTentativa] = useState(0)
  useEffect(() => {
    if (!ativo) return undefined
    let encerrado = false
    let lendo = false
    let controle
    const leitores = [atendimento && ['atendimento', lerInboxDoHub], pedidos && ['pedidos', lerPedidosDoHub], financeiro && ['financeiro', lerCaixaDoHub], cardapio && ['cardapio', lerCardapioDoHub], producao && ['producao', lerProducaoDoHub], parados && ['parados', lerParadosDoHub]].filter(Boolean)
    const atualizar = async () => {
      if (encerrado || lendo || document.visibilityState === 'hidden') return
      lendo = true
      controle = new AbortController()
      const sinal = combinarSinais([controle.signal, AbortSignal.timeout(25000)])
      await Promise.allSettled(leitores.map(async ([id, ler]) => {
        setFontes((anterior) => ({ ...anterior, [id]: { ...anterior[id], estado: 'carregando' } }))
        try {
          const dados = await ler(sinal)
          if (!encerrado) setFontes((anterior) => ({ ...anterior, [id]: { dados, estado: 'ok', em: Date.now() } }))
        } catch (erro) {
          if (!encerrado) setFontes((anterior) => ({ ...anterior, [id]: { ...(erro.status === 401 || erro.status === 403 ? {} : anterior[id]), estado: 'erro', erro: erro.message } }))
        }
      }))
      lendo = false
    }
    atualizar()
    const intervalo = window.setInterval(atualizar, 60000)
    const aoVoltar = () => atualizar()
    window.addEventListener('focus', aoVoltar)
    document.addEventListener('visibilitychange', aoVoltar)
    return () => {
      encerrado = true
      controle?.abort()
      window.clearInterval(intervalo)
      window.removeEventListener('focus', aoVoltar)
      document.removeEventListener('visibilitychange', aoVoltar)
    }
  }, [ativo, atendimento, pedidos, financeiro, cardapio, producao, parados, tentativa])
  return { fontes, atualizar: () => setTentativa((valor) => valor + 1) }
}
