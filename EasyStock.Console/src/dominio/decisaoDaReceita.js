import { analisarReceitas, nomeSemTamanho, tamanhoDoTexto, temReceita } from './analiseDeReceitas'
import { decimalBr } from './formato'

// #3556: o que a janela de receita calcula sobre o rascunho. Puro. O custo da unidade vendida e a margem seguem a mesma
// regra da lista (`analiseDeReceitas`). Sem dado seguro, o valor é null com o motivo.
export const MEDIDA = { G: ['massa', 1], Kg: ['massa', 1000], Ml: ['volume', 1], L: ['volume', 1000], Un: ['unidade', 1] }
const FAMILIA = { massa: ['G', 'Kg'], volume: ['Ml', 'L'], unidade: ['Un'] }

export function converterQuantidade(quantidade, de, para) {
  const a = MEDIDA[de], b = MEDIDA[para]
  return a && b && a[0] === b[0] ? quantidade * a[1] / b[1] : null
}

// A lista de unidade mostra a família do insumo. O que está gravado fora dela continua visível: não se apaga dado.
export function unidadesDaFamilia(unidadeDoInsumo, atual) {
  const familia = FAMILIA[MEDIDA[unidadeDoInsumo]?.[0]] ?? Object.keys(MEDIDA)
  return !atual || familia.includes(atual) ? familia : [...familia, atual]
}
export function unidadeAoEscolher(unidadeDoInsumo, atual) {
  const familia = FAMILIA[MEDIDA[unidadeDoInsumo]?.[0]]
  return !familia || familia.includes(atual) ? atual : familia[0]
}

export const linhaVazia = (l) => !l.insumoId && !l.insumo && String(l.quantidade ?? '').trim() === ''

export function decisaoDaReceita({ prato, linhas, porcoes, rendimento, unidadeRendimento, custoTotal, custoPorRendimento }) {
  const sku = prato?.sku ?? 'rascunho'
  const rascunho = { sku, nome: prato?.nome ?? '', linhas, porcoes, rendimento, unidadeRendimento, custoTotal, custoPorRendimento }
  const [a] = analisarReceitas([rascunho], prato ? [prato] : [])
  const motivoDoCusto = a.custo != null ? null
    : a.motivo ?? (!linhas ? 'escolha os insumos' : !(rendimento > 0) ? 'confira o rendimento' : 'custo incompleto')
  return {
    custo: a.custo, preco: a.preco, variosTamanhos: a.variosTamanhos, margem: a.margem, margemPct: a.margemPct,
    cmvPct: a.margem == null ? null : a.custo / a.preco * 100,
    motivo: motivoDoCusto ?? a.motivo,
  }
}

// A margem desejada é só uma conta na tela: não é regra nem é gravada.
export function precoPelaMargem(custo, texto) {
  const limpo = String(texto ?? '').replace('%', '').trim().replace(',', '.')
  if (limpo === '') return { preco: null, erro: null }
  const margem = Number(limpo)
  if (!(margem >= 0 && margem <= 99)) return { preco: null, erro: 'Use uma margem de 0 a 99%.' }
  return { preco: custo == null ? null : custo / (1 - margem / 100), erro: null }
}

// Quantas receitas inteiras o saldo permite. Saldo desconhecido ou unidade que não converte: não afirma nada.
export function receitasQueOEstoquePermite(linhas, insumos) {
  const precisa = new Map()
  for (const linha of linhas) {
    const insumo = insumos.find((i) => i.id === linha.insumoId)
    const quantidade = converterQuantidade(linha.quantidade, linha.unidade, insumo?.unidade)
    if (!insumo || !Number.isFinite(insumo.saldo) || !(quantidade > 0)) return null
    precisa.set(insumo.id, { insumo, quantidade: (precisa.get(insumo.id)?.quantidade ?? 0) + quantidade })
  }
  let menor = null
  for (const { insumo, quantidade } of precisa.values()) {
    const quantas = Math.max(0, Math.floor(insumo.saldo / quantidade + 1e-9))
    if (!menor || quantas < menor.quantas) menor = { quantas, limitante: insumo.nome }
  }
  return menor
}

// Irmão: o mesmo nome sem o tamanho, na mesma grandeza, com receita. Nome e tamanho repetidos não dão oferta.
export function irmaoParaCopiar(sku, receitas = [], pratos = []) {
  const porSku = new Map(pratos.map((p) => [p.sku, p]))
  const itens = analisarReceitas(receitas, pratos).map(({ receita, tamanhos }) => {
    const prato = porSku.get(receita.sku)
    const tamanho = tamanhoDoTexto(prato?.porcao)
    // Com porção cadastrada, o tamanho que chega é o do item, que pode não ser o dela: sem razão segura para copiar.
    if (!tamanho || tamanhos !== 0) return null
    const grupo = `${nomeSemTamanho(receita.nome)}|${tamanho.grandeza}`
    return { receita, texto: prato.porcao, valor: tamanho.valor, grupo, chave: `${grupo}|${tamanho.valor}` }
  }).filter(Boolean)
  const repetido = (item) => itens.filter((i) => i.chave === item.chave).length > 1
  const alvo = itens.find((i) => i.receita.sku === sku)
  if (!alvo || repetido(alvo)) return null
  const [origem] = itens
    .filter((i) => i !== alvo && i.grupo === alvo.grupo && temReceita(i.receita) && i.receita.produtoId && !repetido(i))
    .sort((a, b) => Math.abs(a.valor - alvo.valor) - Math.abs(b.valor - alvo.valor))
  if (!origem) return null
  return {
    sku: origem.receita.sku, produtoId: origem.receita.produtoId, nome: origem.receita.nome,
    tamanho: origem.texto, razao: alvo.valor / origem.valor,
  }
}

// Em peso ou volume a receita copia como está. Em porções, as quantidades seguem a razão dos tamanhos, menos a embalagem.
export function copiaDaReceita(origem, razao, insumos = []) {
  const embalagem = (linha) => insumos.find((i) => i.id === linha.insumoId)?.embalagem === true
  const escalar = origem.unidadeRendimento === 'Un'
  return {
    rendimento: decimalBr(origem.rendimento),
    unidadeRendimento: origem.unidadeRendimento,
    comEmbalagem: origem.linhas.some(embalagem),
    linhas: origem.linhas.map((l) => ({
      ...l,
      quantidade: decimalBr(escalar && !embalagem(l) ? Math.round(l.quantidade * razao * 1e6) / 1e6 : l.quantidade),
    })),
  }
}

export function proximoSemReceita(receitas = [], sku) {
  const depois = receitas.findIndex((r) => r.sku === sku) + 1
  return [...receitas.slice(depois), ...receitas.slice(0, depois)].find((r) => r.sku !== sku && !temReceita(r))?.sku ?? null
}
