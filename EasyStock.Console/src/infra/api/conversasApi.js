import { chamarApi } from './cliente'
import { nomeDoArquivoDeAudio } from '../../dominio/audio'
import { MENSAGENS_POR_LEITURA } from './traducaoConversas'

// Inbox do console (S07): `api/atendimento/conversas`. Devolve o formato da API;
// a tradução para o formato do console mora em traducaoConversas.js.
const BASE = '/api/atendimento/conversas'

// A API pagina por `pagina` e corta `limite` em 100 (ListarConversasAtendimentoUseCase).
const POR_PAGINA = 100
const PAGINAS_NO_MAXIMO = 10

export const listarConversas = ({ limite = POR_PAGINA, pagina = 1 } = {}) =>
  chamarApi(`${BASE}?limite=${limite}&pagina=${pagina}`)

// #2921: a conversa que a equipe iniciou fica fora da fila até a cliente responder, mas a busca aceita o id dela.
export const buscarConversaPorId = (id) =>
  chamarApi(`${BASE}?q=${encodeURIComponent(id)}&limite=5`).then((itens) => (itens ?? []).find((c) => c.id === id) ?? null)

export const listarAtendentes = () => chamarApi('/api/atendimento/atendentes')

// Leitura da polling. Inbox inteira (F07, item 7): segue as páginas até uma vir incompleta;
// conversa que subiu de página entre uma chamada e outra aparece uma vez só.
// #1576: sem `completa`, para na página 1, que traz quem recebeu mensagem por último, ou segue até
// achar as conversas de `ate` (ids). `completa` na resposta diz se o que veio é a inbox inteira.
export async function listarInbox({ completa = false, ate = [] } = {}) {
  const vistas = new Map()
  for (let pagina = 1; pagina <= PAGINAS_NO_MAXIMO; pagina += 1) {
    const itens = (await listarConversas({ pagina })) ?? []
    for (const item of itens) if (!vistas.has(item.id)) vistas.set(item.id, item)
    if (itens.length < POR_PAGINA) return { itens: [...vistas.values()], completa: true }
    if (!completa && ate.every((id) => vistas.has(id))) break
  }
  // #1787: parou antes de uma página incompleta (teto ou `ate` achado): não é a inbox inteira, e quem
  // funde com `completa` apagaria as conversas que ficaram de fora, inclusive a aberta.
  return { itens: [...vistas.values()], completa: false }
}

// #2005 (console-09): a leitura traz as mais recentes; `antesDe` (instante) segue para trás, uma página por vez.
export const listarMensagens = (id, { limite = MENSAGENS_POR_LEITURA, antesDe = null, sinal, prazoComCancelamento } = {}) =>
  chamarApi(`${BASE}/${id}/mensagens?limite=${limite}${antesDe ? `&antesDe=${encodeURIComponent(antesDe)}` : ''}`, { sinal, prazoComCancelamento })

// Arquivo da mensagem (foto, áudio, documento) do storage privado, autenticado (#1287).
export const baixarMidia = (conversaId, mensagemId) =>
  chamarApi(`${BASE}/${conversaId}/mensagens/${mensagemId}/midia`, { arquivo: true })

// ATD-1 (#2305, #2440): assumir, transferir ou responder (texto, foto, áudio, cardápio, modelo) em conversa de outra
// atendente pede confirmação. A API responde 409 CONVERSA_DE_OUTRA; a dona confirma e a mesma ação repete
// com `confirmar`, com a mesma `chave` de idempotência.
// #3037: quem pergunta é um modal da tela, registrado aqui por `definirPerguntaDeOutra` (a infra não importa UI).
// Sem anfitrião registrado, o erro segue adiante e a mensagem da API aparece como em qualquer falha.
const perguntadores = []
export const definirPerguntaDeOutra = (pergunta) => {
  perguntadores.push(pergunta)
  return () => { const i = perguntadores.lastIndexOf(pergunta); if (i >= 0) perguntadores.splice(i, 1) }
}

export const CONFIRMACAO_RECUSADA = 'CONFIRMACAO_RECUSADA'

export const comConfirmacaoDeOutra = async (chamada) => {
  try {
    return await chamada(false)
  } catch (erro) {
    const perguntar = perguntadores.at(-1)
    if (erro?.codigo !== 'CONVERSA_DE_OUTRA' || !perguntar) throw erro
    if (!(await perguntar(erro.message))) {
      // #3039: recusou a pergunta; o aviso diz o estado verdadeiro, não pede uma confirmação que já foi negada.
      const recusa = new Error('A conversa continua com a outra atendente.', { cause: erro })
      recusa.codigo = CONFIRMACAO_RECUSADA
      recusa.status = erro.status
      throw recusa
    }
    return chamada(true)
  }
}

