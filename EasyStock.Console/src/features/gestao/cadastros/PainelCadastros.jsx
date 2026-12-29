import { useContext, useEffect, useRef, useState } from 'react'
import { useMidia } from '../../../hooks/useMidia'
import { ContextoCatalogo, useAcoes, useAtendimento } from '../../../aplicacao/contextos'
import { anunciarAberturaDeConversa } from '../../../aplicacao/aberturaDeConversa'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { useNovoPedidoDoCliente } from '../../../aplicacao/novoPedidoDoCliente'
import { useConviteDeRecompra } from '../../../aplicacao/conviteDeRecompra'
import { falhaDeEscrita } from '../../../dominio/falha'
import { AvisoDeFalha } from './AvisoDeFalha'
import { useGravacaoDoAjuste, useRascunhoDoAjuste } from '../../../aplicacao/rascunhosDosAjustes'
import { contextoCadastro, obterCadastro, relerListas, salvarCadastro, todosOsCadastros, useContextoVisualCadastro, useDesempenhoDosProdutos, useListaCadastros } from '../../../aplicacao/cadastros'
import { useFotoCliente } from '../../../aplicacao/useFotoCliente'
import { useChegouNaTela } from '../../../hooks/useChegouNaTela'
import { Avatar } from '../../../componentes/Avatar'
import { BarraDeAbas } from '../../../componentes/BarraDeAbas'
import { BarraDeFiltros } from '../../../componentes/BarraDeFiltros'
import { BotaoIcone } from '../../../componentes/BotaoIcone'
import { Explicacao } from '../../../componentes/Explicacao'
import { TopoDaTela } from '../../../componentes/TopoDaTela'
import { DURACAO_COM_ACAO_MS, useAviso } from '../../../componentes/Aviso'
import { Botao } from '../../../componentes/Botao'
import { CampoTexto } from '../../../componentes/Campo'
import { BuscaComSugestoes } from '../../../componentes/BuscaComSugestoes'
import { Combobox } from '../../../componentes/Combobox'
import { Icone } from '../../../componentes/Icone'
import { Pilula } from '../../../componentes/Pilula'
import { BotaoExcel } from '../../../componentes/planilha/BotaoExcel'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { Vazio } from '../../../componentes/Vazio'
import { linkDoConvite, resumoDaRecompra } from '../../../dominio/recompra'
import { avisoDeCelularBr } from '../../../dominio/validacaoDoCadastro'
import { hashDoModulo } from '../../../dominio/modulos'
import { planilhaDeClientes } from '../../../dominio/planilhaDeClientes'
import { clienteDaHash } from '../../../dominio/fichaCliente'
import { conversasDoCliente } from '../../../dominio/conversa'
import { FUSO, moeda, moedaCheia, plural } from '../../../dominio/formato'
import { diasDesde, estagioDoCliente, percentualDoGasto, posicaoDoEstagio, tagsVisiveis } from '../../../dominio/relacionamento'
import { rotuloDaTag } from '../../../dominio/tag'
import { DIAS_PARADA } from '../../../dominio/leituraDoCliente'
import { clienteSemNome, nomeExibido } from '../../../dominio/nomeDoContato'
import { abrirEdicaoCadastro, ATENCAO_DE_PRODUTOS, ordemPorVendas, ordensDaTela, chaveContextoCadastro, emailCadastro, emAtividadeCadastro, filtrarSemCadastro, leituraDaLista, ordemDoCabecalhoNome, ORDENS_CADASTRO, situacaoDaLinha, sortDoNome, TAMANHO_PAGINA_CADASTRO, telefoneCadastro, telefoneNaTela, temProximaPagina, TEXTOS_CADASTRO, TITULOS_CADASTROS } from '../../../dominio/cadastros'
import { CURVAS, numero, porProduto, sinalDoProduto, TENDENCIAS, textoDosDias as diasDaVenda } from '../../../dominio/desempenhoDoProduto'
import { EditorCadastro } from './EditorCadastro'
import { FaixaDeProdutos } from './FaixaDeProdutos'
import { PedirCelularDoPedido } from './CelularDoPedido'
import { useRolagemDaLista } from './rolagemDaLista'
import { CategoriasCadastro } from './CategoriasCadastro'
import { ModelosCadastro } from './ModelosCadastro'
import { MetodosCadastro } from './MetodosCadastro'
import css from './cadastros.module.css'

const FILTROS = [{ valor: '', rotulo: 'Todas' }, { valor: 'ativos', rotulo: 'Ativos' }, { valor: 'inativos', rotulo: 'Inativos' }]
const ABAS_DE_PESSOAS = [['todos', 'Todos'], ['lead', 'Sem pedido'], ['cliente', 'Com pedido'], ['recompra', 'Recompra'], ['sem-cadastro', 'Sem cadastro']].map(([id, rotulo]) => ({ id, rotulo, nome: rotulo }))
// #3241: foto do cliente (ou iniciais) na linha. A foto vem de download autenticado, então só baixa quando a linha chega perto da área visível.
function FotoDaLinha({ nome, fotoUrl }) {
  const ref = useRef(null)
  const foto = useFotoCliente(useChegouNaTela(ref) ? fotoUrl : null)
  return <span ref={ref} className={css.fotoDaLinha}><Avatar nome={nome} foto={foto.url} tamanho="medio" /></span>
}

