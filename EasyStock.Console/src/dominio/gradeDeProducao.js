// Grade de toque da Produção do dia (#1624). A dona produz como no PWA: toca no prato para somar
// uma porção, vê o saldo no cartão e confere o lote antes de confirmar. Aqui ficam as contas da
// grade; a linha do lote continua a mesma que a API recebe (dominio/producao.js, dominio/porcoes.js).
import { categoriasComContagem, daCategoria } from './categorias.js'
import { listaEmPortugues, plural } from './formato.js'
import { gramasDaPorcao, linhaComPorcao, linhaComPrato } from './porcoes.js'

export const VALIDADES_RAPIDAS = [3, 5, 7, 10, 15]

const chaveDoCartao = (sku, variacaoId = '') => `${sku}|${variacaoId}`

// Um cartão por coisa que se produz: o prato de tamanho único ou cada porção do prato. `saldo` nulo
// é prato que ainda não tem estoque ligado (a primeira produção liga): a tela não mostra número.
// #1809: a foto é a mesma do cardápio, para ela achar o prato pelo olho.
export function cartoesDaGrade(pratos, estoque = []) {
  const saldos = new Map((estoque ?? []).map((p) => [p.sku, p]))
  return (pratos ?? []).flatMap((prato) => {
    const noEstoque = saldos.get(prato.sku) ?? null
    const base = { sku: prato.sku, nome: prato.nome, categoria: prato.categoria || null, foto: prato.foto || null }
    if ((prato.porcoes ?? []).length === 0) {
      return [{ ...base, chave: chaveDoCartao(prato.sku), variacaoId: '', tamanho: prato.porcao || '', saldo: noEstoque?.saldo ?? null }]
    }
    return prato.porcoes.map((porcao) => ({
      ...base, chave: chaveDoCartao(prato.sku, porcao.id), variacaoId: porcao.id, tamanho: porcao.rotulo,
      saldo: noEstoque ? noEstoque.porcoes?.find((s) => s.variacaoId === porcao.id)?.saldo ?? 0 : null,
    }))
  })
}

