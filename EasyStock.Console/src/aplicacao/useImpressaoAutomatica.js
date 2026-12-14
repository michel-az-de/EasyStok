import { useCallback, useEffect, useRef, useState } from 'react'
import { dataIsoNoFuso } from '../dominio/formato'
import {
  ESPERA_ENTRE_FOLHAS_MS, FILA_SAUDAVEL, INTERVALO_DA_FILA_MS, NOME_DA_TRAVA, pendentesParaImprimir, registrarListagem, somarImpressa,
} from '../dominio/impressaoAutomatica'
import { EVENTOS_DE_SOM } from '../dominio/automatico'
import { DOCUMENTO_COZINHA } from '../dominio/impressos'
import { tocarAviso } from '../infra/som'
import {
  confirmarImpressao, listarImpressoesPendentes, obterCanhotoParaImprimir, registrarFalhaImpressao,
} from '../infra/api/kdsApi'
import {
  gravarContagemAutomatica, lerContagemAutomatica, lerPreferenciasImpressao, ouvirPreferenciasImpressao,
} from '../infra/preferenciasImpressao'
import { FONTE_API } from '../infra/fonteDados'
import { temSessaoNativa } from '../infra/sessaoNativa'
import { EVENTO_SESSAO_ALTERADA, identidadeDaSessao, lerSessao } from '../infra/api/sessao'

// Impressão automática do canhoto (#2096). Ligada em Configurações › Impressão, NESTE aparelho:
// a aba que segura a trava lê a fila de impressão da API a cada 10 s, imprime cada pendente nova
// no papel do canhoto de cozinha das preferências e confirma `impressa` (ou registra `falhou`).
// `imprimir(html, { sinal })` chega de quem monta (o quadro oculto de `componentes/htmlNoNavegador`).
// Cada pendente é tentada uma vez por visita: nunca sai duas vezes a mesma folha.
const esperar = (ms, sinal) => new Promise((ok) => {
  const t = setTimeout(ok, ms)
  sinal.addEventListener('abort', () => { clearTimeout(t); ok() }, { once: true })
})

const hoje = () => dataIsoNoFuso(Date.now())

// Folha que saiu mas a API ainda não soube: fica guardada neste aparelho para não sair de novo ao recarregar
// a página ou quando outra aba assumir, e a confirmação é repetida a cada volta da fila. #3793: separada só por
// EMPRESA (o servidor procura a impressão na empresa do token; por usuário, outra pessoa da mesma empresa neste
// computador não veria o id e a folha sairia de novo). Guarda `{ [empresaId]: ids }`; a lista antiga, global (um
// array), é adotada pela primeira empresa que ler.
const CHAVE_SEM_CONFIRMAR = 'easystok.impressao.semConfirmar'
const empresaDoEscopo = (escopo) => (typeof escopo === 'string' ? escopo.split(':')[0] : null)
const soIds = (lista) => (Array.isArray(lista) ? lista.filter((id) => typeof id === 'string') : [])
const lerTodosSemConfirmar = () => {
  try {
    const bruto = JSON.parse(globalThis.localStorage?.getItem(CHAVE_SEM_CONFIRMAR) ?? '{}')
    return { antiga: Array.isArray(bruto) ? soIds(bruto) : [], porEmpresa: bruto && typeof bruto === 'object' && !Array.isArray(bruto) ? bruto : {} }
  } catch { return { antiga: [], porEmpresa: {} } }
}
const gravarTodosSemConfirmar = (porEmpresa) => {
  try { globalThis.localStorage?.setItem(CHAVE_SEM_CONFIRMAR, JSON.stringify(porEmpresa)) } catch { /* sem armazenamento */ }
}
export const lerSemConfirmar = (empresa) => {
  if (empresa === null) return []
  const { antiga, porEmpresa } = lerTodosSemConfirmar()
  const propria = soIds(porEmpresa[empresa])
  if (antiga.length === 0) return propria
  const adotada = [...new Set([...antiga, ...propria])]
  gravarTodosSemConfirmar({ [empresa]: adotada.slice(-200) })
  return adotada
}
export const gravarSemConfirmar = (ids, empresa) => {
  if (empresa === null) return
  const { porEmpresa } = lerTodosSemConfirmar()
  const proximo = { ...porEmpresa, [empresa]: [...new Set(ids)].slice(-200) }
  if (ids.length === 0) delete proximo[empresa]
  gravarTodosSemConfirmar(proximo)
}
// A folha já saiu: repete a confirmação até a API aceitar, sem imprimir de novo. 404 = o id não existe nesta
// empresa e nunca vai ser aceito: sai da fila. Rede fora e outros erros ficam para a próxima volta. A confirmação
// leva a identidade do laço: folha que termina depois da troca de conta é recusada aqui (401) e espera a dona.
export const confirmarFila = async (escopo, tentadas, confirmar = confirmarImpressao) => {
  const empresa = empresaDoEscopo(escopo)
  for (const id of lerSemConfirmar(empresa)) {
    tentadas.add(id)
    try {
      await confirmar(id, { identidadeEsperada: escopo })
    } catch (erro) {
      if (erro?.status !== 404) continue
    }
    gravarSemConfirmar(lerSemConfirmar(empresa).filter((outro) => outro !== id), empresa)
  }
}

