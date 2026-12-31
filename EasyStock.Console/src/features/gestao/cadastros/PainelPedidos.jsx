import { useEffect, useRef, useState } from 'react'
import { anunciarAberturaDeConversa } from '../../../aplicacao/aberturaDeConversa'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { contextoCadastro, useContextoVisualCadastro } from '../../../aplicacao/cadastros'
import { useAcoes, useAtendimento } from '../../../aplicacao/contextos'
import { useNovoPedidoDoCliente } from '../../../aplicacao/novoPedidoDoCliente'
import { cancelarPedido, obterPedido, todosOsPedidos, useListaPedidos, useResumoPedidos } from '../../../aplicacao/pedidosCadastro'
import { useAcaoDisponivel } from '../../../aplicacao/useAcaoDisponivel'
import { BarraDeFiltros } from '../../../componentes/BarraDeFiltros'
import { useAviso } from '../../../componentes/Aviso'
import { Botao } from '../../../componentes/Botao'
import { BotaoIcone } from '../../../componentes/BotaoIcone'
import { CampoTexto } from '../../../componentes/Campo'
import { Combobox } from '../../../componentes/Combobox'
import { MenuDeAcoes } from '../../../componentes/MenuDeAcoes'
import { Modal } from '../../../componentes/Modal'
import { Pilula } from '../../../componentes/Pilula'
import { BotaoExcel } from '../../../componentes/planilha/BotaoExcel'
import { TopoDaTela } from '../../../componentes/TopoDaTela'
import { Vazio } from '../../../componentes/Vazio'
import { useMidia } from '../../../hooks/useMidia'
import { telefoneNaTela } from '../../../dominio/cadastros'
import { complementoNaTela, horaCurta, moeda } from '../../../dominio/formato'
import { CONTINUA_AQUI, falhaDeEscrita, falhaDeLeitura, saidaDaFalha, semConfirmacao } from '../../../dominio/falha'
import { hashDoModulo } from '../../../dominio/modulos'
import { planilhaDePedidos } from '../../../dominio/planilhaDePedidos'
import {
  compraDoClienteNaLinha, ENTREGAS_PEDIDO, ERRO_MOTIVO_CANCELAMENTO, itensDaLinha, MOTIVO_CANCELAMENTO_MAXIMO, motivoDoCancelamentoValido, motivoParaNaoCancelarPedido, numeroDoPedido, ORDENS_PEDIDO, PAGINA_PEDIDOS, PERIODOS_PEDIDO,
  quandoEntregar, recorteDaHash, rotuloDaSituacao, rotuloDoCanal, rotuloDoRecorte, situacaoDoPagamento, situacaoPedeAcao, SITUACAO_ATRASADOS, SITUACAO_EM_ABERTO, SITUACOES_PEDIDO, tempoNaSituacao, tituloDoPedido,
} from '../../../dominio/pedidosCadastro'
import { DetalhePedido } from './DetalhePedido'
import { FaixaDePedidos } from './FaixaDePedidos'
import { useRolagemDaLista } from './rolagemDaLista'
import base from './cadastros.module.css'
import css from './pedidos.module.css'

const SITUACOES = [{ valor: '', rotulo: 'Todas' }, SITUACAO_EM_ABERTO, SITUACAO_ATRASADOS, ...SITUACOES_PEDIDO]
const INICIAL = { busca: '', pagina: 1, situacao: '', periodo: 'tudo', entrega: 'tudo', ordem: 'mais-recentes', posicao: 0 }
const FILTROS = ['busca', 'situacao', 'periodo', 'entrega', 'ordem']

// #2478: todos os pedidos da loja, de qualquer canal e dia, em Cadastros. Daqui não se altera pedido; o detalhe abre num modal
// e a lista guarda filtros, página e rolagem enquanto a pessoa navega pelo console.
export function PainelPedidos({ aoAbrirConversa }) {
  const { acoes } = useAcessoModulos()
  const contexto = contextoCadastro()
  if (acoes.verPedidos !== true) return <Vazio titulo="Esta área precisa de outro acesso">Pedidos abre para quem atende ou gerencia a loja. Peça à pessoa responsável para conferir o seu perfil.</Vazio>
  return <ListaPedidos key={contexto.identidade} contexto={contexto} aoAbrirConversa={aoAbrirConversa} />
}

