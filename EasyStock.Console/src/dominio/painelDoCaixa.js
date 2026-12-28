// #3574: o painel do Caixa do dia. Tudo aqui é conta derivada do mesmo dia que a API devolve (`api/caixa/dia`) e dos
// seis dias anteriores que a tela já lê para a tabela; nada de número novo da API.
//
// A regra que amarra o painel à tabela dos 7 dias (banca de 01/12): o que "entrou" é o mesmo de `linhaDoFluxo`.
// Linhas da API (pagamentos de pedido e vendas, com o estorno de venda em valor negativo) mais os lançamentos de
// entrada vivos, sem suprimento (só troca o dinheiro de lugar) e sem o lançamento estornado. No dia fechado, conta
// até a hora do fechamento; o que entrou depois vem à parte, como a tabela já mostra.
import {
  TIPOS_MOVIMENTO, diasComMovimento, ehTrocaDeGaveta, instanteDe, linhaDoFluxo, nomeDoMetodoCaixa, normalizarMetodoCaixa,
} from './caixa.js'
import { diaMes } from './aberturaDaLoja.js'
import { dataIsoNoFuso, horaCurta, moeda, partesNoFuso } from './formato.js'

const centavos = (v) => Math.round((Number(v) || 0) * 100)
const reais = (c) => c / 100
export const SEM_FORMA = 'sem-forma'
const ROTULO_SEM_FORMA = 'Sem forma de pagamento'
const rotuloDaForma = (meio) => (meio === SEM_FORMA ? ROTULO_SEM_FORMA : nomeDoMetodoCaixa(meio))

// Linha da API sem forma fica sem forma (#1627); lançamento sem forma é dinheiro, como em `gavetaDoDia`.
const meioDaLinha = (l) => normalizarMetodoCaixa(l.meio) ?? SEM_FORMA
const meioDoMovimento = (m) => normalizarMetodoCaixa(m.meio) ?? 'dinheiro'
const limiteDoDia = (dia) => (dia?.fechado && dia.fechamento?.fechadoEm ? instanteDe(dia.fechamento.fechadoEm) : Infinity)

// Cada entrada do dia com o instante, o valor em centavos e a forma. `depois` é o que passou da hora do fechamento.
export function entradasDoDia(dia) {
  const limite = limiteDoDia(dia)
  const todas = [
    ...(dia?.linhasExtras ?? []).map((l) => ({ ms: instanteDe(l.em), centavos: centavos(l.valor), meio: meioDaLinha(l), origem: l.origem })),
    ...(dia?.movimentos ?? [])
      .filter((m) => m.tipo === TIPOS_MOVIMENTO.ENTRADA && !m.estornadoEm && !ehTrocaDeGaveta(m))
      .map((m) => ({ ms: instanteDe(m.em), centavos: centavos(m.valor), meio: meioDoMovimento(m), origem: 'Lançamento' })),
  ].filter((e) => Number.isFinite(e.ms))
  return {
    entradas: todas.filter((e) => e.ms <= limite),
    depois: todas.filter((e) => e.ms > limite).reduce((s, e) => s + e.centavos, 0),
  }
}

const minutoDoDia = (ms) => { const p = partesNoFuso(ms); return p.horas * 60 + p.minutos }
const temMovimento = (dia) => diasComMovimento([linhaDoFluxo(dia)]) === 1
const ehHojeAberto = (dia, agora) => Boolean(dia?.data) && !dia.fechado && dia.data === dataIsoNoFuso(agora)