// #3766 (console-atendimento-1): canhoto cujo diálogo demorou espera a conferência da pessoa; guardado aqui
// pelo mesmo motivo do `semConfirmar`: recarregar a página não pode imprimi-lo de novo. O item leva o `pedidoId`,
// então fica separado por empresa e usuário da sessão (navegador compartilhado): a leitura só devolve o da sessão
// atual e a gravação só troca a fatia dela. A fatia 'demo' é só do modo demonstração: com a API e sem sessão
// o escopo é null e nada é lido nem gravado. O escopo é fixado quando a impressão começa e segue com ela.
const CHAVE_CONFERIR = 'easystok.impressao.conferir'
export const escopoDaSessao = (sessao, fonteApi) => {
  if (sessao) return identidadeDaSessao(sessao)
  return fonteApi ? null : 'demo'
}
const escopoAtual = () => escopoDaSessao(lerSessao(), FONTE_API)
// Resultado de impressão que chega depois da troca de sessão: só aparece para a sessão de origem e é gravado
// na fatia dela (a dona vê ao voltar). Sem escopo de origem não grava.
export const destinoDoConferir = (origem, atual) => ({ mostrar: origem !== null && origem === atual, gravarEm: origem })
const lerTodosConferir = () => {
  try {
    const todos = JSON.parse(globalThis.localStorage?.getItem(CHAVE_CONFERIR) ?? '{}')
    return todos && typeof todos === 'object' && !Array.isArray(todos) ? todos : {}
  } catch { return {} }
}
export const lerConferir = (escopo = escopoAtual()) => {
  const lista = escopo === null ? null : lerTodosConferir()[escopo]
  return Array.isArray(lista) ? lista.filter((item) => typeof item?.id === 'string') : []
}
export const gravarConferir = (itens, escopo = escopoAtual()) => {
  if (escopo === null) return
  try {
    const todos = { ...lerTodosConferir(), [escopo]: itens.slice(-50) }
    if (itens.length === 0) delete todos[escopo]
    globalThis.localStorage?.setItem(CHAVE_CONFERIR, JSON.stringify(todos))
  } catch { /* sem armazenamento */ }
}

