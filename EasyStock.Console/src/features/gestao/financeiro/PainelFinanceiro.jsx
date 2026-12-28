import { useCallback, useEffect, useRef, useState } from 'react'
import { Botao } from '../../../componentes/Botao'
import { CampoTexto, CampoSelecao } from '../../../componentes/Campo'
import { Modal } from '../../../componentes/Modal'
import { Pilula } from '../../../componentes/Pilula'
import { IconeDoModulo } from '../../../componentes/IconeDoModulo'
import { Icone } from '../../../componentes/Icone'
import { Vazio } from '../../../componentes/Vazio'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { BotaoIcone } from '../../../componentes/BotaoIcone'
import { MenuDeAcoes } from '../../../componentes/MenuDeAcoes'
import { TopoDaTela } from '../../../componentes/TopoDaTela'
import { BarraDeFiltros } from '../../../componentes/BarraDeFiltros'
import { Linhas, Linha } from '../../../componentes/Linhas'
import { Secao } from '../../../componentes/Secao'
import { Numeros, Numero } from '../../../componentes/Numeros'
import { Explicacao } from '../../../componentes/Explicacao'
import { falhaDaPlanilha } from '../../../componentes/planilha/falhaDaPlanilha'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { useDevolucoesPendentes } from '../../../aplicacao/useDevolucoesPendentes'
import { useConsultaFinanceira, listarContasFinanceiras, listarContasEmAberto, obterContaFinanceira, obterResumoFinanceiro, obterExtratoFinanceiro, obterRelatorioFinanceiro, listarCategoriasFinanceiras, listarCentrosFinanceiros, emitirContaFinanceira, cancelarContaFinanceira, estornarParcelaFinanceira, removerParcelaFinanceira, inativarCadastroFinanceiro, reativarCadastroFinanceiro } from '../../../aplicacao/useFinanceiroApi'
import { nomeDoTipoDeCategoria, STATUS_CONTAS, nomeStatusConta, tomDoStatusConta, nomeStatusPagamento, palavrasDoLado, statusDaConta, parcelasDoDia, somaSaldos, diaFinanceiro, periodoFinanceiro, mesFinanceiro, CHIPS_CONTAS, CHIP_PADRAO, planoDoChip, filtrosDaApi, saldoPrevisto30d, aReceberAte30d, aPagarAte30d, escalaDasBarras, faltaDaLista, FAIXA_DO_CHIP, linhaDaConta, somaDoPrazo, descricaoDoMovimento, ordenarPorVencimento, paginaDaLista, paginaValida, TAMANHO_PAGINA, proximaParcela, parcelaEmAberto, valorLancado, podeEditarConta, podeRegistrarNaConta, cancelamentoExigeEstorno, hashDoChip, chipDaHash } from '../../../dominio/financeiro'
import { dataPorExtenso, moeda } from '../../../dominio/formato'
import { avisoDeDevolucoesNoExtrato, nomeDoMetodoCaixa } from '../../../dominio/caixa'
import { hashDoModulo } from '../../../dominio/modulos'
import { PedidosPorAnuncio } from './PedidosPorAnuncio'
import { ModalContaFinanceira, ModalPagamentoFinanceiro, ModalConfirmacaoFinanceira, ModalCadastroFinanceiro, ModalParcelaFinanceira, ErroFinanceiro, FalhaFinanceira } from './ModaisFinanceiras'
import css from './financeiro.module.css'

// #2258 (F7): um ícone por atalho; antes "Contas a pagar" e "Caixa do dia" desenhavam o mesmo.
// #2258 (F7): o ícone de cada atalho é o mesmo do menu lateral (componentes/iconesDoConsole.js).
const ATALHOS = [['pagar', 'Contas a pagar'], ['receber', 'Contas a receber'], ['caixa', 'Caixa do dia'], ['extrato', 'Extrato'], ['relatorios', 'Relatórios']]
const MODULO_FINANCEIRO = { id: 'financeiro', icone: 'dollar-sign' }
const dataCurta = (valor) => diaFinanceiro(valor).split('-').reverse().join('/')
// Extrato: os movimentos por dia, na ordem em que a API devolve.
const agruparPorDia = (linhas) => [...linhas.reduce((dias, item) => dias.set(diaFinanceiro(item.em), [...(dias.get(diaFinanceiro(item.em)) ?? []), item]), new Map())]
// #3637: suprimento e sangria só trocam o dinheiro de lugar: ficam na lista e fora dos totais, como no Fluxo dos dias (#1627).
const somaDosLados = (linhas, lado) => linhas.filter((item) => !item.estornado && !item.trocaDeGaveta && item.lado === lado).reduce((soma, item) => soma + Math.round(item.valor * 100), 0) / 100
const nomeDoDia = (dia) => (dia === diaFinanceiro() ? 'Hoje' : dia.split('-').reverse().join('/'))
// #4124: "Previsto" separa o que vence no período do "em aberto" da Visão geral.
const COLUNAS_DO_FLUXO = ['Período', 'Previsto a pagar', 'Previsto a receber', 'Pago', 'Recebido', 'Saldo realizado']
const carregarCadastros = async () => { const [categorias, centros] = await Promise.all([listarCategoriasFinanceiras(), listarCentrosFinanceiros()]); return { categorias, centros } }
const pagoNaConta = (conta) => conta.totalPago ?? conta.totalRecebido
const podeVer = (acoes, lado) => acoes[lado === 'pagar' ? 'visualizarContasPagar' : 'visualizarContasReceber'] === true
const podeGerenciarLado = (acoes, lado) => acoes[lado === 'pagar' ? 'gerenciarContasPagar' : 'gerenciarContasReceber'] === true
// No celular o resumo ao lado iria para depois da lista: o toque abre o detalhe direto (#2095, C9).
const telaEstreita = () => globalThis.matchMedia?.('(max-width: 759px)').matches === true
function quandoVence(parcela) {
  if (!parcela) return null
  const dia = diaFinanceiro(parcela.dataVencimento), hoje = diaFinanceiro()
  if (dia === hoje) return 'Vence hoje'
  return `${dia < hoje ? 'Venceu' : 'Vence'} ${dataCurta(parcela.dataVencimento).slice(0, 5)}`
}

// #3393: a data da coluna de vencimento fica vermelha só quando a parcela venceu e ainda falta.
const atrasada = (conta, parcela) => Boolean(parcela) && conta.status !== 'Cancelada' && parcelaEmAberto(parcela) && diaFinanceiro(parcela.dataVencimento) < diaFinanceiro()

