import { useEffect, useRef, useState } from 'react'
import {
  DndContext, DragOverlay, KeyboardSensor, MouseSensor, TouchSensor, useDroppable, useSensor, useSensors,
} from '@dnd-kit/core'
import { useRelogio } from '../../hooks/useRelogio'
import { dataIsoNoFuso, horaCurta, moeda } from '../../dominio/formato'
import {
  COLUNAS_KDS, avisoDeFilaNoTeto, colunaDoStatusKds, diaDaFilaDaCozinha, filtrarPorColunaKds, filtrarPorLinha, impressoesDaCozinha,
  respostaAoSoltarKds, textoDaCozinhaVazia,
} from '../../dominio/kds'
import { ORDEM_DAS_LINHAS, nomeDoPedido } from '../../dominio/pedido'
import { estaNaFila } from '../../dominio/pedidoDoLink'
import { HASH_COZINHA } from '../../dominio/rota'
import { useCozinhaApi } from '../../aplicacao/useCozinhaApi'
import { guardarAmanhaDesde, lerAmanhaDesde } from '../../aplicacao/diaDaCozinha'
import { METODOS_NA_PORTA, metodoSugeridoNaPorta } from '../../aplicacao/recebimentoNaEntrega'
import { trocoDaPorta } from '../../dominio/roteiroDoDia'
import { CampoSelecao } from '../../componentes/Campo'
import { SEGUNDOS_PARA_DESFAZER_ETAPA } from '../../aplicacao/envioComDesfazer'
import { ImprimirPedido } from '../../componentes/ImprimirPedido'
import { impressaoDoPedido } from '../../aplicacao/impressos'
import { Botao } from '../../componentes/Botao'
import { Chip } from '../../componentes/Chip'
import { EsqueletoDeLista } from '../../componentes/Esqueleto'
import { Explicacao } from '../../componentes/Explicacao'
import { Icone } from '../../componentes/Icone'
import { Tooltip } from '../../componentes/Tooltip'
import { Vazio } from '../../componentes/Vazio'
import { CartaoKds, CartaoKdsErguido } from './CartaoKds'
import { ComandaKds } from './ComandaKds'
import { FaixaColunas } from './FaixaColunas'
import { FeedbackArrasto } from './FeedbackArrasto'
import { PedidoDoLink } from './PedidoDoLink'
import { colisaoPorColuna, coordenadasEntreColunas } from './arrastoEntreColunas'
import css from './cozinha.module.css'

// #1686 (item 5): avanços esperando o "Desfazer" (id do pedido -> { status, ate }).
const SEM_ADIADOS = new Map()

// Cozinha no modo API (F05, issue #1218): a fila real do KDS sobre Pedido (S19),
// ao vivo pelo SSE de operação (S18), com início previsto e atraso (S21).
// Issue #1446 (homologação de 07/10): o que a cozinha do protótipo faz e a do
// modo API não fazia. O canhoto é o MESMO PDF de 80 mm do protótipo
// (`dominio/impressao.js`); a fila de impressão da API vira a gaveta de canhotos
// (RN-27); "Ver comanda" abre a comanda do cliente; arrastar leva o pedido ao
// próximo passo; o filtro separa as linhas; e o quadro se mexe quando algo muda.
// A cozinha da demonstração (`TelaCozinha`, espelho do Balcão) segue intacta.
const ABERTURA = Date.now()
const MS_DA_RECUSA = 6000

const reduzMovimento = () => typeof window !== 'undefined'
  && window.matchMedia?.('(prefers-reduced-motion: reduce)').matches
const VOLTA_AO_LUGAR = { duration: 220, easing: 'cubic-bezier(.2, 0, 0, 1)' }