// #3254 (S2): estágio, gasto, ticket, última compra, sinais e tags da linha. Tudo vem da API (item.relacao); campo ausente
// (API antiga) vira traço, nunca erro. O estágio é o código que a API mandou, sem conta no Console.
// #3281: 4 células em vez de 7. Ticket mora com o gasto, "cliente desde" com a última compra e as tags com os sinais;
// o dado secundário ausente some, só o principal ausente vira traço.
const Traco = () => <span className={css.traco} role="img" aria-label="Sem dado" />
const textoDoPercentual = (p) => (p > 0 && p < 1 ? 'menos de 1%' : `${Math.round(p)}%`)
const textoDosDias = (d) => (d === 0 ? 'hoje' : d === 1 ? 'há 1 dia' : `há ${d} dias`)
function CelulasDaRelacao({ relacao: r = {}, totalDaCarteira }) {
  const estagio = estagioDoCliente(r.estagio), posicao = posicaoDoEstagio(r.estagio)
  const temGasto = Number.isFinite(r.gastoTotal)
  const pct = percentualDoGasto(r.gastoTotal, totalDaCarteira)
  const dias = diasDesde(r.ultimaCompraEm)
  const parada = dias !== null && dias >= DIAS_PARADA && r.compras > 0
  const desde = r.criadoEm && Number.isFinite(Date.parse(r.criadoEm)) ? new Date(r.criadoEm).toLocaleDateString('pt-BR', { month: '2-digit', year: 'numeric', timeZone: FUSO }) : null
  const tags = tagsVisiveis(r.tags)
  return <>
    <td>{estagio ? <div className={css.estagio}><strong>{estagio}</strong>
      <span className={css.passos} role="img" aria-label={`Estágio ${posicao + 1} de 4: ${estagio}`}>{[0, 1, 2, 3].map(i => <i key={i} className={i <= posicao ? css.passoAceso : undefined} />)}</span>
      {r.emRisco && <Pilula tom="aviso" tamanho="inline" titulo="Comprou 2 vezes ou mais e está há 30 dias sem pedir.">Em risco</Pilula>}</div> : <Traco />}</td>
    <td>{temGasto ? <div className={css.gasto}><strong>{r.gastoTotal > 0 ? moedaCheia(r.gastoTotal) : 'Sem gasto ainda'}</strong>
      {Number.isFinite(totalDaCarteira) && <span className={css.trilhoGasto} aria-hidden="true"><i style={{ width: `${r.gastoTotal > 0 && totalDaCarteira > 0 ? Math.max(pct, 2) : 0}%` }} /></span>}
      <span className={css.corridos}>{r.gastoTotal > 0 && totalDaCarteira > 0 && <small>{textoDoPercentual(pct)} do total</small>}
        {Number.isFinite(r.ticketMedio) && r.compras > 0 && <small>valor médio {moedaCheia(r.ticketMedio)}</small>}</span></div> : <Traco />}</td>
    <td>{dias === null && !desde && r.compras !== 0 ? <Traco /> : <div className={parada ? `${css.gasto} ${css.recenciaParada}` : css.gasto}>{dias !== null ? <strong>{parada && <><Icone nome="alerta" tamanho={16} /><span className="sr">{DIAS_PARADA} dias ou mais sem pedir: </span></>}{textoDosDias(dias)}</strong> : r.compras === 0 ? <strong>Sem compra ainda</strong> : <Traco />}{desde && <small>cadastro em {desde}</small>}</div>}</td>
    <td><div className={css.sinais}>
      {r.ocorrenciasAbertas > 0 ? <Pilula tom="perigo" tamanho="inline" titulo={r.ocorrenciasAbertas === 1 ? "1 reclamação ainda aberta." : `${r.ocorrenciasAbertas} reclamações ainda abertas.`}>Reclamação</Pilula>
        : r.ocorrenciasTotal > 0 ? <small>{r.ocorrenciasTotal === 1 ? '1 reclamação resolvida' : `${r.ocorrenciasTotal} reclamações resolvidas`}</small> : null}
      {r.notasTotal > 0 ? <span className={css.selo} title={r.ultimaNota || undefined}><Icone nome="conversa" tamanho={16} />{r.notasTotal === 1 ? '1 nota' : `${r.notasTotal} notas`}</span> : null}
      {tags.length > 0 && <ul className={css.tagsDaLinha}>{tags.slice(0, 3).map(t => <li key={t} className={css.selo} title={rotuloDaTag(t)}>{rotuloDaTag(t)}</li>)}</ul>}
      {!(r.ocorrenciasTotal > 0) && !(r.notasTotal > 0) && !tags.length && <Traco />}</div></td>
  </>
}

// #3299: vendas de 90 dias, curva, última venda e preço com margem. Tudo vem da API (item.desempenho); sem o dado,
// traço. "Sem venda" e "sem custo" são ditos por extenso, porque são a resposta, não a falta dela.
function CelulasDoDesempenho({ d, precoTabela }) {
  if (!d) return <><td><Traco /></td><td><Traco /></td><td><Traco /></td><td>{precoTabela > 0 ? moeda(precoTabela) : <Traco />}</td></>
  const tendencia = TENDENCIAS[d.tendencia]
  const sinal = sinalDoProduto(d)
  const vendeu = d.receita > 0
  // O número principal é o preço cadastrado; a média vendida só entra quando diz outra coisa, ou quando não há cadastrado.
  const cadastrado = d.precoTabela > 0 ? d.precoTabela : null
  const preco = cadastrado ?? (d.precoVendido > 0 ? d.precoVendido : null)
  const media = d.precoVendido > 0 && (cadastrado === null ? 'média vendida' : Math.abs(d.precoVendido - cadastrado) >= 0.01 && `média vendida ${moeda(d.precoVendido)}`)
  // A margem da API é sobre a média vendida: as duas ficam na mesma frase.
  const margem = Number.isFinite(d.margem) ? `margem ${numero(d.margem)}%` : preco && 'sem custo'
  return <>
    <td><div className={css.gasto}>
      <span className={css.primeiroNivel}>
        <strong data-ausente={!vendeu || undefined}>{vendeu ? moedaCheia(d.receita) : 'Sem venda'}</strong>
        {tendencia && <Pilula tom={tendencia.tom} tamanho="inline" titulo={tendencia.titulo} icone={tendencia.icone ?? undefined}>{tendencia.rotulo}</Pilula>}</span>
      {vendeu && <small>{plural(d.pedidos, 'pedido', 'pedidos')} · {numero(d.unidades)} {d.unidades === 1 ? 'vendido' : 'vendidos'}{Number.isFinite(d.ritmoDe30Dias) && ` · previsão ~${numero(d.ritmoDe30Dias)} em 30 dias`}</small>}</div></td>
    <td>{d.curva ? <span className={css.curva} data-curva={d.curva} title={CURVAS[d.curva]}><span aria-hidden="true">{d.curva}</span><span className="sr">{CURVAS[d.curva]}</span></span> : <Traco />}</td>
    <td><div className={css.gasto}>
      <span className={css.primeiroNivel}><strong data-ausente={!d.ultimaVenda || undefined}>{d.ultimaVenda ? diasDaVenda(d.diasSemVender) : 'Nunca vendido'}</strong>
        {sinal && <Pilula tom={sinal.tom} tamanho="inline" titulo={sinal.titulo}>{sinal.rotulo}</Pilula>}</span>
      {d.pedidosNoHistorico > 0 && <small>{plural(d.pedidosNoHistorico, 'pedido', 'pedidos')} no total</small>}</div></td>
    <td><div className={css.gasto}>
      <span className={css.primeiroNivel}><strong data-ausente={!preco || undefined}>{preco ? moeda(preco) : 'Sem preço'}</strong>
        {d.abaixoDaTabela && <Pilula tom="aviso" tamanho="inline" titulo="O preço médio vendido no ano ficou mais de 2% abaixo do preço de cadastro.">Abaixo da tabela</Pilula>}</span>
      {(media || margem) && <small data-explica-o-preco={cadastrado === null || undefined}>{media}{margem && <span className={d.margem < 0 ? css.negativo : undefined}>{media ? `, ${margem}` : margem}</span>}</small>}</div></td>
  </>
}
// #3299: no celular as colunas somem e o essencial vai sob o nome.
function resumoMovelDoProduto(d) {
  // O preço vai na coluna à direita; aqui ficam só as vendas e os sinais.
  if (!d) return ''
  const partes = [d.receita > 0 ? `${moedaCheia(d.receita)} em 90 dias` : 'sem venda em 90 dias', d.curva && `curva ${d.curva}`, sinalDoProduto(d)?.rotulo, d.abaixoDaTabela && 'Abaixo da tabela']
  return partes.filter(Boolean).join(' · ')
}

