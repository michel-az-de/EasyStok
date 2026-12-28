import { obterEstoqueDoDia, estoqueDoDiaDaApi, listarLotesRecentes, loteDaListaDaApi } from '../infra/api/producaoApi'
import { ajustarSaldoDoItem } from '../infra/api/cardapioApi'
import { lerSessao } from '../infra/api/sessao'
import { FUSO } from '../dominio/formato'
import { criarGestaoPerdas } from './perdas'

// Estoque do dia no modo API (M2.1, #1490). Lê do EasyStok e relê depois de cada ajuste. O ajuste
// é a contagem que ela fez (absoluta) com o motivo, pela rota do prato (#1241), que resolve o produto.
// #2081 (A8, A10): cada lote ganha o id (para reimprimir as etiquetas), a origem, quem registrou e a
// fabricação, lidos da lista de lotes. Sem a lista, o estoque continua servindo, sem esses dados.
export async function lerEstoqueDoDia() {
  const [estoque, lista] = await Promise.all([
    obterEstoqueDoDia(),
    listarLotesRecentes().catch(() => null),
  ])
  const r = estoqueDoDiaDaApi(estoque)
  const porCodigo = new Map((lista ?? []).map(loteDaListaDaApi).map((l) => [l.codigo, l]))
  const usuario = lerSessao()?.usuario?.id ?? null
  return {
    ...r,
    pratos: r.pratos.map((p) => ({
      ...p,
      lotes: p.lotes.map((l) => {
        const daLista = l.codigo ? porCodigo.get(l.codigo) : null
        const doPrato = { ...l, produtoId: p.produtoId }
        return daLista ? { ...doPrato, id: daLista.id, origem: origemDoLote(daLista, usuario), deAparelho: daLista.origem === 'mobile' } : doPrato
      }),
    })),
  }
}

// "Lançado no aparelho por Rosa · fab. 25/10" ou "Lançado por você · fab. 26/10". O aparelho manda o
// nome de quem operou; o console grava o usuário, então só dá para dizer quando foi a própria pessoa.
// #2235 (banca T1-4): a origem em linguagem de loja; "Console" e "Painel" são nomes do sistema.
const ORIGENS = {
  mobile: { sem: 'Lançado no aparelho', com: (quem) => `Lançado no aparelho por ${quem}` },
  producao: { sem: 'Lançado na produção do dia', com: (quem) => `Lançado por ${quem}` },
  web: { sem: 'Lançado pelo cadastro do estoque', com: (quem) => `Lançado por ${quem}` },
  entrada: { sem: 'Entrada de estoque', com: (quem) => `Entrada de estoque por ${quem}` },
}
const diaCurto = (iso) => new Date(iso).toLocaleDateString('pt-BR', { timeZone: FUSO, day: '2-digit', month: '2-digit' })
export function origemDoLote({ origem, operadorNome, operadorUserId, fabricadoEm }, usuarioId = null) {
  const quem = operadorNome?.trim() || (usuarioId && operadorUserId === usuarioId ? 'você' : null)
  const jeito = ORIGENS[origem] ?? null
  const lancado = jeito ? (quem ? jeito.com(quem) : jeito.sem) : (quem ? `Lançado por ${quem}` : null)
  return [lancado, fabricadoEm ? `fab. ${diaCurto(fabricadoEm)}` : null].filter(Boolean).join(' · ') || null
}

// #2235 (banca T1-1): o topo conta o que pede ação. Antes dizia "2 pratos, 2 lotes, 0 alertas" com
// os dois pratos sem porção e os lotes vencidos.
export function resumoDoEstoque(pratos = [], alertas = []) {
  const lotes = pratos.flatMap((p) => p.lotes ?? [])
  return {
    porcoes: pratos.reduce((soma, p) => soma + (Number(p.saldo) || 0), 0),
    vencidos: lotes.filter((l) => l.vencido).length,
    vendasSemSaldo: alertas.length,
  }
}

