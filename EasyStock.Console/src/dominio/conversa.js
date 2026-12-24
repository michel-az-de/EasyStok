import { ESTADO_DO_NOVO, estadoDoClienteNovo, precisaDeVoce, respostaAtrasada, restricaoSemResposta } from './atencao'
import { inicioDoPedidoAtivo } from './entrega'
import { pedidoEncerrado } from './pedido'
import { normalizarBuscaCadastro, termoBuscaCadastro, telefoneCadastro } from './cadastros'
import { rotuloDaTag } from './tag'

import { agruparFila, GRUPOS, naFilaPrecisaDeVoce } from './grupoDaFila.js'
export const ehLead = (conversa) => conversa.conta === 'lead'

// Rótulo em vez de conteúdo cru (seção 1, rodada 5): mídia vira ícone e
// palavra no cartão do Balcão, texto de mensagem não cabe numa linha só.
// 'arquivo', 'audio' e 'peca' são da frente Anexos (rodada 7).
const ROTULO_DO_FORMATO = {
  figurinha: 'Figurinha', imagem: 'Foto', arquivo: 'Arquivo', audio: 'Áudio', peca: 'Foto',
}

// Prefixo em 600 diz quem escreveu por último sem abrir a conversa:
// "Você:" quando o usuário enviou, Nome confirmado ou "Equipe:" para outro autor humano, "Automática:" para fala do sistema, nada quando foi o cliente. Devolve `{ prefixo, corpo }` em vez de uma
// string só porque só o prefixo é 600 (seção 1); quem monta o texto plano
// (título, aria-label) faz `prefixo + corpo`.
//
// #1474 (R11): nota de sistema ("escalado para a dona", "retomado pelo usuário") é evento da
// conversa, não fala. A prévia mostra a última mensagem do cliente ou da loja.
export function previaDaConversa(conversa, usuario = null) {
  const ultima = conversa.mensagens.findLast((m) => m.dir !== 'sistema')
  // Modo API: conversa encerrada não carrega mensagens na inbox; o resumo traz o texto (#1287).
  if (!ultima) return { prefixo: '', corpo: conversa.ultimaMensagemTexto || 'Sem mensagens' }
  const deOutro = ultima.enviadaPorUsuarioId
    ? ultima.enviadaPorUsuarioId !== usuario?.id
    : Boolean(conversa.situacaoApi)
  const nomeDaAutora = usuario?.id && ultima.enviadaPorUsuarioId && deOutro
    && ultima.enviadaPorUsuarioId === conversa.assumidaPorUsuarioId
    ? conversa.assumidaPorNome : null
  const prefixo = ultima.dir === 'out'
    ? (ultima.automatica ? 'Automática: ' : deOutro ? `${nomeDaAutora || 'Equipe'}: ` : 'Você: ')
    : ''
  return { prefixo, corpo: ROTULO_DO_FORMATO[ultima.formato] ?? ultima.texto }
}

export const conversaEncerrada = (conversa) => conversa?.estado === 'Encerrado'

// Contagens do cabeçalho. Ficam aqui para o layout não conhecer estado nenhum.
// #2185 (F19): "em andamento" é o que o Balcão lista em cima, sem a bloqueada (o chip também não a conta);
// "na esteira" é pedido de verdade e em curso: nem cancelado, nem entregue. No modo API a comanda ainda
// em montagem (sem pedido no EasyStok) não está na esteira.
export const contarAbertas = (conversas) =>
  conversas.filter((c) => c.estado !== 'Encerrado' && !estaBloqueada(c)).length

export const contarNaEsteira = (conversas, { fonteApi = false } = {}) =>
  conversas.filter((c) => c.pedido && !pedidoEncerrado(c.pedido) && (!fonteApi || c.pedido.pedidoId)).length

// --- Balcão (seção 1, rodada 5) ---------------------------------------------
// Duas abas (Precisa de você / Todas), chips de canal que ligam mais de um ao
// mesmo tempo (nenhum ligado é todos) e uma busca. Situação e bloqueado saíram
// de filtro: bloqueado e encerrado viram grupo recolhido no fim de "Todas", e
// não entram na lista de cima nem lá nem em "Precisa de você".

