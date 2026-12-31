// Porções do prato (M1.4a, #1529). O preço da porção é absoluto, não um acréscimo (ADR-0035), e
// cada porção de prato ligado ao estoque tem saldo próprio (D-M1-03). Regras puras do editor: o
// que a tela mostra, valida e manda. O rascunho guarda o preço como texto, do jeito que ela digita.
import { lerReais, textoDosCentavos } from './formato'

let serie = 0
const chaveNova = () => `nova-${serie += 1}`

// Mesma leitura de todo campo de reais (#2080, `lerReais`): "100" é R$ 100,00, "34.90" e "34,90" são
// trinta e quatro e noventa. Tirar todo ponto antes da vírgula fazia "34.90" virar R$ 3.490,00.
// Sem número é NaN. O texto que a tela escreve ("1.500,00") é o que ela relê.
export const precoDoTexto = (texto) => lerReais(texto) / 100
const textoDoPreco = (preco) => (preco == null ? '' : textoDosCentavos(Math.round(Number(preco) * 100)))

export const porcaoNova = () => ({ chave: chaveNova(), id: null, rotulo: '', peso: '', preco: '', disponivel: true, padrao: false, sku: null })

// #3637: ao adicionar a segunda porção, a única do prato vira a primeira linha; se só ela sobrar, o prato volta ao tamanho único.
// Só a linha com esta chave volta sozinha: porção já gravada tem saldo próprio no estoque.
const CHAVE_DA_UNICA = 'unica'
export function comPorcaoNova(linhas, unica = null) {
  const preco = unica?.centavos > 0 ? textoDosCentavos(unica.centavos) : ''
  if (linhas.length > 0 || !(unica?.porcao?.trim() || preco)) return [...linhas, porcaoNova()]
  return [{ ...porcaoNova(), chave: CHAVE_DA_UNICA, rotulo: unica.porcao, preco, padrao: true }, porcaoNova()]
}
// O tamanho único não tem peso, embalagem nem "esgotada": com um deles preenchido, a linha fica.
export const soAUnica = ([linha, outra]) =>
  (linha?.chave === CHAVE_DA_UNICA && !outra && !linha.peso?.trim() && !linha.embalagemId && linha.disponivel ? linha : null)

// M1.4e (#1552): `embalagemId` só existe na linha quando o EasyStok mandou ou quando ela escolheu.
// Sem a chave, a embalagem não vai no corpo e o EasyStok não mexe nela.
export const rascunhoDasPorcoes = (porcoes) => (porcoes ?? []).map((p) => ({
  chave: p.id ?? chaveNova(), id: p.id ?? null, rotulo: p.rotulo ?? '', peso: p.peso ?? '', preco: textoDoPreco(p.preco),
  disponivel: p.disponivel !== false, padrao: p.padrao === true, sku: p.sku ?? null,
  ...(p.embalagemId !== undefined ? { embalagemId: p.embalagemId ?? null } : {}),
}))

export function erroDasPorcoes(linhas) {
  if (linhas.some((l) => !l.rotulo.trim())) return 'Dê um nome a cada porção (ex.: 300 g).'
  if (linhas.some((l) => !(precoDoTexto(l.preco) > 0))) return 'Cada porção precisa de preço.'
  const nomes = linhas.map((l) => l.rotulo.trim().toLowerCase())
  if (new Set(nomes).size !== nomes.length) return 'Duas porções com o mesmo nome.'
  return null
}

// Só uma padrão: marcar uma desmarca as outras; a primeira vale quando nenhuma está marcada.
export const comPadrao = (linhas, chave) => linhas.map((l) => ({ ...l, padrao: l.chave === chave }))

export function corpoDasPorcoes(linhas) {
  const temPadrao = linhas.some((l) => l.padrao)
  return linhas.map((l, i) => ({
    id: l.id, rotulo: l.rotulo.trim(), preco: precoDoTexto(l.preco), peso: l.peso.trim() || null,
    disponivel: l.disponivel, padrao: temPadrao ? l.padrao : i === 0, sku: l.sku ?? null,
    ...(l.embalagemId !== undefined ? { embalagemId: l.embalagemId || null, mexerEmbalagem: true } : {}),
  }))
}

