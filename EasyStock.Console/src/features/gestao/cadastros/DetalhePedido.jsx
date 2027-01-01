import { useEffect, useId, useRef, useState } from 'react'
import { contextoCadastro } from '../../../aplicacao/cadastros'
import { impressaoDoPedido } from '../../../aplicacao/impressos'
import { obterPedido, pagamentoDoDetalheEntrou, registrarPagamentoDoDetalhe } from '../../../aplicacao/pedidosCadastro'
import { saldoMudou } from '../../../aplicacao/pagamentoDoPedido'
import { useMetodosPagamento } from '../../../aplicacao/useMetodosPagamento'
import { contarPagamento } from '../../../aplicacao/usePagamentosQueEntraram'
import { useAviso } from '../../../componentes/Aviso'
import { Botao } from '../../../componentes/Botao'
import { CampoSelecao } from '../../../componentes/Campo'
import { CampoReais } from '../../../componentes/CampoReais'
import { ImprimirPedido } from '../../../componentes/ImprimirPedido'
import { Modal } from '../../../componentes/Modal'
import { Pilula } from '../../../componentes/Pilula'
import { telefoneNaTela } from '../../../dominio/cadastros'
import { falhaDeLeitura, saidaDaFalha } from '../../../dominio/falha'
import { complementoNaTela, dataHora, lerMoeda, moeda, moedaAltaDemais, plural } from '../../../dominio/formato'
import {
  COMPLEMENTO_COM_CONVERSA, lancamentosIguais, linhaDoTempoDoPedido, pagamentoNoDetalhe, quandoEntregar, rotuloDaSituacao, rotuloDoCanal, rotuloDoMetodo, situacaoDoPagamento, situacaoPedeAcao, tituloDoPedido,
} from '../../../dominio/pedidosCadastro'
import base from './cadastros.module.css'
import css from './pedidos.module.css'

const ESPERA_DA_SEGUNDA_LEITURA_MS = 2000

