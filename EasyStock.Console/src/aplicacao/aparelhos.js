import { gerarCodigoDePareamento, listarAparelhos, listarLojas } from '../infra/api/aparelhosApi'
import { lerSessao } from '../infra/api/sessao'

// #2081 (A6): o APK piloto diz "Solicite o código de pareamento à equipe". Aqui a dona ou a gerente
// gera o código, que vale 10 minutos. O código fica só na memória do modal: não vai para URL, log
// nem armazenamento. Separado do componente para a prova rodar sem React.

// As lojas onde o aparelho pode ficar. A lista de lojas é de Configurações (a dona lê); para quem
// não tem o módulo, servem as lojas dos aparelhos já pareados. Sem nenhuma das duas, não há como
// saber a loja e o erro diz isso.
export async function lojasParaParear() {
  const empresaId = lerSessao()?.empresa?.id
  if (!empresaId) throw new Error('Entre novamente na empresa para continuar.')
  try {
    const lojas = (await listarLojas()) ?? []
    const ativas = lojas.filter((l) => l.ativa !== false).map((l) => ({ id: l.id, nome: l.nome ?? 'Loja' }))
    if (ativas.length > 0) return { empresaId, lojas: ativas }
  } catch (erro) {
    if (erro?.status !== 403) throw erro
  }
  const aparelhos = (await listarAparelhos(empresaId)) ?? []
  const ids = [...new Set(aparelhos.filter((a) => !a.revoked && a.lojaId).map((a) => a.lojaId))]
  if (ids.length === 0) {
    throw new Error('Não consegui saber a loja do aparelho. Peça a quem administra a empresa para gerar o código.')
  }
  return { empresaId, lojas: ids.map((id, i) => ({ id, nome: ids.length === 1 ? 'Loja dos aparelhos' : `Loja ${i + 1} dos aparelhos` })) }
}

export async function gerarCodigo({ empresaId, lojaId }) {
  if (!lojaId) throw new Error('Escolha a loja do aparelho.')
  const r = await gerarCodigoDePareamento({ empresaId, lojaId })
  const codigo = String(r?.pairingCode ?? '')
  if (!/^\d{6}$/.test(codigo)) throw new Error('O EasyStok não devolveu o código. Tente de novo.')
  return { codigo, expiraEm: r.expiresAt ?? null }
}

// "9:58" até o código vencer; null quando já venceu (ou sem prazo).
export function tempoRestante(expiraEm, agora = Date.now()) {
  const fim = expiraEm ? Date.parse(expiraEm) : NaN
  if (!Number.isFinite(fim)) return null
  const segundos = Math.floor((fim - agora) / 1000)
  if (segundos <= 0) return null
  return `${Math.floor(segundos / 60)}:${String(segundos % 60).padStart(2, '0')}`
}

// #2235 (banca P2-2): o botão diz qual aparelho está ligado e quando apareceu pela última vez.
// Conta só o pareado e não revogado; o código gerado e ainda não usado não é aparelho.
export function estadoDosAparelhos(aparelhos = [], agora = Date.now()) {
  const ativos = aparelhos.filter((a) => !a.revoked && !a.pendingPair)
  if (ativos.length === 0) return 'Nenhum aparelho conectado'
  if (ativos.length > 1) return `${ativos.length} aparelhos conectados`
  const [a] = ativos
  // O pareamento automático grava o rótulo técnico "auto-provisioned": não é nome de aparelho.
  return `${nomeDoAparelho(a)} · ${vistoEm(a.lastSeenAt, agora)}`
}

function nomeDoAparelho(a) {
  const rotulo = a.label?.trim() === 'auto-provisioned' ? '' : a.label?.trim()
  return rotulo || a.defaultOperatorName?.trim() || 'Aparelho'
}

function vistoEm(iso, agora) {
  const visto = iso ? Date.parse(iso) : NaN
  if (!Number.isFinite(visto)) return 'conectado'
  const minutos = Math.max(0, Math.floor((agora - visto) / 60000))
  if (minutos < 15) return 'ativo agora'
  if (minutos < 60) return `visto há ${minutos} min`
  const horas = Math.floor(minutos / 60)
  if (horas < 24) return `visto há ${horas} h`
  return `visto em ${new Date(visto).toLocaleDateString('pt-BR', { timeZone: 'America/Sao_Paulo', day: '2-digit', month: '2-digit' })}`
}