function EstadoFinanceiro({ oQue, consulta, aoAtualizar, children }) {
  if (consulta.erro) return <FalhaFinanceira oQue={oQue} consulta={consulta} aoAtualizar={aoAtualizar} />
  if (consulta.carregando && !consulta.dados) return <EsqueletoDeLista linhas={4} altura="var(--toque)">Carregando financeiro…</EsqueletoDeLista>
  return <div className={css.estado} aria-busy={consulta.carregando}>{children}</div>
}
// #3393: zero esmaecido; o valor que importa salta sozinho.
const classeDoValor = (valor, negativoEmErro) => (negativoEmErro && valor < 0 ? css.valorSaida : !valor ? css.zero : undefined)
// #3393 (r6): `sinal` mostra + e − e pinta pelo sinal, como o número principal da Visão geral.
function Indicador({ nome, valor, detalhe, negativoEmErro = false, sinal = false, children }) { return <Numero className={css.indicador} rotulo={nome} valor={<span className={sinal ? tomDoSaldo(valor) : classeDoValor(valor, negativoEmErro)}>{sinal ? comSinal(valor) : moeda(valor)}</span>} apoio={detalhe}>{children}</Numero> }
const comSinal = (valor) => `${valor > 0 ? '+ ' : valor < 0 ? '− ' : ''}${moeda(Math.abs(valor))}`
const tomDoSaldo = (valor) => (valor > 0 ? css.saldoPositivo : valor < 0 ? css.saldoNegativo : css.zero)
// #3393: o número principal da Visão geral. Só com os dois lados à vista (#2105, achado 10): com um lado só o sinal mentiria.
function SaldoPrevisto({ resumo }) {
  const saldo = saldoPrevisto30d(resumo)
  const receber = aReceberAte30d(resumo), pagar = aPagarAte30d(resumo)
  const [largReceber, largPagar] = escalaDasBarras([receber, pagar])
  return <section className={css.saldo} aria-label="A receber menos a pagar até 30 dias, com as vencidas">
    <div className={css.saldoNumero}><span>A receber menos a pagar · vencidas e próximos 30 dias</span><strong className={tomDoSaldo(saldo)}>{comSinal(saldo)}</strong><small>Não conta o dinheiro que já está no caixa nem os pedidos a receber.</small></div>
    <div className={css.barrasSaldo} aria-hidden="true">
      <span>A receber</span><span className={css.trilhoBarra}><i className={css.barraRecebido} style={{ width: `${largReceber}%` }} /></span>
      <span>A pagar</span><span className={css.trilhoBarra}><i className={css.barraPago} style={{ width: `${largPagar}%` }} /></span>
    </div>
  </section>
}
// Um bloco por lado: o total em aberto em destaque e, em apoio, de que ele é feito e o que já saiu ou entrou no mês.
function BlocoDoLado({ nome, total, vencido, proximos, contas, noMes, rotuloDoMes, children }) {
  return <Numero rotulo={nome} valor={moeda(total)} apoio="em aberto: vencidas e próximos 30 dias">
    <ul className={css.apoioLado}>
      <li className={vencido > 0 ? css.valorSaida : undefined}><span>Vencidas</span><b>{moeda(vencido)}</b></li>
      <li><span>Vence nos próximos 30 dias · {contas} {contas === 1 ? 'conta' : 'contas'}</span><b>{moeda(proximos)}</b></li>
      <li><span><span>{rotuloDoMes}</span> <small>soma contas, pedidos e Caixa</small></span><b>{moeda(noMes)}</b></li>
    </ul>
    {children}
  </Numero>
}
// #3076 (E4, L3): pedidos sem conta a receber, em linha própria; o número do card segue só com as contas. Sem o campo
// (API antiga) ou sem pedido, a linha não aparece.
const SOBRE_PEDIDOS_A_RECEBER = 'Pedidos sem conta a receber e ainda não pagos, com dia da entrega até 30 dias à frente ou em qualquer dia passado. Saldo: total menos pagamentos. Não entra no valor acima.'
function PedidosAReceber({ total, qtd }) {
  if (!(qtd > 0)) return null
  return <small className={css.pedidosAReceber} title={SOBRE_PEDIDOS_A_RECEBER}>Pedidos a receber: {moeda(total ?? 0)} ({qtd} {qtd === 1 ? 'pedido' : 'pedidos'})</small>
}
function SituacaoConta({ status, lado }) { return <Pilula tom={tomDoStatusConta(status)}>{nomeStatusConta(status, lado)}</Pilula> }

// ------------------------------------------------------------------ visão geral: o que vence
function ListaDoDia({ titulo, lado, chip, itens, podeGerenciar, aoPagar, vazio }) {
  const palavras = palavrasDoLado(lado)
  // Cada item é uma parcela: o "Falta" e o total do bloco são o saldo dela, e o botão paga essa mesma parcela.
  return <section className={css.blocoDia} aria-label={`${titulo} a ${lado}`}>
    <div className={css.barra}><h3>{titulo}{itens.length ? ` · ${moeda(somaSaldos(itens))}` : ''}</h3>{itens.length > 0 && <a className={css.verLista} href={hashDoChip(lado, chip)}>Ver lista<Icone nome="chevron-right" tamanho={16} /></a>}</div>
    {itens.length ? <Linhas>{itens.slice(0, 5).map(({ conta, parcela }) => <Linha key={parcela.id} nivel="h4" className={css.itemDia} titulo={conta.descricao}
      apoio={`${quandoVence(parcela)}${conta.parcelas.length > 1 ? ` · parcela ${parcela.numero} de ${conta.parcelas.length}` : ''}`}
      acoes={<span className={css.pagarItem}><span className={css.valor}><small>Falta</small> {moeda(parcela.saldo)}</span>
        {podeGerenciar && <Botao aria-haspopup="dialog" aria-label={`${palavras.verbo} ${conta.descricao}`} onClick={() => aoPagar({ lado, conta, parcela })}>{palavras.verbo}</Botao>}</span>} />)}</Linhas> : <p className={css.apoio}>{vazio}</p>}
  </section>
}

// O servidor ainda soma os dois na Visão geral e nos Relatórios (#4125); até lá, a tela diz por que difere do Extrato.
const TROCA_DE_GAVETA_SOMADA = 'somam também suprimento e sangria do Caixa. O Extrato mostra os dois e não soma.'

