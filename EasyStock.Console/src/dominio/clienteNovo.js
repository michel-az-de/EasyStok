// #3972: o cliente novo, quem nunca comprou, e de onde ele veio. Puro: a tela só desenha o que sai daqui.
//
// "Sem pedido" é a pessoa sem cadastro ou com cadastro e nenhuma compra (`relacionamento`, vinculoCliente.js).
// Quando ela espera resposta, a conversa vira o "cliente novo" da fila: dos 17 novos em 60 dias, 2 compraram.
// O texto da tela nunca usa a palavra "Lead" (ADR-0063, D1).

import { ultimaSemResposta } from './atencao'
import { diaMes, diasDeCalendarioEntre, duracao, horaCurta } from './formato'

// A regra do cliente novo mora em atencao.js (a fila "Precisa de você" e os contadores a usam); aqui só se reexporta.
export { clienteNovoEsperando, estadoDoClienteNovo, ESTADO_DO_NOVO, semPedido } from './atencao'
import { ESTADO_DO_NOVO } from './atencao'

// "espera 6 min": desde a última fala da pessoa sem resposta. O cartão pinta de vermelho depois do prazo de resposta.
export function esperaDoNovo(conversa, agora) {
  const ultima = ultimaSemResposta(conversa)
  return ultima ? duracao(agora - new Date(ultima.em).getTime()) : null
}

export const SELO_CLIENTE_NOVO = Object.freeze({ texto: 'Novo · sem pedido', icone: 'user-plus', tom: 'marca' })
// A linha de estado do cartão do novo é uma só: "Novo · Instagram" (não visto, âmbar piscando) ou "Visto · WhatsApp direto" (verde, parado).
export function seloDoNovo(estado, origem = null, { semPedido = false } = {}) {
  const visto = estado === ESTADO_DO_NOVO.VISTO
  const complemento = origem ? origem.texto : semPedido ? 'sem pedido' : null
  return { texto: `${visto ? 'Visto' : 'Novo'}${complemento ? ` · ${complemento}` : ''}`, icone: visto ? 'circle-check' : 'user-plus', tom: visto ? 'ok' : 'marca' }
}
// Título "Novos sem pedido · N" acima do bloco de clientes novos esperando. Só vale quando eles estão juntos na lista (na ordem
// por urgência ficam depois da restrição alimentar); espalhados, um título no primeiro enganaria. `{ primeiroId, total }` ou null.
export function grupoDosNovos(lista, esperando) {
  const indices = (lista ?? []).flatMap((c, i) => (esperando(c) ? [i] : []))
  if (!indices.length || indices.at(-1) - indices[0] !== indices.length - 1) return null
  return { primeiroId: lista[indices[0]].id, total: indices.length }
}
export const SELO_SEM_PEDIDO = Object.freeze({ texto: 'Sem pedido', icone: 'ficha', tom: 'marca' })

// --- De onde veio ------------------------------------------------------------
// `conversa.origem` é o que a API grava da visita (traducaoConversas.js): plataforma, via, fonte, meio, campanha,
// tituloAnuncio e temIdClique. O id de clique em si nunca chega ao navegador.

const MEIO_ORGANICO = 'organico'
const NOME_DA_FONTE = {
  instagram: 'Instagram', facebook: 'Facebook', google: 'Google', bing: 'Bing', youtube: 'YouTube',
  tiktok: 'TikTok', whatsapp: 'WhatsApp', direto: 'Site direto',
}
const ICONE_DA_FONTE = { instagram: 'instagram', whatsapp: 'whatsapp' }
const NOME_DA_PLATAFORMA = { google: 'Google', meta: 'Instagram ou Facebook' }
const SEM_ORIGEM_POR_CANAL = { 'Chat do site': 'Origem não informada', WhatsApp: 'WhatsApp direto' }
const ICONE_DO_CANAL_SEM_ORIGEM = { 'Chat do site': 'globo', WhatsApp: 'whatsapp' }

// Anúncio pago: id de clique, Click-to-WhatsApp, ou campanha com meio que não é orgânico.
export const veioDeAnuncio = (origem) => Boolean(origem)
  && (origem.temIdClique === true || origem.via === 'anuncio_whatsapp'
    || (Boolean(origem.campanha) && String(origem.meio ?? '').toLowerCase() !== MEIO_ORGANICO))

