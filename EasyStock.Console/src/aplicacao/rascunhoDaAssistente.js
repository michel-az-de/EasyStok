import { rascunhoDaApi } from '../dominio/rascunhoDaAssistente'
import { criarEnvioComDesfazer } from './envioComDesfazer'

// #3900: o rascunho da assistente por conversa, fora do React (o hook só assina). Cada conversa tem o seu: a
// leitura de uma não aparece na outra, e a resposta que chega atrasada não pisa numa leitura mais nova.
// `ocultoDe` guarda o carimbo do rascunho que a atendente já tratou (enviou, editou, descartou): o mesmo rascunho
// não volta na leitura seguinte, um novo (outro carimbo) volta.
export const PRAZO_DE_DESFAZER_DO_DESCARTE_MS = 8000

const chaveDe = (rascunho) => `${rascunho.em ?? ''}|${rascunho.texto}`

export function rascunhoVisivel(estado, id) {
  const guardado = estado[id]
  if (!guardado?.rascunho || guardado.ocultoDe === chaveDe(guardado.rascunho)) return null
  return guardado.rascunho
}

export function criarRascunhoDaAssistente({ ler, descartar: apagarNoServidor, prazoMs = PRAZO_DE_DESFAZER_DO_DESCARTE_MS, relogio }) {
  let estado = {}
  const ouvintes = new Set()
  const leituras = new Map() // id -> número da última leitura pedida
  const emEnvio = new Set()
  const descartes = criarEnvioComDesfazer({ prazoMs, relogio })

  const mudar = (id, parte) => {
    estado = { ...estado, [id]: { rascunho: null, ocultoDe: null, ...estado[id], ...parte } }
    for (const ouvinte of ouvintes) ouvinte()
  }
  const ocultar = (id) => {
    const rascunho = rascunhoVisivel(estado, id)
    if (rascunho) mudar(id, { ocultoDe: chaveDe(rascunho) })
  }
  const mostrar = (id) => mudar(id, { ocultoDe: null })

  // Falha de leitura não quebra a conversa: o que já estava na tela fica, e sem nada o cartão não aparece.
  async function carregar(id) {
    const numero = (leituras.get(id) ?? 0) + 1
    leituras.set(id, numero)
    try {
      const rascunho = rascunhoDaApi(await ler(id))
      if (leituras.get(id) === numero) mudar(id, { rascunho })
    } catch { /* o cartão só não aparece */ }
  }

  return {
    assinar(ouvinte) { ouvintes.add(ouvinte); return () => ouvintes.delete(ouvinte) },
    ver: () => estado,

    carregar,

    // A cada volta do ciclo de sincronização (sem timer próprio): a assistente grava o rascunho de 10 a 60 s depois da
    // mensagem do cliente. Enquanto a última for do cliente e nada tiver chegado (nem tratado), relê; depois, não.
    voltaDoCiclo(id, { ultimaDoCliente }) {
      if (!ultimaDoCliente || estado[id]?.rascunho) return false
      carregar(id)
      return true
    },

    // Mesmo envio da tela (`enviarTexto`): o cartão some ao clicar e volta se o envio não sair.
    async enviar(id, enviarTexto) {
      const rascunho = rascunhoVisivel(estado, id)
      if (!rascunho || emEnvio.has(id)) return false
      emEnvio.add(id)
      ocultar(id)
      try {
        const ok = (await enviarTexto(rascunho.texto)) !== false
        if (!ok) mostrar(id)
        return ok
      } catch {
        mostrar(id)
        return false
      } finally {
        emEnvio.delete(id)
      }
    },

    // O texto vai para o campo (mesmo caminho das respostas prontas). O que a atendente já tinha digitado
    // não se perde em silêncio: o aviso devolve.
    editar(id, campo, avisar) {
      const rascunho = rascunhoVisivel(estado, id)
      if (!rascunho) return
      const anterior = campo.ler()
      campo.escrever(rascunho.texto)
      ocultar(id)
      if (!anterior.trim() || anterior === rascunho.texto) return
      avisar({
        texto: 'O texto que você digitou foi trocado pelo rascunho',
        acao: { rotulo: 'Desfazer', aoAgir: () => { campo.escrever(anterior); mostrar(id) } },
      })
    },

    // Some na hora; o DELETE só sai quando o prazo do Desfazer passa (ou ao sair da tela).
    descartar(id, avisar) {
      const descartado = rascunhoVisivel(estado, id)
      if (!descartado) return
      // Chave por rascunho: descartar o seguinte dentro do prazo agenda o DELETE dele, sem cair no anterior.
      const chave = `descartar:${id}:${descartado.em}`
      ocultar(id)
      // O DELETE leva o `em` do rascunho descartado e o estado só zera se ainda for ele: um rascunho novo,
      // carregado nos 8 s do Desfazer, nem é apagado no servidor nem some da tela.
      descartes.agendar(chave, async () => {
        try {
          await apagarNoServidor(id, descartado.em)
          if (estado[id]?.rascunho?.em === descartado.em) mudar(id, { rascunho: null, ocultoDe: null })
        } catch { /* fica escondido; o servidor ainda o tem */ }
      })
      avisar({
        texto: 'Rascunho descartado',
        // Só reexibe se o rascunho da tela ainda for o deste aviso: o seguinte pode ter o descarte dele agendado.
        acao: { rotulo: 'Desfazer', aoAgir: () => { if (descartes.desfazer(chave) && estado[id]?.rascunho?.em === descartado.em) mostrar(id) } },
      })
    },

    descarregar: () => descartes.descarregar(),
    pendentes: descartes,
  }
}
