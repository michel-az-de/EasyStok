import { corpoDaPerda, estornarSaida, lancarPerda, obterPerdas, obterVencidos, resumoDePerdasDaApi, vencidoDaApi } from '../infra/api/producaoApi'
import { criarChaveDeEnvio } from './chaveDeEnvio'
import { moeda } from '../dominio/formato'
import { lerCusto } from './insumos'

// Perdas no modo API (M2.6, #1511). D-M2-02: o motivo vem da lista e "Outro" pede texto; acima de
// R$ 50 o EasyStok devolve 403 e a tela avisa que é do Gerente (D-M2-06). Desfazer é o estorno de
// saída (Gerente). Separado do hook para a prova rodar sem React.
export const MOTIVOS_PERDA = [
  { id: 'Vencido', rotulo: 'Vencido' },
  { id: 'PerdaNoPreparo', rotulo: 'Perda no preparo' },
  { id: 'Doacao', rotulo: 'Doação' },
  { id: 'Degustacao', rotulo: 'Degustação' },
  { id: 'Outro', rotulo: 'Outro' },
]

export const lerResumoDePerdas = async (de, ate) => resumoDePerdasDaApi(await obterPerdas(de, ate))

// #2081 (A5/E7): a API manda `valor: 0` quando o lote não tem custo. Mostrar "R$ 0,00" dizia que a
// perda não custou nada; o certo é dizer que falta o custo e contar quantas perdas ficaram assim.
export const semCusto = (l) => !l.desfeita && Number(l.valor ?? 0) === 0 && Number(l.quantidade ?? 0) > 0
export const perdasSemCusto = (resumo) => (resumo?.lancamentos ?? []).filter(semCusto).length

// #2081 (A16): a descrição que a API monta repete o motivo ("Perda · Perda no preparo"). A linha diz
// o motivo uma vez e só acrescenta a descrição quando ela traz algo a mais.
export function textoDaPerda(l) {
  const rotulo = MOTIVOS_PERDA.find((m) => m.id === l.motivo)?.rotulo ?? l.motivo ?? ''
  const resto = String(l.descricao ?? '').split(' · ').map((p) => p.trim())
    .filter((p) => p && p.toLowerCase() !== 'perda' && p.toLowerCase() !== rotulo.toLowerCase() && p !== l.lote)
    .map((p) => p.startsWith(`${rotulo}: `) ? p.slice(rotulo.length + 2) : p)
  return [rotulo, ...resto].filter(Boolean).join(' · ')
}
export const lerVencidos = async () => ((await obterVencidos()) ?? []).map(vencidoDaApi)

// #2235 (banca B2): o prato aparece com o nome do Cardápio, como nas outras telas. A API de perdas
// devolve o nome do produto de estoque, que nasce em minúsculas para o prato avulso.
export function comNomeDoCardapio(itens = [], pratos = []) {
  const nomes = new Map(pratos.filter((p) => p.produtoId && p.nome).map((p) => [p.produtoId, p.nome]))
  return itens.map((i) => (nomes.has(i.produtoId) ? { ...i, nome: nomes.get(i.produtoId), ehPrato: true } : i))
}

// #2235 (banca 4): o mesmo código de lote em dois tamanhos vira duas linhas; o tamanho as separa.
export function comPorcaoDoLote(vencidos = [], pratos = []) {
  const porcoes = new Map(pratos.flatMap((p) => p.lotes ?? []).filter((l) => l.itemEstoqueId && l.porcao).map((l) => [l.itemEstoqueId, l.porcao]))
  return vencidos.map((v) => (porcoes.has(v.itemEstoqueId) ? { ...v, porcao: porcoes.get(v.itemEstoqueId) } : v))
}

// #2235 (banca B3): "LOT-1 · 600 g · 1 porção · venceu em 17/10 · custo do lote não registrado". Antes era
// "· 1 · venceu há 18 dias · R$ 0,00": número sem unidade e custo zero que parecia de graça.
const dataCurta = (iso) => `${iso.slice(8, 10)}/${iso.slice(5, 7)}`
export function detalheDoVencido(v) {
  const n = Number(v.quantidade ?? 0)
  const quanto = v.ehPrato ? `${n.toLocaleString('pt-BR')} ${n === 1 ? 'porção' : 'porções'}` : n.toLocaleString('pt-BR', { maximumFractionDigits: 3 })
  const quando = v.validade ? `venceu em ${dataCurta(v.validade)}` : `venceu há ${v.diasVencido} ${v.diasVencido === 1 ? 'dia' : 'dias'}`
  const custo = Number(v.valor ?? 0) > 0
    ? moeda(Number(v.valor))
    : 'custo do lote não registrado'
  return [v.lote ?? 'sem lote', v.porcao, quanto, quando, custo].filter(Boolean).join(' · ')
}