// #2478: detalhe de um pedido, sem alterá-lo (imprimir só registra a impressão) (`GET api/pedidos/{id}`). Mudar situação, cobrar e cancelar seguem
// na comanda da conversa, onde estão o contexto e as travas; daqui a pessoa vai para lá com "Abrir conversa".
// Usado pela tela Pedidos de Cadastros e pela Busca na Casa (o App injeta, sem import entre features). A Busca
// abre fora do `AtendimentoProvider`, então o detalhe não lê contexto: quem sabe da conversa passa `abrirConversa`.
export function DetalhePedido({ dados: inicial, aoFechar, abrirConversa, aoMudar, avisoDe }) {
  const id = useId()
  const [dados, atualizar] = useState(inicial)
  const [recebendo, receber] = useState(false)
  const [enviando, enviar] = useState(false)
  const { mostrar: confirmarNaTela } = useAviso()
  // Re-pontuação da #3076: o botão vira formulário e some; o foco vai para o valor e, no Voltar, volta ao botão.
  const botaoReceber = useRef(null)
  const voltou = useRef(false)
  useEffect(() => { if (!recebendo && voltou.current) { voltou.current = false; (emDuvida ? quadro : botaoReceber).current?.focus() } }, [recebendo])
  const { pedido, itens = [], eventos = [], pagamentos = [] } = dados
  const pagamento = situacaoDoPagamento(pedido)
  const saldo = pagamentoNoDetalhe(pedido)
  const formas = [...new Set(pagamentos.map((p) => rotuloDoMetodo(p.metodo)))].join(', ')
  const motivo = saldo.botao && !saldo.botao.ligado ? [saldo.botao.motivo, pedido.status === 'aguardando_pagamento' && abrirConversa ? COMPLEMENTO_COM_CONVERSA : null].filter(Boolean).join(' ') : null
  const reler = async () => {
    try { atualizar(await obterPedido(pedido.id, contextoCadastro())) } catch { /* fica o que a tela já tem; a lista recarrega */ }
    aoMudar?.()
  }
  // #4133: sem resposta ao registrar, só a releitura diz se o dinheiro entrou; o registro nunca é repetido daqui.
  const [conferencia, anotar] = useState(null)
  const emDuvida = Boolean(conferencia?.tentativa)
  // Enquanto o pagamento sai ou a tela confere se ele entrou, a janela não fecha: fechada, a resposta não teria onde aparecer.
  const segurando = enviando || Boolean(conferencia?.lendo)
  const quadro = useRef(null)
  const conferindo = useRef(false)
  useEffect(() => {
    if (!conferencia) return
    quadro.current?.scrollIntoView?.({ block: 'nearest' })
    if (!recebendo || !conferencia.lendo) quadro.current?.focus()
  }, [conferencia])
  const dizerOQueFalta = (lido, naoEntrou) => {
    const { falta } = pagamentoNoDetalhe(lido.pedido)
    if (!falta) receber(false)
    anotar({ texto: falta ? (naoEntrou ? `O pagamento não entrou. Falta receber ${moeda(falta)}. Pode confirmar de novo.`
      : `Ainda falta ${moeda(falta)} neste pedido. Confira o valor antes de tentar de novo.`)
      : `${lido.pedido.status === 'cancelado' ? 'O pedido foi cancelado' : 'O pedido já consta como pago'}. Confira os pagamentos antes de registrar de novo.` })
  }
  // O cartão pode estar aberto há tempo: a conferência compara com esta leitura. Se o que falta mudou, nada é enviado.
  async function lerAntesDeRegistrar() {
    const lido = await obterPedido(pedido.id, contextoCadastro())
    if (pagamentoNoDetalhe(lido.pedido).falta === saldo.falta) return lido.pagamentos ?? []
    atualizar(lido); aoMudar?.(); dizerOQueFalta(lido)
    return null
  }
  // #4170: na primeira leitura o EasyStok pode ainda estar gravando. Só a segunda diz que não entrou, e com o envio em andamento nem ela.
  async function conferir(tentativa) {
    if (conferindo.current) return
    conferindo.current = true
    anotar((atual) => ({ texto: tentativa.aviso, ...atual, tentativa, lendo: true }))
    const ler = () => obterPedido(pedido.id, contextoCadastro())
    const entrou = ({ pagamentos: agora }) => pagamentoDoDetalheEntrou(agora, tentativa)
    let lido
    try {
      lido = await ler()
      if (!entrou(lido) && pagamentoNoDetalhe(lido.pedido).falta) {
        await new Promise((seguir) => setTimeout(seguir, ESPERA_DA_SEGUNDA_LEITURA_MS))
        lido = await ler()
      }
    } catch {
      anotar({ texto: 'Não deu para conferir o pedido.', tentativa, falhou: true })
      aoMudar?.()
      return
    } finally { conferindo.current = false }
    atualizar(lido)
    aoMudar?.()
    if (entrou(lido)) {
      tentativa.darPorRegistrado(); contarPagamento(pedido.id)
      anotar(null); receber(false); confirmarNaTela({ texto: 'Pagamento registrado.', tom: 'sucesso' })
      return
    }
    dizerOQueFalta(lido, !tentativa.emAndamento)
  }
  const quadroDaConferencia = conferencia && <div ref={quadro} tabIndex={-1} className={base.erro} role="alert">
    {conferencia.falhou ? <><p>{conferencia.texto}</p><Botao ocupado={conferencia.lendo} onClick={() => conferir(conferencia.tentativa)}>Tentar de novo</Botao></> : conferencia.texto}
  </div>
  const linha = linhaDoTempoDoPedido(eventos)
  const telefone = telefoneNaTela(pedido.clienteTelefone)
  const canal = rotuloDoCanal(pedido.origem)
  const rodape = <>
    {abrirConversa && <Botao variante="primario" icone="conversa" disabled={segurando} onClick={() => { aoFechar(); abrirConversa() }}>Abrir conversa</Botao>}
    <ImprimirPedido {...impressaoDoPedido(pedido.id, null, pedido.clienteNome)} {...(tituloDoPedido(pedido).startsWith('Pedido Nº') && { titulo: 'Imprimir', contexto: tituloDoPedido(pedido) })} />
    <Botao variante="texto" disabled={segurando} onClick={aoFechar}>Fechar</Botao>
  </>

  return <Modal titulo={tituloDoPedido(pedido)} descricao={[pedido.clienteNome || 'Cliente sem nome', canal].filter(Boolean).join(' · ')} aoFechar={segurando ? undefined : aoFechar} segurarFechamento={segurando} largura="lg" rodape={rodape}>
    <div className={css.detalhe}>
      {/* #3539: quem abre pelo link do aviso diz por que o pedido não está na fila; segue o pedido relido. */}
      {avisoDe && <output className={css.avisoDoPedido}>{avisoDe(pedido)}</output>}
      <dl className={css.resumo}>
        <div><dt>Situação</dt><dd>{situacaoPedeAcao(pedido.status) ? <Pilula tom="aviso">{rotuloDaSituacao(pedido.status)}</Pilula> : rotuloDaSituacao(pedido.status)}{inicial.atrasado && !['entregue', 'cancelado'].includes(pedido.status) && <> <Pilula tom="perigo">Atrasado</Pilula></>}</dd></div>
        <div><dt>Cliente</dt><dd>{pedido.clienteNome || 'Cliente sem nome'}{telefone && <small>{telefone}</small>}{pedido.clienteApt && <small>{complementoNaTela(pedido.clienteApt)}</small>}</dd></div>
        <div><dt>Feito em</dt><dd>{pedido.criadoEm ? dataHora(pedido.criadoEm) : 'Data não informada'}{canal && <small>{canal}</small>}</dd></div>
        <div><dt>Entrega</dt><dd>{quandoEntregar(pedido)}<small>{pedido.enderecoEntrega || 'Sem endereço no pedido'}</small></dd></div>
        <div><dt>Pagamento</dt><dd>{saldo.texto}{formas && <small>{formas}</small>}</dd></div>
        {pedido.entreguEm && <div><dt>Entregue em</dt><dd>{dataHora(pedido.entreguEm)}</dd></div>}
        {pedido.canceladoEm && <div><dt>Cancelado em</dt><dd>{dataHora(pedido.canceladoEm)}</dd></div>}
      </dl>

      {saldo.botao && <section className={css.receber} aria-label="Receber pagamento">
        {recebendo ? <ReceberNoDetalhe pedido={pedido} enviando={enviando} enviar={enviar} sugerido={saldo.botao.valor ?? saldo.falta} temConversa={Boolean(abrirConversa)} aoVoltar={() => { voltou.current = true; if (!emDuvida) anotar(null); receber(false) }} aoRegistrar={async () => { contarPagamento(pedido.id); receber(false); confirmarNaTela({ texto: 'Pagamento registrado.', tom: 'sucesso' }); await reler() }} aoEnviar={() => anotar(null)} aoConferir={conferir} aoLerAntes={lerAntesDeRegistrar}
          quadro={quadroDaConferencia} travado={emDuvida} lendo={Boolean(conferencia?.lendo)} />
          : <Botao ref={botaoReceber} variante={saldo.botao.ligado ? 'primario' : 'secundario'} icone="circle-check" disabled={!saldo.botao.ligado || emDuvida} motivo={motivo ?? (emDuvida ? CONFIRA_ANTES : undefined)} onClick={() => { anotar(null); receber(true) }}>Registrar pagamento</Botao>}
      </section>}

      {!(saldo.botao && recebendo) && quadroDaConferencia}

      <section aria-labelledby={`${id}-itens`}>
        <h3 id={`${id}-itens`}>Itens <small>({plural(itens.length, 'item', 'itens')})</small></h3>
        {itens.length === 0 ? <p className={css.apoio}>Este pedido não tem itens.</p> : <table className={css.itens}>
          <thead><tr><th scope="col">Qtd.</th><th scope="col">Item</th><th scope="col" className={css.valor}>Subtotal</th></tr></thead>
          <tbody>{itens.map((item) => <tr key={item.id}>
            <td>{String(item.quantidade).replace('.', ',')}{item.unidade && item.unidade !== 'un' ? ` ${item.unidade}` : ''}</td>
            <td>{item.emoji ? <span aria-hidden="true">{item.emoji} </span> : null}{item.nome}<small>{moeda(item.precoUnitario)} cada</small>{item.observacao && <small>Obs.: {item.observacao}</small>}</td>
            <td className={css.valor}>{moeda(item.subtotal)}</td>
          </tr>)}</tbody>
        </table>}
        <dl className={css.totais}>
          {pedido.desconto > 0 && <div><dt>Desconto primeiro pedido</dt><dd>- {moeda(pedido.desconto)}</dd></div>}
          <div><dt>Total</dt><dd>{moeda(pedido.total)}</dd></div>
          <div><dt>Recebido</dt><dd>{moeda(pedido.totalPago ?? 0)}</dd></div>
          {saldo.falta > 0 && <div className={css.falta}><dt>Falta receber</dt><dd>{moeda(saldo.falta)}</dd></div>}
          {pagamento?.sobra > 0 && <div className={css.falta}><dt>{pedido.status === 'cancelado' ? 'Recebido no pedido cancelado' : 'Recebido a mais'}</dt><dd>{moeda(pagamento.sobra)}</dd></div>}
          {pagamento && !saldo.falta && !pagamento.sobra && <div className={css.pago}><dt>Pagamento</dt><dd>{saldo.texto}</dd></div>}
        </dl>
      </section>

      <section aria-labelledby={`${id}-pagamentos`}>
        <h3 id={`${id}-pagamentos`}>Pagamentos</h3>
        {pagamentos.length === 0 ? <p className={css.apoio}>Nenhum pagamento registrado.</p> : <ul className={css.lista}>
          {pagamentos.map((p, i) => <li key={`${p.pagoEm}:${i}`}>
            <span><strong>{rotuloDoMetodo(p.metodo)}</strong><small>{dataHora(p.pagoEm)}{p.registradoPorNome ? ` · ${p.registradoPorNome}` : ''}{p.observacao ? ` · ${p.observacao}` : ''}</small></span>
            <strong className={css.valor}>{moeda(p.valor)}</strong>
          </li>)}
        </ul>}
      </section>

      {pedido.observacoes && <section aria-labelledby={`${id}-observacoes`}>
        <h3 id={`${id}-observacoes`}>Observações</h3>
        <p className={css.observacoes}>{pedido.observacoes}</p>
      </section>}

      <details className={css.historico}>
        <summary>Histórico ({plural(linha.length, 'registro', 'registros')})</summary>
        {linha.length === 0 ? <p className={css.apoio}>Sem registros para este pedido.</p> : <ol>
          {linha.map((e, i) => <li key={`${e.quando}:${i}`}><span>{e.texto}</span><small>{dataHora(e.quando)}{e.quem ? ` · ${e.quem}` : ''}</small></li>)}
        </ol>}
      </details>
    </div>
  </Modal>
}