// US-016: achar cliente pela tag é a mesma busca do Balcão, não um filtro
// novo (o Balcão acabou de ser enxugado, seção 1). Tag entra na mesma conta
// de nome/telefone/mensagem.
//
// Rodada 10 (achado P1.3, US-052 "filtrar quem já comprou lasanha"): a busca
// também casa contra `conversa.historico` (anexado por `infra/massaConversas.js`
// a partir de `infra/historicoPedidos.js`), não só contra a conversa de hoje.
// Sem isso, quem só falou de lasanha meses atrás e hoje só troca mensagem
// sobre outra coisa nunca aparecia buscando "lasanha", mesmo tendo comprado.
// Busca somente no retrato de conversas já carregadas nesta sessão; não consulta outra empresa ou a API.
const telefoneDaBusca = valor => {
  const digitos = String(valor ?? '').replace(/\D/g, '')
  return /^55\d{10,11}$/.test(digitos) ? digitos.slice(2) : digitos
}

const telefoneDoTermo = busca => {
  const numero = termoBuscaCadastro(busca)
  return /^\d+$/.test(numero) ? telefoneDaBusca(numero) : ''
}

const contemTextoOuTelefone = (valor, termo, telefone) => {
  const texto = normalizarBuscaCadastro(valor)
  if (!/^\d{10,11}$/.test(telefone)) return texto.includes(termo)
  // Conserva a substring textual e reconhece cada telefone formatado, sem juntar números do parágrafo.
  const numeros = texto.matchAll(/(?:\+?55[\s.-]*)?(?:\(\d{2}\)|\d{2})[\s.-]*\d{4,5}[\s.-]*\d{4}/g)
  return texto.includes(telefone) || [...numeros].some(([numero]) => telefoneDaBusca(numero) === telefone)
}

// #2734: a tag gravada vem com "_" ("cliente_antiga"). A busca compara com o rótulo, do jeito que a tela mostra.
const tagContem = (tag, termo, telefone) => contemTextoOuTelefone(rotuloDaTag(tag), termo.replace(/_/g, ' '), telefone)

export const combinaBusca = (conversa, busca) => {
  const termo = normalizarBuscaCadastro(busca).trim()
  if (!termo) return true
  const telefone = telefoneDoTermo(busca)
  const contem = valor => contemTextoOuTelefone(valor, termo, telefone)
  return contem(conversa.nome)
    || [conversa.id, conversa.clienteId, conversa.pedido?.pedidoId].some(id => id && normalizarBuscaCadastro(id) === termo)
    || conversa.numeroComanda != null && ('comanda ' + conversa.numeroComanda).includes(termo)
    || [conversa.cliente?.telefone, telefoneCadastro(conversa)].some(valor => contem(valor)
      || telefone && telefoneDaBusca(valor).includes(telefone))
    || (conversa.cliente?.tags ?? []).some(tag => tagContem(tag, termo, telefone))
    || conversa.mensagens.some(m => contem(m.texto))
    || (conversa.historico ?? []).some(pedido => pedido.itens.some(contem))
}

// Qual tag respondeu pela busca (US-016): usado só pra mostrar no cartão o
// porquê achou, quando o nome sozinho não explicaria ("lasanha" achando
// "Marina" por causa da tag "Gosta de lasanha"). `null` quando não foi a tag
// que achou.
export function tagCorrespondida(conversa, busca) {
  const termo = normalizarBuscaCadastro(busca).trim()
  if (!termo) return null
  return (conversa.cliente?.tags ?? []).find(tag => tagContem(tag, termo, telefoneDoTermo(busca))) ?? null
}

// Chip de canal liga e desliga (zero ou mais). Nenhum ligado é "todos", por
// isso não existe chip "Todos" nem valor `''` aqui: a lista vazia já significa
// sem filtro de canal.
export const combinaCanal = (conversa, canais) =>
  !canais || canais.length === 0 || canais.includes(conversa.canal)

