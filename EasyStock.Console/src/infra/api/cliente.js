import { API_BASE } from '../fonteDados'
import { atualizarTokens, empresaDoToken, gravarSessao, gravarSessaoNativa, identidadeDaSessao, lerSessao, limparSessao } from './sessao'
import { obterSessaoNativa, temSessaoNativa } from '../sessaoNativa'
import { combinarSinais } from './sinais'
import { MENSAGEM_ESCRITA_SEM_RESPOSTA, MENSAGEM_LEITURA_SEM_RESPOSTA, prazoDaChamada } from './prazo'
import { camposDoErro } from './errosDeCampo.js'
import { FRASE_GENERICA, FRASE_GENERICA_DE_ESCRITA, FRASE_NAO_ENCONTRADO } from '../../dominio/falha.js'

// Erro de chamada à API com o que a tela precisa para falar com a dona:
// status HTTP, código da API (`error.code` ou `erro`), mensagem legível e o detalhe
// (`error.detail`), que no CANAL_FALHOU traz o motivo devolvido pelo canal (#1339).
// `dados` (`error.details`): no CANAL_FALHOU, a mensagem que o EasyStok gravou como falhou (#1396).
export class ErroApi extends Error {
  constructor(status, codigo, mensagem, detalhe = null, dados = null) {
    super(mensagem)
    this.status = status
    this.codigo = codigo
    this.detalhe = detalhe
    this.dados = dados
  }
}

// Quem escuta este evento (a sessão da aplicação) volta para o login.
export const EVENTO_SESSAO_EXPIRADA = 'easystok:sessao-expirada'
let renovacao = null

function expirar(sessao) {
  // Uma resposta atrasada de outra conta/renovação não encerra a sessão atual.
  if (lerSessao()?.token !== sessao?.token) return
  limparSessao()
  window.dispatchEvent(new Event(EVENTO_SESSAO_EXPIRADA))
}

export async function garantirSessao({ forcar = false } = {}) {
  const sessao = lerSessao()
  if (temSessaoNativa()) {
    if (sessao?.nativa && sessao.expiraEm > Date.now()) return sessao
    return gravarSessaoNativa(await obterSessaoNativa())
  }
  if (!sessao?.persistente || (!forcar && sessao.expiraEm > Date.now())) return sessao
  if (!renovacao) {
    const renovar = async () => {
      const atual = lerSessao()
      if (!atual?.persistente || (!forcar && atual.expiraEm > Date.now())) return atual
      let dados
      try {
        dados = await chamarApi('/api/auth/refresh', {
          metodo: 'POST', corpo: { refreshToken: atual.refreshToken }, autenticado: false,
          sinal: AbortSignal.timeout(15000),
        })
      } catch (erro) {
        if (erro.status === 401 || erro.status === 403) expirar(atual)
        // Offline/5xx não apaga a chave: a próxima consulta pode renovar.
        throw erro
      }
      if (lerSessao()?.refreshToken !== atual.refreshToken) {
        // Sair durante o refresh também revoga a chave que chegou atrasada.
        await chamarApi('/api/auth/logout', { metodo: 'POST', corpo: { refreshToken: dados?.refreshToken }, autenticado: false, sinal: AbortSignal.timeout(15000) }).catch(() => {})
        throw new ErroApi(401, 'SESSAO_ALTERADA', 'A sessão foi encerrada ou trocada.')
      }
      if (!dados?.accessToken || !dados.refreshToken || empresaDoToken(dados.accessToken) !== atual.empresa.id) {
        expirar(atual)
        throw new ErroApi(401, 'EMPRESA_ALTERADA', 'Seu acesso mudou. Entre de novo.')
      }
      return gravarSessao(atualizarTokens(atual, dados))
    }
    // Uma renovação por vez, inclusive com várias abas do tablet abertas.
    renovacao = globalThis.navigator?.locks
      ? navigator.locks.request('easystok.renovar-sessao', renovar)
      : renovar()
    renovacao = renovacao.finally(() => { renovacao = null })
  }
  return renovacao
}

const MENSAGEM_POR_STATUS = {
  401: 'Sessão expirada. Entre de novo.',
  403: 'Seu usuário não tem permissão para isso.',
  404: FRASE_NAO_ENCONTRADO,
  502: 'O canal não respondeu. Tente de novo.',
}

// #1474: títulos genéricos do GlobalExceptionHandler da API. Com eles o motivo útil está no
// `detail` ("Requisição inválida" sozinho não diz à dona o que fazer).
const MENSAGENS_GENERICAS = new Set([
  'Requisição inválida', 'Violação de regra de negócio', 'Argumento invalido', 'Operacao invalida',
  'Formato invalido', 'Quantidade inválida', 'Registro duplicado', 'Conflito de concorrência',
  'Acesso negado', FRASE_NAO_ENCONTRADO, 'Limite do plano atingido',
])
const RECURSO_NAO_ENCONTRADO = /^Recurso n[aã]o encontrado\.?$/

