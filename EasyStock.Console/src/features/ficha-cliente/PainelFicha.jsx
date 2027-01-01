import { useEffect, useState } from 'react'
import { abrirSecao } from '../../hooks/useRecolhido'
import { useMaisAbaixo } from '../../hooks/useMaisAbaixo'
import { useDroppable } from '@dnd-kit/core'
import { Botao } from '../../componentes/Botao'
import { Icone } from '../../componentes/Icone'
import { Modal } from '../../componentes/Modal'
import { PainelMovel, usePainelMovel } from '../../componentes/PainelMovel'
import { Vazio } from '../../componentes/Vazio'
import { useAcoes, useAtendimento, useCatalogo } from '../../aplicacao/contextos'
import { useSimulacaoDoPedido } from '../../aplicacao/useSimulacaoDoPedido'
import { useAcaoDisponivel } from '../../aplicacao/useAcaoDisponivel'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { useADevolver } from '../../aplicacao/useADevolver'
import { conversaEncerrada, estaBloqueada } from '../../dominio/conversa'
import { acoesDaConversa } from '../../dominio/acoesDaConversa'
import { faltaDaCobranca, valorSugeridoParaBaixa } from '../../dominio/cobranca'
import { faixaDoPedido } from '../../dominio/entrega'
import { faixasDeDistancia, situacaoDoCep } from '../../dominio/areaEntrega'
import { bannerDoEnderecoCapturado, leadSemCadastro, temPosVenda } from '../../dominio/cadastroDoLead'
import { ROTULOS, rotuloDoPedido } from '../../dominio/rotulos'
import { comandaTravada, numeroDaComanda, pedidoEncerrado, totalDoPedido } from '../../dominio/pedido'
import { faltaPagar } from '../../dominio/pagamento'
import { moeda } from '../../dominio/formato'
import { ALVOS_DO_MOTIVO, pendenciaAntesDeCobrar } from '../../dominio/resumoPedido'
import { pedidoMudou } from '../../dominio/cicloDaFicha'
import { permissaoDeEscrita } from '../../dominio/janela'
import { canalDaConversa } from '../../dominio/canal'
import { chavesDaFicha, primeiroPassoAntesDaVenda } from '../../dominio/ficha'
import { BarraProximoPasso } from './BarraProximoPasso'
import { ConferenciaPessoaDaComanda } from './ConferenciaPessoaDaComanda'
import { focarCampoDaFicha } from './focarCampoDaFicha'
import { BlocoCobranca } from './BlocoCobranca'
import { BlocoDevolucoes } from './BlocoDevolucoes'
import { FichaDoClienteNoAtendimento } from './FichaDoClienteNoAtendimento'
import { BlocoEnderecoCapturado } from './BlocoEnderecoCapturado'
import { BlocoOcorrencia } from './BlocoOcorrencia'
import { BlocoOcorrenciasApi } from './BlocoOcorrenciasApi'
import { BlocoEntrega } from './BlocoEntrega'
import { BlocoFreteApi } from './BlocoFreteApi'
import { BlocoPedido } from './BlocoPedido'
import { CartaoDoCliente } from './CartaoDoCliente'
import { Tooltip } from '../../componentes/Tooltip'
import { LinhaDoTopo } from './LinhaDoTopo'
import { ConferenciaVinculo } from './CorrecaoVinculoCliente'
import { fraseDoPedido } from '../../dominio/fraseDoPedido'
import { apresentacaoDoNome, nomeDaConversa } from '../../dominio/nomeDoContato'
import { itemPorSku } from '../../dominio/cardapio'
import { NotasDoCliente } from './NotasDoCliente'
import { MenuDaFicha } from './MenuDaFicha'
import { useBaixarFicha } from './useBaixarFicha'
import { AreaColaborativaIa, BlocoColaborativoIa } from './AreaColaborativaIa'
import { ConsultaFreteCliente } from './ConsultaFreteCliente'
import { MapaDaViagem } from './MapaViagem'
import { useViagemDoCliente } from '../../aplicacao/useViagemDoCliente'
import { ExtratoDoPedido } from './ExtratoDoPedido'
import { ComandaDoCliente } from './ComandaDoCliente'
import {
  acoesDoPedido, bairroDoEndereco, itensDoMenuDaFicha, resumoDaEntrega, resumoDoPagamento, saldoEmDestaque,
} from './apresentacaoDaFicha'
import css from './ficha.module.css'