function ResumoFinanceiro() {
  const { acoes } = useAcessoModulos()
  const verPagar = podeVer(acoes, 'pagar'), verReceber = podeVer(acoes, 'receber')
  const carregar = useCallback(async () => {
    const lados = [verReceber && 'receber', verPagar && 'pagar'].filter(Boolean)
    // Só as contas em aberto; vencidas, hoje e semana saem da mesma regra dos chips e da pílula.
    const [resumo, ...listas] = await Promise.all([obterResumoFinanceiro(), ...lados.map((lado) => listarContasEmAberto(lado))])
    const hoje = diaFinanceiro()
    return { resumo, porLado: Object.fromEntries(lados.map((lado, indice) => [lado, parcelasDoDia(listas[indice], hoje)])) }
  }, [verPagar, verReceber])
  const consulta = useConsultaFinanceira(carregar)
  const [pagamento, setPagamento] = useState(null)
  const resumo = consulta.dados?.resumo
  return <EstadoFinanceiro oQue="A visão geral não carregou." consulta={consulta}>{resumo && <div className={css.painel}>
    <TopoDaTela titulo="Visão geral"><BotaoIcone rotulo="Atualizar" icone="refresh-cw" disabled={consulta.carregando} onClick={consulta.recarregar} /></TopoDaTela>
    {verPagar && verReceber && <SaldoPrevisto resumo={resumo} />}
    {/* Quem só vê um lado não vê os números do outro (#2105, achado 10). */}
    <Numeros className={css.lados}>
      {verReceber && <BlocoDoLado nome="A receber" total={aReceberAte30d(resumo)} vencido={resumo.totalVencidoReceber ?? 0} proximos={resumo.totalAVencer30dReceber} contas={resumo.qtdContasReceberAVencer30d} rotuloDoMes="Recebido no mês" noMes={resumo.totalRecebidoMes}>
        <PedidosAReceber total={resumo.totalPedidosAReceber} qtd={resumo.qtdPedidosAReceber} />
      </BlocoDoLado>}
      {verPagar && <BlocoDoLado nome="A pagar" total={aPagarAte30d(resumo)} vencido={resumo.totalVencidoPagar ?? 0} proximos={resumo.totalAVencer30dPagar} contas={resumo.qtdContasPagarAVencer30d} rotuloDoMes="Pago no mês" noMes={resumo.totalPagoMes} />}
    </Numeros>
    <p className={css.aviso}>Os valores do mês {TROCA_DE_GAVETA_SOMADA}</p>
    <div className={css.dia}>{Object.entries(consulta.dados.porLado).map(([lado, listas]) => {
      const vencido = somaSaldos(listas.vencida)
      return <section key={lado} className={css.ladoDia} aria-label={`Contas a ${lado}`}>
        <h2>{lado === 'pagar' ? 'O que pagar' : 'O que receber'}</h2>
        {/* #3393: "Vencidas R$ 0,00" ocupava o lugar mais nobre sem pedir nada; só aparece quando há o que cobrar. */}
        {vencido > 0 && <a className={`${css.cartaoVencidas} ${css.temVencida}`} href={hashDoChip(lado, 'vencidas')}><span>Vencidas</span><strong>{moeda(vencido)}</strong><small>Ver as vencidas<Icone nome="chevron-right" tamanho={16} /></small></a>}
        <ListaDoDia titulo="Vence hoje" lado={lado} chip="hoje" itens={listas.hoje} podeGerenciar={podeGerenciarLado(acoes, lado)} aoPagar={setPagamento} vazio={`Nada a ${lado} hoje.`} />
        <ListaDoDia titulo="Próximos 7 dias" lado={lado} chip="semana" itens={listas.semana} podeGerenciar={podeGerenciarLado(acoes, lado)} aoPagar={setPagamento} vazio={`Nada a ${lado} nos próximos 7 dias.`} />
      </section>
    })}</div>
    <div className={css.atalhos}>{ATALHOS.filter(([id]) => !['pagar', 'receber'].includes(id) || podeVer(acoes, id)).map(([id, nome]) => <a key={id} className={css.atalho} href={hashDoModulo('financeiro', id)}><IconeDoModulo modulo={MODULO_FINANCEIRO} telaId={id} tamanho={28} />{nome}</a>)}</div>
    {pagamento && <ModalPagamentoFinanceiro lado={pagamento.lado} conta={pagamento.conta} parcela={pagamento.parcela} aoFechar={() => setPagamento(null)} aoGravar={consulta.recarregar} />}
  </div>}</EstadoFinanceiro>
}

// ------------------------------------------------------------------ listas de contas
const SEM_AVANCADO = { status: '', vencimentoDe: '', vencimentoAte: '' }
const semVazios = (objeto) => Object.fromEntries(Object.entries(objeto).filter(([, valor]) => valor !== '' && valor != null))