// "300 g", "800g", "1,2 kg" e "1.200 g" viram gramas inteiros; texto sem peso ("Individual") vira null.
// O peso para mostrar vale antes do nome da porção. Peso errado é pior que campo vazio (vai para a
// etiqueta e para a baixa do insumo), então só vale o texto que começa pelo peso: "2x300 g", "1/2 kg",
// "350 a 400 g" e "1 500 g" não são lidos. Ponto de milhar só em gramas ("1.200 g"); vírgula é decimal.
const PESO = /^\D*(\d+(?:[.,]\d+)?)\s*(kg|quilos?|gramas?|gr|g)(?![a-zà-ú])/i
const PESO_MINIMO_G = 5
const PESO_MAXIMO_G = 20000
// #3555: o volume ("250 ml", "1 L") segue a mesma leitura; `grande` é a unidade que vale mil da base (kg, litro).
const VOLUME = /^\D*(\d+(?:[.,]\d+)?)\s*(ml|mililitros?|litros?|l)(?![a-zà-ú])/i
function medidaDoTexto(texto, padrao, grande) {
  const achado = padrao.exec(String(texto ?? ''))
  if (!achado) return null
  const [, numero, unidade] = achado
  const emMil = grande.test(unidade)
  const valor = !emMil && /^\d{1,3}\.\d{3}$/.test(numero) ? Number(numero.replace('.', '')) : Number(numero.replace(',', '.'))
  // 1,1 × 1000 dá 1100,0000000000002 em ponto flutuante: quilo arredonda ao grama; grama tem de vir inteiro.
  const naBase = emMil ? Math.round(valor * 1000) : valor
  return Number.isInteger(naBase) && naBase >= PESO_MINIMO_G && naBase <= PESO_MAXIMO_G ? naBase : null
}
const gramasDoTexto = (texto) => medidaDoTexto(texto, PESO, /^(k|q)/i)
export const mililitrosDoTexto = (texto) => medidaDoTexto(texto, VOLUME, /^l/i)
export const gramasDaPorcao = (porcao) => gramasDoTexto(porcao?.peso) ?? gramasDoTexto(porcao?.rotulo)

// O peso de uma porção do prato, para o planejamento: o da porção padrão (ou da primeira) e, em prato
// de um tamanho só, o do texto da porção do item.
export function pesoDeReferenciaDoPrato(prato) {
  const porcoes = prato?.porcoes ?? []
  return porcoes.length > 0
    ? gramasDaPorcao(porcoes.find((p) => p.padrao) ?? porcoes[0])
    : gramasDoTexto(prato?.porcao)
}

// M1.4e (#1552): escolher a porção na produção já traz o peso dela, que é o que faz a receita em peso
// baixar o insumo certo. O que ela digitou fica; só troca o peso que veio da porção anterior.
export function pesoAoEscolherPorcao(pesoAtual, porcaoAnterior, porcaoEscolhida) {
  const digitado = String(pesoAtual ?? '').trim()
  const anterior = gramasDaPorcao(porcaoAnterior)
  if (digitado !== '' && digitado !== String(anterior ?? '')) return digitado
  const novo = gramasDaPorcao(porcaoEscolhida)
  return novo == null ? '' : String(novo)
}

// De onde a tela tira o peso da linha: do tamanho dela ou, no prato sem tamanhos, do texto do prato. Sem
// nada quando falta escolher o tamanho, ou quando o tamanho da linha saiu do cardápio.
export function porcaoDaLinha({ sku, variacaoId }, pratos) {
  const prato = pratos.find((p) => p.sku === sku)
  const tamanhos = prato?.porcoes ?? []
  if (variacaoId || tamanhos.length > 0) return tamanhos.find((v) => v.id === variacaoId)
  return prato && { peso: prato.porcao }
}

// A linha da produção do dia quando ela troca a porção ou o prato. `porcaoDoPeso` anota de onde veio o
// peso, porque o cardápio pode mudar com o lote aberto (#4176): o peso que a tela pôs sai junto com a
// porção, e só o que ela digitou fica. Trocar o prato zera a porção, que era do prato anterior: senão os
// 300 g da porção de um prato ficavam como "digitados" e iam para os 800 g do outro.
export function linhaComPorcao(linha, pratos, variacaoId) {
  const porcaoDoPeso = porcaoDaLinha({ ...linha, variacaoId }, pratos)
  return { ...linha, variacaoId, porcaoDoPeso, pesoPorPorcaoG: pesoAoEscolherPorcao(linha.pesoPorPorcaoG, linha.porcaoDoPeso, porcaoDoPeso) }
}
export const linhaComPrato = (linha, pratos, sku) => linhaComPorcao({ ...linha, sku }, pratos, '')

// Compara o que vai com o que veio: sem mudança, o formulário não manda as porções (null = não mexe).
export const porcoesMudaram = (iniciais, linhas) =>
  JSON.stringify(corpoDasPorcoes(rascunhoDasPorcoes(iniciais))) !== JSON.stringify(corpoDasPorcoes(linhas))

// Prato com porções: o preço e a porção do item acompanham a padrão (o "a partir de" é do EasyStok).
export function resumoDoItem(linhas) {
  const corpo = corpoDasPorcoes(linhas)
  const padrao = corpo.find((p) => p.padrao) ?? corpo[0]
  return padrao ? { preco: padrao.preco, porcao: padrao.peso ?? padrao.rotulo } : null
}