export function PainelFicha(props) {
  const { selecionada } = useAtendimento()
  // Nenhum formulário ou modal do ciclo anterior atravessa a troca de contexto.
  // #2185 (F5): o rascunho que vira pedido (`pedidoId` aparece) segue o mesmo ciclo; antes a chave trocava e a
  // Ficha remontava com o cadastro pela metade.
  const agora = {
    conversa: selecionada?.id, encerrada: conversaEncerrada(selecionada),
    pedidoId: selecionada?.pedido?.pedidoId ?? null, numero: selecionada?.pedido?.numero ?? null,
  }
  const [visto, setVisto] = useState({ ...agora, ciclo: 0 })
  const recomeca = visto.conversa !== agora.conversa || visto.encerrada !== agora.encerrada || pedidoMudou(visto, agora)
  if (recomeca) setVisto({ ...agora, ciclo: visto.ciclo + 1 })
  else if (visto.pedidoId !== agora.pedidoId || visto.numero !== agora.numero) setVisto({ ...visto, pedidoId: agora.pedidoId, numero: agora.numero })
  return <FichaDoAtendimento key={`${visto.conversa}:${visto.ciclo}`} {...props} />
}

function AcessoDaFicha({ titulo, resumo, icone, aoAbrir, painel, focoReserva = painel }) {
  return <button type="button" className={css.acessoFicha} onClick={aoAbrir} aria-haspopup={painel ? undefined : 'dialog'} data-foco-reserva={focoReserva}>
    {icone && <Icone nome={icone} tamanho={20} />}
    <span><strong>{titulo}</strong><Tooltip texto={resumo} soSeCortado><small>{resumo}</small></Tooltip></span>
    <Icone nome="chevron-right" tamanho={20} />
  </button>
}

function BlocoIaMovel({ bloco, escopoId, aoRecolher, visivel, ...acoes }) {
  const controle = usePainelMovel(escopoId, `ia:${bloco.geracaoId}:${bloco.id}`)
  const soltar = controle.soltar
  useEffect(() => { soltar() }, [soltar])
  const controleComFoco = { ...controle, devolverFoco: () => {
    if (controle.devolverFoco()) return true
    const alvo = [...document.querySelectorAll('[data-organizar-ficha-ia]')]
      .find(no => no.dataset.organizarFichaIa === bloco.conversaId && !no.disabled && no.getClientRects().length)
    if (!alvo) return false
    alvo.focus({ preventScroll: true }); return true
  } }
  return <PainelMovel controle={controleComFoco} titulo="Ficha" larguraInicial={360} alturaInicial={360} focar aoRecolher={aoRecolher} visivel={visivel}>
    <BlocoColaborativoIa bloco={bloco} conversaId={bloco.conversaId} {...acoes} />
  </PainelMovel>
}

function MapaMovelDaFicha({ controle, dados, clienteId, visivel }) {
  const acompanhamento = useViagemDoCliente({ clienteId: dados?.clienteId ?? clienteId, pedidoId: dados?.pedidoId, ativo: visivel && controle.solto && Boolean(dados?.pedidoId) })
  if (!dados) return null
  return <PainelMovel controle={controle} titulo={`Viagem · ${dados.nomeCliente}`} larguraInicial={520} alturaInicial={560} visivel={visivel}>
    <MapaDaViagem {...dados} viagem={acompanhamento.lida ? acompanhamento.viagem : dados.viagem} />
    {acompanhamento.erro && <p role="status">Não foi possível atualizar a viagem. <Botao variante="texto" onClick={acompanhamento.atualizar}>Tentar de novo</Botao></p>}
  </PainelMovel>
}