const semAcento = (valor) => String(valor ?? '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLocaleLowerCase('pt-BR')

// O cardápio da casa já escreve o tamanho no nome ("Talharim 500 g", porção "500 g"): repetir no
// cartão só ocupa espaço. O tamanho some só quando o nome termina com ele, palavra por palavra:
// "Panqueca de Frango" contém "p" e "g", e as porções P e G têm de continuar escritas.
export function tamanhoNoCartao(cartao) {
  const tamanho = semAcento(cartao.tamanho).trim()
  return tamanho && !` ${semAcento(cartao.nome).trim()}`.endsWith(` ${tamanho}`) ? cartao.tamanho : ''
}

// Como a dona chama o cartão: "Talharim 500 g".
export const nomeDoCartao = (cartao) => [cartao.nome, tamanhoNoCartao(cartao)].filter(Boolean).join(' ')

const ehDoCartao = (linha, cartao) => linha.sku === cartao.sku && (linha.variacaoId || '') === cartao.variacaoId
const porcoesDaLinha = (linha) => {
  const n = Number(String(linha.porcoes ?? '').trim())
  return Number.isInteger(n) && n > 0 ? n : 0
}

// O lote segue a ordem do cardápio, não a dos toques: ela acha o prato onde ele está na grade, e
// o corpo enviado é o mesmo para o mesmo lote. Com a ordem dos toques, refazer o lote depois de
// uma resposta perdida mudava o corpo, a chave de idempotência e gravava em dobro.
export function ordenarPeloCardapio(linhas, pratos) {
  const posicao = (linha) => {
    const indice = pratos.findIndex((p) => p.sku === linha.sku)
    if (indice < 0) return [pratos.length, 0]
    return [indice, (pratos[indice].porcoes ?? []).findIndex((v) => v.id === linha.variacaoId) + 1]
  }
  return linhas
    .map((linha, ordem) => ({ linha, ordem, chave: posicao(linha) }))
    .sort((a, b) => a.chave[0] - b.chave[0] || a.chave[1] - b.chave[1] || a.ordem - b.ordem)
    .map((item) => item.linha)
}

// As linhas com que a tela abre: o rascunho como ela deixou e, vindo do Planejamento, a linha só
// com prato e porções. Essa ganha o resto da linha nova, o tamanho quando o prato só tem um (#4176)
// e o peso que o cardápio diz, igual à linha criada pelo toque. `pesoPorPorcaoG` presente é sinal de
// linha já digitada: não se mexe, nem se o cardápio mudou. Depois de uma resposta perdida, o corpo
// diferente ganharia chave nova e gravaria a produção em dobro.
export function linhasIniciais(guardadas, { pratos, novaLinha }) {
  const linhas = (guardadas ?? []).map((guardada) => {
    const linha = { ...novaLinha(), ...guardada }
    if (guardada.pesoPorPorcaoG !== undefined) return linha
    const tamanhos = pratos.find((p) => p.sku === guardada.sku)?.porcoes ?? []
    return linhaComPorcao(linha, pratos, tamanhos.length === 1 ? tamanhos[0].id : '')
  })
  return ordenarPeloCardapio(linhas, pratos)
}

export const porcoesNoLote = (linhas, cartao) =>
  linhas.filter((l) => ehDoCartao(l, cartao)).reduce((soma, l) => soma + porcoesDaLinha(l), 0)

// Quantas porções do cartão vão no lote: cria a linha, troca o número ou tira a linha (zero).
// A linha nova já traz o peso que o cardápio diz; peso errado é pior que campo vazio, então só
// entra o que `dominio/porcoes.js` consegue ler. Na que já existe, o peso que a tela pôs, ou que não
// achou, vira o do cardápio de agora (#4176); o digitado e o apagado ficam.
export function definirNoLote(linhas, cartao, quantidade, { pratos, novaLinha }) {
  const alvo = Math.max(0, Math.trunc(quantidade))
  if (alvo === 0) return linhas.filter((l) => !ehDoCartao(l, cartao))
  // Um cartão, uma linha: se o mesmo prato entrou duas vezes (do Planejamento e do toque), a
  // primeira linha fica com o total e as outras saem. Sem isso o "−" somava em vez de tirar.
  const primeira = linhas.find((l) => ehDoCartao(l, cartao))
  if (primeira) {
    const apagouOPeso = !primeira.pesoPorPorcaoG && gramasDaPorcao(primeira.porcaoDoPeso) != null
    const linha = apagouOPeso ? primeira : linhaComPorcao(primeira, pratos, cartao.variacaoId)
    return linhas.flatMap((l) => (l === primeira ? [{ ...linha, porcoes: String(alvo) }] : ehDoCartao(l, cartao) ? [] : [l]))
  }
  const linha = linhaComPorcao(linhaComPrato(novaLinha(), pratos, cartao.sku), pratos, cartao.variacaoId)
  return ordenarPeloCardapio([...linhas, { ...linha, porcoes: String(alvo) }], pratos)
}

// É a mesma porção pelo nome ou pelo peso: "500 ml" que ganha 520 g no Cardápio continua sendo ela.
const nomeDaPorcao = (porcao) => semAcento(porcao?.rotulo || porcao?.peso).trim()
const mesmaPorcao = (a, b) => nomeDaPorcao(a) === nomeDaPorcao(b)
  || (gramasDaPorcao(a) != null && gramasDaPorcao(a) === gramasDaPorcao(b))

// Linha do Planejamento de prato com dois tamanhos ou mais chega sem nenhum (o plano é por prato); a de prato
// que ganhou tamanhos com o lote aberto, também. O primeiro toque num cartão do prato, ou a ficha, diz de qual
// porção ela é: a linha vira daquela, com as porções que já tinha, em vez de nascer outra ao lado, que o
// servidor recusa. A que já era de outra porção não vira (#4176): 3 de 500 g não são 3 de 800 g, a não ser
// que 800 g seja o único tamanho.
function comOTamanhoDoCartao(linhas, cartao, { pratos }) {
  if (linhas.some((l) => ehDoCartao(l, cartao))) return linhas
  const unico = pratos.find((p) => p.sku === cartao.sku)?.porcoes?.length === 1
  const noCartao = (linha) => linhaComPorcao(linha, pratos, cartao.variacaoId)
  const semTamanho = linhas.find((l) => l.sku === cartao.sku && !l.variacaoId
    && (unico || !nomeDaPorcao(l.porcaoDoPeso) || mesmaPorcao(l.porcaoDoPeso, noCartao(l).porcaoDoPeso)))
  return semTamanho ? ordenarPeloCardapio(linhas.map((l) => (l === semTamanho ? noCartao(l) : l)), pratos) : linhas
}

// O toque que diz o tamanho só soma se a linha estava sem porções (#4176).
export function somarNoLote(linhas, cartao, delta, apoio) {
  const lote = delta > 0 ? comOTamanhoDoCartao(linhas, cartao, apoio) : linhas
  const jaNoLote = porcoesNoLote(lote, cartao)
  return lote !== linhas && jaNoLote > 0 ? lote : definirNoLote(lote, cartao, jaNoLote + delta, apoio)
}

export function resumoDoLote(linhas) {
  const comPrato = linhas.filter((l) => l.sku)
  return { pratos: comPrato.length, porcoes: comPrato.reduce((soma, l) => soma + porcoesDaLinha(l), 0) }
}

// #2364: o mesmo teto da API (RegistrarProducaoUseCase.TetoPorcoesPorLote), que soma o lote todo:
// uma etiqueta por porção.
export const TETO_PORCOES_POR_LOTE = 9999

// #2364: a quantidade digitada no cartão. Só porção inteira (#1776 item 5); o que cabe é o teto
// menos as porções dos outros pratos do lote, nunca abaixo de 0 (#4176). 0 é válido e tira o prato.
export function quantidadeDigitada(texto, linhas, cartao) {
  const limpo = String(texto ?? '').trim()
  if (limpo === '') return { erro: 'Digite quantas porções ficaram prontas.' }
  if (!/^\d+$/.test(limpo)) return { erro: 'Use um número inteiro de porções, sem vírgula.' }
  const valor = Number(limpo)
  const cabe = Math.max(0, TETO_PORCOES_POR_LOTE - (resumoDoLote(linhas).porcoes - porcoesNoLote(linhas, cartao)))
  if (valor > cabe) return { erro: `O lote vai até ${TETO_PORCOES_POR_LOTE} porções. Para este prato cabem ${cabe}.` }
  return { valor }
}

export const categoriasDaGrade = (cartoes) => categoriasComContagem(cartoes).map((c) => c.nome)

export function filtrarGrade(cartoes, { categoria = null, busca = '' } = {}) {
  const termos = semAcento(busca).split(/\s+/).filter(Boolean)
  return cartoes.filter((c) => daCategoria(c, categoria)
    && termos.every((termo) => semAcento(nomeDoCartao(c)).includes(termo)))
}

// "Falta produzir": a sugestão do planejamento (mínimo + pedidos agendados + vendido sem saldo −
// estoque), por prato. Prato de um tamanho só vai direto para o lote (`cartao`); prato com porções
// não tem como adivinhar o tamanho, então a tela mostra os tamanhos dele para ela escolher.
export function faltaProduzir(sugestoes, cartoes) {
  return (sugestoes ?? []).filter((s) => s.sugestao > 0).flatMap((s) => {
    const doPrato = cartoes.filter((c) => c.sku === s.sku)
    if (doPrato.length === 0) return []
    // O nome é o do cardápio (o da sugestão vem do estoque, em minúsculas).
    return [{ sku: s.sku, nome: doPrato[0].nome, quantidade: s.sugestao, agendados: s.agendados ?? 0, cartao: doPrato.length === 1 ? doPrato[0] : null }]
  })
}

// #3316: o que já está no lote desconta do que falta. As fichas e o total do topo leem daqui, para a conta bater.
// A falta é do prato: porção de qualquer tamanho dele conta.
export const descontarDoLote = (falta, linhas) => falta.map((item) => {
  const noLote = resumoDoLote(linhas.filter((l) => l.sku === item.sku)).porcoes
  return { ...item, noLote, restante: Math.max(0, item.quantidade - noLote) }
})

// #3301: "Pôr tudo no lote" e o toque na ficha. Cada prato de um tamanho só entra com o que falta, sem nunca
// ficar abaixo do que ela já pôs e sem passar do teto do lote: o que não cabe fica em `cortados`. Prato com
// porções fica em `semTamanho`: o tamanho não se adivinha, ela escolhe na grade.
export function porTudoNoLote(linhas, falta, apoio) {
  let atual = linhas
  const postos = []
  const semTamanho = []
  const cortados = []
  for (const item of falta) {
    if (!item.cartao) { semTamanho.push(item); continue }
    atual = comOTamanhoDoCartao(atual, item.cartao, apoio)
    const jaNoLote = porcoesNoLote(atual, item.cartao)
    const alvo = jaNoLote + descontarDoLote([item], atual)[0].restante
    if (alvo === jaNoLote) continue
    const cabe = TETO_PORCOES_POR_LOTE - (resumoDoLote(atual).porcoes - jaNoLote)
    const final = Math.min(alvo, cabe)
    if (final < alvo) cortados.push(item)
    if (final <= jaNoLote) continue
    atual = definirNoLote(atual, item.cartao, final, apoio)
    postos.push(item)
  }
  return { linhas: atual, postos, semTamanho, cortados }
}

export function mensagemDoPorTudo({ postos, semTamanho, cortados }) {
  const nomes = (itens) => listaEmPortugues(itens.map((i) => i.nome))
  const frases = [
    postos.length > 0 && `${plural(postos.length, 'prato', 'pratos')} no lote.`,
    semTamanho.length > 0 && `${nomes(semTamanho)} ${semTamanho.length === 1 ? 'tem' : 'têm'} tamanhos: escolha na grade.`,
    cortados.length > 0 && `O lote vai até ${TETO_PORCOES_POR_LOTE.toLocaleString('pt-BR')} porções: ${nomes(cortados)} ${cortados.length === 1 ? 'ficou' : 'ficaram'} com menos.`,
  ].filter(Boolean)
  return frases.length > 0 ? frases.join(' ') : 'O lote já cobre o que falta.'
}
