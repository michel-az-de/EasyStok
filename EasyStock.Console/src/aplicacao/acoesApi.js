import * as acao from './acoes'
import {
  CONFIRMACAO_RECUSADA, abrirConversaDoCliente, apagarMensagem, assumir, buscarConversaPorId, consultarLinkCardapio, encerrar, enviarTexto, gerarLinkCardapio, liberarAutomatico, listarAtendentes,
  listarNaoEntregues, marcarLida, reabrir, reagirMensagem, reenviarMensagem, transferir,
} from '../infra/api/conversasApi'
import { conversaDaApi, mensagemDaApi, naoEntregueDaApi, situacaoConversaDaApi } from '../infra/api/traducaoConversas'
import { lerSessao } from '../infra/api/sessao'
import { proximoId } from '../infra/numeracao'
import { avisoDeVariaveisNaoResolvidas } from '../dominio/respostas'
import { FRASE_DA_FALHA, TIPOS_DE_FALHA, textoDaFalhaDeEnvio } from '../dominio/falhaDeEnvio'
import { envioBloqueado } from '../dominio/janela'
import { canalDaConversa } from '../dominio/canal'
import { aplicarVinculoConfirmado } from '../dominio/vinculoCliente'
import { criarAcoesExpedienteApi } from './api/expediente'
import { criarAcoesCaixaApi } from './api/caixa'
import { criarAcoesLembretesApi } from './api/lembretes'
import { criarAcoesConfiguracaoApi } from './api/configuracao'
import { criarAcoesAssistenteApi } from './api/assistente'
import { criarAcoesAgenteApi } from './api/agente'
import { criarAcoesConsentimentosApi } from './api/consentimentos'
import { criarAcoesOcorrenciasApi } from './api/ocorrencias'
import { criarAcoesComandaApi } from './api/comanda'
import { criarAcoesClienteApi, precisaLerFicha } from './api/cliente'
import { criarAcoesEncerramentoEMidiaApi } from './api/encerramentoEMidia'
import { criarAcoesRespostasApi } from './api/respostas'
import { criarAcoesTagsApi } from './api/tags'
import { criarAcoesLoteApi } from './api/lote'
import { criarAcoesCardapioApi } from './api/cardapio'
import { criarAcoesMensagensProgramadasApi } from './api/mensagensProgramadas'
import { criarAcoesModelosApi } from './api/modelos'
import { criarAcoesMensagensAnterioresApi } from './api/mensagensAnteriores'
import { criarAvisosNaoLigadas, envioNaoLigado, textoNaoLigado } from './api/naoLigadas'
import { criarAssumirAntesDeEnviar } from './api/assumirAntesDeEnviar'
import { criarChavesDeMensagem } from './chavesDeMensagem'
import { proximoInstante } from './relogioDeLeitura'
import { guardarMensagemNaMemoria } from './cicloDeSincronizacao'

const FORA_DA_JANELA = 'fora_da_janela_24h'

const CANAL_FALHOU = 'CANAL_FALHOU'

// #1786: respostas da proteção contra envio repetido. A mensagem não ficou sem sair: já saiu ou está saindo.
const ENVIO_REPETIDO = {
  IDEMPOTENCY_PAYLOAD_MISMATCH: 'Esta mensagem já tinha saído. Confira na conversa antes de mandar de novo.',
  IDEMPOTENCY_IN_FLIGHT: 'Esta mensagem ainda está saindo. Confira na conversa em instantes.',
}

const motivoDaRecusa = (erro) => {
  // #1761: o detalhe do canal é o erro cru do provedor, em inglês; a frase sai do mapa do domínio.
  if (erro.codigo === FORA_DA_JANELA) return FRASE_DA_FALHA[TIPOS_DE_FALHA.FORA_DA_JANELA]
  if (ENVIO_REPETIDO[erro.codigo]) return ENVIO_REPETIDO[erro.codigo]
  if (erro.codigo === CANAL_FALHOU && erro.detalhe) return textoDaFalhaDeEnvio(erro.detalhe)
  return `Não enviada: ${erro.message}`
}

// #1396: falha do canal devolve a mensagem que o EasyStok gravou como falhou; o balão local troca
// para ela (id do servidor, que o Reenviar usa). Sem ela, o balão fica sem Reenviar.
const falhaDoEnvio = (id, mensagemId, erro) => ({
  tipo: acao.FALHAR_ENVIO_API,
  id,
  mensagemId,
  erro: motivoDaRecusa(erro),
  ...(erro.dados?.id ? { mensagem: mensagemDaApi(erro.dados, id) } : { semIdServidor: true }),
})