// #1786: `chave` (Idempotency-Key) é a do balão. Repetir o mesmo envio depois de uma resposta perdida devolve a
// mensagem já gravada em vez de mandar outra ao cliente.
export const enviarTexto = (id, texto, { chave = null } = {}) =>
  comConfirmacaoDeOutra((confirmar) =>
    chamarApi(`${BASE}/${id}/mensagens`, { metodo: 'POST', corpo: confirmar ? { texto, confirmar } : { texto }, chave }))

// Reenvio de texto que falhou (S57): devolve a mensagem atualizada (enviada, ou com o novo erro).
export const reenviarMensagem = (conversaId, mensagemId) =>
  chamarApi(`${BASE}/${conversaId}/mensagens/${mensagemId}/reenviar`, { metodo: 'POST' })

// #2833: reação da loja (emoji nulo retira) e apagar para todos. As duas devolvem a mensagem atualizada.
export const reagirMensagem = (conversaId, mensagemId, emoji) =>
  chamarApi(`${BASE}/${conversaId}/mensagens/${mensagemId}/reacao`, { metodo: 'POST', corpo: { emoji } })

export const apagarMensagem = (conversaId, mensagemId) =>
  chamarApi(`${BASE}/${conversaId}/mensagens/${mensagemId}`, { metodo: 'DELETE' })

// Mensagens que não chegaram ao cliente, de todas as conversas (S59).
export const listarNaoEntregues = ({ limite = 50 } = {}) => chamarApi(`${BASE}/nao-entregues?limite=${limite}`)

export const assumir = (id) => comConfirmacaoDeOutra((confirmar) =>
  chamarApi(`${BASE}/${id}/assumir${confirmar ? '?confirmar=true' : ''}`, { metodo: 'POST' }))
// #1239 (S41): passa a conversa para outro atendente da empresa.
export const transferir = (id, paraUsuarioId) => comConfirmacaoDeOutra((confirmar) =>
  chamarApi(`${BASE}/${id}/transferir`, { metodo: 'POST', corpo: confirmar ? { paraUsuarioId, confirmar } : { paraUsuarioId } }))
export const encerrar = (id) => chamarApi(`${BASE}/${id}/encerrar`, { metodo: 'POST' })
export const reabrir = (id) => chamarApi(`${BASE}/${id}/reabrir`, { metodo: 'POST' })
export const marcarLida = (id) => chamarApi(`${BASE}/${id}/marcar-lida`, { metodo: 'POST' })
// #3900: rascunho que a assistente deixou na conversa. `texto` nulo = nada a mostrar; o DELETE devolve 204.
export const lerRascunhoDaAssistente = (id) => chamarApi(`${BASE}/${id}/rascunho-assistente`)
// `em` (a string do GET, sem converter) diz qual rascunho apagar: se já há outro no servidor, ele fica.
export const descartarRascunhoDaAssistente = (id, em) =>
  chamarApi(`${BASE}/${id}/rascunho-assistente${em ? `?em=${encodeURIComponent(em)}` : ''}`, { metodo: 'DELETE' })
// #2871: "Novo pedido" do cliente que pediu pelo WhatsApp pessoal da dona. Abre (ou reaproveita) a conversa do WhatsApp
// da loja com ele, sem mandar mensagem, e devolve a linha da inbox para o Balcão mostrar antes da próxima leitura.
// #2930: `celular` só vale para cliente sem telefone no cadastro; a API grava antes de abrir a conversa.
export const abrirConversaDoCliente = (clienteId, celular) =>
  chamarApi(`${BASE}/do-cliente`, { metodo: 'POST', corpo: celular ? { clienteId, celular } : { clienteId } })

// Link do cardápio da loja ligado à conversa (#1353, S48).
// #3509: sem `novo`, o servidor devolve o link já enviado que ainda serve; `novo` vence o anterior.
export const gerarLinkCardapio = (id, { novo = false } = {}) =>
  chamarApi(`${BASE}/${id}/link-cardapio${novo ? '?novo=true' : ''}`, { metodo: 'POST' })
// #3509: só lê o link vigente (endereço apenas se já saiu em mensagem), para reenviar o mesmo.
export const consultarLinkCardapio = (id, sinal) => chamarApi(`${BASE}/${id}/link-cardapio`, { sinal, prazoComCancelamento: true })