export function combinaResponsavel(conversa, filtro, usuario) {
  if (filtro === 'sem-dono') return !conversa.assumidaPorUsuarioId && !conversa.responsavel
  if (filtro !== 'minhas') return true
  if (conversa.situacaoApi) return Boolean(usuario?.id && conversa.assumidaPorUsuarioId === usuario.id)
  return Boolean(usuario?.nome && conversa.responsavel === usuario.nome)
}

const foraDoTopo = (conversa) => estaBloqueada(conversa) || conversa.estado === 'Encerrado'

// Lista principal do Balcão: nunca traz bloqueado nem encerrado (grupo próprio
// no fim de "Todas"), respeita canal e busca sempre.
export function conversasDoBalcao(
  conversas, filtros, agora, assumidas = {}, aberta = true, janelas = [], expediente = null, usuario = null,
) {
  const base = conversas.filter((c) =>
    !foraDoTopo(c) && combinaCanal(c, filtros.canais) && combinaBusca(c, filtros.busca)
    && combinaResponsavel(c, filtros.responsavel, usuario))
  if (filtros.aba !== 'precisa') return base
  return base.filter((c) => naFilaPrecisaDeVoce(c, agora, assumidas[c.id] ?? false, aberta, janelas, expediente))
}

// Os dois grupos recolhidos do fim de "Todas" (seção 1): mesma busca e mesmo
// canal da lista de cima, sem a aba, porque nenhum dos dois existe em
// "Precisa de você".
export const conversasEncerradasDoBalcao = (conversas, filtros, usuario = null) =>
  conversas.filter((c) =>
    !estaBloqueada(c) && c.estado === 'Encerrado'
    && combinaCanal(c, filtros.canais) && combinaBusca(c, filtros.busca) && combinaResponsavel(c, filtros.responsavel, usuario))

export const conversasBloqueadasDoBalcao = (conversas, filtros, usuario = null) =>
  conversas.filter((c) =>
    estaBloqueada(c) && combinaCanal(c, filtros.canais) && combinaBusca(c, filtros.busca) && combinaResponsavel(c, filtros.responsavel, usuario))

// #2185 (F18): UM número para "Conversas" no título, no chip "Todas" e na aba do celular: o que o Balcão
// lista em cima (nem encerrada, nem bloqueada), com a busca, o canal e o responsável ligados e sem a aba
// "Precisa de você". Encerradas e bloqueadas têm a contagem própria nos grupos do fim da lista.
export const contarAbertasDoBalcao = (conversas, filtros, usuario = null) =>
  conversas.filter((c) =>
    !foraDoTopo(c) && combinaCanal(c, filtros.canais) && combinaBusca(c, filtros.busca)
    && combinaResponsavel(c, filtros.responsavel, usuario)).length

// Contador por canal do topo do Balcão (issue #2). Conta o que está aberto na
// lista de cima (nem encerrada nem bloqueada) e, dentro disso, quantas
// precisam de você. Ignora busca e canal ligado de propósito: ligar um canal
// ou digitar na busca não pode mudar o número dos outros canais.
export function contarPorCanal(conversas, canais, agora, assumidas = {}, aberta = true, janelas = [], expediente = null) {
  return (canais ?? []).map((canal) => {
    const abertas = conversas.filter((c) => c.canal === canal.nome && !foraDoTopo(c))
    return {
      nome: canal.nome,
      abertas: abertas.length,
      precisam: abertas
        .filter((c) => naFilaPrecisaDeVoce(c, agora, assumidas[c.id] ?? false, aberta, janelas, expediente)).length,
    }
  })
}