// Modo API (F01, F02, F03, F06, #1276, #1420, #1424): as ações que a caixa de entrada, o expediente, a
// configuração, o assistente, a sugestão do agente, os avisos da Ficha, a comanda (pedido e cobrança), o cadastro do
// cliente, o encerramento, a foto e a mensagem programada já ligam passam a valer no EasyStok.
// O despacho local vem antes, para a tela responder na hora; a próxima sincronização
// traz o estado do servidor. As ações ainda não ligadas (lista única em
// `api/naoLigadas.js`) não mexem na memória do navegador: só avisam na faixa.
export function comApi(acoes, { despachar, agoraRef, estadoRef, comItensForaRef = null, memoria = null }) {
  const avisar = (erro) => despachar({ tipo: acao.AVISO_API, mensagem: erro.message })
  // #2833: a resposta é a mensagem inteira; devolve a traduzida, ou null quando a API recusou. Ela entra também
  // na lista do laço, senão a volta seguinte desfaz a mudança na tela (`guardarMensagemNaMemoria`).
  const atualizarMensagem = (id, chamada) => chamada
    .then((m) => {
      const mensagem = mensagemDaApi(m, id)
      guardarMensagemNaMemoria(memoria, id, m)
      despachar({ tipo: acao.ATUALIZAR_MENSAGEM_API, id, mensagem })
      return mensagem
    })
    .catch((erro) => { avisar(erro); return null })
  // #1787: o reducer recusa o envio sem criar balão; sem esta guarda o texto saía pela API e a falha ficava muda.
  // A mesma regra do reducer (envioBloqueado); conversa que o estado não conhece segue para o EasyStok decidir.
  const envioRecusado = (id) => {
    const { conversas = [], catalogo } = estadoRef.current
    const conversa = conversas.find((c) => c.id === id)
    if (!conversa || !envioBloqueado(conversa, agoraRef.current, canalDaConversa(catalogo?.canais, conversa))) return false
    despachar({ tipo: acao.AVISO_API, mensagem: 'Cadastro bloqueado: a mensagem não saiu. A gerência desbloqueia na ficha.' })
    return true
  }
  const clienteApi = criarAcoesClienteApi({ despachar, estadoRef })
  const chaves = criarChavesDeMensagem()
  const confirmarResponsavel = (id, chamada) => chamada(id)
    .then((resumo) => {
      despachar({ tipo: acao.CONFIRMAR_RESPONSAVEL_API, id, confirmadaEm: proximoInstante(), situacao: situacaoConversaDaApi(resumo, lerSessao()?.usuario) })
      return true
    })
    // #3039: recusar a pergunta não é falha: sem aviso, a faixa fica limpa.
    .catch((erro) => { if (erro?.codigo !== CONFIRMACAO_RECUSADA) avisar(erro); return false })
  // #2185 (F12, E09): o botão Assumir, o campo e todo envio humano assumem pelo mesmo caminho.
  const assumirDaConversa = criarAssumirAntesDeEnviar({
    despachar, estadoRef, agoraRef, assumirNaApi: (id) => confirmarResponsavel(id, assumir),
  })

  const selecionar = (id, resumoEncontrado = null, { reter = false } = {}) => {
    if (resumoEncontrado?.id === id && !estadoRef.current.conversas.some(c => c.id === id)) {
      const encontrada = conversaDaApi(resumoEncontrado, null, lerSessao()?.usuario)
      despachar({ tipo: acao.SINCRONIZAR_CONVERSAS, conversas: [...estadoRef.current.conversas, encontrada], semMensagens: [id] })
    }
    despachar({ tipo: acao.SELECIONAR_CONVERSA, id, reter })
    marcarLida(id).catch(() => {})
    // Conversa com cliente e Ficha ainda não lida do EasyStok: o dossiê preenche (#1276).
    const c = estadoRef.current.conversas.find((x) => x.id === id)
    if (precisaLerFicha(c)) clienteApi.carregarClienteDaConversa(id)
  }
  return {
    ...acoes,
    listarAtendentes,
    ...criarAvisosNaoLigadas(despachar),
    ...criarAcoesEncerramentoEMidiaApi({ despachar, agoraRef, estadoRef, falhaDoEnvio, envioRecusado, chaves, assumirParaEnviar: assumirDaConversa.paraEnviar }),
    // #1474: sem `fixo`, fecha só o aviso de ação; o persistente (configuração) só com `fixo: true`.
    fecharAvisoApi: ({ fixo = false } = {}) => despachar({ tipo: acao.FECHAR_AVISO_API, fixo }),
    ...criarAcoesExpedienteApi({ despachar, estadoRef }),
    ...criarAcoesCaixaApi(),
    ...criarAcoesLembretesApi({ despachar }),
    ...criarAcoesConfiguracaoApi(),
    ...criarAcoesAssistenteApi(),
    ...criarAcoesAgenteApi({ despachar, estadoRef }),
    ...criarAcoesConsentimentosApi(),
    ...criarAcoesOcorrenciasApi(),
    ...criarAcoesComandaApi(acoes, { despachar, estadoRef, antesDeEnviar: assumirDaConversa.antesDeEnviar }),
    ...clienteApi,
    // #1441: respostas prontas, automáticas e tags do cliente.
    ...criarAcoesRespostasApi({ despachar, estadoRef }),
    ...criarAcoesTagsApi({ despachar, estadoRef }),
    // #1241: lote de papel no EasyStok.
    ...criarAcoesLoteApi({ despachar, estadoRef }),
    // #1241: cardápio do dia (disponibilidade e saldo) no EasyStok.
    ...criarAcoesCardapioApi({ despachar, estadoRef, comItensForaRef }),
    ...criarAcoesMensagensProgramadasApi({ estadoRef }),
    ...criarAcoesModelosApi({ despachar, antesDeEnviar: assumirDaConversa.antesDeEnviar }),
    // #2005 (console-09): "Ver mensagens anteriores" no topo do fio.
    ...criarAcoesMensagensAnterioresApi({ despachar, estadoRef }),
    enviar: (id, texto, opcoes = {}) => {
      // #1287: texto vazio a API recusa (400); modelo e automática ainda não têm endpoint.
      if (!texto?.trim()) return false
      if (opcoes.modelo) {
        despachar({ tipo: acao.AVISO_API, mensagem: 'Escolha o modelo e preencha os parâmetros em Modelos aprovados.' })
        return false
      }
      const naoLigado = envioNaoLigado(opcoes)
      if (naoLigado) {
        despachar({ tipo: acao.AVISO_API, mensagem: textoNaoLigado(naoLigado) })
        return false
      }
      // #1474: defesa em profundidade do composer. Variável sem valor não sai literal ao cliente.
      const variavelSobrando = avisoDeVariaveisNaoResolvidas(texto)
      if (variavelSobrando) {
        despachar({ tipo: acao.AVISO_API, mensagem: variavelSobrando })
        return false
      }
      if (envioRecusado(id)) return false
      // #2185 (F12): cardápio, Assistente e campo assumem antes de falar; sem o que assumir, sai na hora.
      return assumirDaConversa.antesDeEnviar(id, () => {
        let mensagemId = proximoId('msg')
        let chaveEnvio
        return chaves.enviar(id, { texto }, (chave) => {
          chaveEnvio = chave
          mensagemId = estadoRef.current?.conversas.find(c => c.id === id)?.mensagens?.find(m => m.dir === 'out' && m.chaveEnvio === chave)?.id ?? mensagemId
          despachar({ tipo: acao.ENVIAR_MENSAGEM, id, texto, mensagemId, chaveEnvio, agora: agoraRef.current })
          return enviarTexto(id, texto, { chave })
        })
          .then((m) => {
            despachar({ tipo: acao.CONFIRMAR_ENVIO_API, id, mensagemId, chaveEnvio, mensagem: mensagemDaApi(m) })
            return true
          })
          .catch((erro) => {
            despachar(falhaDoEnvio(id, mensagemId, erro))
            return false
          })
      })
    },
    // S57: só no modo API (a massa local não tem envio de verdade). A resposta substitui o balão.
    reenviar: (id, mensagemId) =>
      reenviarMensagem(id, mensagemId)
        .then((m) => {
          const mensagem = mensagemDaApi(m, id)
          despachar({ tipo: acao.CONFIRMAR_ENVIO_API, id, mensagemId, mensagem })
          return mensagem
        })
        // #1396: o erro do reenvio fica no próprio balão, que segue com o id do servidor.
        .catch((erro) => {
          despachar({ tipo: acao.FALHAR_ENVIO_API, id, mensagemId, erro: motivoDaRecusa(erro) })
          return null
        }),
    // #2833: reação (emoji nulo retira) e apagar para todos, só no modo API. A mensagem que a API devolve troca a
    // da conversa; a recusa (prazo, canal sem a ação) vira aviso, e a bolha fica como estava.
    reagir: (id, mensagemId, emoji) => atualizarMensagem(id, reagirMensagem(id, mensagemId, emoji)),
    apagar: (id, mensagemId) => atualizarMensagem(id, apagarMensagem(id, mensagemId)),
    // #1353: a tela do link no console não tem dado no modo API; o link é o da loja.
    obterLinkCardapio: (id, opcoes) => gerarLinkCardapio(id, opcoes)
      .then((link) => ({ url: link.url, numeroComanda: link.numeroComanda, reaproveitado: link.reaproveitado, daLoja: true }))
      .catch((erro) => {
        avisar(erro)
        return null
      }),
    // #3509: só no modo API. O erro sobe para o modal, que mostra o motivo com "Tentar de novo".
    consultarLinkCardapio,
    // #2871: só no modo API; sem a ação (demonstração) o "Novo pedido" do cliente não aparece.
    abrirConversaDoCliente,
    // #2921: a janela "Novo pedido" prepara a conversa SEM selecioná-la (nada de hash nem anúncio): entra no estado
    // para guardar a montagem, fica fora da fila e a volta de 5 s a retém enquanto a janela estiver aberta.
    abrirJanelaDoPedido: (resumo, { clienteId, nome, daMontagem = false } = {}) => {
      let conversa = estadoRef.current.conversas.find((c) => c.id === resumo.id)
      if (!conversa) {
        conversa = conversaDaApi(resumo, null, lerSessao()?.usuario)
        despachar({ tipo: acao.SINCRONIZAR_CONVERSAS, conversas: [...estadoRef.current.conversas, conversa], semMensagens: [resumo.id] })
      } else if (resumo.vinculoRevisao > (conversa.vinculoRevisao ?? 0)) {
        // #3537 F16: o vínculo que acabou de vir vale já; com o antigo, a comanda de antes pareceria desta pessoa.
        const vinculo = { clienteId: resumo.clienteId, clienteNome: resumo.contatoNome, vinculoRevisao: resumo.vinculoRevisao, temPedido: resumo.temPedido }
        conversa = aplicarVinculoConfirmado(conversa, vinculo)
        despachar({ tipo: acao.VINCULO_CLIENTE_DA_API, id: resumo.id, vinculo })
      }
      despachar({ tipo: acao.ABRIR_JANELA_DO_PEDIDO, janela: { conversaId: resumo.id, clienteId: clienteId ?? resumo.clienteId ?? null, nome: nome ?? resumo.nome ?? '', ...(daMontagem ? { daMontagem: true } : {}) } })
      // #3076: sem seleção ninguém lia o dossiê; a janela ficava sem o endereço Padrão e sem o celular do cadastro.
      // #3537: com a revisão desta conversa, e depois da leitura em voo, que pode ser do vínculo antigo.
      if (precisaLerFicha(conversa)) clienteApi.relerClienteDaConversa(resumo.id, conversa.vinculoRevisao ?? 0)
    },
    // #3537: "Novo pedido" sem cliente: a janela abre na tela cheia com o combo; sem conversa até o cliente ser escolhido.
    abrirJanelaSemCliente: () => despachar({ tipo: acao.ABRIR_JANELA_DO_PEDIDO, janela: { conversaId: null, clienteId: null, nome: '' } }),
    fecharJanelaDoPedido: () => despachar({ tipo: acao.FECHAR_JANELA_DO_PEDIDO }),
    // S59: painel "Não entregues", direto da API (não passa pelo reducer).
    listarNaoEntregues: () => listarNaoEntregues().then((linhas) => (linhas ?? []).map(naoEntregueDaApi)),
    selecionar,
    // #2921: "Iniciar" e "Chamar no WhatsApp": a conversa nova some da fila até a cliente responder; busca-a pelo id e
    // a retém enquanto selecionada. Sem achá-la, cai no caminho antigo (espera a sincronização).
    selecionarIniciada: async (id) => {
      const antes = estadoRef.current.selecionadaId
      const resumo = await buscarConversaPorId(id).catch(() => null)
      // Vigência: se a usuária escolheu outra conversa durante a espera, o GET tardio não rouba a seleção.
      const agora = estadoRef.current.selecionadaId
      if (agora != null && agora !== antes && agora !== id) return undefined
      return selecionar(id, resumo, { reter: true })
    },
    assumirAtendimento: assumirDaConversa.assumir,
    devolverAutomatico: (id) => confirmarResponsavel(id, liberarAutomatico),
    // #1239: "Passar para…" do cabeçalho da conversa. A resposta é a situação nova (outro dono);
    // a recusa (destino que não atende, conversa mudou) volta como `{ erro }` para o modal.
    transferirConversa: (id, paraUsuarioId) => transferir(id, paraUsuarioId)
      .then((resumo) => {
        despachar({ tipo: acao.CONFIRMAR_RESPONSAVEL_API, id, confirmadaEm: proximoInstante(), situacao: situacaoConversaDaApi(resumo, lerSessao()?.usuario) })
        return { ok: true }
      }, (erro) => ({ erro: erro.message })),
    encerrarAtendimento: (id) => {
      despachar({ tipo: acao.ENCERRAR_ATENDIMENTO, id, confirmadaEm: proximoInstante() })
      encerrar(id).catch(avisar)
    },
    // A confirmação vem do servidor. Falha ou resposta perdida mantém a tela até a próxima leitura.
    reabrir: (id) => reabrir(id)
      .then((resumo) => despachar({
        tipo: acao.CONFIRMAR_REABERTURA_API, id, confirmadaEm: proximoInstante(),
        situacao: situacaoConversaDaApi(resumo, lerSessao()?.usuario),
      }))
      .catch(avisar),
  }
}