// #2235 (banca T1-5): o lote vencido diz quando venceu. A validade vem como AAAA-MM-DD.
const dataCurta = (iso) => `${iso.slice(8, 10)}/${iso.slice(5, 7)}`
export function quandoVence(lote) {
  if (!lote?.validade) return 'Sem validade informada'
  // #2258 (auditoria P2): o lote vencido não entra no saldo do prato; sem isso o "1 porção" do lote
  // e o "0 porções" do prato pareciam números sem relação.
  if (lote.vencido) return `Venceu em ${dataCurta(lote.validade)} · fora do saldo`
  if (lote.diasParaVencer === 0) return 'Vence hoje'
  if (lote.diasParaVencer === 1) return 'Vence amanhã'
  return `Vence em ${dataCurta(lote.validade)}`
}

// #2439: a validade do lote na coluna da tabela. Vencido fica em duas linhas: a data com o tom e,
// apagado embaixo, que ele já saiu do saldo.
export function validadeDoLote(lote) {
  if (lote?.vencido && lote.validade) return { texto: `Vencido em ${dataCurta(lote.validade)}`, apoio: 'Fora do saldo', tom: 'atencao' }
  return { texto: quandoVence(lote), apoio: null, tom: lote?.vencendo ? 'atencao' : 'neutro' }
}

// #2439: a situação do prato numa frase só ("Sem saldo · lote vencido"), com o ícone e o tom da pior.
// Sem saldo e sem outra causa é vermelho; com lote vencido ou venda sem saldo é âmbar, porque há o
// que fazer (registrar a perda, ajustar a contagem).
export function situacaoDoPrato(prato) {
  const lotes = prato?.lotes ?? []
  const vencido = lotes.some((l) => l.vencido)
  const partes = [
    prato?.saldo === 0 && 'sem saldo',
    prato?.descoberto > 0 && `${prato.descoberto === 1 ? '1 vendida' : `${prato.descoberto} vendidas`} sem saldo`,
    vencido && 'lote vencido',
    lotes.some((l) => l.vencendo) && 'lote vencendo',
  ].filter(Boolean)
  if (partes.length === 0) return { texto: 'Disponível', tom: 'ok', icone: 'check' }
  const texto = partes.join(' · ')
  const soSemSaldo = partes.length === 1 && prato.saldo === 0
  const soVencendo = partes.length === 1 && !vencido && prato.saldo !== 0 && !(prato.descoberto > 0)
  return { texto: texto[0].toUpperCase() + texto.slice(1), tom: soSemSaldo ? 'perigo' : 'atencao', icone: soSemSaldo ? 'circle-x' : soVencendo ? 'hourglass' : 'alerta' }
}

// #2258 (auditoria P6): "Salvar contagem" parado diz o que falta, em vez de ficar apagado sem explicação.
// Nulo: pode salvar (ou já está salvando).
export function motivoDaContagem({ salvando = false, contagem = '', motivo = '', porPorcao = false, contado = true } = {}) {
  if (salvando) return null
  if (porPorcao && !contado) return 'Escolha a porção que você contou.'
  if (String(contagem).trim() === '') return 'Informe quantas porções você contou.'
  if (!String(motivo).trim()) return 'Informe o motivo do ajuste.'
  return null
}

// #2235 (banca T1-4): o mesmo código leva vários tamanhos; a linha diz qual é.
export const detalheDoLote = (lote) => [
  [lote.codigo ?? 'Sem código', lote.porcao].filter(Boolean).join(' · '),
  lote.origem,
].filter(Boolean).join(' · ')

// #2235 (banca T1-5): só o lote vencido com item de estoque e prato ligado lança a perda na linha.
export const podeRegistrarPerda = (lote) => Boolean(lote?.vencido && lote.itemEstoqueId && lote.produtoId && lote.quantidade > 0)

// #2081 (A8): só o lote que tem etiquetas no EasyStok reimprime. O do aparelho imprime no aparelho.
export const podeReimprimir = (lote) => Boolean(lote?.id) && !lote.deAparelho

export { porcaoQueNaoRepete } from '../dominio/opcoesDoCartao'