// Entre 701 e 1100 px somem a curva, a última venda e os sinais do cliente: o dado vai sob o nome.
const dadosDoProduto = (d) => !d ? [] : [d.curva && `curva ${d.curva}`, d.ultimaVenda ? `última venda ${diasDaVenda(d.diasSemVender)}` : !d.nuncaVendeu && 'nunca vendido'].filter(Boolean)
const dadosDoCliente = (r = {}) => [
  !(r.ocorrenciasAbertas > 0) && r.ocorrenciasTotal > 0 && plural(r.ocorrenciasTotal, 'reclamação resolvida', 'reclamações resolvidas'),
  r.notasTotal > 0 && plural(r.notasTotal, 'nota', 'notas'), ...tagsVisiveis(r.tags).slice(0, 3).map(rotuloDaTag)].filter(Boolean)

const ICONE = { clientes: 'usuarios', produtos: 'package', fornecedores: 'empresa', bancos: 'banco' }
const CHAVE_LEITURA = { produtos: 'verCadastrosProdutos', categorias: 'verCadastrosProdutos', fornecedores: 'verCadastrosFornecedores', bancos: 'verCadastrosFinanceiros', pagamentos: 'verCadastrosFinanceiros' }
const CHAVE_EDICAO = { produtos: 'editarCadastrosProdutos', fornecedores: 'editarCadastrosFornecedores', bancos: 'gerenciarCadastrosFinanceiros' }
const nome = (c) => nomeExibido({ nome: c.nome || c.contatoInformado?.nome, telefone: telefoneCadastro(c) })
// #2457 (U2): telefone na máscara da tela, não no E.164 que a API grava.
const telefone = (item) => telefoneNaTela(telefoneCadastro(item))
const SEM_RESTRICOES = []
const ID_MOTIVO_NOVO_PEDIDO = 'cadastros-motivo-novo-pedido'
const LISTA_NAO_CARREGOU = { clientes: 'Os clientes não carregaram.', produtos: 'Os produtos não carregaram.', fornecedores: 'Os fornecedores não carregaram.', bancos: 'As contas não carregaram.' }

export function PainelCadastros({ tela, respostas, impressao, aoAbrirConversa }) {
  const { selecionada, conversas } = useAtendimento()
  const [contextoFixado, fixarContexto] = useState(undefined)
  const [contextoDaConsulta, fixarConsulta] = useState(undefined)
  const { acoes } = useAcessoModulos()
  const contexto = contextoCadastro()
  const permitida = !CHAVE_LEITURA[tela] || acoes[CHAVE_LEITURA[tela]] === true
  if (!permitida) return <Vazio titulo="Esta área precisa de outro acesso">Peça à pessoa responsável pelos cadastros para conferir estes dados.</Vazio>
  if (tela === 'modelos') return <ModelosCadastro contexto={contexto} respostas={respostas} impressao={impressao} />
  if (tela === 'pagamentos') return <MetodosCadastro contexto={contexto} />
  if (tela === 'categorias') return <CategoriasCadastro contexto={contexto} />
  const contextoAtivo = contextoFixado === undefined ? contextoDaConsulta : contextoFixado
  const conversa = contextoAtivo === undefined || contextoAtivo?.id === selecionada?.id ? selecionada : contextoAtivo
  return <ListaCadastro key={`${tela}:${contexto.identidade}:${conversa?.id ?? 'geral'}`} tela={tela} contexto={contexto} conversa={conversa} conversas={conversas} acoes={acoes}
    aoFixarContexto={fixar => fixarContexto(fixar ? conversa ?? null : undefined)} aoFixarConsulta={() => fixarConsulta(conversa ?? null)} aoAbrirConversa={aoAbrirConversa} />
}