const nomeDaFonte = (origem) => {
  const fonte = origem.fonte?.trim()
  if (fonte) return NOME_DA_FONTE[fonte.toLowerCase()] ?? fonte
  return NOME_DA_PLATAFORMA[origem.plataforma] ?? null
}

// `{ texto, icone, informada }` ou null (canal sem regra de origem, como o e-mail).
export function origemDoContato(conversa) {
  const origem = conversa?.origem
  const nome = origem ? nomeDaFonte(origem) : null
  if (origem && (nome || veioDeAnuncio(origem))) {
    const campanha = origem.campanha ?? origem.tituloAnuncio
    const anuncio = veioDeAnuncio(origem) ? ` (anúncio${campanha ? ` ${campanha}` : ''})` : ''
    const chave = origem.fonte?.trim().toLowerCase()
    const texto = `${nome ?? 'Anúncio'}${anuncio}`
    // `relevante`: diz algo além do canal (anúncio, Instagram, Google, campanha). "Site direto" e "WhatsApp" já estão no ícone do canal.
    return { texto, icone: ICONE_DA_FONTE[chave] ?? (origem.plataforma === 'meta' ? 'instagram' : 'globo'), informada: true, relevante: !/^(Site direto|WhatsApp)$/.test(texto) }
  }
  const texto = SEM_ORIGEM_POR_CANAL[conversa?.canal]
  return texto ? { texto, icone: ICONE_DO_CANAL_SEM_ORIGEM[conversa.canal], informada: false, relevante: false } : null
}

// --- O caminho da pessoa -----------------------------------------------------
// Chat do site e WhatsApp da mesma pessoa (mesmo cadastro) aparecem em ordem de hora, sem unir as conversas:
// cada uma segue sua linha na fila. Sem cadastro não há como saber que são a mesma pessoa, e o caminho tem um passo só.
const NOME_NO_CAMINHO = { 'Chat do site': 'chat do site' }

// Hora do 1º contato: quando a conversa começou (a API manda `iniciadaEm`); sem ela, a primeira fala carregada.
export const primeiroContato = (conversa) => conversa?.iniciadaEm ?? conversa?.mensagens?.[0]?.em ?? conversa?.ultimaEm ?? null
export const horaDoPrimeiroContato = (conversa) => {
  const iso = primeiroContato(conversa)
  return iso ? horaCurta(new Date(iso).getTime()) : null
}

const mesmoDia = (a, b) => {
  const [x, y] = [primeiroContato(a), primeiroContato(b)]
  return Boolean(x && y) && diasDeCalendarioEntre(new Date(x).getTime(), new Date(y).getTime()) === 0
}

// Só entram as conversas da mesma pessoa que começaram no mesmo dia da aberta ou que ainda estão abertas: quem volta semanas depois
// não herda a origem da primeira visita. Fora do dia da aberta, o passo mostra a data antes da hora ("22/12 12:20").
export function caminhoDaPessoa(conversa, conversas = []) {
  const irmas = conversa?.clienteId ? conversas.filter((c) => c.clienteId === conversa.clienteId && c.id !== conversa.id) : []
  const doGrupo = [conversa, ...irmas.filter((c) => mesmoDia(c, conversa) || c.estado !== 'Encerrado')]
  const ordem = [...doGrupo].sort((a, b) => new Date(primeiroContato(a)) - new Date(primeiroContato(b)))
  const origem = ordem.map(origemDoContato).find((o) => o?.informada) ?? origemDoContato(ordem[0])
  const direto = origem && !origem.informada && ordem[0].canal === 'WhatsApp'
  const quando = (c) => {
    const hora = horaDoPrimeiroContato(c)
    return hora && !mesmoDia(c, conversa) ? `${diaMes(primeiroContato(c))} ${hora}` : hora
  }
  const passos = ordem.map((c, i) => ({
    chave: c.id,
    canal: c.canal,
    texto: `${direto && i === 0 ? origem.texto : (NOME_NO_CAMINHO[c.canal] ?? c.canal)} ${quando(c) ?? ''}`.trim(),
  }))
  return { origem: direto ? null : origem, passos }
}

// O caminho só aparece quando há o que contar: uma origem, ou mais de um canal. Faixa do cabeçalho e bloco da Ficha usam a mesma regra.
export function caminhoParaMostrar(conversa, conversas = []) {
  const caminho = caminhoDaPessoa(conversa, conversas)
  return caminho.origem || caminho.passos.length > 1 ? caminho : null
}