const rotuloDaColuna = (status) => COLUNAS_KDS.find((c) => c.status === colunaDoStatusKds(status))?.rotulo ?? status
const ANUNCIOS = {
  onDragStart: ({ active }) => `Pegou o pedido ${active.data.current.numero} de ${active.data.current.nome}.`,
  onDragOver: ({ active, over }) => {
    if (!over) return 'Fora das colunas.'
    const r = respostaAoSoltarKds(active.data.current.status, over.id)
    if (r.aceita) return `Sobre ${rotuloDaColuna(over.id)}. Soltar aqui avança o pedido.`
    return r.motivo ? `Sobre ${rotuloDaColuna(over.id)}. ${r.motivo}` : `De volta a ${rotuloDaColuna(over.id)}.`
  },
  onDragEnd: ({ active, over }) => {
    const r = over ? respostaAoSoltarKds(active.data.current.status, over.id) : { aceita: false }
    return r.aceita ? `Movendo o pedido de ${active.data.current.nome} para ${rotuloDaColuna(over.id)}.` : 'O pedido ficou onde estava.'
  },
  onDragCancel: () => 'Arrasto cancelado. O pedido ficou onde estava.',
}
const INSTRUCOES = {
  draggable: 'Para mudar o pedido de coluna, aperte Espaço ou Enter. As setas escolhem a coluna,'
    + ' Espaço ou Enter solta e Esc cancela. Só a coluna do próximo passo aceita o pedido.',
}