function ListaCadastro({ tela, contexto, conversa, conversas, acoes, aoFixarContexto, aoFixarConsulta, aoAbrirConversa }) {
  const { selecionar, relerClienteDaConversa, abrirConversaDoCliente } = useAcoes()
  const { conta } = useAcessoModulos()
  // #2734: as restrições do catálogo destacam a tag de restrição no editor, como na Ficha. A lista de cadastros
  // funciona sem o catálogo; só o destaque depende dele, por isso a leitura não exige o provider.
  const restricoes = useContext(ContextoCatalogo)?.restricoes ?? SEM_RESTRICOES
  const chave = chaveContextoCadastro(tela, conversa?.id)
  const [editor, guardarEditor] = useRascunhoDoAjuste(chave)
  const [memoria, guardarVisual] = useContextoVisualCadastro(chave, contexto.identidade, { busca: '', pagina: 1, filtro: '', tipo: 'todos', ordem: '', atencao: '', posicao: 0 })
  const { busca, pagina, filtro, tipo, ordem: ordemGuardada = '', atencao: atencaoGuardada = '' } = memoria
  // #3303: números, ordens por vendas e filtros da faixa são de quem edita produtos (Operador com Cardápio), a porta da API.
  const comDesempenho = tela === 'produtos' && acoes[CHAVE_EDICAO.produtos] === true
  const ordem = tela === 'produtos' && !comDesempenho && ordemPorVendas(tela, ordemGuardada) ? '' : ordemGuardada
  const atencao = comDesempenho ? atencaoGuardada : ''
  const definir = (valores) => {
    const { editor: novoEditor, ...visuais } = valores
    if (Object.hasOwn(valores, 'editor')) guardarEditor(novoEditor)
    if (['busca', 'pagina', 'filtro', 'tipo', 'ordem', 'atencao'].some(campo => Object.hasOwn(visuais, campo))) aoFixarConsulta()
    if (Object.keys(visuais).length) guardarVisual({ ...memoria, ...visuais })
  }
  const soLeads = tela === 'clientes' && tipo === 'sem-cadastro'
  // #2946: a lista de recompra é do modo API (a tag mora na API); a ordem é fixa, quem espera há mais tempo vem primeiro.
  const emRecompra = tela === 'clientes' && tipo === 'recompra' && Boolean(abrirConversaDoCliente)
  const abas = abrirConversaDoCliente ? ABAS_DE_PESSOAS : ABAS_DE_PESSOAS.filter(a => a.id !== 'recompra')
  // #2871: aberto o pedido no Atendimento, a ficha fecha; voltar a Clientes não a reabre como rascunho.
  const novoPedido = useNovoPedidoDoCliente({ aoAbrir: () => { pedirCelular(null) } })
  const podeNovoPedido = tela === 'clientes' && !soLeads && novoPedido.disponivel
  // #2930: cliente sem telefone pede o celular antes de abrir o pedido, em vez de parar no erro do topo.
  const [celularDe, pedirCelular] = useState(null)
  const filtrosDaLista = { busca, filtro: emRecompra ? '' : filtro, ordem: emRecompra ? 'sem-comprar' : ordem, atencao, relacionamento: emRecompra ? 'recompra' : tela === 'clientes' && ['lead', 'cliente'].includes(tipo) ? tipo : '' }
  const consulta = useListaCadastros(tela, { ...filtrosDaLista, pagina }, contexto, !soLeads)
  // #3076: o sucesso vai ao Aviso, que some sozinho; só o que pede ação (endereço não gravado) fica na tela.
  const avisoDaTela = useAviso()
  // Orientação ("Volte à conversa…") pede leitura: fica o tempo do aviso com ação.
  const avisar = (texto, { orienta = false } = {}) => avisoDaTela.mostrar({ texto, tom: 'sucesso', ...(orienta ? { duracao: DURACAO_COM_ACAO_MS } : {}) })
  const [pendencia, anotarPendencia] = useState(null)
  const recompra = useConviteDeRecompra({ aoMudar: () => consulta.recarregar() })
  const [reversao, prepararReversao] = useState(null)
  const [desfazendo, iniciarDesfazer] = useGravacaoDoAjuste(`cadastros:bancos:${reversao?.id}`)
  const [abrindo, abrir] = useState(null)
  const [naoAbriu, anotarNaoAbriu] = useState(null)
  const [erro, falhar] = useState(null)
  const pedido = useRef(null)
  const tabela = useRef(null)
  const podeEditar = !CHAVE_EDICAO[tela] || acoes[CHAVE_EDICAO[tela]] === true
  const leads = filtrarSemCadastro(conversas ?? [], busca)
  const lista = soLeads ? leads : consulta.itens
  const comRelacao = tela === 'clientes' && !soLeads
  // Nessa largura as colunas de sinais somem (CSS): o que elas dizem vai junto do nome.
  const semColunaDeSinais = useMidia('(min-width: 701px) and (max-width: 1100px)')
  const desempenho = useDesempenhoDosProdutos(contexto, consulta.revisao, comDesempenho)
  const indice = porProduto(desempenho.desempenho)
  const leitura = leituraDaLista(consulta, soLeads)
  // #2495 (S1, I6): a busca de produto usa outra rota, sem ordem; ali a escolha fica parada.
  const ordenavel = !soLeads && !emRecompra && Boolean(ORDENS_CADASTRO[tela]) && !(tela === 'produtos' && busca.trim())
  const comFiltro = Boolean(filtro) || tipo !== 'todos' || (tela === 'produtos' && Boolean(atencao))
  // Fornecedores e contas sem nada cadastrado: só o vazio, sem filtros nem rodapé.
  // A lista só muda quando chega resposta: guarda se ela veio sem busca nem filtro. Apagar a busca, por si, não prova que não há nada.
  const [resposta, anotarResposta] = useState({ itens: null, semRecorte: false })
  if (resposta.itens !== consulta.itens) anotarResposta({ itens: consulta.itens, semRecorte: !consulta.busca && !comFiltro })
  const nadaCadastrado = (tela === 'fornecedores' || tela === 'bancos') && !['carregando', 'falhou'].includes(leitura) && lista.length === 0 && !busca && !comFiltro && resposta.semRecorte
  // Vazio sem busca nem filtro: a tela inteira ou a aba (Recompra e Sem cadastro). Ganha ícone e dispensa o rodapé que só contaria zero.
  const semNinguem = nadaCadastrado || ((soLeads || (emRecompra && !consulta.busca && pagina === 1)) && !['carregando', 'falhou'].includes(leitura) && lista.length === 0 && !busca)
  // #3303: o contador da faixa filtra a lista; a busca de texto vai por outra rota, então um tira o outro.
  const filtrarAtencao = (valor) => definir({ atencao: valor, filtro: '', pagina: 1, posicao: 0, ...(valor ? { busca: '' } : {}) })
  const ordenar = (valor) => definir({ ordem: valor, pagina: 1, posicao: 0 })
  const naTela = useRef(true)
  useEffect(() => { naTela.current = true; return () => { naTela.current = false; pedido.current?.abort() } }, [])
  // A última pessoa da última página saiu da lista: volta para a página que ainda existe.
  const paginas = Math.max(1, Math.ceil(consulta.total / TAMANHO_PAGINA_CADASTRO))
  useEffect(() => { if (!soLeads && !consulta.carregando && !consulta.erro && pagina > paginas) guardarVisual({ ...memoria, pagina: paginas, posicao: 0 }) }, [consulta.carregando])
  // #2792: uma rolagem só, a da página; a posição da lista é a dela.
  useRolagemDaLista(tabela, { posicao: memoria.posicao, aoRolar: posicao => definir({ posicao }), pronto: !consulta.carregando, comLista: lista.length > 0 })

  const abrirConversa = (id) => { selecionar(id); window.location.hash = hashDoModulo('atendimento', 'balcao'); anunciarAberturaDeConversa(id); aoAbrirConversa?.(id) }
  async function editar(item) {
    if (abrindo || desfazendo) return
    prepararReversao(null)
    aoFixarContexto(true)
    falhar(null); anotarNaoAbriu(null); novoPedido.cancelar(); novoPedido.limparErro(); abrir(item.id ?? item.produtoId)
    const abortar = new AbortController(); pedido.current = abortar
    try {
      const dados = tela === 'bancos' ? abrirEdicaoCadastro(tela, item) : await obterCadastro(tela, item.id ?? item.produtoId, contexto, abortar.signal)
      if (!abortar.signal.aborted) definir({ editor: { dados, inicial: dados, ...(tela === 'clientes' && item.relacao ? { relacao: item.relacao } : {}) } })
    } catch (e) { if (!abortar.signal.aborted) { anotarNaoAbriu({ item, e }); aoFixarContexto(false) } }
    finally { if (!abortar.signal.aborted) abrir(null) }
  }
  const novo = () => {
    if (desfazendo) return
    prepararReversao(null)
    aoFixarContexto(true)
    pedido.current?.abort(); abrir(null); novoPedido.cancelar(); novoPedido.limparErro()
    const dados = { nome: '', tipoPessoa: 'fisica', tipo: tela === 'bancos' ? 'corrente' : 'Alimento', status: 'Inativo', ativo: true, requestId: crypto.randomUUID() }
    definir({ editor: { dados, inicial: dados, ...(tela === 'clientes' && conversa && !conversa.clienteId ? { origemConversa: { id: conversa.id, vinculoRevisao: conversa.vinculoRevisao ?? 0 } } : {}) } })
  }
  // #2734 (C-11): a Ficha do Atendimento não relê a pessoa sozinha. Toda conversa carregada desse cliente relê o
  // cadastro, não só a que está selecionada; a do contexto entra também quando o cadastro nasceu dela (sem vínculo).
  // A leitura pedida é nova: a que já estava em voo pode ter saído do servidor antes da gravação.
  const relerConversasDoCliente = (clienteId) => {
    if (tela !== 'clientes') return
    const alvos = new Set(conversasDoCliente(conversas, clienteId))
    if (conversa && conversa.clienteId === clienteId) alvos.add(conversa.id)
    alvos.forEach(id => relerClienteDaConversa?.(id))
  }
  const salvo = ({ anterior, atual, aviso } = {}) => {
    prepararReversao(tela === 'bancos' && anterior?.id && atual?.id === anterior.id && Number.isInteger(atual.revisao)
      ? { ...anterior, revisao: atual.revisao, requestId: crypto.randomUUID() } : null)
    definir({ editor: null }); aoFixarContexto(false); const volta = editor?.origemConversa ? ' Volte à conversa e confira o vínculo com a pessoa.' : ''
    // #4133: com ela em outra tela, o aviso diz de quem é, para não parecer o cadastro que ela preenche agora. Editar volta sem corpo.
    const quem = naTela.current ? '' : (atual?.nome ?? editor?.dados.nome)?.trim()
    anotarPendencia(aviso ? aviso + volta : null); if (!aviso) avisar(`${quem ? `Cadastro de ${quem} salvo.` : 'Cadastro salvo.'}${volta}`, { orienta: Boolean(volta) }); relerListas(tela)
    relerConversasDoCliente(editor?.dados.id)
  }
  // #2495 (S2): inativar ou reativar fecha o editor, avisa e relê a lista (e as conversas desse cliente).
  const atividadeAlternada = (mensagem) => {
    definir({ editor: null }); aoFixarContexto(false); avisar(mensagem); consulta.recarregar()
    relerConversasDoCliente(editor?.dados.id)
  }
  // #2734: a Ficha do Atendimento abre o cadastro completo por `#/m/cadastros/clientes/<id>`. O id sai do endereço
  // depois de lido. Outro cadastro aberto com mudança por salvar, ou com nota ou tag sendo escrita, não é trocado:
  // o pedido espera a pessoa salvar ou descartar.
  const [daRota, pedirDaRota] = useState(() => (tela === 'clientes' ? clienteDaHash(window.location.hash) : null))
  const [rascunhoNoRelacionamento, marcarRascunho] = useState(false)
  const editorAlterado = Boolean(editor) && (rascunhoNoRelacionamento || JSON.stringify(editor.dados) !== JSON.stringify(editor.inicial))
  useEffect(() => {
    if (tela !== 'clientes') return undefined
    const ler = () => pedirDaRota(clienteDaHash(window.location.hash))
    window.addEventListener('hashchange', ler)
    return () => window.removeEventListener('hashchange', ler)
  }, [tela])
  useEffect(() => {
    if (!daRota || abrindo || desfazendo) return
    const aberto = editor?.dados.id
    if (editor && aberto !== daRota && editorAlterado) return
    pedirDaRota(null)
    window.history.replaceState(null, '', hashDoModulo('cadastros', 'clientes'))
    if (aberto !== daRota) editar({ id: daRota })
  }, [daRota, editor, abrindo, desfazendo, rascunhoNoRelacionamento])
  async function desfazer() {
    if (!reversao || !podeEditar) return
    const concluir = iniciarDesfazer(); if (!concluir) return
    falhar(null)
    try {
      await salvarCadastro('bancos', reversao, contexto)
      prepararReversao(null); avisar(`Edição desfeita somente na conta ${reversao.nome}. As alterações dos outros cadastros foram mantidas.`); consulta.recarregar()
    } catch (e) {
      if (e.status === 409) prepararReversao(null)
      falhar(e.status === 409 ? 'A conta mudou depois desta edição. Nada foi desfeito. Abra o cadastro para conferir a versão atual.' : falhaDeEscrita('A edição não foi desfeita.', e))
    } finally { concluir() }
  }
  const rotuloDoNovo = tela === 'clientes' && conversa && !conversa.clienteId ? 'Cadastrar pessoa da conversa' : TEXTOS_CADASTRO[tela].novo
  const botaoNovo = podeEditar && !soLeads && <Botao variante="primario" icone="mais" onClick={novo}>{rotuloDoNovo}</Botao>
  return <section className={css.painel} aria-label={TITULOS_CADASTROS[tela]}>
    <TopoDaTela titulo={TITULOS_CADASTROS[tela]}>
      {!soLeads && <BotaoIcone rotulo="Atualizar" icone="refresh-cw" dica={consulta.carregando ? 'Atualizando…' : 'Atualizar'} disabled={consulta.carregando} onClick={consulta.recarregar} />}
      {/* #3627: a planilha de clientes leva o filtro inteiro (todas as páginas), não só a página da tela. */}
      {tela === 'clientes' && !soLeads && <BotaoExcel rotulo="Exportar os clientes do filtro para Excel" disabled={consulta.carregando || lista.length === 0} motivo={!consulta.carregando && lista.length === 0 ? 'Nenhum cliente na lista para exportar.' : undefined}
        planilha={async () => { const coleta = await todosOsCadastros('clientes', filtrosDaLista, contexto); return planilhaDeClientes(coleta.itens, coleta) }} />}
      {/* #3281: os limites do estágio são os da API (spec 3237, seção 4, item 1); mudou lá, muda aqui. */}
      {comRelacao && <Explicacao rotulo="Como ler o estágio e o gasto"><p>Estágio é quantas vezes a pessoa comprou. Sem pedido: nenhuma. Primeira compra: 1. Recorrente: 2 a 4. Fiel: 5 ou mais. Em risco: 2 compras ou mais e 30 dias sem pedir.</p><p>A barra é a parte dela no gasto de todos os clientes. Valor médio é quanto ela costuma gastar por compra.</p><p>Sinais são notas, tags e reclamações.</p><p>Recompra: quem comprou 2 vezes ou mais e está há 30 dias sem pedir. Compra cancelada, rascunho ou reserva sem pagamento não conta.</p></Explicacao>}
      {!nadaCadastrado && botaoNovo}
    </TopoDaTela>
    {conversa && <div className={css.contexto}><Icone nome="conversa" tamanho={20} /><span>Atendimento de <strong>{nome(conversa)}</strong></span>
      <Botao variante="texto" onClick={() => abrirConversa(conversa.id)}>Voltar à conversa</Botao>
      {tela === 'clientes' && conversa.clienteId && <Botao disabled={Boolean(abrindo)} onClick={() => editar({ id: conversa.clienteId })}>Conferir cadastro</Botao>}
      {tela === 'clientes' && !conversa.clienteId && podeEditar && <Botao onClick={novo}>Preencher novo cadastro</Botao>}
    </div>}
    {pendencia && <div className={css.erro} role="alert"><p>{pendencia}</p><Botao onClick={() => anotarPendencia(null)}>Entendi</Botao></div>}
    {emRecompra && recompra.convite && <div className={css.contexto} role="status"><span>Convite aberto para <strong>{recompra.convite.nome}</strong>. Sai da lista por 30 dias.</span><Botao variante="texto" onClick={recompra.desfazer} aria-label={`Desfazer o convite de ${recompra.convite.nome}`}>Desfazer</Botao></div>}
    {emRecompra && recompra.erro && <div className={css.erro} role="alert"><p>{falhaDeEscrita(recompra.erro, recompra.falha)}</p><Botao onClick={recompra.limparErro}>Entendi</Botao></div>}
    {reversao && podeEditar && <div className={css.contexto}><span>Desfazer restaura somente a edição da conta <strong>{reversao.nome}</strong> e registra uma nova alteração.</span><Botao disabled={desfazendo} onClick={desfazer}>{desfazendo ? 'Desfazendo…' : 'Desfazer edição desta conta'}</Botao></div>}
    {novoPedido.falha && !editor && !celularDe && <div ref={novoPedido.refDoErro} tabIndex={-1} className={css.erro} role="alert"><p>{novoPedido.falha}</p><Botao onClick={novoPedido.limparErro}>Entendi</Botao></div>}
    {erro && <div className={css.erro} role="alert"><p>{erro}</p><Botao onClick={() => { falhar(null); consulta.recarregar() }}>Entendi</Botao></div>}
    {naoAbriu && <AvisoDeFalha oQue={tela === 'clientes' ? 'A ficha não abriu.' : 'O cadastro não abriu.'} erro={naoAbriu.e} aoRepetir={() => editar(naoAbriu.item)} aoAtualizar={() => { anotarNaoAbriu(null); consulta.recarregar() }} aoFechar={() => anotarNaoAbriu(null)} />}
    {consulta.erro && <AvisoDeFalha oQue={LISTA_NAO_CARREGOU[tela]} erro={consulta.falha ?? consulta.erro} aoRepetir={consulta.recarregar} />}
    <div className={css.superficie}>
      {/* #2792: abas de verdade (tablist, aria-selected e setas), como em Modelos. */}
      {tela === 'clientes' && <div className={css.topoDasAbas}><BarraDeAbas className={css.abasDaTela} rotulo="Tipos de cadastro" abas={abas} ativa={tipo} aoTrocar={valor => definir({ tipo: valor, pagina: 1, filtro: '', posicao: 0 })} idPainel="cadastros-painel" prefixoId="cadastros-aba" />
      </div>}
      <div id="cadastros-painel" className={css.conteudo} role={tela === 'clientes' ? 'tabpanel' : undefined} aria-labelledby={tela === 'clientes' ? `cadastros-aba-${tipo}` : undefined}>
      {comDesempenho && ATENCAO_DE_PRODUTOS[atencao] && <div className={css.contexto}><output>Mostrando só os produtos <strong>{ATENCAO_DE_PRODUTOS[atencao]}</strong>.</output><Botao variante="texto" onClick={() => filtrarAtencao('')}>Mostrar todos</Botao></div>}
      {/* #3193: loja desligada, o motivo aparece uma vez aqui e cada "Novo pedido" da lista aponta para ele. */}
      {podeNovoPedido && novoPedido.motivo && lista.length > 0 && <p id={ID_MOTIVO_NOVO_PEDIDO} className={css.contexto} role="status">{novoPedido.motivo}</p>}
      {!nadaCadastrado && <BarraDeFiltros>
        {soLeads ? <CampoTexto rotulo="Buscar" type="search" data-lupa placeholder="Nome ou telefone" value={busca} onChange={e => definir({ busca: e.target.value, pagina: 1, posicao: 0 })} /> : <BuscaComSugestoes placeholder={TEXTOS_CADASTRO[tela].busca} valor={busca} aoMudar={valor => definir({ busca: valor, pagina: 1, posicao: 0, ...(valor.trim() ? { atencao: '' } : {}) })} carregando={consulta.carregando}
          opcoes={consulta.busca === busca ? lista.slice(0, 6).map(item => ({ id: item.id ?? item.produtoId, rotulo: nome(item), descricao: telefone(item) || emailCadastro(item) || item.marca || item.instituicao, item })) : []} aoEscolher={editar} />}
        {!soLeads && !emRecompra && ['clientes', 'produtos', 'fornecedores'].includes(tela) && <Combobox rotulo="Situação" valor={filtro} opcoes={FILTROS} disabled={tela === 'produtos' && Boolean(ATENCAO_DE_PRODUTOS[atencao])} aoMudar={valor => definir({ filtro: valor, pagina: 1, posicao: 0 })} />}
        {!soLeads && !emRecompra && ORDENS_CADASTRO[tela] && <Combobox rotulo="Ordem" valor={ordem} opcoes={ordensDaTela(tela, comDesempenho)} disabled={!ordenavel} aoMudar={ordenar} />}
      </BarraDeFiltros>}
      {/* A faixa de números fica sempre abaixo dos filtros. */}
      {comDesempenho && <FaixaDeProdutos desempenho={desempenho.desempenho} carregando={desempenho.carregando} erro={desempenho.erro} aoTentar={desempenho.tentar} atencao={atencao} aoFiltrar={filtrarAtencao} />}
      {leitura === 'carregando' && lista.length === 0 ? <EsqueletoDeLista linhas={6}>Carregando cadastros…</EsqueletoDeLista> : leitura === 'falhou' ? null : lista.length === 0 ? <Vazio titulo={busca ? 'Nenhum resultado para esta busca' : emRecompra ? 'Ninguém para chamar agora' : soLeads ? 'Nenhum contato sem cadastro nesta lista de conversas' : comFiltro ? 'Nenhum cadastro com estes filtros' : TEXTOS_CADASTRO[tela].semItens}
        icone={semNinguem ? ICONE[tela] : undefined} centro={semNinguem}
        acao={nadaCadastrado ? botaoNovo || undefined : busca ? <Botao onClick={() => definir({ busca: '', pagina: 1, posicao: 0 })}>Limpar busca</Botao> : comFiltro && !soLeads && !emRecompra ? <Botao onClick={() => definir({ busca: '', filtro: '', tipo: 'todos', atencao: '', pagina: 1, posicao: 0 })}>Limpar filtros</Botao> : undefined}>
        {busca ? 'Tente outro nome ou contato.' : emRecompra ? 'Aparece aqui quem já comprou 2 vezes ou mais e está há 30 dias sem pedir.' : soLeads ? 'As pessoas que ainda não têm cadastro aparecem aqui ao chegar no Atendimento.' : comFiltro ? (tela === 'clientes' ? 'Tente outra aba ou situação.' : atencao ? 'Nenhum produto com este sinal agora.' : 'Tente outra situação.') : TEXTOS_CADASTRO[tela].vazio}</Vazio> : <div ref={tabela} className={css.lista} aria-busy={leitura === 'carregando'}>
        <table className={`${css.fichas} ${comRelacao ? css.comRelacao : comDesempenho ? css.comDesempenho : css.simples} ${emRecompra ? css.comConvite : tela === 'produtos' ? css.deProdutos : ''}`}><caption className="sr">{TITULOS_CADASTROS[tela]}</caption><thead><tr>{ordenavel ? <th scope="col" aria-sort={sortDoNome(tela, ordem)}><button type="button" className={css.ordenar} onClick={() => ordenar(ordemDoCabecalhoNome(tela, ordem))}>{tela === 'produtos' ? 'Produto' : 'Nome'}<Icone nome={({ ascending: 'arrow-up', descending: 'arrow-down' })[sortDoNome(tela, ordem)] ?? 'arrow-up-down'} tamanho={16} /></button></th>
          : <th scope="col">{tela === 'produtos' ? 'Produto' : tela === 'bancos' ? 'Conta' : 'Nome'}</th>}{comRelacao ? ['Estágio', 'Gasto', 'Última compra', 'Sinais'].map(t => <th key={t} scope="col">{t}</th>) : comDesempenho ? ['Vendas em 90 dias', 'Curva do ano', 'Última venda', 'Preço'].map(t => <th key={t} scope="col">{t}</th>) : <th scope="col">{tela === 'produtos' ? 'Preço' : tela === 'bancos' ? 'Instituição' : 'Contato'}</th>}<th scope="col"><span className="sr">Ações</span></th></tr></thead><tbody>{lista.map(item => {
          const id = item.id ?? item.produtoId
          const c = soLeads ? item : (conversas ?? []).find(c => c.clienteId === id)
          const situacao = situacaoDaLinha(tela, item, soLeads)
          const sinal = !semColunaDeSinais ? null : comRelacao ? (item.relacao?.ocorrenciasAbertas > 0 ? { tom: 'perigo', rotulo: 'Reclamação' } : null)
            : comDesempenho ? sinalDoProduto(indice.get(id)) : null
          const semColuna = !semColunaDeSinais ? [] : comRelacao ? dadosDoCliente(item.relacao) : comDesempenho ? dadosDoProduto(indice.get(id)) : []
          // #3281: sem nome de verdade, o telefone formatado é o nome e ganha o selo "Sem nome" (#2232); não se repete embaixo.
          const semNome = comRelacao && clienteSemNome({ nome: item.nome || item.contatoInformado?.nome, telefone: telefoneCadastro(item) })
          const link = emRecompra ? linkDoConvite(telefoneCadastro(item), nome(item) === 'Contato sem nome' ? '' : nome(item), conta?.casa) : null
          // #2457 (U9): a linha inteira abre o cadastro; o botão Editar continua sendo o alvo do teclado.
          return <tr key={id} className={soLeads ? undefined : css.clicavel} onClick={soLeads ? undefined : e => { if (!e.target.closest('button, a')) editar(item) }}>
            <td><div className={css.identidade}>{tela === 'clientes' ? <FotoDaLinha nome={nome(item)} fotoUrl={item.fotoUrl} /> : <span className={css.icone}><Icone nome={ICONE[tela]} tamanho={20} /></span>}<div>{comRelacao ? <span className={css.nomeDaLinha}><button type="button" className={css.nomeFicha} disabled={Boolean(abrindo)} onClick={() => editar(item)} aria-label={`Abrir ficha de ${nome(item)}`}>{abrindo === id ? 'Abrindo…' : nome(item)}</button>{semNome && <span className={css.selo}>Sem nome</span>}{podeNovoPedido && emAtividadeCadastro(item) && novoPedido.comecado(id) && <span className={`${css.selo} ${css.pedidoComecado}`}>Pedido começado</span>}</span> : <strong>{nome(item)}</strong>}<span className={css.corridos}><small>{soLeads ? item.canal : emRecompra ? (Number.isFinite(item.relacao?.compras) ? plural(item.relacao.compras, 'compra', 'compras') : resumoDaRecompra(item.orderCount, item.lastOrderAt)) : item.nomeFantasia || item.marca || item.contato || item.titular || (comRelacao && Number.isFinite(item.relacao?.compras) ? (item.relacao.compras ? `${item.relacao.compras} compra${item.relacao.compras === 1 ? '' : 's'}` : '') : item.orderCount ? `${item.orderCount} pedido${item.orderCount === 1 ? '' : 's'}` : '')}</small>{!(semNome && !emailCadastro(item)) && <small className={css.contatoMovel}>{tela === 'produtos' ? resumoMovelDoProduto(indice.get(id)) : (semNome ? '' : telefone(item)) || emailCadastro(item) || item.instituicao || (comRelacao ? 'Contato não informado' : '')}</small>}{comRelacao && !semNome && telefone(item) && emailCadastro(item) && <small className={css.contatoMovel}>{emailCadastro(item)}</small>}{semColuna.map((texto) => <small key={texto}>{texto}</small>)}{comRelacao && (!Number.isFinite(item.relacao?.compras) || !emAtividadeCadastro(item)) && <span>{situacao.tom ? <Pilula tom={situacao.tom} titulo={situacao.titulo}>{situacao.rotulo ?? situacao.texto}</Pilula> : <span className={css.situacao}>{situacao.texto}</span>}</span>}{!comRelacao && !soLeads && (situacao.tom || !emAtividadeCadastro(item)) && <span><Pilula tom={situacao.tom ?? 'neutro'} tamanho="inline" titulo={situacao.titulo}>{tela === 'bancos' && situacao.texto === 'Inativo' ? 'Inativa' : situacao.rotulo ?? situacao.texto}</Pilula></span>}{sinal && <span><Pilula tom={sinal.tom} tamanho="inline" titulo={sinal.titulo}>{sinal.rotulo}</Pilula></span>}</span></div></div></td>
            {comRelacao && <CelulasDaRelacao relacao={item.relacao} totalDaCarteira={consulta.gastoTotalDaCarteira} />}
            {comDesempenho && <CelulasDoDesempenho d={indice.get(id)} precoTabela={item.precoReferencia} />}
{!comRelacao && !comDesempenho && <>
            <td>{tela === 'produtos' ? moeda(item.precoReferencia ?? 0) : tela === 'bancos' ? item.instituicao || 'Não informada' : <><span>{telefone(item) || emailCadastro(item) || 'Contato não informado'}</span>{telefone(item) && <small>{emailCadastro(item)}</small>}</>}</td>
            </>}
            <td><div className={css.acoes}>{emRecompra && (link ? <a className={css.chamar} href={link} target="_blank" rel="noopener noreferrer" aria-label={`Chamar ${nome(item)} no WhatsApp`} onClick={() => recompra.convidar(id, nome(item))} onAuxClick={e => e.button === 1 && recompra.convidar(id, nome(item))}>Chamar<span className={css.rotuloDoConvite}>&nbsp;no WhatsApp</span></a> : <span className={css.situacao}>Sem telefone</span>)}{!soLeads && !comRelacao && <BotaoIcone rotulo={`${podeEditar ? 'Editar' : 'Ver'} ${nome(item)}`} dica={podeEditar ? 'Editar' : 'Ver'} icone={podeEditar ? 'lapis' : 'chevron-right'} disabled={Boolean(abrindo)} aria-busy={abrindo === id || undefined} onClick={() => editar(item)} />}{podeNovoPedido && emAtividadeCadastro(item) && <Botao icone="pedido-novo" disabled={Boolean(novoPedido.abrindo || novoPedido.motivo)} title={novoPedido.motivo ?? novoPedido.rotulo(id)} aria-describedby={novoPedido.motivo ? ID_MOTIVO_NOVO_PEDIDO : undefined} onClick={() => (!telefoneCadastro(item) ? pedirCelular({ id, nome: nome(item) }) : avisoDeCelularBr(telefoneCadastro(item)) ? editar(item) : novoPedido.iniciar(id, { nome: nome(item) }))} aria-label={`${novoPedido.rotulo(id)} de ${nome(item)}`}><span className={css.rotuloDoPedido}>{novoPedido.abrindo === id ? 'Abrindo…' : novoPedido.rotulo(id)}</span></Botao>}{/* #3281: com a relação, a conversa abre pela ficha; a Recompra, que existe para chamar, mantém o atalho. */}{c && (!comRelacao || emRecompra) && <BotaoIcone rotulo={`Abrir conversa de ${nome(item)}`} dica="Conversa" icone="conversa" onClick={() => abrirConversa(c.id)} />}</div></td>
          </tr>
        })}</tbody></table>
      </div>}
      {!semNinguem && <footer className={css.rodape}><span>{leitura === 'falhou' ? 'Lista não carregada' : soLeads ? `${plural(leads.length, 'contato', 'contatos')} sem cadastro nas conversas carregadas` : consulta.pesquisaLimitada ? `${lista.length} resultados, até 100 por busca` : `${consulta.total} ${consulta.total === 1 ? TEXTOS_CADASTRO[tela].itens.replace(/s$/, '') : TEXTOS_CADASTRO[tela].itens}`}</span>{leitura !== 'falhou' && !soLeads && !consulta.pesquisaLimitada && tela !== 'bancos' && (pagina > 1 || temProximaPagina(pagina, consulta.total)) && <div className={css.acoes}><Botao disabled={pagina <= 1 || consulta.carregando} onClick={() => definir({ pagina: pagina - 1, posicao: 0 })}>Anterior</Botao><span>Página {pagina}</span><Botao disabled={!temProximaPagina(pagina, consulta.total) || consulta.carregando} onClick={() => definir({ pagina: pagina + 1, posicao: 0 })}>Próxima</Botao></div>}</footer>}
      </div>
    </div>
    {celularDe && <PedirCelularDoPedido cliente={celularDe} novoPedido={novoPedido} aoFechar={() => { pedirCelular(null); novoPedido.limparErro() }} />}
    {tela === 'produtos' && <div className={css.links}><a href={hashDoModulo('cardapio', 'itens')}>Abrir itens do cardápio</a><a href={hashDoModulo('producao', 'estoque')}>Conferir estoque do dia</a></div>}
    {editor && <EditorCadastro tela={tela} editor={editor} aoMudar={valor => definir({ editor: valor })} contexto={contexto} conversa={tela === 'clientes' && ((editor.dados.id && conversa?.clienteId === editor.dados.id) || (!editor.dados.id && !conversa?.clienteId && editor.origemConversa?.id === conversa?.id && editor.origemConversa?.vinculoRevisao === (conversa?.vinculoRevisao ?? 0))) ? conversa : null} podeEditar={podeEditar} aoFechar={() => { definir({ editor: null }); aoFixarContexto(false) }} aoSalvo={salvo} aoAlternarAtividade={atividadeAlternada} aoAbrirCadastro={item => { definir({ editor: null }); editar(item) }}
      conversasNoAtendimento={(conversas ?? []).map(c => c.id)} aoAbrirConversa={id => { definir({ editor: null }); aoFixarContexto(false); abrirConversa(id) }} aoGravarRelacionamento={() => relerConversasDoCliente(editor.dados.id)} aoRascunharRelacionamento={marcarRascunho} restricoes={restricoes} novoPedido={podeNovoPedido ? novoPedido : null} />}
  </section>
}