// #3076 (E4, L1): valor (o saldo, editável) e forma; confirmar registra pela baixa compartilhada com a conversa. A recusa
// fica no formulário; sem confirmação da rede, o detalhe relê o pedido antes de aceitar nova tentativa.
const CONFIRA_ANTES = 'Confira o pedido antes de registrar outro pagamento.'
function ReceberNoDetalhe({ pedido, enviando, enviar, sugerido, temConversa, aoVoltar, aoRegistrar, aoEnviar, aoLerAntes, aoConferir, quadro, travado, lendo }) {
  const [centavos, mudar] = useState(() => Math.round((sugerido ?? 0) * 100))
  const [metodo, escolher] = useState('')
  const [recusa, recusar] = useState(null)
  const formas = useMetodosPagamento()
  const campo = useRef(null)
  useEffect(() => { campo.current?.focus() }, [])
  // #4124: no celular a recusa nascia abaixo da dobra.
  const aviso = useRef(null)
  useEffect(() => { if (recusa) aviso.current?.scrollIntoView?.({ block: 'nearest' }) }, [recusa])
  const alto = moedaAltaDemais(centavos)
  const valido = centavos > 0 && !alto && Boolean(metodo) && !formas.carregando && !formas.erro
  async function confirmar(e) {
    e.preventDefault()
    if (!valido || enviando || travado) return
    enviar(true); recusar(null); aoEnviar()
    let antes
    try { antes = await aoLerAntes() } catch (falha) { recusar(falhaDeLeitura('Não deu para conferir o pedido. O pagamento não foi registrado.', falha)) }
    if (!antes) { enviar(false); return }
    const lancamento = { valor: centavos / 100, metodo }
    const iguaisAntes = lancamentosIguais(antes, lancamento)
    const r = await registrarPagamentoDoDetalhe(pedido, lancamento.valor, metodo, iguaisAntes)
    // #4169: o que falta mudou entre a leitura e o envio, e nada foi gravado. A releitura diz quanto falta agora; sem ela, fica a frase da API.
    const mudou = saldoMudou(r.codigo) && !(await aoLerAntes().catch(() => true))
    enviar(false)
    if (mudou) return
    if (r.ok) return aoRegistrar()
    if (r.semConfirmacao) return aoConferir({ ...lancamento, aviso: r.erro, iguaisAntes, emAndamento: r.codigo === 'IDEMPOTENCY_IN_FLIGHT', darPorRegistrado: r.darPorRegistrado })
    recusar(temConversa ? `${r.erro} Se precisar, abra a conversa do pedido.` : r.erro)
  }
  return <form className={css.formReceber} onSubmit={confirmar} noValidate aria-label="Registrar pagamento">
    <CampoReais ref={campo} rotulo="Valor recebido" centavos={centavos} ler={lerMoeda} erro={alto ? 'Valor alto demais.' : centavos <= 0 ? 'Informe um valor maior que zero.' : null} aoMudar={(v) => mudar(v ?? 0)} />
    <CampoSelecao rotulo="Como recebeu" value={metodo} disabled={formas.carregando || enviando} onChange={(e) => escolher(e.target.value)}
      opcoes={[{ valor: '', rotulo: formas.carregando ? 'Carregando formas…' : 'Selecione' }, ...formas.opcoes]} />
    {formas.erro && <div className={base.erro} role="alert"><p>{falhaDeLeitura('As formas de pagamento não carregaram.', formas.falha)}</p>
      {saidaDaFalha(formas.falha) && <Botao onClick={formas.recarregar}>Tentar de novo</Botao>}</div>}
    {recusa && <p ref={aviso} className={base.erro} role="alert">{recusa}</p>}
    {quadro}
    <div className={css.acoesReceber}>
      <Botao tipo="submit" variante="primario" disabled={!valido || enviando || travado}
        motivo={travado && !lendo ? CONFIRA_ANTES : !metodo && !formas.carregando && !formas.erro ? 'Escolha como recebeu.' : undefined} aria-busy={enviando || undefined}>{enviando ? 'Registrando…' : 'Confirmar pagamento'}</Botao>
      <Botao disabled={enviando || lendo} onClick={aoVoltar}>Voltar</Botao>
    </div>
  </form>
}