// #4124: o que a API escreve para quem programa, dito para quem está na loja.
const MENSAGEM_POR_CODIGO = {
  IDEMPOTENCY_IN_FLIGHT: 'O envio anterior ainda não terminou. Espere um pouco e tente de novo.',
  IDEMPOTENCY_PAYLOAD_MISMATCH: 'O envio anterior já foi salvo com outros dados. Feche e confira antes de criar outro.',
}
// Página de erro do servidor da frente (Caddy, nginx) no lugar do corpo da API: ela nem respondeu.
const FORA_DO_AR = new Set([502, 503, 504])

function mensagemDoErro(json, status, metodo) {
  const leitura = metodo === 'GET'
  if (json?.error?.code === 'INTERNAL_ERROR') return leitura ? FRASE_GENERICA : FRASE_GENERICA_DE_ESCRITA
  if (!json && FORA_DO_AR.has(status)) return leitura ? 'O EasyStok não respondeu.' : MENSAGEM_ESCRITA_SEM_RESPOSTA
  const daApi = MENSAGEM_POR_CODIGO[json?.error?.code] ?? json?.error?.message
  const mensagem = RECURSO_NAO_ENCONTRADO.test(daApi) ? FRASE_NAO_ENCONTRADO : daApi
  const detalhe = json?.error?.detail
  if (typeof detalhe === 'string' && detalhe.trim() && (!mensagem || MENSAGENS_GENERICAS.has(mensagem))) return detalhe
  // #1989: `Problem(motivo, 409)` do controller chega como ProblemDetails, com a frase em `detail`
  // ("O pedido mudou desde a solicitação. Gere um novo link…"). Ela diz o próximo passo.
  const problema = !mensagem && typeof json?.detail === 'string' && json.detail.trim() ? json.detail : null
  return mensagem ?? problema ?? MENSAGEM_POR_STATUS[status] ?? (json?.title ? 'Confira os campos.' : FRASE_GENERICA)
}

const comoJson = (texto) => {
  if (!texto) return null
  try { return JSON.parse(texto) } catch { return null }
}

// Envelope da EasyStock.Api: sucesso em `{ data, meta }`; erro em `{ error: { code, message } }`,
// exceto o 409 da janela de 24 h (`{ erro, sugestao }`) e os 401/403 de corpo vazio.
// `formulario` (FormData) vai como multipart: o navegador escreve o Content-Type com o boundary.
// `texto`: página pronta fora do envelope (canhoto HTML da S20); devolve o corpo cru.
// `arquivo`: binário fora do envelope (mídia da conversa, #1287); devolve o Blob.
// `chave` (#1491): Idempotency-Key das rotas que criam algo caro de duplicar (produção, pedido).
// `aoRepetir` (#4136): chamado quando a API devolve a resposta guardada da `chave`; nada foi gravado agora.
// #1565: leitura sem prazo ficava pendurada em rede ruim; a polling de 5 s parava calada e as de intervalo
// fixo empilhavam requisição. Arquivo (mídia, PDF) pode demorar e fica sem prazo.
// #2379: a escrita também tem prazo (`prazo.js`) e a mensagem pede para conferir antes de repetir.
// O prazo estourado tem código próprio: a internet pode estar lá, então não é a queda que liga o papel.
const semResposta = (metodo) => new ErroApi(0, 'SEM_RESPOSTA',
  metodo === 'GET' ? MENSAGEM_LEITURA_SEM_RESPOSTA : MENSAGEM_ESCRITA_SEM_RESPOSTA)

// #2598: leitura que depende da loja online. Sem vitrine ativa a API responde 200 com o vazio e meta.lojaDisponivel=false;
// aqui vira o erro VITRINE_DESLIGADA da escrita, que as telas já mostram como "a loja online ainda não está ligada".
export async function lerDaLoja(caminho, opcoes = {}) {
  const json = await chamarApi(caminho, { ...opcoes, envelope: true })
  if (json?.meta?.lojaDisponivel === false) throw new ErroApi(200, 'VITRINE_DESLIGADA', 'A empresa não tem vitrine ativa.')
  return json?.data ?? null
}