export function useImpressaoAutomatica({ imprimir }) {
  const [preferencias, setPreferencias] = useState(lerPreferenciasImpressao)
  const [contagem, setContagem] = useState(() => lerContagemAutomatica(hoje()))
  const [nestaAba, setNestaAba] = useState(false)
  const [falhas, setFalhas] = useState(0)
  // #2377: folhas cujo `print()` demorou (diálogo humano): ninguém sabe se saiu, a pessoa confirma.
  const [conferir, setConferir] = useState(lerConferir)
  const [fila, setFila] = useState(FILA_SAUDAVEL)
  const filaRef = useRef(FILA_SAUDAVEL)
  const acoesRef = useRef({})
  const [escopo, setEscopo] = useState(escopoAtual)
  const tentadas = useRef(new Set())
  const imprimirRef = useRef(imprimir)
  useEffect(() => { imprimirRef.current = imprimir }, [imprimir])
  // Outra pessoa entrou sem recarregar a página: a lista a conferir passa a ser a dela.
  useEffect(() => {
    const recarregar = () => { setEscopo(escopoAtual()); setConferir(lerConferir()) }
    globalThis.addEventListener?.(EVENTO_SESSAO_ALTERADA, recarregar)
    return () => globalThis.removeEventListener?.(EVENTO_SESSAO_ALTERADA, recarregar)
  }, [])

  useEffect(() => ouvirPreferenciasImpressao(() => {
    setPreferencias(lerPreferenciasImpressao())
    // A contagem também vem da outra aba que imprimiu.
    setContagem(lerContagemAutomatica(hoje()))
  }), [])

  // #3470: no app não há diálogo. Não lê a fila, não confirma e não marca falha: o canhoto fica pendente.
  const semImpressora = preferencias.canhotoAutomatico && temSessaoNativa()
  const ligada = preferencias.canhotoAutomatico && !semImpressora
  const desde = preferencias.canhotoAutomaticoDesde

  useEffect(() => {
    if (!ligada) return undefined
    const controle = new AbortController()
    const { signal: sinal } = controle
    // A fila desta sessão: o escopo fixado aqui segue com cada impressão; trocar de sessão reinicia o laço.
    const empresa = empresaDoEscopo(escopo)
    tentadas.current = new Set(lerConferir(escopo).map((item) => item.id))

    const imprimirUma = async (item) => {
      tentadas.current.add(item.id)
      const atuais = lerPreferenciasImpressao()
      let destino
      try {
        const html = await obterCanhotoParaImprimir(item.pedidoId, {
          modelo: atuais.papeis[DOCUMENTO_COZINHA], logoTermica: atuais.logoTermica,
        }, sinal)
        if (sinal.aborted) return
        destino = await imprimirRef.current(html, { sinal })
      } catch (erro) {
        if (sinal.aborted) return
        setFalhas((n) => n + 1)
        await registrarFalhaImpressao(item.id, erro?.message).catch(() => {})
        return
      }
      if (destino === 'dialogo-lento') {
        // Sem `--kiosk-printing` o diálogo abriu: não dá para saber se saiu. Não confirma sozinho.
        const { mostrar, gravarEm } = destinoDoConferir(escopo, escopoAtual())
        if (mostrar) setConferir((lista) => (lista.some((outra) => outra.id === item.id) ? lista : [...lista, item]))
        gravarConferir([...lerConferir(gravarEm).filter((outra) => outra.id !== item.id), item], gravarEm)
        tocarAviso(EVENTOS_DE_SOM.PASSOU_PARA_VOCE)
        return
      }
      await registrarSaida(item)
    }

    const registrarSaida = async (item) => {
      gravarSemConfirmar([...lerSemConfirmar(empresa), item.id], empresa)
      const proxima = somarImpressa(lerContagemAutomatica(hoje()), hoje())
      gravarContagemAutomatica(proxima)
      setContagem(proxima)
      await confirmarPendentes()
    }

    const confirmarPendentes = () => confirmarFila(escopo, tentadas.current)

    const marcarListagem = (ok) => {
      const anterior = filaRef.current
      filaRef.current = registrarListagem(anterior, ok, Date.now())
      setFila(filaRef.current)
      if (!ok && anterior.falhas === 0) tocarAviso(EVENTOS_DE_SOM.PASSOU_PARA_VOCE)
    }

    acoesRef.current = {
      saiu: async (item) => { await registrarSaida(item) },
      denovo: async (item) => { await imprimirUma(item) },
    }

    const trabalhar = async () => {
      setNestaAba(true)
      while (!sinal.aborted) {
        try {
          await confirmarPendentes()
          const lista = await listarImpressoesPendentes(desde)
          marcarListagem(true)
          for (const item of pendentesParaImprimir(lista, { tentadas: tentadas.current, desde })) {
            if (sinal.aborted) break
            await imprimirUma(item)
            await esperar(ESPERA_ENTRE_FOLHAS_MS, sinal)
          }
        } catch {
          // Fila fora (rede, perfil): o indicador avisa desde quando; tenta de novo na próxima volta.
          if (!sinal.aborted) marcarListagem(false)
        }
        await esperar(INTERVALO_DA_FILA_MS, sinal)
      }
      setNestaAba(false)
    }

    // Uma aba imprime; as outras esperam a trava e assumem quando aquela fecha.
    const travas = globalThis.navigator?.locks
    if (travas?.request) travas.request(NOME_DA_TRAVA, { signal: sinal }, trabalhar).catch(() => {})
    else trabalhar()
    return () => controle.abort()
  }, [ligada, desde, escopo])

  const resolverConferencia = useCallback(async (item, acao) => {
    setConferir((lista) => lista.filter((outra) => outra.id !== item.id))
    gravarConferir(lerConferir().filter((outra) => outra.id !== item.id))
    await acoesRef.current[acao]?.(item)
  }, [])

  const contagemDeHoje = contagem.dia === hoje() ? contagem.total : 0
  return { ligada, semImpressora, nestaAba, contagem: contagemDeHoje, falhas, conferir, fila, resolverConferencia }
}