function FichaDoAtendimento({ aoAbrirCardapio, aoAbrirNota, aoRascunho, acaoCompartilhar, acoesCabecalho,
  visivel = true, comandaVisivel = visivel, solicitacaoFicha, aoConsumirSolicitacaoFicha }) {
  const {
    selecionada, conversas, alertasEstoque, ultimoAvanco, agora, assumidas, fonteApi, sessao,
  } = useAtendimento()
  const {
    avancarEsteira, cadastrarEndereco, fecharAlerta,
    ajustarQuantidade, ajustarObservacao, gerarPedido, desfazerEsteira, corrigirPasso,
    gerarCobranca, reenviarCobranca, confirmarPagamento,
    marcarComprovante, aceitarDivergencia, escolherJanela, forcarEncaixe,
    cancelarPedido, marcarEstorno, abrirEncerramento, decidirAreaEntrega, escolherMeioPagamento,
    alterarMeioPagamento, desfazerPagamento, aprovarPedido, novaComanda, recarregarPedido,
  } = useAcoes()
  const { janelas, prefixosCepAtendidos, cardapio, canais } = useCatalogo()
  // #1884 ("Quanto fica?"): uma simulação por comanda, para a comanda e a barra mostrarem os mesmos números.
  const simulacao = useSimulacaoDoPedido({
    conversaId: selecionada?.id, clienteId: selecionada?.clienteId, endereco: selecionada?.cliente?.endereco,
    pedido: selecionada?.pedido, ativo: Boolean(fonteApi && selecionada && !conversaEncerrada(selecionada)),
  })
  // J2 (#1990): pedido pago cancelado diz no Resumo e no Pagamento quanto falta devolver.
  const aDevolver = useADevolver(fonteApi ? selecionada?.pedido : null)
  const [secao, setSecao] = useState(null)
  const refConteudo = useMaisAbaixo()
  // #2849: quem pediu para editar (menu, endereço) cai na ficha única já com o formulário aberto.
  const [editarFicha, setEditarFicha] = useState(false)
  // #3207: "Cadastrar cliente" do cartão do lead abre a ficha já no formulário de cadastro; toda outra
  // abertura (nome, avatar, motivo, comanda) passa por abrirFicha e zera o cadastro forçado.
  const [cadastrarLead, setCadastrarLead] = useState(false)
  const abrirFicha = () => { setCadastrarLead(false); setSecao('cliente') }
  const abrirFichaEditando = () => { setEditarFicha(true); abrirFicha() }
  const abrirCadastroDoLead = () => { setCadastrarLead(true); setSecao('cliente') }
  // #2232 (F1, F7): o menu "Ações da ficha" reúne cadastro, PDF e as ações do pedido.
  const disponivel = useAcaoDisponivel()
  const { acoes: capacidades } = useAcessoModulos()
  const pdfDaFicha = useBaixarFicha({ clienteId: selecionada?.clienteId, fonteApi })
  const [vinculando, setVinculando] = useState(false)
  const [pedidoDeAcao, setPedidoDeAcao] = useState({ chave: null, n: 0 })
  const [blocosSoltos, setBlocosSoltos] = useState([])
  const [freteAberto, setFreteAberto] = useState(false)
  const [mapaAoLado, setMapaAoLado] = useState(null)
  const escopoMovel = `ficha:${sessao?.empresa?.id ?? 'demo'}:${sessao?.usuario?.id ?? 'demo'}:${selecionada?.id ?? 'sem-conversa'}`
  const comandaMovel = usePainelMovel(escopoMovel, 'comanda')
  const mapaMovel = usePainelMovel(escopoMovel, 'mapa')
  const soltarComanda = comandaMovel.soltar
  useEffect(() => {
    if (!visivel || !solicitacaoFicha || solicitacaoFicha.conversaId !== selecionada?.id) return
    if (solicitacaoFicha.destino === 'cadastro') abrirFicha()
    else {
      setSecao(null)
      if (selecionada?.pedido) soltarComanda()
    }
    aoConsumirSolicitacaoFicha?.()
  }, [visivel, solicitacaoFicha, selecionada?.id, selecionada?.pedido, soltarComanda, aoConsumirSolicitacaoFicha])
  const abrirComanda = () => comandaMovel.soltar()
  const abrirMapaAoLado = (dados) => {
    setMapaAoLado(dados); setFreteAberto(false)
    mapaMovel.soltar({ x: Math.max(8, window.innerWidth - 540), y: 96 })
  }
  // #1686 (item 4): "Cancelar e refazer" na Seleção abre a confirmação de cancelar da barra.
  const [pedidoDeCancelar, setPedidoDeCancelar] = useState(0)
  // #4173: quantas vezes a janela Pagamento terminou com dinheiro no pedido. A barra segue montada atrás dela, com o formulário que já
  // estava aberto.
  const [pagosPelaJanela, setPagosPelaJanela] = useState(0)
  // #1683: conversa em que o cliente está escolhendo pelo link (quem sabe é a ComandaDoCliente).
  const [conversaEscolhendo, setConversaEscolhendo] = useState(null)
  const { setNodeRef: receberPrato, isOver: recebendoPrato } = useDroppable({
    id: 'comanda-resumo', data: { type: 'comanda' },
    disabled: Boolean(secao) || comandaMovel.solto || !selecionada?.pedido || conversaEncerrada(selecionada) || pedidoEncerrado(selecionada?.pedido)
      || comandaTravada(selecionada?.pedido, { fonteApi }) || conversaEscolhendo === selecionada?.id,
  })

  if (!selecionada) {
    return (
      <Vazio titulo="Ficha">
        Escolha uma conversa para ver o cliente e o pedido.
      </Vazio>
    )
  }

  const { cliente, pedido } = selecionada
  const editavel = !conversaEncerrada(selecionada)
  const faixa = faixaDoPedido(janelas, pedido)
  const avancoEm = ultimoAvanco?.conversaId === selecionada.id ? ultimoAvanco.em : null
  const primeiroNome = selecionada.nome.split(' ')[0]
  const clienteEscolhendo = conversaEscolhendo === selecionada.id
  const numero = selecionada.numeroComanda || (pedido ? numeroDaComanda(pedido, { fonteApi }) : null)
  const posVenda = pedido && pedidoEncerrado(pedido)
  const pedidoCriado = Boolean(pedido && (fonteApi ? pedido.pedidoId : pedido.cobranca || pedido.estado !== 'aguardando'))
  const tituloPedido = 'Revisar pedido'
  const total = pedido?.totalApi ?? totalDoPedido(pedido, cardapio)
  const saldo = faltaPagar(pedido, cardapio)
  // #1868: o saldo ganha linha própria no Resumo; o acesso Pagamento não repete o valor.
  const destacaSaldo = saldoEmDestaque({ editavel, pedidoCriado, saldo, cancelado: pedido?.estado === 'cancelado' })
  const resumoPagamento = resumoDoPagamento({ cancelado: pedido?.estado === 'cancelado', saldo, destaque: destacaSaldo, aDevolver })
  // #1474 (R3): o que falta antes de gerar a cobrança, na ordem em que se resolve. A barra
  // mostra o motivo e desabilita o botão em vez de deixar o EasyStok recusar depois.
  const foraDaJanela = fonteApi && permissaoDeEscrita(selecionada, agora, canalDaConversa(canais, selecionada)).motivo?.acao === 'janela'
  const pendencia = pedido
    ? pendenciaAntesDeCobrar({ pedido, clienteId: selecionada.clienteId, endereco: cliente.endereco, bloqueado: estaBloqueada(selecionada) }, {
      fonteApi,
    })
    : null
  const prerequisito = pendencia?.motivo ?? null
  // #2232 (F7): o que o ⋮ da barra oferecia, agora no menu do cabeçalho.
  const acoesDoMenu = acoesDoPedido({ pedido: editavel ? pedido : null, fonteApi, disponivel, capacidades })
  const escolherNoMenu = (chave) => {
    if (chave === 'editar') abrirFichaEditando()
    else if (chave === 'vincular') setVinculando(true)
    else if (chave === 'baixar') pdfDaFicha.baixar()
    else if (chave === 'encerrar') aoEncerrarAtendimento?.()
    else setPedidoDeAcao(({ n }) => ({ chave, n: n + 1 }))
  }

  // Texto pronto que o cliente lê ao cancelar (mesmo padrão de ENVIAR_MIDIA e
  // GERAR_PEDIDO: o domínio não escreve copy, quem monta é a tela). Reusado
  // pelo cancelamento direto e por "Encerrar atendimento" quando ele precisa
  // cancelar o pedido antes de fechar a conversa (secao 6, "ao zerar").
  const aoCancelarPedido = (motivo) => cancelarPedido(
    selecionada.id, fonteApi ? motivo : 'Cancelei o pedido ' + pedido.numero + '. Qualquer coisa, é só chamar.',
  )
  // Ponta (c) da integração: a barra do pedido (Entregue, Cancelado) e o
  // anel zerado abrem a MESMA modal do cabeçalho e do menu ⋯, com o resumo.
  // Quem cancela pedido sem pagamento é a própria modal (faixa da seção 5).
  // #3374 (C12): Concluir só depois de assumir (mesma conta do ⋮ da conversa); sem a ação, os botões não aparecem.
  const concluivel = acoesDaConversa({
    conversa: selecionada, pausado: assumidas?.[selecionada.id] ?? false,
    bloqueada: estaBloqueada(selecionada),
  }).concluir
  const aoEncerrarAtendimento = concluivel ? () => { setSecao(null); abrirEncerramento(selecionada.id) } : undefined
  const abrirCardapio = () => { setSecao(null); aoAbrirCardapio() }
  // #1686 (item 9): o link do motivo abre onde ele se resolve e põe o foco no campo.
  const irParaMotivo = (alvo) => {
    if (alvo === ALVOS_DO_MOTIVO.CARDAPIO) { abrirCardapio(); return }
    if (alvo === ALVOS_DO_MOTIVO.JANELA) { abrirComanda(); focarCampoDaFicha('janela'); return }
    abrirSecao('contato')
    abrirFicha()
    focarCampoDaFicha(alvo)
  }
  const chaves = chavesDaFicha({
    conversaId: selecionada.id, pedidoId: pedido?.pedidoId ?? null,
    pagamentos: (pedido?.pagamentosApi ?? []).map((p) => p.pagamentoId),
  })
  const nomeNoTopo = apresentacaoDoNome(nomeDaConversa(selecionada), { comanda: selecionada.numeroComanda })
  const titulo = /^visitante/i.test(nomeNoTopo.rotulo) ? 'Visitante' : nomeNoTopo.completo || nomeNoTopo.rotulo
  // #4071: quem nunca comprou não tem histórico nem pós-venda para ver.
  const semCompra = leadSemCadastro(selecionada) || (cliente.pedidos === 0 && !pedidoCriado)
  // #4071: pedido feito no site não reenvia link à mão; a cobrança leva a origem até quem a descreve.
  const doSite = selecionada.pedidoDoSite ?? selecionada.canal === 'Chat do site'
  const pedidoCobrado = pedido?.cobranca ? { ...pedido, cobranca: { ...pedido.cobranca, doSite } } : pedido
  const frase = pedido && fraseDoPedido({
    pedido: { ...pedido, itens: pedido.itens.map((i) => ({ ...i, nome: itemPorSku(cardapio, i.sku)?.nome ?? i.nome })) },
    total, saldo, entrega: pedido.frete > 0, emMontagem: !pedidoCriado,
    sinal: pedido.sinalNaReserva ? valorSugeridoParaBaixa(pedido) : 0,
  })
  // #1761 (L10): sem pedido, "Adicionar itens" é o próximo passo e mora no bloco da comanda.
  // #1806: lead sem cadastro cadastra primeiro, com o formulário já preenchido pela conversa.
  const cadastrarPrimeiro = primeiroPassoAntesDaVenda({ conversa: selecionada, pedido, fonteApi }) === 'cadastro'
  const acaoMontar = !clienteEscolhendo && (!pedido || (!pedidoCriado && !comandaTravada(pedido, { fonteApi })))
    // #3265 (R2): primário só com pedido em montagem; sem pedido (ou com o cadastro antes da venda) é secundário.
    ? <Botao largo variante={pedido && !cadastrarPrimeiro ? 'primario' : 'secundario'} icone="plus" aria-label="Adicionar itens" disabled={!editavel} onClick={aoAbrirCardapio}>{pedido?.itens?.length ? 'Itens' : 'Montar pedido'}</Botao>
    : null
  const comandaCompartilhada = <ComandaDoCliente key={chaves.comandaCompartilhada} conversaId={selecionada.id} compacta
    nomeCliente={selecionada.nome}
    numeroComanda={numero} ativo={fonteApi} acaoCompartilhar={acaoCompartilhar}
    pedido={pedido} aoMudarEscolha={setConversaEscolhendo} />

  return (
    <div className={css.painel}>
      <header className={css.cabecalhoFicha} data-cabecalho-ficha>
        <div className={css.topo}>
          <h2><button type="button" onClick={abrirFicha} aria-label={`Abrir ficha de ${titulo}`}>{titulo}</button></h2>
          <LinhaDoTopo conversa={selecionada} conversas={conversas} />
        </div>
        <span className={css.ferramentasFicha}>
          <MenuDaFicha itens={itensDoMenuDaFicha({ acoes: acoesDoMenu, comPedido: Boolean(pedido && editavel), podeConcluir: Boolean(aoEncerrarAtendimento), podeVincular: Boolean(fonteApi && editavel && capacidades?.corrigirVinculoClienteConversa && leadSemCadastro(selecionada)) })} pdf={pdfDaFicha}
            aoEscolher={escolherNoMenu} />
          {acoesCabecalho}
        </span>
      </header>
      {/* Alerta no topo, em corpo de texto e como região viva. Estava nascendo
          a 1140 px de altura, em 13 px, invisível na prática. Lista, não campo
          único: um segundo desacerto de saldo não pode apagar o primeiro antes
          dela ver os dois (QA2-16). */}
      {alertasEstoque.map((item) => (
        <output key={item.id} className={css.alerta}>
          <Icone nome="alerta" />
          <p>{item.texto}</p>
          <Botao onClick={() => fecharAlerta(item.id)}>Entendi</Botao>
        </output>
      ))}

      <div className={css.conteudo} ref={refConteudo}>
        {/* #1839: o cliente sempre à vista (resumo da IA, total de pedidos, tags e a última nota). */}
        <CartaoDoCliente conversa={selecionada} fonteApi={fonteApi} mostrarEntrega={false} aoAbrir={abrirFicha} aoVincular={() => setVinculando(true)} aoCadastrar={editavel ? abrirCadastroDoLead : undefined}
          aoVerEntrega={pedidoCriado ? abrirComanda : undefined} aoVerAoLado={abrirMapaAoLado} focoFrete={mapaMovel.chave}
          aoConsultarFrete={() => setFreteAberto(true)} />

        <section ref={receberPrato} className={css.resumoAtual} data-recebendo-prato={recebendoPrato || undefined} aria-label="Resumo do atendimento">
          <h3>{!editavel ? 'Conversa concluída' : numero ? rotuloDoPedido(numero) : ROTULOS.PEDIDO}</h3>
          <p>{!editavel ? 'O histórico está guardado.' : frase || 'Nenhum pedido ainda.'}</p>
          {aDevolver > 0 && <p className={css.saldoFicha}>{moeda(aDevolver)} a devolver</p>}
          {/* #2420: a ação de montar mora dentro do cartão da comanda. */}
          {editavel && acaoMontar && <div className={css.acaoMontar}>{acaoMontar}</div>}
          {/* #1686 (item 3): pedido entregue ou cancelado, a mesma conversa começa outra compra. #2427: no cartão. */}
          {editavel && fonteApi && posVenda && novaComanda && (
            <div className={css.acaoMontar}>
              <Botao largo variante="secundario" icone="plus" onClick={() => novaComanda(selecionada.id)}>Novo pedido</Botao>
            </div>
          )}
        </section>
        <nav className={css.acessosFicha} aria-label="Detalhes do atendimento">
          {pedido && <AcessoDaFicha painel={comandaMovel.chave} icone="shopping-cart" titulo={editavel ? tituloPedido : 'Consultar pedido vinculado'}
            resumo={editavel ? faixa || 'Itens e horário' : 'Só consulta'} aoAbrir={abrirComanda} />}
          {(pedidoCriado || (fonteApi && selecionada.clienteId)) && <AcessoDaFicha icone="map-pin" titulo="Entrega" focoReserva={mapaMovel.chave}
            resumo={resumoDaEntrega({ faixa: pedido ? faixa : null, endereco: cliente.endereco, bairro: bairroDoEndereco(cliente.endereco) })} aoAbrir={() => cliente.endereco ? setFreteAberto(true) : abrirFichaEditando()} />}
          {editavel && pedidoCriado && <AcessoDaFicha icone="credit-card" titulo="Pagamento" resumo={resumoPagamento} aoAbrir={() => setSecao('pagamento')} />}
          {!semCompra && <AcessoDaFicha icone="historico" titulo="Histórico do cliente"
            resumo={cliente.pedidos != null ? `${cliente.pedidos} ${cliente.pedidos === 1 ? 'compra' : 'compras'}` : 'Notas e conversas'} aoAbrir={abrirFicha} />}
          {editavel && pedidoCriado && temPosVenda(selecionada, { fonteApi }) && <AcessoDaFicha icone="undo-2" titulo="Pós-venda"
            resumo={pedido.ocorrencia ? 'Acompanhar problema relatado' : 'Ocorrências e devoluções'} aoAbrir={() => setSecao('pos-venda')} />}
        </nav>
        <div className={css.notasDaFicha}>
          <NotasDoCliente key={selecionada.id} conversaId={selecionada.id} clienteId={selecionada.clienteId ?? selecionada.id}
            clienteNome={selecionada.nome} fonteApi={fonteApi && Boolean(selecionada.clienteId)} notas={cliente.notas ?? []} observacao={cliente.observacoes ?? null}
            aoCriarNota={editavel ? aoAbrirNota : undefined} podeCriarNota />
        </div>
        {editavel && fonteApi && (pedido || !semCompra) && <details className={css.linkCompartilhado}><summary>Link do cliente<Icone nome="chevron-down" tamanho={16} /></summary>{comandaCompartilhada}</details>}
        {fonteApi && editavel && (pedido || !semCompra) && <AreaColaborativaIa conversaId={selecionada.id}
          aoAbrirComanda={pedido ? abrirComanda : undefined} aoProporNota={aoAbrirNota}
          aoCalcularFrete={() => setFreteAberto(true)} aoAbrirCardapio={aoAbrirCardapio} aoRascunho={aoRascunho}
          blocosSoltos={blocosSoltos.map((b) => `${b.geracaoId}:${b.id}`)}
          aoSoltar={(bloco) => setBlocosSoltos((atuais) => atuais.some((b) => b.geracaoId === bloco.geracaoId && b.id === bloco.id) ? atuais : [...atuais, bloco])} />}


      </div>

      {vinculando && <ConferenciaVinculo key={`vinculo:${selecionada.id}`} conversa={selecionada} aoFechar={() => setVinculando(false)} />}

      {secao === 'cliente' && <FichaDoClienteNoAtendimento key={`ficha:${selecionada.id}`} conversa={selecionada} editarAoAbrir={editarFicha} cadastrarLead={cadastrarLead} aoFechar={() => { setSecao(null); setEditarFicha(false); setCadastrarLead(false) }}>

        {/* #3207: aberta por "Cadastrar cliente", o formulário já traz o endereço captado; o banner seria um segundo caminho. */}
        {cliente.enderecoCapturado && !cliente.endereco && bannerDoEnderecoCapturado(cadastrarLead, fonteApi ? null : situacaoDoCep(cliente.enderecoCapturado, prefixosCepAtendidos)) && (
          <BlocoEnderecoCapturado
            key={selecionada.id}
            conversa={fonteApi ? selecionada : undefined}
            endereco={cliente.enderecoCapturado}
            // #1474 (R9): no modo API os prefixos de CEP são da demonstração; quem diz se o
            // endereço está na área é o EasyStok, ao cadastrar (aviso "fora da área").
            situacaoArea={fonteApi ? null : situacaoDoCep(cliente.enderecoCapturado, prefixosCepAtendidos)}
            faixasDeDistancia={fonteApi ? null : faixasDeDistancia(cliente.enderecoCapturado, prefixosCepAtendidos)}
            aoConfirmar={(identidade, endereco) => cadastrarEndereco(selecionada.id, identidade, endereco)}
            aoDecidirArea={(decisao) => decidirAreaEntrega(selecionada.id, decisao, agora)}
          />
        )}

      </FichaDoClienteNoAtendimento>}

      {pedido && <PainelMovel controle={comandaMovel} titulo={`${ROTULOS.PEDIDO} · ${selecionada.nome}`} larguraInicial={480} alturaInicial={480} alinharDireita visivel={comandaVisivel}>
        {editavel && !pedidoCriado && <p>Estes itens ainda estão em montagem. O pedido será criado ao gerar a cobrança.</p>}
        {!editavel && <p>Consulta da conversa concluída.</p>}
        <BlocoPedido
          pedido={pedido}
          editavel={editavel}
          aoTrocarJanela={(janela, avisar) => escolherJanela(selecionada.id, janela, avisar)}
          aoForcarEncaixe={(janela, faixa, motivo) => forcarEncaixe(selecionada.id, janela, faixa, motivo)}
          acaoAlterarPeloLink={fonteApi ? acaoCompartilhar : null}
          aoCancelarParaRefazer={() => { setSecao(null); setPedidoDeCancelar((n) => n + 1) }}
          aoAbrirCardapio={abrirCardapio}
          aoAjustar={(chave, delta) => ajustarQuantidade(selecionada.id, chave, delta)}
          aoAjustarObservacao={(chave, texto) => ajustarObservacao(selecionada.id, chave, texto)}
          foraDaJanela={foraDaJanela}
          aoGerarPedido={(meio) => { escolherMeioPagamento(selecionada.id, meio); return gerarPedido(selecionada.id, meio) }}
          nomeCliente={selecionada.nome}
          endereco={cliente.endereco}
          faixa={faixa}
          bloqueado={estaBloqueada(selecionada)}
          conversaId={selecionada.id}
          numeroComanda={pedidoCriado ? numero : null}
          clienteEscolhendo={clienteEscolhendo}
          simulacao={simulacao}
        />
        {editavel && <>
            <BlocoEntrega conversa={selecionada} />
            {fonteApi && pedido.pedidoId && <BlocoFreteApi key={chaves.frete} pedido={pedido}
              cliente={selecionada.nome} numero={numero} endereco={cliente.endereco} />}
        </>}
      </PainelMovel>}

      {freteAberto && <ConsultaFreteCliente conversa={selecionada} pedidoId={pedido?.pedidoId} aoFechar={() => setFreteAberto(false)}
        aoEditarEndereco={() => { setFreteAberto(false); abrirFichaEditando() }} aoVerAoLado={abrirMapaAoLado} />}
      <MapaMovelDaFicha controle={mapaMovel} dados={mapaAoLado ?? (mapaMovel.solto ? { pedidoId: pedido?.pedidoId, endereco: cliente.endereco, nomeCliente: selecionada.nome } : null)} clienteId={selecionada.clienteId} visivel={visivel} />
      {blocosSoltos.filter((b) => b.conversaId === selecionada.id).map((bloco) => <BlocoIaMovel key={`${bloco.geracaoId}:${bloco.id}`} bloco={bloco} escopoId={escopoMovel} visivel={visivel}
        aoAbrirComanda={pedido ? abrirComanda : undefined} aoProporNota={aoAbrirNota} aoCalcularFrete={() => setFreteAberto(true)}
        aoAbrirCardapio={aoAbrirCardapio} aoRascunho={aoRascunho}
        aoRecolher={() => setBlocosSoltos((atuais) => atuais.filter((b) => b !== bloco))} />)}

      {secao === 'pagamento' && editavel && pedido && <Modal titulo={`Pagamento · ${selecionada.nome}`} largura="md" aoFechar={() => setSecao(null)}>
        {fonteApi && <ExtratoDoPedido pedido={pedido} aDevolver={aDevolver} />}
        <BlocoCobranca
          key={chaves.cobranca}
          pedido={pedidoCobrado}
          agora={agora}
          editavel={editavel && !pedido.statusDesconhecido}
          nomeCliente={primeiroNome}
          conversaId={selecionada.id}
          aoGerar={(meio) => gerarCobranca(selecionada.id, pedido, meio)}
          aoReenviar={(valorForcado, meio) => reenviarCobranca(selecionada.id, pedido, valorForcado ?? null, meio ?? null)}
          aoMarcarComprovante={() => marcarComprovante(selecionada.id)}
          aoAceitarDivergencia={() => aceitarDivergencia(selecionada.id)}
          aoAbrirCardapio={abrirCardapio}
          aoCancelarPedido={aoCancelarPedido}
          aoEncerrarAtendimento={aoEncerrarAtendimento}
          aoAlterarMeio={(meio) => alterarMeioPagamento(selecionada.id, meio)}
          aoRegistrar={() => setPagosPelaJanela((n) => n + 1)}
        />
      </Modal>}

      {secao === 'pos-venda' && editavel && pedido && <Modal titulo={`Pós-venda · ${selecionada.nome}`} largura="md" aoFechar={() => setSecao(null)}>
            {fonteApi && pedido.pedidoId && <BlocoDevolucoes
              key={chaves.devolucoes}
              pedidoId={pedido.pedidoId}
              cancelado={pedido.estado === 'cancelado'}
              aoAlterado={() => recarregarPedido?.(selecionada.id)}
            />}
            {fonteApi && pedido.pedidoId && <BlocoOcorrenciasApi key={chaves.ocorrenciasApi} pedidoId={pedido.pedidoId} conversaId={selecionada.id} />}
            {!fonteApi && pedido.ocorrencia && (
              <BlocoOcorrencia
                key={chaves.ocorrencia}
                ocorrencia={pedido.ocorrencia}
                conversaId={selecionada.id}
                nomeCliente={selecionada.nome}
                pedido={pedido}
              />
            )}
        {!fonteApi && !pedido.ocorrencia && <p>Nenhum problema registrado neste pedido.</p>}
      </Modal>}

      {fonteApi && pedido && editavel && <ConferenciaPessoaDaComanda key={`pessoa:${selecionada.id}`} conversa={selecionada} aoAbrirCadastro={abrirFicha} />}
      {pedido && editavel && (
        <BarraProximoPasso
          key={`${selecionada.id}:${avancoEm ?? 'sem-avanco'}`}
          emDesfazer={Boolean(avancoEm)}
          simulacao={simulacao}
          pedido={pedidoCobrado}
          conversaId={selecionada.id}
          agora={agora}
          nomeCliente={primeiroNome}
          bloqueado={estaBloqueada(selecionada)}
          prerequisito={prerequisito}
          alvoDoPrerequisito={pendencia?.alvo ?? null}
          aoIrParaMotivo={irParaMotivo}
          pedidoDeCancelar={pedidoDeCancelar}
          pedidoDeAcao={pedidoDeAcao.chave ? pedidoDeAcao : null}
          pagosPelaJanela={pagosPelaJanela}
          aoAvancar={(passo, entregador, opcoes) => avancarEsteira(selecionada.id, passo, entregador, opcoes)}
          aoDesfazer={() => desfazerEsteira(selecionada.id, ultimoAvanco.mensagemId, ultimoAvanco.posEntregaId)}
          foraDaJanela={foraDaJanela}
          aoPedirMeio={() => { if (comandaMovel.solto) comandaMovel.recolher() }}
          aoGerarPix={(meio) => { escolherMeioPagamento(selecionada.id, meio); return gerarCobranca(selecionada.id, pedido, meio) }}
          aoReenviarPix={(valorForcado) => reenviarCobranca(selecionada.id, pedido, valorForcado ?? null)}
          aoAprovarPedido={aprovarPedido ? () => aprovarPedido(selecionada.id) : null}
          aoConfirmarPagamento={(valorPago, ...resto) => confirmarPagamento(selecionada.id, valorPago ?? null, ...resto)}
          aoAceitarDivergencia={() => aceitarDivergencia(selecionada.id)}
          aoCobrarDiferenca={() => reenviarCobranca(selecionada.id, pedido, faltaDaCobranca(pedido.cobranca))}
          aoVoltarEtapa={() => corrigirPasso(selecionada.id)}
          aoCancelarPedido={aoCancelarPedido}
          aoMarcarEstorno={(motivo, valor) => marcarEstorno(selecionada.id, motivo, valor)}
          aoDesfazerPagamento={(motivo) => desfazerPagamento(selecionada.id, motivo)}
          aoEncerrarAtendimento={aoEncerrarAtendimento}
        />
      )}
    </div>
  )
}