function ContasFinanceiras({ lado }) {
  const { acoes } = useAcessoModulos()
  const podeGerenciar = podeGerenciarLado(acoes, lado)
  const palavras = palavrasDoLado(lado)
  const [chip, setChip] = useState(() => chipDaHash(globalThis.location?.hash) ?? CHIP_PADRAO)
  const [busca, setBusca] = useState('')
  const [buscaAplicada, setBuscaAplicada] = useState('')
  const [avancado, setAvancado] = useState(SEM_AVANCADO)
  const [avancadoAplicado, setAvancadoAplicado] = useState(SEM_AVANCADO)
  const [pagina, setPagina] = useState(1)
  // A conta selecionada fica na lista depois de paga: a dona vê "Pago" e o foco volta à linha.
  const manter = useRef(null)
  const carregar = useCallback(async () => {
    const plano = planoDoChip(chip)
    const filtros = { ...plano.api, ...semVazios(filtrosDaApi({ busca: buscaAplicada, ...avancadoAplicado })) }
    if (!plano.emAberto) {
      let resposta = await listarContasFinanceiras(lado, { ...filtros, page: pagina, pageSize: TAMANHO_PAGINA })
      // Página que esvaziou (pagou com filtro ligado) volta para a primeira, sem efeito extra (C12).
      const valida = paginaValida(pagina, resposta.total)
      if (valida !== pagina) resposta = await listarContasFinanceiras(lado, { ...filtros, page: valida, pageSize: TAMANHO_PAGINA })
      return { itens: ordenarPorVencimento(resposta.itens), total: resposta.total, pagina: valida }
    }
    const abertas = await listarContasEmAberto(lado, filtros)
    const lista = abertas.filter(plano.local)
    // A conta selecionada segue visível depois de paga, até trocar o chip ou a busca (#2105, achado 2).
    if (manter.current && !lista.some((conta) => conta.id === manter.current)) {
      const mantida = abertas.find((conta) => conta.id === manter.current) ?? await obterContaFinanceira(lado, manter.current).catch(() => null)
      if (mantida) lista.push(mantida)
    }
    const ordenadas = ordenarPorVencimento(lista, chip), valida = paginaValida(pagina, ordenadas.length)
    return { itens: paginaDaLista(ordenadas, valida), total: ordenadas.length, pagina: valida }
  }, [lado, chip, buscaAplicada, avancadoAplicado, pagina])
  const consulta = useConsultaFinanceira(carregar)
  const cadastros = useConsultaFinanceira(carregarCadastros)
  const [nova, setNova] = useState(false)
  const [selecionadaId, setSelecionadaId] = useState(null)
  const [detalheId, setDetalheId] = useState(null)
  const [pagamento, setPagamento] = useState(null)
  const selecionada = consulta.dados?.itens.find((item) => item.id === selecionadaId)
  useEffect(() => { manter.current = selecionadaId }, [selecionadaId])
  const total = consulta.dados?.total
  const paginaAtual = consulta.dados?.pagina ?? pagina
  const esquecerSelecionada = () => { manter.current = null; setSelecionadaId(null) }
  const ultimaBusca = useRef('')
  const aplicarBusca = (texto) => {
    if (texto !== ultimaBusca.current) { ultimaBusca.current = texto; esquecerSelecionada(); setPagina(1) }
    setBuscaAplicada(texto)
  }
  // Busca filtra enquanto digita (com um respiro curto); o Enter aplica na hora.
  const espera = useRef(null)
  useEffect(() => () => clearTimeout(espera.current), [])
  const digitarBusca = (texto) => { setBusca(texto); clearTimeout(espera.current); espera.current = setTimeout(() => aplicarBusca(texto), 350) }
  useEffect(() => {
    const aoMudarHash = () => { const doLink = chipDaHash(window.location.hash); if (doLink) { manter.current = null; setSelecionadaId(null); setChip(doLink); setAvancado(SEM_AVANCADO); setAvancadoAplicado(SEM_AVANCADO); setPagina(1) } }
    window.addEventListener('hashchange', aoMudarHash)
    return () => window.removeEventListener('hashchange', aoMudarHash)
  }, [])
  const escolherChip = (id) => {
    esquecerSelecionada(); setChip(id); setAvancado(SEM_AVANCADO); setAvancadoAplicado(SEM_AVANCADO); setPagina(1)
    try { history.replaceState(null, '', hashDoChip(lado, id)) } catch { /* a rota segue a mesma */ }
  }
  const campo = (nome, valor) => setAvancado((atual) => ({ ...atual, [nome]: valor }))
  const limparBuscaEFiltros = () => { clearTimeout(espera.current); setBusca(''); aplicarBusca(''); escolherChip(CHIP_PADRAO) }
  const selecionar = (conta) => { setSelecionadaId(conta.id); if (telaEstreita()) setDetalheId(conta.id) }
  const comAvancado = Object.values(avancadoAplicado).some(Boolean)
  const faltaNaLista = faltaDaLista(consulta.dados?.itens ?? [])
  const chipLigado = comAvancado ? 'todas' : chip
  const doPrazo = FAIXA_DO_CHIP[chipLigado] ? somaDoPrazo(consulta.dados?.itens ?? [], chipLigado) : null
  const vencidoNaLista = somaDoPrazo(consulta.dados?.itens ?? [], 'vencidas')
  const onde = total > TAMANHO_PAGINA ? 'nesta página' : 'nesta lista'
  const atualizar = () => { consulta.recarregar(); if (cadastros.erro) cadastros.recarregar() }
  const nomeDaCategoria = (conta) => cadastros.dados?.categorias?.find((item) => item.id === conta.categoriaFinanceiraId)?.nome
  const nomeDoChip = CHIPS_CONTAS.find((item) => item.id === chip)?.rotulo
  return <div className={css.painel}>
    <TopoDaTela titulo={`Contas a ${lado}`}>
      <BotaoIcone rotulo="Atualizar" icone="refresh-cw" disabled={consulta.carregando} onClick={atualizar} />
      {podeGerenciar && <Botao variante="primario" icone="mais" aria-haspopup="dialog" onClick={() => setNova(true)}>Nova conta a {lado}</Botao>}
    </TopoDaTela>
    <BarraDeFiltros>
      <form onSubmit={(evento) => { evento.preventDefault(); clearTimeout(espera.current); aplicarBusca(busca) }}>
        <CampoTexto rotulo="Buscar conta" rotuloOculto placeholder="Buscar conta" tipo="search" data-lupa value={busca} onChange={(e) => digitarBusca(e.target.value)} />
      </form>
      <div className={css.faixa}>
      <fieldset className={css.chips}><legend className="sr">Mostrar contas</legend>{CHIPS_CONTAS.map((item) => <button key={item.id} type="button" className={`${css.chip} ${chip === item.id && !comAvancado ? css.chipAtivo : ''}`} aria-pressed={chip === item.id && !comAvancado} onClick={() => escolherChip(item.id)}>{item.rotulo}</button>)}</fieldset>
      <details className={css.maisFiltros} open={comAvancado || undefined}>
        <summary>Mais filtros{comAvancado ? ' (ligados)' : ''}</summary>
        <form className={css.filtros} onSubmit={(evento) => { evento.preventDefault(); esquecerSelecionada(); setAvancadoAplicado(avancado); setChip('todas'); setPagina(1) }}>
          <CampoSelecao rotulo="Situação" value={avancado.status} onChange={(e) => campo('status', e.target.value)} opcoes={[{ valor: '', rotulo: 'Todas' }, ...STATUS_CONTAS.map((valor) => ({ valor, rotulo: nomeStatusConta(valor, lado) }))]} />
          <CampoTexto rotulo="Vencimento de" tipo="date" value={avancado.vencimentoDe} onChange={(e) => campo('vencimentoDe', e.target.value)} />
          <CampoTexto rotulo="Vencimento até" tipo="date" min={avancado.vencimentoDe || undefined} value={avancado.vencimentoAte} onChange={(e) => campo('vencimentoAte', e.target.value)} />
          <Botao tipo="submit" icone="busca">Filtrar</Botao>
          {comAvancado && <Botao onClick={() => escolherChip(CHIP_PADRAO)}>Limpar filtros</Botao>}
        </form>
      </details>
      </div>
    </BarraDeFiltros>
    {/* #3393: o que ainda falta nas contas à vista. */}
    {consulta.dados && <Numeros aria-live="polite">
      <Numero rotulo={comAvancado ? 'Com os filtros' : nomeDoChip} valor={`${total} ${total === 1 ? 'conta' : 'contas'}`} />
      {doPrazo !== null
        ? <Numero rotulo={`${{ vencidas: 'Vencido', hoje: 'Vence hoje', semana: 'Vence em 7 dias' }[chipLigado]} ${onde}`} valor={moeda(doPrazo)} />
        : faltaNaLista > 0 && <Numero rotulo={`Falta ${lado} ${onde}`} valor={moeda(faltaNaLista)} apoio="com todas as parcelas" />}
      {doPrazo === null && vencidoNaLista > 0 && <Numero rotulo={`Já vencido ${onde}`} valor={moeda(vencidoNaLista)} tom="perigo" />}
    </Numeros>}
    <EstadoFinanceiro oQue={`As contas a ${lado} não carregaram.`} consulta={{ ...consulta, recarregar: atualizar }}>
      <div className={selecionada ? css.comContexto : css.painel}>
        <div className={css.painel}>
          {consulta.dados?.itens.length === 0 && <Vazio icone={lado === 'receber' ? 'entrada' : 'recibo'} acao={buscaAplicada || comAvancado ? <Botao onClick={limparBuscaEFiltros}>Limpar busca e filtros</Botao> : chip !== 'todas' ? <Botao onClick={() => escolherChip('todas')}>Ver todas</Botao> : podeGerenciar ? <Botao icone="mais" aria-haspopup="dialog" onClick={() => setNova(true)}>Cadastrar a primeira conta</Botao> : undefined} titulo={buscaAplicada || comAvancado ? 'Nenhuma conta encontrada' : chip === 'todas' ? `Nenhuma conta a ${lado} ainda` : 'Nenhuma conta nesta lista'}>{buscaAplicada || comAvancado ? 'Limpe a busca ou os filtros para ver mais contas.' : chip === 'todas' ? `Use Nova conta a ${lado}, no topo, para acompanhar vencimentos e pagamentos.` : 'Escolha Todas para ver as demais ou cadastre uma conta nova.'}</Vazio>}
          <ul className={css.lista}>{consulta.dados?.itens.map((conta) => {
            const linha = linhaDaConta(conta, chipLigado, lado)
            const { parcela } = linha
            const parcelas = conta.parcelas.length
            const situacao = statusDaConta(conta)
            const daParcela = parcelas > 1 && parcela ? `, parcela ${parcela.numero} de ${parcelas}` : ''
            const apoio = [linha.faltaNoTotal !== null ? `Falta ${moeda(linha.faltaNoTotal)} no total` : parcelas > 1 && `${parcelas} parcelas`, nomeDaCategoria(conta)].filter(Boolean)
            return <li key={conta.id} className={`${css.linha} ${conta.id === selecionadaId ? css.linhaSelecionada : ''}`}>
              <span className={`${css.vence} ${atrasada(conta, parcela) ? css.venceAtrasada : ''}`}>{parcela && conta.status !== 'Cancelada' ? quandoVence(parcela) : ''}</span>
              <button type="button" className={css.selecionar} aria-current={conta.id === selecionadaId ? 'true' : undefined} onClick={() => selecionar(conta)}><strong>{conta.descricao}</strong><small>{(situacao === 'Vencida' ? !atrasada(conta, parcela) : situacao !== 'Aberta') && <SituacaoConta status={situacao} lado={lado} />}{apoio.map((texto) => <span key={texto}>{texto}</span>)}</small></button>
              <span className={css.valorLinha}><small>{linha.rotulo}</small><span className={css.valor}>{moeda(linha.valor)}</span></span>
              <div className={css.acoesLinha}>
                {podeRegistrarNaConta(conta, podeGerenciar) && <Botao aria-haspopup="dialog" aria-label={`${palavras.verbo} ${conta.descricao}${daParcela}`} onClick={() => { setSelecionadaId(conta.id); setPagamento({ conta, parcela }) }}>{palavras.verbo}</Botao>}
                <BotaoIcone rotulo={`Abrir conta ${conta.descricao}`} icone="chevron-right" aria-haspopup="dialog" onClick={() => { setSelecionadaId(conta.id); setDetalheId(conta.id) }} />
              </div>
            </li>
          })}</ul>
          {total > TAMANHO_PAGINA && <div className={css.paginacao}><Botao disabled={paginaAtual === 1 || consulta.carregando} onClick={() => setPagina(paginaAtual - 1)}>Anterior</Botao><span>Página {paginaAtual} de {Math.ceil(total / TAMANHO_PAGINA)}</span><Botao disabled={paginaAtual * TAMANHO_PAGINA >= total || consulta.carregando} onClick={() => setPagina(paginaAtual + 1)}>Próxima</Botao></div>}
        </div>
        {selecionada && <aside className={css.contexto} aria-label="Resumo da conta selecionada">
          <h2>{selecionada.descricao}</h2><SituacaoConta status={statusDaConta(selecionada)} lado={lado} />
          <dl className={css.detalhes}>{selecionada.status === 'Cancelada'
            ? <div><dt>Valor lançado</dt><dd>{moeda(valorLancado(selecionada))}</dd></div>
            : <><div><dt>Total</dt><dd>{moeda(selecionada.valorTotal)}</dd></div><div><dt>{palavras.feito}</dt><dd>{moeda(pagoNaConta(selecionada))}</dd></div><div><dt>Falta</dt><dd>{moeda(selecionada.pendente)}</dd></div></>}
            <div><dt>Emissão</dt><dd>{dataCurta(selecionada.dataEmissao)}</dd></div></dl>
          {podeRegistrarNaConta(selecionada, podeGerenciar) && <Botao aria-haspopup="dialog" onClick={() => setPagamento({ conta: selecionada, parcela: proximaParcela(selecionada) })}>{palavras.verbo} {selecionada.parcelas.length > 1 ? `a parcela ${proximaParcela(selecionada)?.numero} de ${selecionada.parcelas.length}` : 'a próxima parcela'}</Botao>}
          <Botao aria-haspopup="dialog" onClick={() => setDetalheId(selecionada.id)}>Parcelas e histórico</Botao>
        </aside>}
      </div>
    </EstadoFinanceiro>
    {nova && <EstadoCadastroEmModal consulta={cadastros} aoFechar={() => setNova(false)}>{(lidos) => <ModalContaFinanceira lado={lado} cadastros={lidos} aoFechar={() => setNova(false)} aoGravar={consulta.recarregar} aoCriarCategoria={cadastros.recarregar} aoCriar={(conta) => { setSelecionadaId(conta.id); setDetalheId(conta.id) }} />}</EstadoCadastroEmModal>}
    {pagamento && <ModalPagamentoFinanceiro lado={lado} conta={pagamento.conta} parcela={pagamento.parcela} aoFechar={() => setPagamento(null)} aoGravar={consulta.recarregar} />}
    {detalheId && <ModalDetalheConta lado={lado} id={detalheId} cadastros={cadastros} podeGerenciar={podeGerenciar} aoFechar={() => setDetalheId(null)} aoGravar={consulta.recarregar} />}
  </div>
}

