import { useEffect, useState } from 'react'
import { lerCaixaDoHub, lerCardapioDoHub, lerClientesDoHub, lerInboxDoHub, lerPedidosDoHub, lerVendasDoHub } from '../infra/api/hubApi'
import { obterVencidos } from '../infra/api/producaoApi'
import { combinarSinais } from '../infra/api/sinais'
import { contextoCadastro } from '../infra/api/cadastrosApi'
import { lerPedidosParados } from '../infra/api/pedidosCadastroApi'
import { consultaDePedidosParados } from '../dominio/radarDoHall'

// #2258 (P1): a Produção é medida pelos lotes vencidos; sem essa leitura o cartão não afirma nada.
const lerProducaoDoHub = async () => ({ vencidos: (await obterVencidos()) ?? [] })
// #3435: o Radar da Mesa do dia lê no mesmo ciclo (pausa com a aba oculta); o "ontem" é calculado a cada leitura.
const lerParadosDoHub = (sinal) => lerPedidosParados(consultaDePedidosParados(Date.now()), contextoCadastro(), sinal)

// Um ciclo de leitura: lê ao abrir, a cada `intervalo` e ao voltar à janela (no máximo uma vez por `folga`), e pausa com
// a aba oculta. Falha guarda o dado anterior, salvo 401/403, que o apaga.
function iniciarCiclo(leitores, { intervalo, folga }, setFontes) {
  let encerrado = false
  let lendo = false
  let ultima = 0
  let controle
  const atualizar = async (forcar = false) => {
    if (encerrado || lendo || document.visibilityState === 'hidden') return
    if (!forcar && Date.now() - ultima < folga) return
    lendo = true
    ultima = Date.now()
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
  atualizar(true)
  const relogio = window.setInterval(() => atualizar(true), intervalo)
  const aoVoltar = () => atualizar()
  window.addEventListener('focus', aoVoltar)
  document.addEventListener('visibilitychange', aoVoltar)
  return () => {
    encerrado = true
    controle?.abort()
    window.clearInterval(relogio)
    window.removeEventListener('focus', aoVoltar)
    document.removeEventListener('visibilitychange', aoVoltar)
  }
}

export function usePulsoDoHall({ ativo, atendimento, pedidos, financeiro, cardapio = false, producao = false, parados = false, clientes = false, vendas = false }) {
  const [fontes, setFontes] = useState({})
  const [tentativa, setTentativa] = useState(0)
  useEffect(() => {
    if (!ativo) return undefined
    const leitores = [atendimento && ['atendimento', lerInboxDoHub], pedidos && ['pedidos', lerPedidosDoHub], financeiro && ['financeiro', lerCaixaDoHub], cardapio && ['cardapio', lerCardapioDoHub], producao && ['producao', lerProducaoDoHub], parados && ['parados', lerParadosDoHub]].filter(Boolean)
    return iniciarCiclo(leitores, { intervalo: 60000, folga: 0 }, setFontes)
  }, [ativo, atendimento, pedidos, financeiro, cardapio, producao, parados, tentativa])
  // #3459: os números dos atalhos Clientes e Pedidos mudam devagar e custam mais (contagens com subconsulta): leem ao
  // abrir, a cada 5 min e ao voltar à janela no máximo uma vez por minuto.
  useEffect(() => {
    if (!ativo) return undefined
    const leitores = [clientes && ['clientes', lerClientesDoHub], vendas && ['vendas', lerVendasDoHub]].filter(Boolean)
    if (!leitores.length) return undefined
    return iniciarCiclo(leitores, { intervalo: 300000, folga: 60000 }, setFontes)
  }, [ativo, clientes, vendas, tentativa])
  return { fontes, atualizar: () => setTentativa((valor) => valor + 1) }
}