// M1.4d (#1542): em prato com porções o saldo é de cada porção, então a contagem também. Só entra
// porção que já tem lote (a contagem cai nos lotes dela; sem lote, quem cria é a produção); o que
// ficou sem porção tem chave própria. No fim vem sempre o prato inteiro, a contagem de antes: é a
// saída para lote de porção que saiu do cardápio e para quando nenhuma porção tem lote.
const SEM_PORCAO = 'sem-porcao'
const PRATO_INTEIRO = 'prato-inteiro'
export function porcoesParaAjuste(prato) {
  // API anterior à contagem por porção ignoraria a porção e contaria o prato inteiro sem avisar.
  if (!prato?.contagemPorPorcao || (prato.porcoes ?? []).length === 0) return []
  return [
    ...prato.porcoes.filter((s) => s.temLote).map((s) => ({
      chave: s.variacaoId ?? SEM_PORCAO, rotulo: s.rotulo, saldo: s.saldo, descoberto: s.descoberto, fisico: s.fisico,
      corpo: s.variacaoId ? { variacaoId: s.variacaoId } : { semPorcao: true },
    })),
    {
      chave: PRATO_INTEIRO, rotulo: 'O prato inteiro, sem separar por porção',
      saldo: prato.saldo, descoberto: prato.descoberto, fisico: prato.fisico, corpo: null,
    },
  ]
}

// A opção em que o formulário abre: a única porção com lote, ou a única com venda sem saldo. Sem
// porção nenhuma com lote, só resta o prato inteiro.
export function porcaoSugerida(opcoes) {
  const porcoes = opcoes.filter((s) => s.corpo)
  if (porcoes.length === 0) return opcoes[0]?.chave ?? ''
  if (porcoes.length === 1) return porcoes[0].chave
  const comVendaSemSaldo = porcoes.filter((s) => s.descoberto > 0)
  return comVendaSemSaldo.length === 1 ? comVendaSemSaldo[0].chave : ''
}

// A contagem é do que está guardado, vencido incluído: é assim que a API reparte entre os lotes.
// O saldo da tela não conta vencido, então o formulário começa pelo guardado e diz quantas são.
export const contagemInicial = (alvo) => (alvo ? alvo.fisico ?? alvo.saldo ?? '' : '')
export const vencidasNaContagem = (alvo) => Math.max((alvo?.fisico ?? 0) - (alvo?.saldo ?? 0), 0)
// #3637: 30 onde havia 3 costuma ser dedo a mais. Pergunta com 10 ou mais porções e o triplo do guardado.
export const contagemForaDoComum = (alvo, contagem) =>
  Number(contagem) >= 10 && Number(contagem) >= 3 * (Number(contagemInicial(alvo)) || 0)

export function criarEstoqueDoDia({ recarregar, aoErro, aoFeito = () => {}, gerarChave, agora }) {
  // A perda do lote vencido sai pelo mesmo caminho da tela de Perdas (chave de envio, aviso do Gerente).
  const perdas = criarGestaoPerdas({ recarregar, aoErro, aoFeito, gerarChave, agora })
  return {
    registrarPerda: (lote) => perdas.lancarVencido({
      produtoId: lote.produtoId, itemEstoqueId: lote.itemEstoqueId, quantidade: lote.quantidade, lote: lote.codigo,
      nome: lote.prato, porcao: lote.porcao, ehPrato: true,
    }),
    ajustar: async (sku, contagem, motivo, { porcoes = [], porcao = '' } = {}) => {
      if (!sku) {
        aoErro('Este produto não está no cardápio: ajuste pelo cadastro do estoque.')
        return false
      }
      // Campo vazio não é zero: Number('') daria 0 e zeraria o saldo sem ela ter contado.
      const texto = String(contagem ?? '').trim()
      const quantidade = Number(texto)
      if (texto === '' || !Number.isFinite(quantidade) || quantidade < 0) {
        aoErro('Informe quantas porções você contou.')
        return false
      }
      if (!motivo?.trim()) {
        aoErro('Diga o motivo do ajuste.')
        return false
      }
      const escolhida = porcoes.find((s) => s.chave === porcao) ?? null
      if (porcoes.length > 0 && !escolhida) {
        aoErro('Escolha a porção que você contou.')
        return false
      }
      try {
        await ajustarSaldoDoItem(sku, quantidade, motivo.trim(), escolhida?.corpo ?? null)
        return true
      } catch (erro) {
        aoErro(erro.message)
        return false
      } finally {
        await recarregar()
      }
    },
  }
}