export function TelaCozinhaApi({ linhas, pedidoDoLinkId = null, renderizarPedido }) {
  const agora = useRelogio(ABERTURA, undefined, { real: true })
  // #1474: o pedido pago para amanhã não aparecia em lugar nenhum. Hoje ou Amanhã, como em
  // Entregas do dia; a API recebe a data só quando não é hoje.
  // #1584: guarda o dia em que "Amanhã" foi escolhido; na virada a fila volta sozinha para Hoje.
  // #3637: recarregar mantém o Amanhã; sair da Cozinha volta para Hoje. O link de um pedido abre na fila de hoje.
  const [amanhaDesde, setAmanhaDesde] = useState(() => (pedidoDoLinkId ? null : lerAmanhaDesde()))
  useEffect(() => { guardarAmanhaDesde(amanhaDesde); return () => guardarAmanhaDesde(null) }, [amanhaDesde])
  const { amanha, data: dataDaFila } = diaDaFilaDaCozinha(amanhaDesde, agora)
  const {
    pedidos, erro, aoVivo, movendo, novos, mudaram, saindo, impressoes, saldoPendente, descartarSaldoPendente,
    avancar, receberEEntregar, recarregar, reimprimir, limparErro, adiados = SEM_ADIADOS, desfazerAvanco,
  } = useCozinhaApi({ data: dataDaFila })
  const [linhaFiltro, setLinhaFiltro] = useState(null)
  const [abertoId, setAbertoId] = useState(null)
  const [arrastadoId, setArrastadoId] = useState(null)
  const [sobreId, setSobreId] = useState(null)
  const [recusa, setRecusa] = useState(null)
  const [feedback, setFeedback] = useState(null)
  const [porTeclado, setPorTeclado] = useState(false)

  useEffect(() => {
    if (!recusa) return undefined
    const t = setTimeout(() => setRecusa(null), MS_DA_RECUSA)
    return () => clearTimeout(t)
  }, [recusa])

  const sensores = useSensors(
    useSensor(MouseSensor, { activationConstraint: { distance: 6 } }),
    useSensor(TouchSensor, { activationConstraint: { delay: 250, tolerance: 5 } }),
    useSensor(KeyboardSensor, { coordinateGetter: coordenadasEntreColunas, scrollBehavior: 'auto' }),
  )

  const lista = pedidos ?? []
  // #3539: o link do aviso decide uma vez, com a fila lida: no quadro abre a comanda; fora dele, o detalhe com o motivo.
  const [link, setLink] = useState(null)
  if ((link?.id ?? null) !== pedidoDoLinkId && (!pedidoDoLinkId || pedidos !== null)) {
    const noQuadro = Boolean(pedidoDoLinkId) && estaNaFila(lista, pedidoDoLinkId)
    setLink(pedidoDoLinkId ? { id: pedidoDoLinkId, noQuadro } : null)
    setAbertoId(noQuadro ? pedidoDoLinkId : null)
  }
  // Sair do pedido do link tira o id do endereço, sem entrada nova no histórico: recarregar não reabre.
  const fecharLink = () => window.location.replace(HASH_COZINHA)
  const fecharComanda = () => { setAbertoId(null); if (abertoId === pedidoDoLinkId) fecharLink() }
  const filaDeCanhotos = impressoesDaCozinha(impressoes, lista)
  // #1632: o topo da fila também sai pelo impresso da API (papel do aparelho); confirma igual ao PDF.
  const topoDaFila = filaDeCanhotos[0] ?? null

  const aberto = abertoId ? lista.find((p) => p.id === abertoId) : null
  const arrastado = arrastadoId ? lista.find((p) => p.id === arrastadoId) : null
  const respostaPara = (status) => (arrastado ? respostaAoSoltarKds(arrastado.status, status) : null)
  const respostaSobre = sobreId ? respostaPara(sobreId) : null
  const fantasmas = reduzMovimento() ? [] : saindo
  const visiveis = filtrarPorLinha(lista, linhaFiltro)
  const quadroRef = useRef(null)
  const cartoesPorColuna = new Map(COLUNAS_KDS.map((coluna) => [coluna.status, filtrarPorColunaKds(visiveis, coluna.status)]))
  const vazia = pedidos !== null && lista.length === 0
  const filtroVazio = !vazia && linhaFiltro !== null && visiveis.length === 0

  // O hook conserva o erro e pode terminar sem atualizar a fila. Só o estado
  // observado confirma o destino; o fim da Promise não prova a mudança.
  if (feedback?.destino && !feedback.confirmado
    && lista.some((p) => p.id === feedback.id && p.status === feedback.destino)) {
    setFeedback({ ...feedback, confirmado: true, requerConferencia: false,
      texto: `Pedido ${feedback.numero} confirmado em ${rotuloDaColuna(feedback.destino)}.` })
  } else if (feedback?.destino && !feedback.confirmado && !feedback.requerConferencia
    && (erro || saldoPendente?.id === feedback.id) && !movendo.has(feedback.id)) {
    // Uma leitura posterior pode limpar o alerta sem confirmar o destino.
    // Esse pedido continua pedindo conferência até chegar o estado real.
    setFeedback({ ...feedback, requerConferencia: true })
  }

  const aoLargar = () => { setArrastadoId(null); setSobreId(null) }
  const aoCancelar = () => {
    aoLargar()
    setFeedback({ texto: 'Arrasto cancelado. O pedido ficou onde estava.' })
  }
  const aoSoltar = ({ active, over }) => {
    aoLargar()
    const pedido = lista.find((p) => p.id === active.id)
    if (!pedido) return
    if (!over) {
      setFeedback({ texto: `${nomeDoPedido(pedido).frase} ficou em ${rotuloDaColuna(pedido.status)}.` })
      return
    }
    if (movendo.has(pedido.id)) return
    const r = respostaAoSoltarKds(pedido.status, over.id)
    if (r.aceita) {
      setFeedback({ id: pedido.id, numero: pedido.numeroCurto, destino: over.id, porTeclado,
        texto: `${nomeDoPedido(pedido).frase} solto em ${rotuloDaColuna(over.id)}. Aguardando confirmação da fila; dá para desfazer no cartão por ${SEGUNDOS_PARA_DESFAZER_ETAPA} s.` })
      avancar(pedido.id, over.id)
    } else {
      if (r.motivo) setRecusa({ id: pedido.id, motivo: r.motivo })
      setFeedback({ texto: `${nomeDoPedido(pedido).frase} ficou em ${rotuloDaColuna(pedido.status)}.${r.motivo ? ` ${r.motivo}` : ''}` })
    }
  }

  const naFilaDeImpressao = filaDeCanhotos.length === 1 ? '1 via na fila' : `${filaDeCanhotos.length} vias na fila`

  return (
    <div className={css.pagina}>
      <div className={css.filtros}>
        <div className={css.dias} role="radiogroup" aria-label="Dia da fila">
          <Chip papel="escolha" ativo={!amanha} onClick={() => setAmanhaDesde(null)}>Hoje</Chip>
          <Chip papel="escolha" ativo={amanha} onClick={() => setAmanhaDesde(dataIsoNoFuso(agora))}>Amanhã</Chip>
        </div>
        <div className={css.chipsFiltro} role="radiogroup" aria-label="Filtrar por linha de produto">
          <Chip papel="escolha" ativo={linhaFiltro === null} onClick={() => setLinhaFiltro(null)}>
            Todas as linhas
          </Chip>
          {ORDEM_DAS_LINHAS.map((chave) => (
            <Chip key={chave} papel="escolha" ativo={linhaFiltro === chave} onClick={() => setLinhaFiltro(chave)}>
              {linhas[chave]?.rotulo ?? chave}
            </Chip>
          ))}
        </div>
        <div className={css.situacaoFila}>
          {filaDeCanhotos.length > 0 && (
            <output className={css.gavetaCanhotos} aria-live="polite">
              <span>{naFilaDeImpressao}</span>
              <Tooltip texto="Imprimir via da cozinha">
                <ImprimirPedido
                  key={topoDaFila.id} {...impressaoDoPedido(topoDaFila.pedidoId, topoDaFila.id)} documentoInicial="cozinha"
                  variante="secundario" rotulo="Imprimir via" aoImprimir={() => recarregar()}
                />
              </Tooltip>
            </output>
          )}
          <span className={`${css.aoVivo} ${aoVivo ? css.aoVivoLigado : ''}`}>
            <span className={css.pontoVivo} aria-hidden="true" />
            <span>{aoVivo ? 'Ao vivo' : 'Atualizando a cada 15 s'}</span>
          </span>
          <span className={css.horaTopo}>{horaCurta(new Date(agora).toISOString())}</span>
          <Explicacao rotulo="Como mover um pedido">Arraste pela alça para o próximo passo ou use o botão do pedido.</Explicacao>
        </div>
      </div>
      {erro && (
        <p className={css.motivoRecusa} role="alert">
          <Icone nome="circle-x" tamanho={16} /> {erro}
          <Botao variante="secundario" onClick={recarregar}>Atualizar fila</Botao>
          {pedidos !== null && <Botao variante="texto" onClick={limparErro}>Fechar aviso</Botao>}
        </p>
      )}
      {saldoPendente && (
        <PerguntaDoSaldo
          key={`${saldoPendente.id}|${saldoPendente.valor}`} saldo={saldoPendente}
          pedido={lista.find((p) => p.id === saldoPendente.id) ?? {}} ocupado={movendo.has(saldoPendente.id)}
          aoReceber={(metodo) => receberEEntregar(saldoPendente.id, saldoPendente.status, saldoPendente.valor, metodo)}
          aoEntregarSemReceber={() => avancar(saldoPendente.id, saldoPendente.status, true)}
          aoVoltar={descartarSaldoPendente}
        />
      )}
      {avisoDeFilaNoTeto(lista.length) && (
        <p className={css.motivoRecusa} role="alert">
          <Icone nome="alerta" tamanho={16} /> {avisoDeFilaNoTeto(lista.length)}
        </p>
      )}
      {pedidos === null
        ? !erro && <EsqueletoDeLista linhas={3} altura="calc(var(--toque) * 2)">Carregando a fila da cozinha…</EsqueletoDeLista>
        : (
          <DndContext
            sensors={sensores} collisionDetection={colisaoPorColuna}
            accessibility={{ announcements: ANUNCIOS, screenReaderInstructions: INSTRUCOES }}
            onDragStart={({ active, activatorEvent }) => {
              setArrastadoId(active.id); setRecusa(null)
              setPorTeclado(activatorEvent?.type === 'keydown')
              setFeedback({ texto: `Pedido ${active.data.current.numero} de ${active.data.current.nome}. Escolha o próximo passo destacado.` })
            }}
            onDragOver={({ over }) => setSobreId(over?.id ?? null)}
            onDragEnd={aoSoltar} onDragCancel={aoCancelar}
          >
            <div className={css.conteudo}>
              <FeedbackArrasto feedback={feedback} erro={Boolean(erro) && !movendo.has(feedback?.id)} />
              {vazia && (
                <p className={css.cozinhaEmDia}>{textoDaCozinhaVazia({ amanha })}</p>
              )}
              {filtroVazio && (
                <div className={css.cozinhaEmDia}>
                  <output className={css.textoStatus}>Nenhum pedido nesta linha de produto.</output>
                  <Botao variante="secundario" onClick={() => setLinhaFiltro(null)}>Ver todas as linhas</Botao>
                </div>
              )}
              <FaixaColunas quadroRef={quadroRef} itens={COLUNAS_KDS.map((c) => ({ id: c.status, rotulo: c.rotulo, contagem: cartoesPorColuna.get(c.status).length }))} />
              <div ref={quadroRef} className={css.colunas} data-arrastando={arrastado ? '' : undefined}>
                {COLUNAS_KDS.map((coluna) => {
                  const cartoes = cartoesPorColuna.get(coluna.status)
                  const saindoDaqui = filtrarPorColunaKds(fantasmas, coluna.status)
                  return (
                    <ColunaKds
                      key={coluna.status} coluna={coluna} resposta={respostaPara(coluna.status)}
                      arrastando={Boolean(arrastado)}
                      acao={arrastado && COLUNAS_KDS.find((c) => c.status === colunaDoStatusKds(arrastado.status))?.toque}
                    >
                      <h2>
                        {coluna.rotulo}{' '}
                        <span key={cartoes.length} className={`${css.contagem} ${css.contagemPula}`}>{cartoes.length}</span>
                      </h2>
                      <ul className={css.listaColuna}>
                        {/* #1474: com a fila toda vazia o aviso do topo basta; não repete em cada coluna. */}
                        {!vazia && !filtroVazio && cartoes.length === 0 && saindoDaqui.length === 0 && (
                          <li><Vazio titulo="Nenhum pedido">Os cartões aparecem aqui conforme o pedido avança.</Vazio></li>
                        )}
                        {cartoes.map((p) => (
                          <CartaoKds
                            key={p.id} pedido={p} agora={agora} linhas={linhas} linhaFiltro={linhaFiltro}
                            movendo={movendo.has(p.id)} novo={novos.has(p.id)} mudou={mudaram.has(p.id)}
                            recusa={recusa?.id === p.id ? recusa.motivo : null}
                            retomarFoco={feedback?.id === p.id && feedback.confirmado && feedback.porTeclado && !movendo.has(p.id)}
                            aoConsumirFoco={() => setFeedback((atual) => atual === feedback ? { ...atual, porTeclado: false } : atual)}
                            aoAvancar={avancar} aoAbrir={setAbertoId}
                            adiado={adiados.get(p.id) ?? null} aoDesfazer={desfazerAvanco}
                          />
                        ))}
                        {saindoDaqui.map((p) => (
                          <CartaoKds key={`saindo-${p.id}`} pedido={p} agora={agora} linhas={linhas} linhaFiltro={linhaFiltro} saindo />
                        ))}
                      </ul>
                    </ColunaKds>
                  )
                })}
              </div>
            </div>
            <DragOverlay dropAnimation={respostaSobre?.aceita || reduzMovimento() ? null : VOLTA_AO_LUGAR}>
              {arrastado && <CartaoKdsErguido pedido={arrastado} agora={agora} linhas={linhas} linhaFiltro={linhaFiltro} />}
            </DragOverlay>
          </DndContext>
        )}
      {aberto && (
        <ComandaKds
          pedido={aberto} agora={agora} linhas={linhas} movendo={movendo.has(aberto.id)} erro={erro}
          aoAvancar={avancar} aoReimprimir={reimprimir} aoLimparErro={limparErro}
          adiado={adiados.get(aberto.id) ?? null} aoDesfazer={desfazerAvanco}
          aoFechar={fecharComanda}
        />
      )}
      {link && !link.noQuadro && link.id === pedidoDoLinkId && (
        <PedidoDoLink
          key={link.id} id={link.id} naFila={estaNaFila(lista, link.id)} amanha={amanha}
          aoFechar={fecharLink} aoMudar={recarregar} renderizarPedido={renderizarPedido}
        />
      )}
    </div>
  )
}