function ListaPedidos({ contexto, aoAbrirConversa }) {
  const [guardada, guardar] = useContextoVisualCadastro('pedidos', contexto.identidade, INICIAL)
  // #3457: o Radar do Início abre `#/m/cadastros/pedidos/abertos-de-dias-anteriores`. O recorte vale já na primeira
  // leitura (lido no inicializador, sem consulta com os filtros que sobraram), fica guardado como filtro escolhido à
  // mão e sai do endereço depois de aplicado (mesmo desenho de `#/m/cadastros/clientes/<id>`).
  const [daRota, pedirDaRota] = useState(() => recorteDaHash(window.location.hash))
  const memoria = daRota ? { ...guardada, ...daRota } : guardada
  useEffect(() => {
    const ler = () => { const recorte = recorteDaHash(window.location.hash); if (recorte) pedirDaRota(recorte) }
    window.addEventListener('hashchange', ler)
    return () => window.removeEventListener('hashchange', ler)
  }, [])
  useEffect(() => {
    if (!daRota) return
    guardar(memoria)
    pedirDaRota(null)
    window.history.replaceState(null, '', hashDoModulo('cadastros', 'pedidos'))
  }, [daRota])
  const { busca, pagina, situacao, periodo, ordem } = memoria
  const entrega = memoria.entrega ?? INICIAL.entrega
  const definir = (valores) => guardar({ ...memoria, ...valores })
  const filtrar = (valores) => definir({ ...valores, pagina: 1, posicao: 0 })
  const vendoAtrasados = situacao === SITUACAO_ATRASADOS.valor
  // #4175: o pedido se atrasa sozinho, com a hora: nos atrasados, quem relê a lista relê o número do botão, e os dois dizem o mesmo.
  const irPara = (valores, atrasados = vendoAtrasados) => { definir({ pagina: 1, posicao: 0, ...valores }); if (atrasados) consulta.recarregar() }
  // A ordem de urgência só existe nos atrasados; sair deles não a deixa para trás.
  const escolherSituacao = (valor, comOrdem = ordem) => {
    const atrasados = valor === SITUACAO_ATRASADOS.valor
    irPara({ situacao: valor, ordem: comOrdem === 'urgencia' && !atrasados ? INICIAL.ordem : comOrdem }, atrasados)
  }
  const consulta = useListaPedidos({ busca, pagina, situacao, periodo, ordem, entrega }, contexto)
  // #3294: os indicadores do recorte (sem situação nem página) recarregam junto com a lista.
  const resumo = useResumoPedidos({ busca, periodo, entrega }, contexto, consulta.revisao)
  // #4168: logo depois de trocar a situação a consulta ainda não se diz carregando e o total é o da anterior.
  const naLista = situacao && consulta.situacaoLida === situacao && !consulta.carregando && !consulta.erro ? consulta.total : null
  const [detalhe, mostrar] = useState(null)
  const [abrindo, abrir] = useState(null)
  const [erro, falhar] = useState(null)
  const [aviso, avisar] = useState(null)
  const { mostrar: confirmarNaTela } = useAviso()
  const [cancelando, cancelar] = useState(null)
  const disponivel = useAcaoDisponivel()
  const { acoes: capacidades } = useAcessoModulos()
  const semCancelar = (item) => motivoParaNaoCancelarPedido(item, { permitido: disponivel('cancelarPedido'), capacidades })
  const leitura = useRef(null)
  const tabela = useRef(null)
  const { conversas } = useAtendimento()
  const { selecionar } = useAcoes()
  const novoPedido = useNovoPedidoDoCliente()
  const celular = useMidia('(max-width: 700px)')
  const comFiltro = FILTROS.some((campo) => memoria[campo] !== INICIAL[campo])
  // Só depois de lidos a lista e o número: a tela não nega o atraso que o botão ao lado mostra.
  const nenhumAtrasado = vendoAtrasados && naLista === 0 && resumo.resumo?.atrasados === 0 && ['busca', 'periodo', 'entrega'].every((campo) => (memoria[campo] ?? INICIAL[campo]) === INICIAL[campo])
  const paginas = Math.max(1, Math.ceil(consulta.total / PAGINA_PEDIDOS))
  useEffect(() => () => leitura.current?.abort(), [])
  // #2792: a lista de Pedidos usa a mesma classe e também deixou de rolar sozinha.
  useRolagemDaLista(tabela, { posicao: memoria.posicao, aoRolar: posicao => definir({ posicao }), pronto: consulta.carregado && !consulta.carregando, comLista: consulta.itens.length > 0 })
  // Filtro que encolhe a lista (outra pessoa cancelou, o período virou o dia) não deixa a página vazia além do fim.
  useEffect(() => { if (consulta.carregado && !consulta.carregando && !consulta.erro && pagina > paginas) definir({ pagina: paginas, posicao: 0 }) }, [consulta.carregando])
  useEffect(() => { if (consulta.falha) falhar(null) }, [consulta.falha])

  async function verPedido(item) {
    if (abrindo) return
    falhar(null); abrir(item.id)
    const controle = new AbortController(); leitura.current?.abort(); leitura.current = controle
    try {
      const dados = await obterPedido(item.id, contexto, controle.signal)
      if (!controle.signal.aborted) mostrar({ ...dados, atrasado: item.atrasado })
    } catch (e) { if (!controle.signal.aborted) falhar({ item, falha: e }) }
    finally { if (!controle.signal.aborted) abrir(null) }
  }

  // #2944 (E1-17): mesma regra da Ficha (3 a 500 caracteres). Cancelado, a lista recarrega e a Ficha relê a conversa pelo laço de sincronização.
  async function confirmarCancelamento() {
    const { item, motivo } = cancelando
    if (!motivoDoCancelamentoValido(motivo)) { cancelar({ ...cancelando, erro: ERRO_MOTIVO_CANCELAMENTO }); return }
    cancelar({ ...cancelando, ocupado: true, erro: null })
    avisar(null)
    try {
      const resposta = await cancelarPedido(item.id, motivo.trim())
      cancelar(null); consulta.recarregar(); globalThis.dispatchEvent(new Event('easystok:sincronizar-agora'))
      // #3800: cancelado, mas sobrou valor recebido na conta; o aviso do servidor não é erro e tem faixa própria.
      avisar(resposta?.avisos?.[0] ?? null)
      if (!resposta?.avisos?.[0]) confirmarNaTela({ texto: 'Pedido cancelado.', tom: 'sucesso' })
    } catch (e) {
      // #4133: sem resposta ele pode já estar cancelado; a saída segura é abrir o pedido, não "manter".
      const duvida = semConfirmacao(e)
      const texto = duvida
        ? [e.codigo === 'SEM_CONEXAO' && e.message, 'Não deu para saber se o pedido foi cancelado. Veja a situação dele antes de tentar de novo.'].filter(Boolean).join(' ')
        : falhaDeEscrita('O pedido não foi cancelado.', e, { fica: CONTINUA_AQUI })
      cancelar({ ...cancelando, ocupado: false, duvida, erro: texto })
      if (duvida) consulta.recarregar()
    }
  }

  // #3130: só a conversa DESTE pedido, já carregada no Atendimento. A conversa da cliente sem este pedido abriria a
  // comanda de outro pedido; sem a conversa dele, o detalhe não oferece o atalho e diz o motivo.
  const abridorDaConversa = (pedido) => {
    const lista = conversas ?? []
    const conversa = lista.find((c) => c.pedido?.pedidoId === pedido.id)
    if (!conversa) return null
    return () => { selecionar(conversa.id); window.location.hash = hashDoModulo('atendimento', 'balcao'); anunciarAberturaDeConversa(conversa.id); aoAbrirConversa?.(conversa.id) }
  }
  // #4124: uma falha, um aviso: vale a mais recente, a do pedido que não abriu ou a da lista.
  const falhaDaTela = erro?.falha ?? consulta.falha
  const saida = falhaDaTela && saidaDaFalha(falhaDaTela)
  const sairDaFalha = () => {
    if (erro && saida === 'repetir') return verPedido(erro.item)
    falhar(null); consulta.recarregar()
  }
  const lista = consulta.itens
  const primeiraCarga = consulta.carregando && !consulta.carregado
  return <section className={base.painel} aria-label="Pedidos">
    <TopoDaTela titulo="Pedidos" apoio="Todos os pedidos da loja, de qualquer canal e de qualquer dia.">
      <BotaoIcone rotulo="Atualizar" icone="refresh-cw" disabled={consulta.carregando} onClick={consulta.recarregar} />
      {/* #3627: a planilha leva o filtro inteiro (todas as páginas), não só a página da tela. */}
      <BotaoExcel rotulo="Exportar os pedidos do filtro para Excel" disabled={primeiraCarga || lista.length === 0} motivo={!primeiraCarga && lista.length === 0 ? 'Nenhum pedido na lista para exportar.' : undefined}
        planilha={async () => { const coleta = await todosOsPedidos({ busca, situacao, periodo, ordem, entrega }, contexto); return planilhaDePedidos(coleta.itens, coleta) }} />
      {novoPedido.disponivel && <Botao variante="primario" icone="mais" disabled={Boolean(novoPedido.motivo)} motivo={novoPedido.motivo ?? undefined} onClick={() => novoPedido.abrirSemCliente()}>Novo pedido</Botao>}
    </TopoDaTela>
    {aviso && <output className={base.avisoDuplicado}><p>{aviso}</p><Botao onClick={() => avisar(null)}>Entendi</Botao></output>}
    {falhaDaTela && <div className={base.erro} role="alert"><p>{falhaDeLeitura(erro ? 'O pedido não abriu.' : 'Os pedidos não carregaram.', falhaDaTela)}</p>
      {saida ? <Botao onClick={sairDaFalha}>{saida === 'atualizar' ? 'Atualizar a lista' : 'Tentar de novo'}</Botao>
        : erro && <Botao onClick={() => falhar(null)}>Entendi</Botao>}</div>}
    <div className={`${base.superficie} ${css.superficie}`}>
      <BarraDeFiltros>
        <CampoTexto rotulo="Buscar pedido" tipo="search" data-lupa placeholder="Nº, nome ou telefone" value={busca} onChange={(e) => filtrar({ busca: e.target.value })} />
        <Combobox rotulo="Feito em" valor={periodo} opcoes={PERIODOS_PEDIDO} aoMudar={(valor) => filtrar({ periodo: valor })} />
        <Combobox rotulo="Entrega" valor={entrega} opcoes={ENTREGAS_PEDIDO} aoMudar={(valor) => filtrar({ entrega: valor })} />
        <Combobox rotulo="Situação" valor={situacao} opcoes={SITUACOES} aoMudar={escolherSituacao} />
        <Combobox rotulo="Ordem" valor={ordem} opcoes={ORDENS_PEDIDO.filter((o) => o.valor !== 'urgencia' || vendoAtrasados)} aoMudar={(valor) => irPara({ ordem: valor })} />
      </BarraDeFiltros>
      <FaixaDePedidos {...resumo} recorte={rotuloDoRecorte({ periodo, entrega, busca })} periodo={periodo} situacao={situacao}
        aoFiltrar={escolherSituacao} aoTentar={consulta.recarregar} listaFalhou={Boolean(consulta.erro)} naLista={naLista}
        atrasadosLigado={vendoAtrasados}
        aoVerAtrasados={(ligar) => (ligar ? escolherSituacao(SITUACAO_ATRASADOS.valor, 'urgencia') : escolherSituacao(''))} />
      {primeiraCarga ? <Vazio titulo="Carregando pedidos">Aguarde um instante.</Vazio>
        : lista.length === 0 && !consulta.erro ? <Vazio titulo={nenhumAtrasado ? 'Nenhum pedido atrasado' : comFiltro ? 'Nenhum pedido com estes filtros' : 'Nenhum pedido ainda'}
          acao={comFiltro ? <Botao onClick={() => filtrar({ busca: '', situacao: '', periodo: 'tudo', entrega: 'tudo', ordem: 'mais-recentes' })}>Limpar filtros</Botao> : <Botao onClick={() => { window.location.hash = hashDoModulo('atendimento', 'balcao') }}>Abrir Conversas</Botao>}>
          {nenhumAtrasado ? 'Nenhum passou da hora marcada.' : comFiltro ? 'Tente outro número, nome ou período.' : 'Os pedidos do site, do WhatsApp e do balcão aparecem aqui.'}</Vazio>
        : lista.length > 0 && <div ref={tabela} className={`${base.lista} ${css.tabela}`} aria-busy={consulta.carregando}>
          <table>
            <caption className="sr">Pedidos, página {pagina} de {paginas}</caption>
            <thead><tr><th scope="col">Pedido</th><th scope="col">Cliente</th><th scope="col">Itens</th><th scope="col">Situação</th><th scope="col">Entrega</th><th scope="col" className={css.valor}>Total</th><th scope="col"><span className="sr">Ações</span></th></tr></thead>
            <tbody>{lista.map((item) => {
              const pagamento = situacaoDoPagamento(item)
              const telefone = telefoneNaTela(item.clienteTelefone)
              const canal = rotuloDoCanal(item.origem)
              const nome = item.clienteNome || 'Cliente sem nome'
              const rotulo = rotuloDaSituacao(item.status)
              const encerrado = item.status === 'entregue' || item.status === 'cancelado'
              const situacaoNaLinha = situacaoPedeAcao(item.status) ? <Pilula tom="aviso">{rotulo}</Pilula> : <span className={encerrado ? css.encerrado : undefined}>{rotulo}</span>
              const atrasado = item.atrasado ? <Pilula tom="perigo">Atrasado</Pilula> : null
              const itens = itensDaLinha(item)
              const compra = compraDoClienteNaLinha(item)
              // A espera em vermelho segue o atraso que a API já marca (`atrasado`); o tempo sai uma vez só, na célula visível.
              const haQuanto = tempoNaSituacao(item)
              const tempo = haQuanto && <small className={item.atrasado ? css.esperaAtrasada : undefined}>{haQuanto}</small>
              const numero = numeroDoPedido(item).match(/^Nº (\S+)/)?.[1]
              const seloDaCompra = compra && <span className={compra.nova ? css.primeiraCompra : base.selo}>{compra.texto}</span>
              const motivoSemCancelar = semCancelar(item)
              return <tr key={item.id} className={`${base.clicavel} ${item.id === consulta.novoId ? css.linhaNova : ''}`.trim()} onClick={(e) => { if (e.currentTarget.contains(e.target) && !e.target.closest('button, a')) verPedido(item) }}>
                {/* O menu abre num portal: o clique nele sobe pela árvore do React até aqui, mas não está dentro da linha. */}
                <td><strong>{numeroDoPedido(item)}</strong><small>{[item.criadoEm && horaCurta(item.criadoEm), canal !== 'Painel' && canal].filter(Boolean).join(' · ')}</small>
                  <span className={css.soCelular}><small className={css.cliente}>{nome}{seloDaCompra}</small><small className={css.situacao}>{situacaoNaLinha}{celular && tempo}{atrasado}</small><small>Entrega: {quandoEntregar(item)}</small></span></td>
                <td><span className={css.cliente}><span>{nome}</span>{seloDaCompra}</span>{(telefone || item.clienteApt) && <small>{[telefone, complementoNaTela(item.clienteApt)].filter(Boolean).join(' · ')}</small>}</td>
                <td>{itens ? <span className={css.itensDaLinha} title={itens.texto}><span>{itens.texto}</span>{itens.resto && <span className={`${base.selo} ${css.restoDosItens}`}>{itens.resto}</span>}</span> : <small>Sem itens</small>}</td>
                <td><span className={css.situacao}>{situacaoNaLinha}{atrasado}{!celular && tempo}</span></td>
                <td className={css.entrega}>{quandoEntregar(item)}</td>
                <td className={css.valor}><span>{moeda(item.total)}</span>{(pagamento?.falta > 0 || pagamento?.sobra > 0) && <small className={css.falta}>{pagamento.texto}</small>}</td>
                <td><div className={css.acoes}>{/* #3294: cancelar mora no menu do pedido, como na Ficha; o motivo de não poder aparece ao abrir, não em toda linha. */}
                  <MenuDeAcoes rotulo={`Mais opções do ${tituloDoPedido(item)}, ${nome}`} itens={[{ chave: 'cancelar', rotulo: numero ? `Cancelar pedido ${numero}` : 'Cancelar pedido', icone: 'circle-x', tom: 'perigo', abreJanela: true,
                    desabilitado: Boolean(motivoSemCancelar), motivo: motivoSemCancelar ?? undefined, aoEscolher: () => cancelar({ item, motivo: '' }) }]} />
                  <BotaoIcone rotulo={`Abrir ${tituloDoPedido(item)}, ${nome}`} dica="Abrir o pedido" icone="chevron-right" disabled={Boolean(abrindo)} aria-busy={abrindo === item.id || undefined} onClick={() => verPedido(item)} /></div></td>
              </tr>
            })}</tbody>
          </table>
        </div>}
      <footer className={base.rodape}>
        <span role="status">{consulta.carregando ? 'Atualizando…' : consulta.carregado && consulta.total > 0 ? `${consulta.total} ${consulta.total === 1 ? 'pedido' : 'pedidos'}` : ''}</span>
        {paginas > 1 && <div className={base.acoes}>
          <Botao disabled={pagina <= 1 || consulta.carregando} onClick={() => irPara({ pagina: pagina - 1 })}>Anterior</Botao>
          <span>Página {pagina} de {paginas}</span>
          <Botao disabled={pagina >= paginas || consulta.carregando} onClick={() => irPara({ pagina: pagina + 1 })}>Próxima</Botao>
        </div>}
      </footer>
    </div>
    {cancelando && <Modal titulo={`Cancelar ${tituloDoPedido(cancelando.item)}?`} descricao={['O pedido sai da fila e o que já saiu do estoque volta. Não dá para desfazer.',
      cancelando.item.totalPago > 0 && String(cancelando.item.origem).toLowerCase() !== 'ifood' && `Já entrou ${moeda(cancelando.item.totalPago)}. O dinheiro não volta sozinho: depois de cancelar, registre a devolução.`].filter(Boolean).join(' ')} focarCampo
      aoFechar={cancelando.ocupado ? undefined : () => cancelar(null)} segurarFechamento={cancelando.ocupado}
      rodape={<>
        <Botao variante="perigo" disabled={cancelando.ocupado || !motivoDoCancelamentoValido(cancelando.motivo)} motivo={cancelando.ocupado ? 'Cancelando…' : 'Informe o motivo (3 a 500 caracteres)'} onClick={confirmarCancelamento}>{cancelando.ocupado ? 'Cancelando…' : 'Cancelar pedido'}</Botao>
        {cancelando.duvida ? <Botao disabled={cancelando.ocupado} onClick={() => { cancelar(null); verPedido(cancelando.item) }}>Ver o pedido</Botao>
          : <Botao disabled={cancelando.ocupado} onClick={() => cancelar(null)}>Manter pedido</Botao>}
      </>}>
      {cancelando.erro && <p className={base.erro} role="alert">{cancelando.erro}</p>}
      <CampoTexto rotulo="Motivo do cancelamento" limite={MOTIVO_CANCELAMENTO_MAXIMO} value={cancelando.motivo} onChange={(e) => cancelar({ ...cancelando, motivo: e.target.value })} />
    </Modal>}
    {detalhe && <DetalhePedido dados={detalhe} aoFechar={() => mostrar(null)} abrirConversa={abridorDaConversa(detalhe.pedido)} aoMudar={consulta.recarregar} />}
  </section>
}