// #4124: para a janela já aberta vale a última leitura boa. A releitura que cai não leva o que a pessoa digitou nem quebra a tela.
function useUltimaLeitura(dados) {
  const [lidos, guardar] = useState(dados)
  if (dados && dados !== lidos) guardar(dados)
  return dados ?? lidos
}

function EstadoCadastroEmModal({ consulta, aoFechar, children }) {
  const lidos = useUltimaLeitura(consulta.dados)
  return lidos ? children(lidos) : <Modal titulo="Cadastros financeiros" aoFechar={aoFechar}><EstadoFinanceiro oQue='As categorias e os centros de custo não carregaram.' consulta={consulta} /></Modal>
}

function ModalDetalheConta({ lado, id, cadastros, podeGerenciar, aoFechar, aoGravar }) {
  const carregar = useCallback(() => obterContaFinanceira(lado, id), [lado, id])
  const consulta = useConsultaFinanceira(carregar)
  const conta = consulta.dados
  const contaDaJanela = useUltimaLeitura(conta)
  const semNome = (idDoCadastro, vazio) => (!idDoCadastro ? vazio : cadastros.carregando ? 'Carregando…' : cadastros.erro ? 'Não carregou' : vazio)
  const palavras = palavrasDoLado(lado)
  const [modal, setModal] = useState(null)
  const atualizado = async () => { await Promise.all([consulta.recarregar(), aoGravar()]) }
  const confirmar = (titulo, descricao, acao, exigirMotivo = false, rotulos = {}) => setModal({ tipo: 'confirmar', onde: 'na conta', titulo, descricao, acao, exigirMotivo, ...rotulos })
  const cancelada = conta?.status === 'Cancelada'
  const motivoCancelamento = cancelamentoExigeEstorno(conta) ? `Estorne o ${palavras.registro} parcial antes de cancelar a conta.` : null
  return <Modal titulo={conta?.descricao ?? 'Detalhes da conta'} aoFechar={aoFechar} largura="min(900px, calc(100vw - 24px))">
    <EstadoFinanceiro oQue="Esta conta não abriu." consulta={consulta} aoAtualizar={() => { aoFechar(); aoGravar() }}>{conta && <div className={css.painel}>
      <div className={css.barra}><SituacaoConta status={statusDaConta(conta)} lado={lado} /><div className={css.acoes}>{podeGerenciar && <>
        {podeEditarConta(conta, podeGerenciar) && <Botao aria-haspopup="dialog" onClick={() => setModal({ tipo: 'editar' })}>Editar conta</Botao>}
        {conta.status === 'Rascunho' && <><Botao aria-haspopup="dialog" onClick={() => setModal({ tipo: 'parcela' })}>Adicionar parcela</Botao><Botao variante="primario" aria-haspopup="dialog" onClick={() => confirmar('Emitir conta', 'A conta emitida passa a compor os vencimentos do financeiro.', () => emitirContaFinanceira(lado, id), false, { oQue: 'A conta não foi emitida.' })}>Emitir conta</Botao></>}
        {!['Cancelada', 'Paga'].includes(conta.status) && <Botao aria-haspopup="dialog" disabled={Boolean(motivoCancelamento)} motivo={motivoCancelamento} onClick={() => confirmar('Cancelar conta', `A conta sai dos vencimentos e deixa de aceitar ${palavras.registros}. O que já foi ${palavras.feito.toLowerCase()} continua no histórico; para devolver um valor, estorne o registro na parcela. Escreva o motivo do cancelamento.`, (motivo) => cancelarContaFinanceira(lado, id, motivo), true, { oQue: 'A conta não foi cancelada.', salvar: 'Cancelar a conta', fechar: 'Voltar', variante: 'perigo' })}>Cancelar conta</Botao>}
      </>}</div></div>
      <dl className={css.detalhes}>{cancelada
        ? <><div><dt>Valor lançado</dt><dd>{moeda(valorLancado(conta))}</dd></div><div><dt>Situação</dt><dd>Cancelada: nada mais a {lado}</dd></div></>
        : <><div><dt>Valor total</dt><dd>{moeda(conta.valorTotal)}</dd></div><div><dt>Falta {lado}</dt><dd>{moeda(conta.pendente)}</dd></div></>}
        <div><dt>Categoria</dt><dd>{cadastros.dados?.categorias?.find((item) => item.id === conta.categoriaFinanceiraId)?.nome ?? semNome(conta.categoriaFinanceiraId, 'Categoria indisponível')}</dd></div><div><dt>Centro de custo</dt><dd>{cadastros.dados?.centros.find((item) => item.id === conta.centroCustoId)?.nome ?? semNome(conta.centroCustoId, 'Sem centro de custo')}</dd></div></dl>
      {conta.observacoes && <p>{conta.observacoes}</p>}
      {conta.parcelas.map((parcela) => {
        const parcelaCancelada = cancelada || parcela.status === 'Cancelada'
        return <section key={parcela.id} className={css.parcela} aria-label={`Parcela ${parcela.numero}`}>
          <div className={css.barra}><h3>Parcela {parcela.numero} · {parcelaCancelada ? 'Cancelada' : `vence ${dataCurta(parcela.dataVencimento)}`}</h3><span className={css.valor}>{moeda(parcela.valor)}{parcelaCancelada ? '' : parcela.saldo > 0 ? ` · Falta ${moeda(parcela.saldo)}` : ` · ${palavras.feito}`}</span></div>
          <div className={css.acoes}>{podeGerenciar && parcelaEmAberto(parcela) && !['Rascunho', 'Cancelada'].includes(conta.status) && <Botao variante="primario" aria-haspopup="dialog" onClick={() => setModal({ tipo: 'pagamento', parcela })}>{lado === 'pagar' ? 'Registrar pagamento' : 'Registrar recebimento'}</Botao>}
            {podeGerenciar && conta.status === 'Rascunho' && conta.parcelas.length > 1 && <Botao aria-haspopup="dialog" onClick={() => confirmar('Remover parcela', `Remover a parcela ${parcela.numero} de ${moeda(parcela.valor)} do rascunho?`, () => removerParcelaFinanceira(lado, id, parcela.id), false, { oQue: 'A parcela não foi removida.' })}>Remover parcela</Botao>}
          </div>
          {parcela.pagamentos.length ? <ul className={css.historico}>{parcela.pagamentos.map((pagamento) => <li key={pagamento.id}><div className={css.barra}><span>{dataCurta(pagamento.dataPagamento)} · {nomeDoMetodoCaixa(pagamento.metodo)} · {moeda(pagamento.valor)} · {nomeStatusPagamento(pagamento.status)}</span>{podeGerenciar && pagamento.status !== 'Estornado' && <Botao aria-haspopup="dialog" onClick={() => confirmar('Estornar registro', 'O estorno corrige o registro financeiro e o Caixa. Informe o motivo.', (motivo) => estornarParcelaFinanceira(lado, parcela.id, pagamento.id, motivo), true, { oQue: `O ${palavras.registro} não foi estornado.`, variante: 'perigo' })}>Estornar</Botao>}</div>{pagamento.observacao && <p className={css.apoio}>{pagamento.observacao}</p>}{pagamento.motivoEstorno && <p className={css.apoio}>Motivo: {pagamento.motivoEstorno}</p>}</li>)}</ul> : <p className={css.apoio}>Nenhum {palavras.registro} registrado nesta parcela.</p>}
        </section>
      })}
    </div>}</EstadoFinanceiro>
    {modal?.tipo === 'editar' && <EstadoCadastroEmModal consulta={cadastros} aoFechar={() => setModal(null)}>{(lidos) => <ModalContaFinanceira lado={lado} conta={contaDaJanela} cadastros={lidos} aoFechar={() => setModal(null)} aoGravar={atualizado} aoCriarCategoria={cadastros.recarregar} />}</EstadoCadastroEmModal>}
    {modal?.tipo === 'parcela' && <ModalParcelaFinanceira lado={lado} conta={contaDaJanela} aoFechar={() => setModal(null)} aoGravar={atualizado} />}
    {modal?.tipo === 'pagamento' && <ModalPagamentoFinanceiro lado={lado} conta={contaDaJanela} parcela={modal.parcela} aoFechar={() => setModal(null)} aoGravar={atualizado} />}
    {modal?.tipo === 'confirmar' && <ModalConfirmacaoFinanceira {...modal} aoFechar={() => setModal(null)} aoGravar={atualizado} />}
  </Modal>
}