// #2079 (C1): a pergunta do saldo é a da porta das Entregas (J2): "Recebi R$ X" lança o pagamento e marca
// entregue; "Entregue sem receber" é a saída explícita de quem combinou a cobrança para depois.
function PerguntaDoSaldo({ saldo, pedido, ocupado, aoReceber, aoEntregarSemReceber, aoVoltar }) {
  const [metodo, setMetodo] = useState(() => metodoSugeridoNaPorta(pedido.observacoes))
  const troco = trocoDaPorta(pedido.observacoes, saldo.valor)
  // #2762: o foco vai para o botão que confirma, como a confirmação da corrida (CorridaLalamove).
  const receberRef = useRef(null)
  useEffect(() => { receberRef.current?.focus() }, [])
  return (
    // Pergunta neutra (não é erro): tom de apoio no lugar do vermelho do `.motivoRecusa`.
    <div className={css.motivoRecusa} style={{ background: 'var(--preenchimento)', color: 'var(--tinta)' }} role="alertdialog" aria-label="Confirmar a entrega com valor a receber">
      <Icone nome="alerta" tamanho={16} />
      <span>
        {nomeDoPedido(pedido).frase}: falta receber {moeda(saldo.valor)}. Recebeu na porta? Diga como e o pagamento
        entra no Caixa junto com a entrega.{troco && <> {troco}.</>}
      </span>
      <span className={css.acoesCartao}>
        <CampoSelecao rotulo="Como recebeu" rotuloOculto opcoes={METODOS_NA_PORTA} value={metodo}
          disabled={ocupado} onChange={(e) => setMetodo(e.target.value)} />
        <Botao ref={receberRef} variante="primario" disabled={ocupado || !metodo} aria-busy={ocupado} onClick={() => aoReceber(metodo)}>
          Recebi {moeda(saldo.valor)}
        </Botao>
        <Botao variante="secundario" disabled={ocupado} onClick={aoEntregarSemReceber}>Entregue sem receber</Botao>
        <Botao variante="texto" disabled={ocupado} onClick={aoVoltar}>Voltar</Botao>
      </span>
    </div>
  )
}