// Cliente da conversa (#1276): cadastra ou atualiza (`{ nome, telefone, endereco }`) e o dossiê (S25)
// que a Ficha relê depois. Conversa sem cliente devolve o dossiê mínimo.
export const cadastrarClienteDaConversa = (id, corpo) => chamarApi(`${BASE}/${id}/cliente`, { metodo: 'POST', corpo })
export const obterDossie = (id) => chamarApi(`${BASE}/${id}/dossie`)
// #1839: uma ou duas frases sobre o cliente, pela IA; texto nulo com a IA desligada.
export const obterResumoDoCliente = (id, sinal) => chamarApi(`${BASE}/${id}/resumo-cliente`, { sinal, prazoComCancelamento: true })
// #1436: nota interna no cadastro do cliente (o cliente nunca vê).
export const adicionarNotaCliente = (clienteId, texto, chave) =>
  chamarApi(`/api/clientes/${clienteId}/notas`, { metodo: 'POST', corpo: { texto }, chave })

// #4070: nota de quem ainda não tem cadastro.
export const adicionarNotaConversa = (conversaId, texto, chave) =>
  chamarApi(`/api/atendimento/conversas/${conversaId}/notas`, { metodo: 'POST', corpo: { texto }, chave })
// #1474 (R2): bloqueio do cadastro em todos os canais (policy Gerente na API).
export const bloquearClienteApi = (clienteId, motivo) =>
  chamarApi(`/api/clientes/${clienteId}/bloquear`, { metodo: 'POST', corpo: { motivo } })
export const desbloquearClienteApi = (clienteId) =>
  chamarApi(`/api/clientes/${clienteId}/desbloquear`, { metodo: 'POST' })

// Foto da dona (S02): multipart com `file` e `legenda`. A imagem chega como data URL
// (o Composer já leu o arquivo para a prévia) e volta a ser binário aqui.
function arquivoDoDataUrl(dataUrl, nomeArquivo) {
  const [cabecalho, base64 = ''] = dataUrl.split(',')
  const tipo = /data:([^;]+)/.exec(cabecalho)?.[1] ?? 'application/octet-stream'
  const binario = atob(base64)
  const bytes = new Uint8Array(binario.length)
  for (let i = 0; i < binario.length; i += 1) bytes[i] = binario.charCodeAt(i)
  return { blob: new Blob([bytes], { type: tipo }), nome: nomeArquivo || 'foto' }
}

export async function enviarImagem(id, { dataUrl, nomeArquivo, legenda }, { chave = null } = {}) {
  // Só arquivo lido no navegador. Foto por endereço (cardápio) vai pelo id: enviarImagemCardapio.
  if (!dataUrl?.startsWith('data:')) throw new Error('Foto sem arquivo: anexe do computador.')
  const { blob, nome } = arquivoDoDataUrl(dataUrl, nomeArquivo)
  const formulario = new FormData()
  formulario.append('file', blob, nome)
  if (legenda?.trim()) formulario.append('legenda', legenda.trim())
  return comConfirmacaoDeOutra((confirmar) =>
    chamarApi(`${BASE}/${id}/mensagens/imagem${confirmar ? '?confirmar=true' : ''}`, { metodo: 'POST', formulario, chave }))
}

// Áudio gravado no console (#1444). Vai como veio do navegador; o EasyStok converte o WebM do
// Chrome em Ogg/Opus, que é o que a Meta aceita como nota de voz.
export async function enviarAudio(id, { dataUrl }, { chave = null } = {}) {
  if (!dataUrl?.startsWith('data:')) throw new Error('Áudio sem gravação: grave de novo.')
  const { blob } = arquivoDoDataUrl(dataUrl)
  const formulario = new FormData()
  formulario.append('file', blob, nomeDoArquivoDeAudio(blob.type))
  return comConfirmacaoDeOutra((confirmar) =>
    chamarApi(`${BASE}/${id}/mensagens/audio${confirmar ? '?confirmar=true' : ''}`, { metodo: 'POST', formulario, chave }))
}

// Foto da galeria do cardápio (#1437): o EasyStok lê a foto do storage pelo id do item e o índice;
// o navegador não baixa a URL (cross-origin, host gravado pode estar fora do ar).
export const enviarImagemCardapio = (id, { cardapioItemId, indice, legenda }, { chave = null } = {}) =>
  comConfirmacaoDeOutra((confirmar) => chamarApi(`${BASE}/${id}/mensagens/imagem-cardapio`, {
    metodo: 'POST', corpo: { cardapioItemId, indice, legenda: legenda?.trim() || null, ...(confirmar && { confirmar }) }, chave,
  }))

// #4070: texto sugerido pela Claude para a conversa. 204 = nada a sugerir; 503 = IA desligada.
export const sugerirResposta = (conversaId, para) =>
  chamarApi('/api/atendimento/ia/resposta', { metodo: 'POST', corpo: { conversaId, para } })