function PeriodoFinanceiro({ periodo, aoMudar }) {
  return <><CampoTexto rotulo="De" tipo="date" required value={periodo.inicio} onChange={(e) => aoMudar({ ...periodo, inicio: e.target.value })} /><CampoTexto rotulo="Até" tipo="date" required min={periodo.inicio} value={periodo.fim} onChange={(e) => aoMudar({ ...periodo, fim: e.target.value })} /></>
}

function ExtratoFinanceiro() {
  const { acoes } = useAcessoModulos()
  const [rascunho, setRascunho] = useState(periodoFinanceiro)
  const [periodo, setPeriodo] = useState(rascunho)
  const carregar = useCallback(() => obterExtratoFinanceiro(periodo, acoes), [periodo, acoes])
  const consulta = useConsultaFinanceira(carregar)
  const [linha, setLinha] = useState(null)
  const linhas = consulta.dados ?? []
  // #2267: recebimento de pedido cancelado entra nas entradas; o aviso diz que ainda há o que devolver.
  const avisoDevolucoes = avisoDeDevolucoesNoExtrato(useDevolucoesPendentes(true))
  const total = (lado) => somaDosLados(linhas, lado)
  return <div className={css.painel}>
    <TopoDaTela titulo="Extrato"><Explicacao rotulo="O que entra no extrato">Tudo que entrou e saiu no período: Caixa, pedidos, vendas e as contas que o seu perfil pode ver. O que veio do Caixa aparece uma vez só, e os estornos continuam no histórico. Suprimento e sangria só trocam o dinheiro de lugar: aparecem na lista e não contam nos totais.</Explicacao></TopoDaTela>
    <form onSubmit={(e) => { e.preventDefault(); setPeriodo(rascunho) }}><BarraDeFiltros><PeriodoFinanceiro periodo={rascunho} aoMudar={setRascunho} /><Botao tipo="submit" variante="primario">Consultar extrato</Botao></BarraDeFiltros></form>
    <EstadoFinanceiro oQue="O extrato não carregou." consulta={consulta}><div className={css.painel}>
      <Numeros className={css.indicadoresTres}><Indicador nome="Entradas" valor={total('receber')} /><Indicador nome="Saídas" valor={total('pagar')} /><Indicador nome="Resultado" valor={total('receber') - total('pagar')} sinal /></Numeros>
      {avisoDevolucoes && <output className={css.avisoAtencao}>{avisoDevolucoes}</output>}
      {!linhas.length && <Vazio icone="extrato" titulo="Sem movimentos no período">Escolha outro período e toque em Consultar extrato.</Vazio>}
      {agruparPorDia(linhas).map(([dia, doDia]) => {
        const doResultado = somaDosLados(doDia, 'receber') - somaDosLados(doDia, 'pagar')
        return <Secao key={dia} titulo={nomeDoDia(dia)} acoes={<span className={`${css.valor} ${tomDoSaldo(doResultado)}`}><small>Resultado do dia</small> {comSinal(doResultado)}</span>}>
          <Linhas>{doDia.map((item) => {
            const { nome, parcela } = descricaoDoMovimento(item.descricao)
            return <Linha key={item.id} nivel="h3" titulo={nome} apoio={[parcela, nomeDoMetodoCaixa(item.metodo), item.estornado ? 'Estornado' : item.trocaDeGaveta && 'Não conta nos totais'].filter(Boolean).join(' · ')}
              acoes={<><span className={`${css.valor} ${item.estornado ? css.estornado : item.lado === 'pagar' ? css.valorSaida : css.valorEntrada}`}>{item.lado === 'pagar' ? '−' : '+'} {moeda(item.valor)}</span><BotaoIcone rotulo={`Detalhes de ${nome}${parcela ? `, ${parcela}` : ''}`} icone="chevron-right" aria-haspopup="dialog" onClick={() => setLinha(item)} /></>} />
          })}</Linhas>
        </Secao>
      })}
    </div></EstadoFinanceiro>
    {linha && <Modal titulo="Movimento financeiro" aoFechar={() => setLinha(null)}><dl className={css.detalhes}><div><dt>Descrição</dt><dd>{linha.descricao}</dd></div><div><dt>Data</dt><dd>{dataCurta(linha.em)}</dd></div><div><dt>Valor</dt><dd>{linha.lado === 'pagar' ? '−' : '+'} {moeda(linha.valor)}</dd></div><div><dt>Situação</dt><dd>{linha.estornado ? 'Estornado' : 'Registrado'}</dd></div></dl>{linha.contaId && <a className={css.atalho} href={hashDoModulo('financeiro', linha.lado)} onClick={() => setLinha(null)}>Consultar conta a {linha.lado}</a>}</Modal>}
  </div>
}