// A coluna é o alvo do soltar, com o mesmo convite e a mesma recusa da cozinha do protótipo.
function ColunaKds({ coluna, resposta, arrastando, acao, children }) {
  const { setNodeRef, isOver } = useDroppable({ id: coluna.status })
  const aceita = arrastando && resposta?.aceita
  const recusa = arrastando && isOver && !resposta?.aceita && resposta?.motivo
  const classes = [
    css.coluna, aceita && css.colunaAlvo, aceita && isOver && css.colunaSobre, recusa && css.colunaRecusa,
    arrastando && !aceita && !isOver && css.colunaQuieta,
  ].filter(Boolean).join(' ')
  return (
    <section ref={setNodeRef} className={classes} aria-label={coluna.rotulo} data-coluna={coluna.status} data-destino-arrasto={aceita ? (isOver ? 'sobre' : 'disponivel') : undefined}>
      {children}
      {aceita && (
        <p className={css.dicaColuna} aria-hidden="true">
          <Icone nome="check" tamanho={16} /> Solte aqui: {acao}
        </p>
      )}
      {recusa && (
        <p className={`${css.dicaColuna} ${css.dicaRecusa}`} aria-hidden="true">
          <Icone nome="circle-x" tamanho={16} /> {resposta.motivo}
        </p>
      )}
    </section>
  )
}