export async function lerEstadoDosAparelhos() {
  const empresaId = lerSessao()?.empresa?.id
  if (!empresaId) return null
  return estadoDosAparelhos((await listarAparelhos(empresaId)) ?? [])
}

// "123 456": dois grupos de três, mais fácil de ditar e de digitar no celular.
export const codigoEmGrupos = (codigo) => `${codigo.slice(0, 3)} ${codigo.slice(3)}`

// #3717 (fase 1 do sincronismo único, #3706): a aba Configurações › Aparelhos, só leitura. Tudo aqui é função pura;
// a API antiga não manda os campos de sincronismo, então nulo e ausente valem o mesmo: "sem dado".
export const SEM_DADO = 'sem dado (aparelho antigo)'
export const NAO_CONFERIU = 'ainda não conferiu'

const presente = (v) => v !== null && v !== undefined && v !== ''

// "3 min", "1 h 30 min", "2 d 4 h": as duas maiores unidades que não são zero; null sem dado.
export function atrasoLegivel(ms) {
  if (!Number.isFinite(ms)) return null
  const segundos = Math.floor(Math.max(0, ms) / 1000)
  if (segundos === 0) return 'sem atraso'
  if (segundos < 60) return `${segundos} s`
  const minutos = Math.floor(segundos / 60)
  if (minutos < 60) return `${minutos} min`
  const horas = Math.floor(minutos / 60)
  if (horas < 24) return minutos % 60 ? `${horas} h ${minutos % 60} min` : `${horas} h`
  const dias = Math.floor(horas / 24)
  return horas % 24 ? `${dias} d ${horas % 24} h` : `${dias} d`
}

const quando = (iso) => {
  const t = iso ? Date.parse(iso) : NaN
  return Number.isFinite(t)
    ? new Date(t).toLocaleString('pt-BR', { timeZone: 'America/Sao_Paulo', day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' }).replace(', ', ' ')
    : null
}

const plural = (n, um, varios) => `${n} ${n === 1 ? um : varios}`

function ultimoEnvio(a) {
  const hora = quando(a.lastPushAt)
  if (!hora) return null
  const atraso = atrasoLegivel(a.lastPushAtrasoMs)
  const partes = [
    hora,
    Number.isFinite(a.lastPushTamanho) ? plural(a.lastPushTamanho, 'item', 'itens') : null,
    atraso ? (atraso === 'sem atraso' ? atraso : `atraso de ${atraso}`) : null,
    a.lastPushReenviadas > 0 ? plural(a.lastPushReenviadas, 'reenviada', 'reenviadas') : null,
  ]
  return partes.filter(Boolean).join(' · ')
}

// Uma linha por aparelho: nome e os campos na ordem da tela. `semDado` marca o campo que o aparelho antigo não manda.
export function linhaDoAparelho(a, agora = Date.now()) {
  const campo = (rotulo, valor) => ({ rotulo, valor: presente(valor) ? String(valor) : SEM_DADO, semDado: !presente(valor) })
  const conferencia = quando(a.conferenciaEm)
  return {
    id: a.id,
    nome: nomeDoAparelho(a),
    campos: [
      campo('Último contato', a.lastSeenAt ? vistoEm(a.lastSeenAt, agora) : null),
      campo('Versão do app', a.appVersion),
      campo('Pacote', a.bundleVersion),
      campo('Versão do cache', a.cacheVersion),
      campo('Fila na abertura', a.queueSize),
      campo('Baixou até', a.pullCursor),
      campo('Última baixada', quando(a.lastPullAt)),
      campo('Último envio', ultimoEnvio(a)),
      { rotulo: 'Conferência', valor: conferencia ?? NAO_CONFERIU, semDado: false },
    ],
  }
}

// Revogado e código de pareamento ainda pendente não são aparelho em uso: ficam fora. A ordem é a da API.
export const aparelhosParaListar = (aparelhos, agora = Date.now()) =>
  (aparelhos ?? []).filter((a) => !a.revoked && !a.pendingPair).map((a) => linhaDoAparelho(a, agora))

export async function lerAparelhosParaListar() {
  const empresaId = lerSessao()?.empresa?.id
  if (!empresaId) throw new Error('Entre novamente na empresa para continuar.')
  return aparelhosParaListar(await listarAparelhos(empresaId))
}