// Entradas por hora do relógio da loja, com a média dos dias anteriores que tiveram movimento na mesma hora.
// Caixa esquecido aberto: a sessão soma vários dias e as horas se misturariam; sem gráfico, com a data de início.
export function ritmoPorHora(dia, anteriores = [], agora = Date.now()) {
  if (dia?.esquecidoAberto) return { horas: [], desde: dia.abertoDesde ?? null, pico: null, ultima: null, diasDaMedia: 0, depoisDoFechamento: 0, atual: null, maximo: 0 }
  const { entradas, depois } = entradasDoDia(dia)
  const porHora = new Map()
  for (const e of entradas) {
    const h = partesNoFuso(e.ms).horas
    const atual = porHora.get(h) ?? { centavos: 0, quantos: 0 }
    porHora.set(h, { centavos: atual.centavos + e.centavos, quantos: atual.quantos + (e.centavos > 0 ? 1 : 0) })
  }
  const base = anteriores.filter(temMovimento)
  const somaBase = new Map()
  for (const d of base) {
    for (const e of entradasDoDia(d).entradas) {
      const h = partesNoFuso(e.ms).horas
      somaBase.set(h, (somaBase.get(h) ?? 0) + e.centavos)
    }
  }
  const atual = ehHojeAberto(dia, agora) ? partesNoFuso(agora).horas : null
  const usadas = [...porHora.keys(), ...somaBase.keys(), ...(atual == null || porHora.size === 0 ? [] : [atual])]
  if (usadas.length === 0) return { horas: [], desde: null, pico: null, ultima: null, diasDaMedia: base.length, depoisDoFechamento: reais(depois), atual, maximo: 0 }
  const de = Math.min(...usadas), ate = Math.max(...usadas)
  const horas = []
  for (let h = de; h <= ate; h++) {
    const v = porHora.get(h) ?? { centavos: 0, quantos: 0 }
    horas.push({ hora: h, valor: reais(v.centavos), quantos: v.quantos, media: base.length ? reais(Math.round((somaBase.get(h) ?? 0) / base.length)) : null })
  }
  const comValor = horas.filter((h) => h.valor > 0)
  const pico = comValor.length ? comValor.reduce((a, b) => (b.valor > a.valor ? b : a)) : null
  const ultimaEntrada = entradas.filter((e) => e.centavos > 0).sort((a, b) => b.ms - a.ms)[0]
  return {
    horas,
    desde: null,
    pico,
    ultima: ultimaEntrada ? { em: new Date(ultimaEntrada.ms).toISOString(), valor: reais(ultimaEntrada.centavos) } : null,
    diasDaMedia: base.length,
    depoisDoFechamento: reais(depois),
    atual,
    maximo: Math.max(0, ...horas.map((h) => Math.max(h.valor, h.media ?? 0))),
  }
}

// O que entrou, por forma de pagamento, do maior para o menor; somam o "entrou" do dia.
export function formasDeEntrada(dia) {
  const soma = new Map()
  for (const e of entradasDoDia(dia).entradas) soma.set(e.meio, (soma.get(e.meio) ?? 0) + e.centavos)
  const total = [...soma.values()].reduce((s, v) => s + v, 0)
  if (total <= 0) return []
  return [...soma.entries()]
    .filter(([, v]) => v !== 0)
    .map(([meio, v]) => ({ meio, rotulo: rotuloDaForma(meio), valor: reais(v), parte: v / total }))
    .sort((a, b) => b.valor - a.valor)
}

// Hoje comparado com a média dos dias anteriores com movimento. Com o caixa de hoje aberto, a comparação é até o
// mesmo horário (às 11 h o dia não perde para um dia inteiro); dia fechado ou passado compara o dia inteiro.
const LIMIAR = 0.05
export function comparacaoDoDia(dia, anteriores = [], agora = Date.now()) {
  if (dia?.esquecidoAberto) {
    return { media: null, dias: 0, variacao: null, tom: 'neutro', mesmoHorario: false, texto: `Sessão aberta desde ${dia.abertoDesde ? diaMes(dia.abertoDesde) : 'outro dia'}: soma mais de um dia, sem comparação.` }
  }
  const base = anteriores.filter(temMovimento)
  if (base.length === 0) return { media: null, dias: 0, variacao: null, tom: 'neutro', mesmoHorario: false, texto: 'Sem dias anteriores com movimento para comparar.' }
  const mesmoHorario = ehHojeAberto(dia, agora)
  const corte = minutoDoDia(agora)
  const entrouAte = (d) => (mesmoHorario
    ? entradasDoDia(d).entradas.filter((e) => minutoDoDia(e.ms) <= corte).reduce((s, e) => s + e.centavos, 0)
    : centavos(linhaDoFluxo(d).entrou))
  const media = Math.round(base.reduce((s, d) => s + entrouAte(d), 0) / base.length)
  const hoje = centavos(linhaDoFluxo(dia).entrou)
  const variacao = media > 0 ? (hoje - media) / media : null
  const tom = variacao == null ? 'neutro' : variacao >= LIMIAR ? 'ok' : variacao <= -LIMIAR ? 'perigo' : 'neutro'
  const dias = base.length === 1 ? 'média de 1 dia' : `média de ${base.length} dias`
  const ate = mesmoHorario ? ` até ${horaCurta(new Date(agora).toISOString())}` : ''
  const texto = variacao == null
    ? `${dias}${ate}: ${moeda(reais(media))}`
    : Math.abs(variacao) < LIMIAR
      ? `Em linha com a ${dias}${ate} (${moeda(reais(media))})`
      : `${Math.round(Math.abs(variacao) * 100)}% ${variacao > 0 ? 'acima' : 'abaixo'} da ${dias}${ate} (${moeda(reais(media))})`
  return { media: reais(media), dias: base.length, variacao, tom, mesmoHorario, texto }
}