// Três ordens (seção 1), um botão só. `janelas` só importa para "entrega": sem
// pedido ativo ou sem janela escolhida, a conversa vai para o fim dessa ordem.
//
// #1427: na aba "Precisa de você" o SLA de resposta estourado vai para o topo
// em qualquer das três ordens (a ordem escolhida vale dentro de cada grupo);
// em "Urgência" ele já é o primeiro degrau de prioridade em qualquer aba.
// #3436: acima dele, a conversa que precisa de você com a restrição alimentar nas falas ainda sem
// resposta: risco à saúde passa na frente de atraso. Respondida, ela volta à regra do #1427.
// #3972: abaixo dela e acima do SLA estourado, quem nunca comprou e espera resposta (o cliente novo). É um degrau da
// ordenação "Urgência", não um grupo novo. Na aba "Precisa de você" o novo fica logo abaixo da restrição em qualquer ordenação.
// #4040: dentro do grupo dos novos, quem ninguém abriu (não visto) vem antes de quem já foi visto.
export function ordenarBalcao(conversas, agora, {
  ordenacao = 'urgencia', assumidas = {}, janelas = [], aberta = true, expediente = null, aba = null,
} = {}) {
  // Uma conta por conversa, não uma por comparação do sort: com expediente, o
  // SLA anda pelo horário da loja.
  const atrasadas = new Set(conversas
    .filter((c) => respostaAtrasada(c, agora, assumidas[c.id] ?? false, expediente)).map((c) => c.id))
  const atrasada = (c) => atrasadas.has(c.id)
  const restritas = new Set(conversas.filter((c) => restricaoSemResposta(c)
    && precisaDeVoce(c, agora, assumidas[c.id] ?? false, aberta, janelas, expediente)).map((c) => c.id))
  const restrita = (c) => restritas.has(c.id)
  // #4040: uma conta por conversa; `estadoDoClienteNovo` é a fonte única do visto e do não visto (null = não é novo).
  const estadosDoNovo = new Map(conversas.map((c) => [c.id, estadoDoClienteNovo(c, agora, assumidas[c.id] ?? false, aberta, janelas, expediente)]))
  const novo = (c) => estadosDoNovo.get(c.id) != null
  const novoNaoVisto = (c) => estadosDoNovo.get(c.id) === ESTADO_DO_NOVO.NAO_VISTO
  const ordenada = ordenarSemSla([...conversas], agora, {
    ordenacao, assumidas, janelas, aberta, expediente, atrasada, restrita, novo, novoNaoVisto,
  })
  if (aba !== 'precisa' || ordenacao === 'urgencia') return ordenada
  return [
    ...ordenada.filter(restrita),
    ...ordenada.filter((c) => !restrita(c) && novoNaoVisto(c)),
    ...ordenada.filter((c) => !restrita(c) && novo(c) && !novoNaoVisto(c)),
    ...ordenada.filter((c) => !restrita(c) && !novo(c) && atrasada(c)),
    ...ordenada.filter((c) => !restrita(c) && !novo(c) && !atrasada(c)),
  ]
}

function ordenarSemSla(lista, agora, { ordenacao, assumidas, janelas, aberta, expediente, atrasada, restrita, novo, novoNaoVisto }) {
  if (ordenacao === 'recentes') {
    return lista.sort((a, b) => new Date(b.ultimaEm).getTime() - new Date(a.ultimaEm).getTime())
  }
  if (ordenacao === 'entrega') {
    return lista.sort((a, b) => {
      const inicioA = inicioDoPedidoAtivo(a, janelas, agora) ?? Infinity
      const inicioB = inicioDoPedidoAtivo(b, janelas, agora) ?? Infinity
      if (inicioA !== inicioB) return inicioA - inicioB
      return new Date(a.ultimaEm).getTime() - new Date(b.ultimaEm).getTime()
    })
  }
  // Padrão "Urgência": restrição alimentar sem resposta (#3436), cliente novo que ninguém abriu (#4040), cliente novo
  // já visto (#3972), SLA de resposta estourado (#1427), depois quem precisa dela, e dentro de cada faixa quem espera
  // há mais tempo sobe.
  const prioridades = new Map(lista.map((c) => [c.id, restrita(c) ? 5 : novoNaoVisto(c) ? 4 : novo(c) ? 3 : atrasada(c) ? 2
    : precisaDeVoce(c, agora, assumidas[c.id] ?? false, aberta, janelas, expediente) ? 1 : 0]))
  return lista.sort((a, b) => {
    const prioridadeA = prioridades.get(a.id)
    const prioridadeB = prioridades.get(b.id)
    if (prioridadeA !== prioridadeB) return prioridadeB - prioridadeA
    return new Date(a.ultimaEm).getTime() - new Date(b.ultimaEm).getTime()
  })
}