// #3470: no celular o aviso nascia fora da tela e o toque parecia não fazer nada.
const trazerParaATela = (no) => no?.scrollIntoView({ block: 'nearest' })

function RelatoriosFinanceiros() {
  const [rascunho, setRascunho] = useState(() => ({ ...mesFinanceiro(), periodicidade: 'Mensal', categoriaId: '', centroCustoId: '' }))
  const [filtros, setFiltros] = useState(rascunho)
  const carregar = useCallback(() => obterRelatorioFinanceiro(filtros), [filtros])
  const consulta = useConsultaFinanceira(carregar)
  const cadastros = useConsultaFinanceira(carregarCadastros)
  const [aberto, setAberto] = useState(false)
  const [exportando, setExportando] = useState(false)
  const [erroExportacao, setErroExportacao] = useState(null)
  const campo = (nome, valor) => setRascunho((atual) => ({ ...atual, [nome]: valor }))
  const tabela = <div className={css.tabelaRolavel}><table className={`${css.tabela} ${css.tabelaEmpilha}`}><caption className="sr">Fluxo de caixa previsto e realizado de {dataPorExtenso(filtros.inicio)} a {dataPorExtenso(filtros.fim)}</caption><thead><tr>{COLUNAS_DO_FLUXO.map((nome) => <th scope="col" key={nome}>{nome}</th>)}</tr></thead><tbody>{consulta.dados?.map((item) => <tr key={item.inicioBucket ?? item.rotulo}><th scope="row">{item.rotulo}</th>{[item.previstoPagar, item.previstoReceber, item.realizadoPagar, item.realizadoReceber, item.realizadoReceber - item.realizadoPagar].map((valor, indice) => <td key={indice} data-rotulo={COLUNAS_DO_FLUXO[indice + 1]}>{moeda(valor)}</td>)}</tr>)}</tbody></table></div>
  // #3393: barras pareadas Recebido x Pago por período; a tabela abaixo é o texto equivalente.
  const linhasGrafico = consulta.dados ?? []
  const escala = escalaDasBarras(linhasGrafico.flatMap((item) => [item.realizadoReceber, item.realizadoPagar]))
  const grafico = escala.some(Boolean) && <figure className={css.grafico}>
    <figcaption className={css.legendaGrafico}><span><i className={css.barraRecebido} />Recebido</span><span><i className={css.barraPago} />Pago</span><span>Saldo do período à direita; os valores exatos vêm abaixo.</span></figcaption>
    <ol aria-hidden="true">{linhasGrafico.map((item, indice) => <li key={item.inicioBucket ?? item.rotulo}><span className={css.rotuloGrafico}>{item.rotulo}</span>
      <span className={css.parBarras}><i className={css.barraRecebido} style={{ width: `${escala[indice * 2]}%` }} /><i className={css.barraPago} style={{ width: `${escala[indice * 2 + 1]}%` }} /></span>
      <b className={tomDoSaldo(item.realizadoReceber - item.realizadoPagar)}>{comSinal(item.realizadoReceber - item.realizadoPagar)}</b></li>)}</ol>
  </figure>
  const exportar = async () => {
    setExportando(true); setErroExportacao(null)
    try {
      const { baixarCsv } = await import('../../../componentes/baixarCsv')
      baixarCsv(`financeiro-${filtros.inicio}-${filtros.fim}.csv`, COLUNAS_DO_FLUXO, consulta.dados.map((item) => [item.rotulo, item.previstoPagar, item.previstoReceber, item.realizadoPagar, item.realizadoReceber, item.realizadoReceber - item.realizadoPagar]))
    } catch (erro) { setErroExportacao(falhaDaPlanilha(erro)) } finally { setExportando(false) }
  }
  const semRecorte = !filtros.categoriaId && !filtros.centroCustoId
  return <div className={css.painel}>
    <TopoDaTela titulo="Relatórios" />
    <Secao titulo="Fluxo de caixa" acoes={<>
      <Explicacao rotulo="Como ler o fluxo de caixa">Previsto por vencimento; o período já vem até o fim do mês. Soma o que vence no período, inclusive o que já foi pago. {semRecorte ? 'Pago e Recebido somam contas, pedidos, vendas e movimentos do Caixa.' : 'Com categoria ou centro de custo, Pago e Recebido são só das contas.'}</Explicacao>
      <BotaoIcone rotulo="Ampliar relatório" icone="ampliar" disabled={!consulta.dados?.length} aria-haspopup="dialog" onClick={() => setAberto(true)} />
      <Botao icone="download" disabled={!consulta.dados?.length || exportando} onClick={exportar}>Exportar planilha</Botao>
    </>}>
      <form onSubmit={(e) => { e.preventDefault(); setFiltros(rascunho) }}><BarraDeFiltros><PeriodoFinanceiro periodo={rascunho} aoMudar={setRascunho} />
        <CampoSelecao rotulo="Agrupar por" value={rascunho.periodicidade} onChange={(e) => campo('periodicidade', e.target.value)} opcoes={['Diario', 'Semanal', 'Mensal'].map((valor) => ({ valor, rotulo: { Diario: 'Dia', Semanal: 'Semana', Mensal: 'Mês' }[valor] }))} />
        <CampoSelecao rotulo="Categoria" value={rascunho.categoriaId} onChange={(e) => campo('categoriaId', e.target.value)} opcoes={[{ valor: '', rotulo: 'Todas' }, ...(cadastros.dados?.categorias ?? []).map((item) => ({ valor: item.id, rotulo: item.nome }))]} />
        <CampoSelecao rotulo="Centro de custo" value={rascunho.centroCustoId} onChange={(e) => campo('centroCustoId', e.target.value)} opcoes={[{ valor: '', rotulo: 'Todos' }, ...(cadastros.dados?.centros ?? []).map((item) => ({ valor: item.id, rotulo: item.nome }))]} />
        <Botao tipo="submit" variante="primario">Gerar relatório</Botao>
      </BarraDeFiltros></form>{cadastros.erro && <FalhaFinanceira oQue='As categorias e os centros de custo não carregaram.' consulta={cadastros} />}
      <EstadoFinanceiro oQue="O relatório não carregou." consulta={consulta}><div className={css.painel}><p className={css.aviso}>{semRecorte ? `Pago e Recebido ${TROCA_DE_GAVETA_SOMADA}` : 'Previsto por vencimento; Pago e Recebido só das contas, porque pedidos e vendas não têm categoria nem centro de custo.'}</p>{erroExportacao && <div ref={trazerParaATela}><ErroFinanceiro erro={erroExportacao} /></div>}{consulta.dados?.every((i) => !i.previstoPagar && !i.previstoReceber && !i.realizadoPagar && !i.realizadoReceber) && <p className={css.aviso}>Sem movimentos neste período. Cadastre contas ou registre vendas para ver o fluxo.</p>}{grafico}{tabela}</div></EstadoFinanceiro>
    </Secao>
    {aberto && <Modal titulo="Relatório de fluxo de caixa" aoFechar={() => setAberto(false)} largura="min(1100px, calc(100vw - 24px))">{tabela}</Modal>}
  </div>
}