export function mensagemDoVencido(v) {
  const n = Number(v.quantidade ?? 0)
  const quanto = v.ehPrato ? `${n.toLocaleString('pt-BR')} ${n === 1 ? 'porção' : 'porções'}` : n.toLocaleString('pt-BR', { maximumFractionDigits: 3 })
  const deQue = v.nome ? ` de ${v.nome}${v.porcao ? ` (${v.porcao})` : ''}` : ''
  const lote = v.lote ? `, lote ${v.lote}` : ''
  return `Perda por vencimento registrada: ${quanto}${deQue}${lote}.`
}

// A quantidade lê como o custo: "1.500" é mil e quinhentos, não 1,5 (console-gestao-1).
const numero = (texto) => lerCusto(texto) ?? NaN

// M1.4c (#1540): o saldo de prato com porções é de cada porção, então a perda diz de qual saiu.
// A chave separa "ainda não escolheu" de "o que ficou sem porção" (estoque antigo).
const SEM_PORCAO = 'sem-porcao'
export const porcoesComSaldo = (prato) => (prato?.porcoes ?? []).filter((s) => s.saldo > 0)
  .map((s) => ({ chave: s.variacaoId ?? SEM_PORCAO, rotulo: s.rotulo, saldo: s.saldo, produtoVariacaoId: s.produtoVariacaoId ?? null }))

export function erroDaPerda({ produtoId, quantidade, motivo, texto, porcoes = [], porcao = '' }) {
  if (!produtoId) return 'Escolha o prato ou o insumo perdido.'
  if (porcoes.length > 0 && !porcoes.some((s) => s.chave === porcao)) return 'Escolha a porção perdida.'
  if (!(numero(quantidade) > 0)) return 'Quantidade perdida maior que zero.'
  if (!MOTIVOS_PERDA.some((m) => m.id === motivo)) return 'Escolha o motivo da perda.'
  if (motivo === 'Outro' && String(texto ?? '').trim().length < 3) return 'Em "Outro", escreva o motivo da perda.'
  return null
}

export function criarGestaoPerdas({ recarregar, aoErro, aoFeito = () => {}, gerarChave, agora }) {
  // #2003 (estoque-09): a mesma perda reenviada depois de uma resposta perdida repete a chave e a API
  // devolve o que já gravou; só uma resposta de sucesso a consome.
  const envio = criarChaveDeEnvio(gerarChave, agora)
  const enviar = async (perda) => {
    const chave = envio.para(corpoDaPerda(perda))
    const r = await lancarPerda(perda, chave)
    envio.confirmar(chave)
    return r
  }

  const gravar = async (chamada, sucesso) => {
    try {
      const r = await chamada()
      aoFeito(sucesso(r))
      return true
    } catch (e) {
      aoErro(e.status === 403 ? (e.codigo === 'PERDA_EXIGE_GERENTE' ? e.message : 'Isso é do Gerente.') : e.message)
      return false
    } finally {
      await recarregar()
    }
  }

  return {
    lancar: async (rascunho) => {
      const erro = erroDaPerda(rascunho)
      if (erro) { aoErro(erro); return false }
      return gravar(() => enviar({
        produtoId: rascunho.produtoId,
        itemEstoqueId: rascunho.itemEstoqueId ?? null,
        produtoVariacaoId: (rascunho.porcoes ?? []).find((s) => s.chave === rascunho.porcao)?.produtoVariacaoId ?? null,
        quantidade: numero(rascunho.quantidade),
        motivo: rascunho.motivo,
        texto: rascunho.motivo === 'Outro' ? String(rascunho.texto).trim() : null,
      }), (r) => `Perda lançada: ${r?.quantidade?.toLocaleString('pt-BR') ?? rascunho.quantidade} de ${rascunho.nome ?? 'item'}.`)
    },
    // Sugestão de lote vencido: lança o lote inteiro como Vencido, só quando ela confirma.
    lancarVencido: (v) => gravar(
      () => enviar({ produtoId: v.produtoId, itemEstoqueId: v.itemEstoqueId, quantidade: v.quantidade, motivo: 'Vencido' }),
      () => mensagemDoVencido(v)),
    desfazer: (lancamento) => gravar(
      () => estornarSaida(lancamento.id, 'Perda desfeita pelo console'),
      () => `Perda de ${lancamento.nome} desfeita.`),
  }
}