// #3363 (S3): a conversa do topo de "Precisa de você" que não é `atualId`, ou `null`. É a mesma lista da aba (mesma regra
// e mesma ordem, inclusive o SLA estourado no topo), com o canal e o responsável ligados; ignora a aba exibida e a busca,
// porque Ctrl+Enter vai à próxima que precisa dela e não à que a atendente estava procurando.
// #4068: a fila da tela, grupo a grupo. "urgencia" é a ordem da spec; as outras reordenam dentro do grupo.
export function filaEmGrupos(conversas, agora, opcoes = {}) {
  const grupos = agruparFila(conversas, agora, opcoes)
  if ((opcoes.ordenacao ?? 'urgencia') === 'urgencia') return grupos
  for (const chave of Object.keys(grupos)) {
    grupos[chave] = ordenarBalcao(grupos[chave], agora, { ...opcoes, aba: chave === GRUPOS.AGUARDANDO ? 'precisa' : null })
  }
  return grupos
}

export function proximaDaFila(conversas, atualId, filtros, agora, {
  assumidas = {}, aberta = true, janelas = [], expediente = null, usuario = null,
} = {}) {
  const abertas = conversasDoBalcao(conversas, { ...filtros, busca: '' }, agora, assumidas, aberta, janelas, expediente, usuario)
  const { aguardando } = filaEmGrupos(abertas, agora, { ordenacao: filtros.ordenacao, assumidas, janelas, aberta, expediente })
  return aguardando.find((c) => c.id !== atualId)?.id ?? null
}

// --- Bloqueio de cadastro (RN-14) -------------------------------------------
// O bloqueio é do cadastro, nunca de uma conversa só: vale ao mesmo tempo em
// WhatsApp, Instagram e chat do site. Tudo aqui é função pura, o reducer é
// quem guarda o resultado.

export const TAG_BLOQUEADO = 'Bloqueado'

export const estaBloqueada = (conversa) => Boolean(conversa?.bloqueio)

export const bloqueioDe = (conversa) => conversa?.bloqueio ?? null

// `em` chega já formatado para leitura, do mesmo jeito que a nota da ficha.
export const novoBloqueio = ({ motivo, em, por }) => ({
  motivo: motivo.trim(), em, por, alcance: 'todos os canais',
})

// Rodada 5, seção 2: `cadastroId` no lugar do nome. Renomear na edição em
// linha não pode quebrar o bloqueio (RN-14) nem o vínculo de domicílio, e os
// dois viviam comparando `nome` até aqui.
export const mesmoCadastro = (conversa, cadastroId) => conversa.cadastroId === cadastroId

export const conversasDoCadastro = (conversas, cadastroId) =>
  conversas.filter((c) => mesmoCadastro(c, cadastroId))

export const bloquearCadastro = (conversas, cadastroId, bloqueio) =>
  conversas.map((c) => (mesmoCadastro(c, cadastroId) ? { ...c, bloqueio } : c))

export const desbloquearCadastro = (conversas, cadastroId) =>
  conversas.map((c) => (mesmoCadastro(c, cadastroId) ? { ...c, bloqueio: null } : c))

export function resumoDoBloqueio(bloqueio) {
  if (!bloqueio) return ''
  const quem = bloqueio.por ? ` por ${bloqueio.por}` : ''
  return bloqueio.em ? `Bloqueado em ${bloqueio.em}${quem}.` : `Bloqueado${quem}.`
}