// Pagamentos e vendas que entraram (sem o estorno) e o valor médio de cada um.
export function pagamentosDoDia(dia) {
  const limite = limiteDoDia(dia)
  const linhas = (dia?.linhasExtras ?? []).filter((l) => l.valor > 0 && instanteDe(l.em) <= limite)
  const total = linhas.reduce((s, l) => s + centavos(l.valor), 0)
  return { quantos: linhas.length, total: reais(total), ticketMedio: linhas.length ? reais(Math.round(total / linhas.length)) : 0 }
}

// A categoria que mais tirou dinheiro no dia (sem sangria, que só leva ao cofre, e sem o estornado).
export function maiorSaida(dia) {
  const soma = new Map()
  for (const m of dia?.movimentos ?? []) {
    if (m.tipo !== TIPOS_MOVIMENTO.SAIDA || m.estornadoEm || ehTrocaDeGaveta(m)) continue
    // Sem categoria, `movimentoDaApi` põe o próprio tipo ("saida") no lugar dela.
    const nome = String(m.categoria ?? '').trim().replace(/^saida$/, '') || 'Sem categoria'
    soma.set(nome, (soma.get(nome) ?? 0) + centavos(m.valor))
  }
  if (soma.size === 0) return null
  const [categoria, valor] = [...soma.entries()].reduce((a, b) => (b[1] > a[1] ? b : a))
  return { categoria, valor: reais(valor), categorias: soma.size }
}

// Média do que entrou nos dias da tabela que tiveram movimento (a mesma regra de `diasComMovimento`).
export function mediaDoFluxo(linhas) {
  const validas = (linhas ?? []).filter((l) => diasComMovimento([l]) === 1)
  if (validas.length === 0) return null
  return reais(Math.round(validas.reduce((s, l) => s + centavos(l.entrou), 0) / validas.length))
}

// --- Filtros da lista de lançamentos -------------------------------------------------------------
const ehEstornado = (m) => Boolean(m.estornadoEm) || (m.origemLinha === 'extra' && m.tipo === 'estorno')
const ehEntrada = (m) => !ehEstornado(m) && (m.origemLinha === 'extra' ? m.valor > 0 : m.tipo === TIPOS_MOVIMENTO.ENTRADA)
const ehSaida = (m) => !ehEstornado(m) && m.origemLinha !== 'extra' && m.tipo === TIPOS_MOVIMENTO.SAIDA
const ehPedido = (m) => m.origemLinha === 'extra' && m.origem === 'Pedido'
const TESTE_DO_TIPO = { entradas: ehEntrada, saidas: ehSaida, pedidos: ehPedido, estornados: ehEstornado }
export const meioDoLancamento = (m) => (m.origemLinha === 'extra' ? meioDaLinha(m) : meioDoMovimento(m))

export function filtrarLancamentos(lista, { tipo = null, hora = null, meio = null } = {}) {
  return (lista ?? []).filter((m) => (!tipo || (TESTE_DO_TIPO[tipo]?.(m) ?? true))
    && (hora == null || partesNoFuso(instanteDe(m.em)).horas === hora)
    && (!meio || meioDoLancamento(m) === meio))
}

export function contagemPorTipo(lista) {
  const l = lista ?? []
  return { todos: l.length, entradas: l.filter(ehEntrada).length, saidas: l.filter(ehSaida).length, pedidos: l.filter(ehPedido).length, estornados: l.filter(ehEstornado).length }
}

// #3586: o filtro escolhido guarda a data do dia; na virada do dia a lista volta inteira.
export const filtroDoDia = (escolha, data) => (escolha?.data === data ? escolha.filtro : {})
export const escolherFiltro = (escolha, data, mudar) => ({
  data, filtro: typeof mudar === 'function' ? mudar(filtroDoDia(escolha, data)) : mudar,
})
// Tipo que ficou sem lançamento (a única saída estornada, por exemplo) sai do filtro guardado: senão a lista
// voltaria sozinha a ele quando chegasse um lançamento novo. Sem mudança, devolve o mesmo objeto.
export const filtroSemTipoOrfao = (filtro, contagem) => (filtro.tipo && !contagem[filtro.tipo] ? { ...filtro, tipo: null } : filtro)
// O gráfico dos 7 dias só desenha com algum dia de movimento: sete traços zerados não dizem nada.
export const semanaTemMovimento = (linhas) => diasComMovimento(linhas) > 0

export const rotuloDaHora = (h) => `${String(h).padStart(2, '0')}h`
export { rotuloDaForma }