function CadastrosFinanceiros({ tipo }) {
  const { acoes } = useAcessoModulos()
  const categoria = tipo === 'categorias'
  const podeGerenciar = acoes[categoria ? 'gerenciarCategoriasFinanceiras' : 'gerenciarCentrosCusto'] === true
  const consulta = useConsultaFinanceira(categoria ? listarCategoriasFinanceiras : listarCentrosFinanceiros)
  const [modal, setModal] = useState(null)
  const [busca, setBusca] = useState('')
  const itens = consulta.dados?.filter((item) => item.nome.toLocaleLowerCase('pt-BR').includes(busca.toLocaleLowerCase('pt-BR'))) ?? []
  // Categoria separa Receita de Despesa; centro de custo não tem tipo.
  const grupos = categoria
    ? [...new Set(['Receita', 'Despesa', ...itens.map((item) => nomeDoTipoDeCategoria(item.tipo))])].map((tipo) => [tipo, itens.filter((item) => nomeDoTipoDeCategoria(item.tipo) === tipo)]).filter(([, doGrupo]) => doGrupo.length)
    : itens.length ? [[null, itens]] : []
  const nova = categoria ? 'Nova categoria' : 'Novo centro de custo'
  const abrirNovo = () => setModal({ tipo: 'editar' })
  const temCadastro = consulta.dados?.length > 0
  const titulo = categoria ? 'Categorias financeiras' : 'Centros de custo'
  return <div className={css.painel}>
    <TopoDaTela titulo={titulo}>{podeGerenciar && <Botao variante="primario" icone="mais" aria-haspopup="dialog" onClick={abrirNovo}>{nova}</Botao>}</TopoDaTela>
    {temCadastro && <BarraDeFiltros><CampoTexto rotulo={categoria ? 'Buscar categoria' : 'Buscar centro de custo'} rotuloOculto placeholder={categoria ? 'Buscar categoria' : 'Buscar centro de custo'} tipo="search" data-lupa value={busca} onChange={(e) => setBusca(e.target.value)} /></BarraDeFiltros>}
    <EstadoFinanceiro oQue={categoria ? 'As categorias não carregaram.' : 'Os centros de custo não carregaram.'} consulta={consulta}>
      <div className={categoria ? css.porTipo : css.listaUnica}>{grupos.map(([tipo, doGrupo]) => {
        const lista = <Linhas>{doGrupo.map((item) => {
          const ativo = categoria ? item.ativa : item.ativo
          return <Linha key={item.id} nivel={tipo ? 'h3' : 'h2'} titulo={item.nome}
            apoio={<>{categoria ? null : item.codigo}{!ativo && <> <Pilula tom="neutro">{categoria ? 'Inativa' : 'Inativo'}</Pilula></>}</>}
            acoes={podeGerenciar && <>
              <BotaoIcone rotulo={`Editar ${item.nome}`} icone="lapis" aria-haspopup="dialog" onClick={() => setModal({ tipo: 'editar', item })} />
              <MenuDeAcoes rotulo={`Mais opções de ${item.nome}`} itens={[ativo
                ? { chave: 'inativar', rotulo: 'Inativar', icone: 'circle-x', abreJanela: true, aoEscolher: () => setModal({ tipo: 'inativar', item }) }
                : { chave: 'reativar', rotulo: 'Reativar', icone: 'refresh-cw', abreJanela: true, aoEscolher: () => setModal({ tipo: 'reativar', item }) }]} />
            </>} />
        })}</Linhas>
        return tipo ? <Secao key={tipo} titulo={tipo} contagem={doGrupo.length}>{lista}</Secao> : <div key="centros">{lista}</div>
      })}</div>
      {!itens.length && (busca
        ? <Vazio icone="search" titulo="Nada encontrado">Revise o texto da busca.</Vazio>
        : <Vazio icone={categoria ? 'etiqueta' : 'alvo'} titulo={categoria ? 'Nenhuma categoria ainda' : 'Nenhum centro de custo ainda'} acao={podeGerenciar ? <Botao icone="mais" aria-haspopup="dialog" onClick={abrirNovo}>{categoria ? 'Cadastrar a primeira categoria' : 'Cadastrar o primeiro centro'}</Botao> : undefined}>{categoria ? 'Categorias como Aluguel ou Fornecedores organizam as contas.' : 'Centros como Cozinha ou Entregas mostram quanto cada área gasta.'}</Vazio>)}
    </EstadoFinanceiro>
    {modal?.tipo === 'editar' && <ModalCadastroFinanceiro tipo={tipo} item={modal.item} aoFechar={() => setModal(null)} aoGravar={consulta.recarregar} />}
    {modal?.tipo === 'reativar' && <ModalConfirmacaoFinanceira onde="na lista" oQue={categoria ? 'A categoria não foi reativada.' : 'O centro de custo não foi reativado.'} titulo="Reativar cadastro" descricao={`Reativar ${modal.item.nome}? Volta a aparecer na escolha das contas novas.`} acao={() => reativarCadastroFinanceiro(categoria ? tipo : 'centros-custo', modal.item.id)} aoFechar={() => setModal(null)} aoGravar={consulta.recarregar} />}
    {modal?.tipo === 'inativar' && <ModalConfirmacaoFinanceira onde="na lista" oQue={categoria ? 'A categoria não foi inativada.' : 'O centro de custo não foi inativado.'} titulo={categoria ? 'Inativar categoria' : 'Inativar centro de custo'} salvar={categoria ? 'Inativar categoria' : 'Inativar centro de custo'} variante="perigo" descricao={`Inativar ${modal.item.nome}? As contas existentes conservam seu histórico.`} acao={() => inativarCadastroFinanceiro(categoria ? tipo : 'centros-custo', modal.item.id)} aoFechar={() => setModal(null)} aoGravar={consulta.recarregar} />}
  </div>
}

export function PainelFinanceiro({ tela }) {
  const { acoes } = useAcessoModulos()
  const permitido = tela === 'pagar' ? acoes.visualizarContasPagar : tela === 'receber' ? acoes.visualizarContasReceber : acoes.visualizarContasPagar || acoes.visualizarContasReceber
  if (!permitido) return <Vazio titulo="Seu perfil não pode consultar estas contas">Consulte o Caixa do dia ou peça à administração da loja para revisar seu acesso.</Vazio>
  if (['pagar', 'receber'].includes(tela)) return <ContasFinanceiras key={tela} lado={tela} />
  if (tela === 'extrato') return <ExtratoFinanceiro />
  if (tela === 'relatorios') return <><RelatoriosFinanceiros /><PedidosPorAnuncio /></>
  if (['categorias', 'centros'].includes(tela)) return <CadastrosFinanceiros key={tela} tipo={tela} />
  return <ResumoFinanceiro />
}