export async function chamarApi(caminho, {
  metodo = 'GET', corpo, formulario, autenticado = true, texto = false, arquivo = false, chave = null, sinal, envelope = false, prazoComCancelamento = false, identidadeEsperada = null, keepalive = false, repetida = false, prazoMs = null, aoRepetir = null,
} = {}) {
  const sessao = autenticado ? await garantirSessao() : null
  // Uma operação em etapas pertence à conta que a iniciou, mesmo durante a renovação do token.
  if (identidadeEsperada !== null && (identidadeDaSessao(sessao) !== identidadeEsperada || identidadeDaSessao(lerSessao()) !== identidadeEsperada)) {
    throw new ErroApi(401, 'SESSAO_ALTERADA', 'A sessão foi encerrada ou trocada.')
  }
  // Conta a partir daqui: a renovação da sessão não gasta o prazo da leitura.
  const ms = prazoDaChamada({ metodo, arquivo, keepalive, formulario, sinal, prazoComCancelamento, prazoMs })
  const prazo = ms ? AbortSignal.timeout(ms) : null
  const cabecalhos = { Accept: arquivo ? '*/*' : 'application/json' }
  if (corpo !== undefined) cabecalhos['Content-Type'] = 'application/json'
  if (chave) cabecalhos['Idempotency-Key'] = chave
  if (autenticado) {
    if (sessao) cabecalhos.Authorization = `Bearer ${sessao.token}`
  }
  let resposta
  try {
    resposta = await fetch(API_BASE + caminho, {
      method: metodo,
      headers: cabecalhos,
      body: formulario ?? (corpo === undefined ? undefined : JSON.stringify(corpo)),
      signal: sinal && prazo ? combinarSinais([sinal, prazo]) : sinal ?? prazo ?? undefined,
      // Escrita pequena que precisa sobreviver à aba fechando (#2005, estoque-10).
      keepalive: keepalive || undefined,
    })
  } catch {
    if (prazo?.aborted && !sinal?.aborted) throw semResposta(metodo)
    throw new ErroApi(0, 'SEM_CONEXAO', 'Sem conexão com o EasyStok.')
  }
  if (resposta.ok && arquivo) return resposta.blob()
  let bruto
  try {
    bruto = await resposta.text()
  } catch {
    // Cortou no meio do corpo: mesmo erro de quando a resposta nem chegou.
    if (prazo?.aborted && !sinal?.aborted) throw semResposta(metodo)
    throw new ErroApi(0, 'SEM_CONEXAO', 'Sem conexão com o EasyStok.')
  }
  if (resposta.ok && texto) return bruto
  const json = comoJson(bruto)
  if (resposta.ok) {
    if (aoRepetir && resposta.headers.get('X-Idempotent-Replay') === 'true') aoRepetir()
    return envelope ? json : json?.data ?? null
  }

  if (resposta.status === 401 && autenticado && metodo === 'GET' && !repetida && sessao?.persistente && !temSessaoNativa()) {
    // Leitura rejeitada com refresh válido (relógio atrasado, token revogado cedo): renova uma vez e repete
    // a leitura uma vez. Escrita nunca repete: pode já ter tido efeito.
    let renovada = null
    try { renovada = lerSessao()?.token !== sessao.token ? lerSessao() : await garantirSessao({ forcar: true }) } catch { /* cai no 401 abaixo */ }
    if (renovada?.token && renovada.token !== sessao.token) {
      return chamarApi(caminho, { metodo, corpo, formulario, autenticado, texto, arquivo, chave, sinal, envelope, prazoComCancelamento, identidadeEsperada, keepalive, repetida: true, prazoMs })
    }
  }
  if (resposta.status === 401 && autenticado) {
    if (sessao?.nativa && temSessaoNativa() && lerSessao()?.token === sessao.token) {
      try {
        const revalidada = await obterSessaoNativa({ tokenRejeitado: sessao.token })
        if (lerSessao()?.token === sessao.token) {
          if (revalidada?.autenticado) {
            gravarSessaoNativa(revalidada)
            // O comando original pode ter efeitos. A operadora decide a retentativa.
            throw new ErroApi(401, 'CONTA_REVALIDADA', 'Sua conta foi reconectada. Tente essa ação novamente.')
          }
          expirar(sessao)
        }
      } catch (erro) {
        if (erro.codigo === 'CONTA_REVALIDADA') throw erro
        expirar(sessao)
      }
    } else expirar(sessao)
  }
  const codigo = json?.error?.code ?? json?.erro ?? `HTTP_${resposta.status}`
  const mensagem = mensagemDoErro(json, resposta.status, metodo)
  const erro = new ErroApi(resposta.status, codigo, mensagem, json?.error?.detail ?? null, json?.error?.details ?? null)
  // #2457 (B5): o formulário mostra cada erro de validação embaixo do próprio campo.
  erro.campos = camposDoErro(json)
  throw erro
}