// Conversa que nasce da massa ou da semente. Padrão seguro: sem o campo
// `bloqueio` e sem a etiqueta antiga, a conversa nasce livre. A etiqueta
// continua sendo lida porque a massa de teste guarda o caso assim.
// Início do atendimento CORRENTE (rodada 5, seção 5): primeira mensagem
// depois do último encerramento em `conversa.atendimentos` (a F5 grava um
// resumo por encerramento ali), ou a primeira mensagem da conversa quando
// não há nenhum ainda. A F5 usa isto para calcular a duração do resumo.
// Fronteira por ÍNDICE, não por tempo (decisão 46, "Encerrar" v2): o relógio
// simulado anda em passos (30 s reais, ou o salto do painel de simulações),
// então a mensagem que reabre pode nascer no MESMO instante gravado que o
// encerramento anterior. Comparar só `em` confundiria as duas. `ateIndice`
// (gravado no resumo por `casos/encerramento.js`) é a posição da última
// mensagem que pertence ao atendimento fechado; tudo com índice maior é do
// atendimento novo, na ordem em que chegou.
// Índice, não tempo: dois eventos do protótipo podem cair no mesmo passo do
// relógio simulado (ele só anda 30 s a cada 30 s reais, ou no salto do
// painel de simulações), então a mensagem que reabre pode nascer com o
// MESMO carimbo gravado do encerramento anterior. `ateIndice` (gravado no
// resumo por `casos/encerramento.js`) é a posição da última mensagem que
// pertence ao atendimento fechado; a próxima é sempre a de índice seguinte,
// não "a próxima com horário maior".
export function indiceInicioDoAtendimento(conversa) {
  const ultimo = (conversa?.atendimentos ?? []).at(-1) ?? null
  return ultimo ? (ultimo.ateIndice ?? -1) + 1 : 0
}

export function atendimentoDesde(conversa) {
  const mensagens = conversa?.mensagens ?? []
  if (mensagens.length === 0) return null
  const indice = indiceInicioDoAtendimento(conversa)
  if (indice === 0) return mensagens[0].em
  return mensagens[indice]?.em ?? conversa.atendimentos.at(-1)?.encerradoEm
}

// Fronteiras do fio (rodada 5, "Encerrar" v2, decisão 46): encerrado nunca
// reabre o MESMO atendimento — a próxima mensagem do cliente começa um
// atendimento novo na mesma conversa. Mesma fronteira por ÍNDICE que
// `atendimentoDesde` usa (ver o comentário lá): por posição na lista de
// mensagens, não por instante, porque dois eventos podem cair no mesmo passo
// do relógio simulado. Uma fronteira por encerramento, na ordem em que
// aconteceram (mesma ordem de `atendimentos`).
export function fronteirasDoFio(atendimentos) {
  return (atendimentos ?? [])
    .filter((a) => a.ateIndice != null)
    .map((a) => ({ numero: a.numero, aposIndice: a.ateIndice }))
}

// #1761 (L15): canal sem conversa aberta não ganha chip no Balcão ("Instagram 0"). Fica o que
// está ligado como filtro, para dar como desligar.
export const mostraChipDoCanal = (contagem, ligado = false) => ligado || (contagem?.abertas ?? 0) > 0

export function bloqueioDeSemente(conversa) {
  if (conversa.bloqueio) {
    return novoBloqueio({
      motivo: conversa.bloqueio.motivo ?? 'Motivo não registrado.',
      em: conversa.bloqueio.em ?? null,
      por: conversa.bloqueio.por ?? 'Thatiane',
    })
  }
  const tags = conversa.cliente?.tags ?? []
  if (!tags.includes(TAG_BLOQUEADO)) return null
  const nota = (conversa.cliente?.notas ?? []).find((n) => /bloquead/i.test(n.texto))
  return novoBloqueio({
    motivo: nota?.texto ?? 'Bloqueado antes deste registro, sem motivo escrito.',
    em: nota?.em ?? null,
    por: nota?.autor ?? 'Thatiane',
  })
}

// #2734: as conversas carregadas que mostram essa pessoa (mesmo cadastro). Quem grava o cadastro relê só elas.
export const conversasDoCliente = (conversas, clienteId) => (
  clienteId ? (conversas ?? []).filter((c) => c.clienteId === clienteId).map((c) => c.id) : []
)
