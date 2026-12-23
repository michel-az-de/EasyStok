import { abrirOcorrencia } from '../../dominio/ocorrencia'
import * as acao from '../acoes'
import { comRascunhoDeFora, comRascunhoDoCampo } from '../rascunhoLocal'
import { comEscritaDaCasa, comMensagem, mapear, recusaEnvio } from '../reducer/auxiliares'
import { ATENDENTE } from '../reducer/estadoInicial'

// Casos de conversa que os dois modos despacham: selecionar, filtro, rascunho, envio, encerramento, mídia,
// alerta de estoque, som e a modal de encerramento. O modo API usa estes
// mesmos casos (`aplicacao/acoesApi.js`, `api/*`): não são da demonstração.

export const casosAtendimento = {
  [acao.SELECIONAR_CONVERSA]: (estado, { id, reter = false, confirmadaEm }) => ({
    ...estado,
    selecionadaId: id,
    // #2921: conversa iniciada pela equipe, fora da fila até a cliente responder: a sincronização a retém enquanto selecionada.
    selecaoRetida: reter ? id : null,
    // #3972: abrir é ver: o cartão de quem abriu fica "Visto" na hora; a API zera `naoLidas` para a equipe toda (`marcarLida`).
    // `confirmadaEm` (modo API): uma leitura que saiu antes da abertura não devolve o `naoLidas` antigo e não faz o cartão piscar de novo.
    conversas: estado.conversas.map((c) => (c.id === id && c.naoLidas !== 0 ? { ...c, naoLidas: 0, ...(confirmadaEm != null ? { confirmadaEm } : null) } : c)),
    selecaoPendente: estado.conversas.some((c) => c.id === id) ? null : { id, voltas: 0 },
  }),

  [acao.MUDAR_FILTRO]: (estado, { chave, valor }) => ({
    ...estado, filtros: { ...estado.filtros, ...('posicao' in estado.filtros ? { posicao: 0 } : {}), [chave]: valor },
  }),

  // O rascunho vive no estado da conversa, não dentro do componente. Assim as respostas rápidas
  // escrevem nele sem truque de remontagem.
  // #1577: o campo de escrever manda o texto na pausa da digitação (`doCampo`); o resto é escrita de fora.
  [acao.DEFINIR_RASCUNHO]: (estado, { id, texto, doCampo = false, escritaVista, adotar = false }) =>
    (doCampo ? comRascunhoDoCampo(estado, { id, texto, escritaVista, adotar }) : comRascunhoDeFora(estado, id, texto)),

  [acao.ENVIAR_MENSAGEM]: (estado, { id, texto, agora, mensagemId, chaveEnvio, modelo = false, regra = null }) => {
    if (recusaEnvio(estado, id, agora)) return estado
    const base = mapear(estado, id, (c) => {
      const anterior = chaveEnvio && c.mensagens?.find(m => m.dir === 'out' && m.chaveEnvio === chaveEnvio)
      const conversa = anterior ? { ...c, mensagens: c.mensagens.map(m => m === anterior && !['enviada', 'entregue', 'lida'].includes(m.status)
        ? { ...m, status: 'enviando', erro: undefined } : m) } : comMensagem(c, {
        dir: 'out', texto, modelo, regra, ...(chaveEnvio ? { chaveEnvio } : {}),
        status: 'enviando',
      }, { id: mensagemId, agora })
      return { ...conversa,
        estado: c.estado === 'Aberto' ? 'Em atendimento' : c.estado,
        responsavel: c.responsavel ?? ATENDENTE,
      }
    })
    // #2185 (F2): só o envio do próprio rascunho esvazia o campo. Cardápio e despedida mandam
    // outro texto, e o que ela estava digitando continua lá.
    const doRascunho = (estado.rascunhos?.[id] ?? '').trim() === (texto ?? '').trim()
    const comRascunhoLimpo = doRascunho ? comRascunhoDeFora(base, id, '') : base
    return {
      ...comRascunhoLimpo,
      assumidas: { ...comRascunhoLimpo.assumidas, [id]: true },
    }
  },

  // Fecha o ciclo depois de "Entregue" ou "Cancelado" (seção 2, ações de
  // pedido). Copy da confirmação em linha é da Frente A.
  [acao.ENCERRAR_ATENDIMENTO]: (estado, { id, confirmadaEm }) =>
    mapear(estado, id, (c) => ({ ...c, estado: 'Encerrado', ...(confirmadaEm != null ? { confirmadaEm } : null) })),

  // Figurinha, carta de cardápio, e (rodada 7, frente Anexos) arquivo, áudio
  // gravado e peça da galeria: mensagem como qualquer outra, com tipo próprio.
  // Saem na hora, sem rascunho, porque é resposta de mão ocupada. Gravam o dono
  // igual ao texto: quem mandou foi ela, e a conversa passou a ser dela. `...extra` é só espalhado (nunca lido aqui):
  // cada formato novo carrega os campos que o molde de `dominio/anexos.js`
  // decidiu (duracaoMs do áudio, nome/descrição da peça etc.), sem este case
  // precisar conhecer formato nenhum por nome.
  [acao.ENVIAR_MIDIA]: (estado, {
    id, formato, arte, texto, agora, mensagemId, ...extra
  }) => {
    if (recusaEnvio(estado, id, agora)) return estado
    return mapear(comEscritaDaCasa(estado, id), id, (c) => comMensagem(c, {
      dir: 'out', formato, arte, texto, status: 'lida', ...extra,
    }, { id: mensagemId, agora }))
  },

  // #1241: o "Entendi" de um alerta do EasyStok vale até recarregar a página; sem isso a
  // releitura do minuto seguinte traria o mesmo cartão de volta.
  [acao.FECHAR_ALERTA]: (estado, { alertaId }) => ({
    ...estado,
    alertasEstoque: estado.alertasEstoque.filter((a) => a.id !== alertaId),
    alertasFechados: [...(estado.alertasFechados ?? []), alertaId],
  }),

  [acao.ALERTAS_DE_ESTOQUE_DA_API]: (estado, { alertas }) => {
    const fechados = new Set(estado.alertasFechados ?? [])
    return {
      ...estado,
      alertasEstoque: [
        ...estado.alertasEstoque.filter((a) => !a.daApi),
        ...alertas.filter((a) => !fechados.has(a.id)),
      ],
    }
  },

  // US-049: abertura da ocorrência de pedido entregue. Uma ocorrência aberta
  // por pedido: uma segunda tentativa de abrir não duplica.
  // `origem` é novo na rodada 10 (item 4, ocorrência de entrega): default
  // preserva quem já chamava isto sem saber do motivo novo (reclamação).
  [acao.ABRIR_OCORRENCIA]: (estado, { id, agora, ocorrenciaId, relatoCliente, origem }) => {
    const conversa = estado.conversas.find((c) => c.id === id)
    if (!conversa?.pedido || conversa.pedido.ocorrencia) return estado
    const ocorrencia = abrirOcorrencia({
      id: ocorrenciaId, pedidoNumero: conversa.pedido.numero, relatoCliente, agora, ...(origem ? { origem } : {}),
    })
    return mapear(estado, id, (c) => ({ ...c, pedido: { ...c.pedido, ocorrencia } }))
  },

  // Ponta (d) da integração: com `numero`, abre em leitura o resumo daquele
  // atendimento (modal Histórico, aba Atendimentos).
  [acao.ABRIR_ENCERRAMENTO]: (estado, { id, numero = null }) => ({
    ...estado, ui: { ...estado.ui, encerrando: id, encerrandoNumero: numero },
  }),

  [acao.FECHAR_ENCERRAMENTO]: (estado) => ({ ...estado, ui: { ...estado.ui, encerrando: null, encerrandoNumero: null } }),
}
