import { useEffect, useRef, useState } from 'react'
import { Botao } from '../../componentes/Botao'
import { SugestaoDeTexto } from '../../componentes/SugestaoDeTexto'
import { useComplementoDeTexto } from '../../aplicacao/useComplementoDeTexto'
import { Modal } from '../../componentes/Modal'
import { moeda } from '../../dominio/formato'
import { algumPassaDoLimite, erroDoLimite } from '../../componentes/limiteDoCampo'
import campo from '../../componentes/Campo.module.css'
import { AnuncioDoLimite } from '../../componentes/Campo'
import { partesDoSku, produtoDaPorcao } from '../../dominio/cardapio'
import { itensDoDia } from '../../dominio/cardapioLink'
import {
  clienteEscolhendoPeloLink, linhasDaMudancaDeData, mudancaDeDataDaAlteracao, rascunhoMantendoEdicao, rotuloDaJanelaDoPedido,
  rotuloDoTotalDaSelecao, saldoDaAlteracao, tituloDaComanda,
} from '../../dominio/pedido'
import { useAcoes, useCatalogo } from '../../aplicacao/contextos'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { useComandasCliente, idDaJanela, janelaDoId } from '../../aplicacao/useComandasCliente'
import { useRascunhoDoAjuste } from '../../aplicacao/rascunhosDosAjustes'
import { SeletorJanelaApi } from './SeletorJanelaApi'
import { Cabecalho } from './Cabecalho'
import css from './comanda.module.css'

// #2792: limites que espelham o servidor; sem `maxLength`, o texto colado fica inteiro, o aviso aparece e o Salvar trava.
const LIMITE_OBSERVACAO_ITEM = 500
const LIMITE_OBSERVACAO_PEDIDO = 2000
// #3499: teto técnico da equipe, o mesmo do servidor; o cliente segue em 99.
const LIMITE_UNIDADES_DA_EQUIPE = 9999

// #2007 (item 4): a data e a janela que o cliente pediu pelo link aparecem ao lado dos itens, para aprovar sabendo.
function MudancaDeData({ comanda: c }) {
  const { carregarJanelasComanda } = useAcoes()
  const mudanca = mudancaDeDataDaAlteracao(c)
  const [rotuloNovo, setRotuloNovo] = useState(null)
  const dataNova = mudanca?.para.data ?? null
  const alvo = mudanca && !mudanca.mesmaJanela ? idDaJanela(mudanca.para.janelaId, dataNova) : null
  const skus = (c.rascunho?.itens ?? []).map(i => i.cardapioItemId).join(',')
  useEffect(() => {
    if (!alvo || !carregarJanelasComanda) return undefined
    let vivo = true
    carregarJanelasComanda(skus ? skus.split(',') : [], dataNova)
      .then(lidas => { if (vivo) setRotuloNovo(lidas?.janelas?.find(j => j.id === alvo)?.rotulo ?? null) })
      .catch(() => { if (vivo) setRotuloNovo(null) })
    return () => { vivo = false }
  }, [alvo, skus, dataNova, carregarJanelasComanda])
  const linhas = linhasDaMudancaDeData(mudanca, { rotuloAtual: rotuloDaJanelaDoPedido(c.pedido?.janela), rotuloNovo: alvo ? rotuloNovo : null })
  if (!linhas.length) return null
  return <div className={css.comparativo}>{linhas.map(l => <p key={l}>{l}</p>)}</div>
}

function AcertoDaComanda({ comanda: c }) {
  const f = c.financeiro, a = c.acerto, uso = c.envio?.cupomAplicado
  if (!f && !a && !uso) return null
  const situacao = { pendente: 'Em acompanhamento', confirmado: 'Confirmado', recusado: 'Não confirmado' }
  return <section className={css.comparativo} aria-label="Acerto do pedido">
    {f && <details className={css.historicoFinanceiro}>
      <summary>Histórico financeiro</summary>
      <p>Dinheiro recebido: {moeda(f.recebido)}</p>
      <p>Dinheiro devolvido: {moeda(f.devolvido)}</p>
      <p>Convertido em cupom: {moeda(f.convertidoEmCupom)}</p>
      <p>Cupom aplicado: {moeda(f.cupomAplicado)}</p>
      <p>Cobertura atual do pedido: {moeda(f.alocado)}</p>
    </details>}
    {f?.reservado > 0 && <p>Reservado para acerto: {moeda(f.reservado)}</p>}
    {f?.dinheiroDisponivel > 0 && <p>Disponível no pagamento para acerto: {moeda(f.dinheiroDisponivel)}</p>}
    {a && <>
      <b>{a.tipo === 'cupom' ? 'Cupom desta edição' : 'Devolução desta edição'} · {a.situacao === 'recusado' ? 'Precisa de conferência' : situacao[a.situacao] ?? 'Em acompanhamento'} · {moeda(a.valor)}</b>
      {a.codigoCupom && <p>Código do cupom: {a.codigoCupom}</p>}
      {a.tipo === 'cupom' && a.saldoCupom != null && <p>Saldo atual do cupom: {moeda(a.saldoCupom)}</p>}
      {a.devolucoes?.map(d => <p key={d.operacaoId}>{moeda(d.valor)} · {d.meio} · {situacao[d.situacao] ?? 'Em acompanhamento'}</p>)}
      {a.tipo === 'estorno' && a.situacao === 'confirmado' && <p>Confirmação registrada no provedor. O prazo para aparecer na conta depende do meio de pagamento.</p>}
      {a.situacao === 'pendente' && <p>O acerto ainda não foi confirmado. O cliente acompanha a atualização neste mesmo pedido.</p>}
      {a.situacao === 'recusado' && <p>O acerto ainda exige conferência. Confira os valores confirmados e não confirmados antes de solicitar outra devolução.</p>}
    </>}
    {uso && <>
      <b>Cupom aplicado neste envio</b>
      <p>{uso.codigo} · {moeda(uso.valor)} utilizados · Saldo atual: {moeda(uso.saldoCupom)}</p>
    </>}
  </section>
}

function etapaDaSelecao(c) {
  // #1686-2: o link usado de pedido cancelado ou entregue não traz mais o pedido nem o saldo dele.
  if (!c.pedido && c.pedidoEncerrado) return {
    titulo: 'Histórico do link', acao: 'Consultar histórico',
    estado: c.pedidoEncerrado === 'cancelado' ? 'Pedido cancelado' : 'Pedido entregue',
    orientacao: 'O pedido deste link foi encerrado. Para uma nova compra, envie um link novo ao cliente.',
  }
  if (!c.pedido) return {
    titulo: 'Itens do cliente', estado: 'Não confirmados', acao: c.podeEditar ? 'Revisar itens' : 'Consultar itens',
    orientacao: 'Salvar os itens atualiza o link. Para virar pedido, é preciso revisar e confirmar.',
  }
  if (c.podeEditar || c.envio?.situacao === 'alteracao_aguardando_confirmacao') return {
    titulo: c.podeEditar ? 'Alteração em edição' : 'Alteração para aprovar', estado: 'Pedido atual mantido',
    acao: c.podeEditar ? 'Revisar alteração' : 'Comparar e aprovar',
    orientacao: c.podeEditar ? 'Esses itens ainda não alteram o pedido. O cliente precisa enviar a alteração pelo link para você aprovar.'
      : 'O pedido atual continua valendo. Compare os itens antes de aprovar a alteração.',
  }
  return {
    titulo: 'Histórico do link', acao: 'Consultar histórico',
    estado: c.envio?.situacao === 'alteracao_recusada' ? 'Alteração recusada'
      : c.envio?.situacao === 'estorno_pendente' ? 'Devolução em acompanhamento'
        : c.envio?.situacao === 'estorno_recusado' ? 'Devolução para conferir' : 'Pedido criado',
    orientacao: 'Estes são os itens enviados pelo link. Consulte o pedido atual abaixo; pagamento e entrega ficam no Resumo.',
  }
}

export function ConfirmacaoPedidoCompartilhado({ comanda: c, janela, ocupado, erro, desatualizado, aoFechar, aoConfirmar }) {
  const endereco = c.rascunho.endereco
  return <Modal titulo="Confirmar pedido com o cliente" aoFechar={ocupado ? undefined : aoFechar}
    rodape={<><Botao disabled={ocupado} onClick={aoFechar}>Voltar aos itens</Botao>
      <Botao variante="primario" disabled={ocupado || desatualizado} onClick={aoConfirmar}>Criar pedido</Botao></>}>
    <p>Os itens só viram pedido ao tocar em Criar pedido. Confira os itens e a entrega com o cliente. Se houver saldo, ele ficará aguardando pagamento.</p>
    <ul>{c.selecao.map(i => <li key={i.cardapioItemId + ':' + i.variacaoId}>{i.qtd}× {i.nome} · {moeda(i.qtd * i.preco)}{i.observacao && ' · ' + i.observacao}</li>)}</ul>
    {c.rascunho.observacoes && <p>Observação: {c.rascunho.observacoes}</p>}
    <p>Entrega: {endereco.logradouro}, {endereco.numero}{endereco.complemento && ' · ' + endereco.complemento} · {endereco.bairro} · {endereco.cidade}/{endereco.uf} · CEP {endereco.cep}</p>
    <p>Janela de entrega: <strong>{janela}</strong></p>
    <p>Frete combinado: <strong>{moeda(c.freteCombinado)}</strong></p>
    <p>Total com frete: <strong>{moeda(c.totalPrevisto)}</strong></p>
    {desatualizado && <p role="alert">Os itens mudaram. Volte para conferir os dados atuais antes de criar o pedido.</p>}
    {erro && <p role="alert">{erro}</p>}
  </Modal>
}

export function SelecaoCompartilhada({ conversaId, comanda: c, ocupado, erro, salvar, confirmar, combinarFrete, encaminharEntrega, confirmarPedido, cardapio, podeDevolver, numeroComanda, nomeCliente }) {
  const [edicao, setEdicao] = useRascunhoDoAjuste('comanda-cliente:' + c.linkId)
  const [prato, setPrato] = useState('')
  const [frete, setFrete] = useState('')
  const [janelas, setJanelas] = useState([])
  const [confirmacao, setConfirmacao] = useState(null)
  const selecaoRef = useRef(null)
  const rascunho = c.podeEditar && edicao ? edicao.rascunho : c.rascunho
  const conflito = c.podeEditar && edicao && (edicao.revisao !== c.revisao
    || edicao.rascunho.pedidoAtualizadoEm !== c.rascunho.pedidoAtualizadoEm || edicao.rascunho.pedidoId !== c.rascunho.pedidoId)
  const catalogo = cardapio.flatMap(p => p.porcoes?.length ? p.porcoes.map(v => produtoDaPorcao(p, v)) : [p])
  function editar(novo) { setEdicao({ revisao: edicao?.revisao ?? c.revisao, base: edicao?.base ?? c.rascunho, rascunho: novo }) }
  const sugestao = useComplementoDeTexto({
    texto: rascunho.observacoes ?? '', contexto: 'cozinha', conversaId,
    ativo: Boolean(conversaId) && c.podeEditar && !ocupado,
    aoCompletar: observacoes => editar({ ...rascunho, observacoes }),
  })
  // #3506: digitação de uma quantidade. `antes` é o valor de antes de digitar; `texto` só existe enquanto o campo
  // não vale (vazio ou 0) e vence quando a quantidade muda por outro caminho.
  const [digitacao, setDigitacao] = useState(null)
  const emBranco = (chave, qtd) => digitacao?.chave === chave && digitacao.qtd === qtd && digitacao.texto !== null
  function mudarItem(indice, campos) {
    editar({ ...rascunho, itens: rascunho.itens.map((i, n) => n === indice ? { ...i, ...campos } : i).filter(i => i.qtd > 0) })
    if (campos.qtd === 0) selecaoRef.current?.focus()
  }
  function passarUm(indice, qtd) { setDigitacao(null); mudarItem(indice, { qtd }) }
  function digitarQuantidade(indice, chave, qtd, texto) {
    if (!/^\d{0,4}$/.test(texto)) return
    const nova = Number(texto)
    // A digitação só continua se a quantidade é a que a tecla anterior deixou; servidor ou botão recomeçam o `antes`.
    const segue = digitacao?.chave === chave && digitacao.qtd === qtd
    setDigitacao({ chave, qtd: nova || qtd, texto: nova ? null : texto, antes: segue ? digitacao.antes : qtd })
    if (nova && nova !== qtd) mudarItem(indice, { qtd: nova })
  }
  function sairDaQuantidade(indice, chave, qtd) {
    if (emBranco(chave, qtd) && digitacao.antes !== qtd) mudarItem(indice, { qtd: digitacao.antes })
    setDigitacao(null)
  }
  function limparEdicao() { setEdicao(null); selecaoRef.current?.focus() }
  async function persistir() {
    setDigitacao(null)
    if (await salvar({ ...c, revisao: edicao.revisao }, rascunho)) limparEdicao()
  }
  function adicionar() {
    const { itemSku, variacaoId } = partesDoSku(prato)
    if (!itemSku) return
    const indice = rascunho.itens.findIndex(i => i.cardapioItemId === itemSku && (i.variacaoId ?? null) === variacaoId)
    if (indice >= 0) mudarItem(indice, { qtd: Math.min(LIMITE_UNIDADES_DA_EQUIPE, rascunho.itens[indice].qtd + 1) })
    else editar({ ...rascunho, itens: [...rascunho.itens, { cardapioItemId: itemSku, variacaoId, qtd: 1 }] })
    setPrato('')
  }
  const pendente = !c.pedidoEncerrado && c.envio?.situacao === 'alteracao_aguardando_confirmacao'
  const passaDoLimite = algumPassaDoLimite([rascunho.observacoes, LIMITE_OBSERVACAO_PEDIDO], ...rascunho.itens.map(i => [i.observacao, LIMITE_OBSERVACAO_ITEM]))
  // J2 (#1990): a diferença acompanha a edição antes de salvar (antes dizia "Sem diferença" com +R$ 38 na tela).
  const saldo = saldoDaAlteracao(c, edicao?.rascunho ?? null, catalogo)
  const naoSalvo = Boolean(edicao) && c.podeEditar && !c.pedidoEncerrado
  const resumoSaldo = (saldo < 0 ? 'A devolver: ' + moeda(-saldo) + ' em ' + (c.rascunho.acerto === 'cupom' ? 'cupom' : 'estorno') + '.'
    : saldo > 0 ? 'Mais a pagar: ' + moeda(saldo) + '.' : 'Sem diferença de pagamento.')
    + (naoSalvo ? ' Conta com os ajustes ainda não salvos.' : '')
  const exigeGerente = saldo < 0 || c.envio?.situacao === 'estorno_pendente'
  const janela = rascunho.janelaId && rascunho.dataEntrega ? idDaJanela(rascunho.janelaId, rascunho.dataEntrega) : null
  const rotuloJanela = janelas.find(j => j.id === janela)?.rotulo
  const etapa = etapaDaSelecao(c)
  const faltaConfirmar = edicao ? 'Salve os ajustes dos itens antes de confirmar o pedido.'
    : !rascunho.itens.length ? 'Adicione e salve os pratos antes de confirmar.'
      : !rascunho.endereco ? 'Peça o endereço ao cliente e registre na Ficha.'
        : !janela || !rotuloJanela ? 'Escolha uma janela de entrega disponível e salve os itens.'
          : c.freteCombinado == null ? 'Abra “Combinar entrega” e confirme o frete antes de criar o pedido, inclusive se for R$ 0,00.' : null
  const enderecoCompartilhado = c.rascunho.endereco && <details className={css.enderecoCompartilhado}>
      <summary>Entrega · {c.rascunho.endereco.logradouro}, {c.rascunho.endereco.numero}</summary>
      <p>{c.rascunho.endereco.logradouro}, {c.rascunho.endereco.numero}
      {c.rascunho.endereco.complemento && ' · ' + c.rascunho.endereco.complemento} · {c.rascunho.endereco.bairro}
      {' · ' + c.rascunho.endereco.cidade + '/' + c.rascunho.endereco.uf + ' · CEP ' + c.rascunho.endereco.cep}</p>
    </details>
  return <section ref={selecaoRef} tabIndex={-1} className={css.papelSelecao} aria-label="Itens do pedido">
    {(nomeCliente || numeroComanda) && <Cabecalho numero={numeroComanda} nomeCliente={nomeCliente} />}
    <div className={css.etapaCompartilhada}>
      <strong>{etapa.estado}</strong><p>{etapa.orientacao}</p>
    </div>
    {c.ajudaSolicitada && <output className={css.ajudaCompartilhada}>
      <strong>Pedido de ajuda registrado</strong>
    </output>}
    {c.pedido && enderecoCompartilhado}
    {conflito && <p role="alert">Os itens mudaram enquanto você editava. Sua edição foi preservada. Confira os itens atuais abaixo antes de continuar.</p>}
    {c.pedido && <details className={css.pedidoAtualCompartilhado} open={pendente}>
      <summary>Pedido atual · {moeda(c.pedido.total)}</summary>
      <ul>{c.pedido.itens?.map((i, n) => <li key={n}>{i.quantidade}× {i.nome}{i.observacao && ' · ' + i.observacao}</li>)}</ul>
      {c.pedido.desconto > 0 && <p>Desconto primeiro pedido: - {moeda(c.pedido.desconto)}</p>}
      <p>Pagamento já coberto: {moeda(c.pedido.alocado ?? c.pedido.totalPago ?? 0)}</p>
    </details>}
    {c.pedido && (pendente || c.podeEditar) && <MudancaDeData comanda={c} />}
    {c.pedido && <h3>{c.podeEditar || pendente ? 'Alteração proposta' : 'Itens enviados pelo link'}</h3>}
    {conflito && <p>Itens atuais: {c.selecao.map(i => i.qtd + '× ' + i.nome + (i.observacao ? ' (' + i.observacao + ')' : '')).join(', ')}. Observação: {c.rascunho.observacoes || 'nenhuma'}.</p>}
    <p className={css.totalCompartilhado}>{c.pedido && !edicao ? (c.podeEditar || pendente ? 'Total proposto' : 'Total enviado pelo link') : rotuloDoTotalDaSelecao(c, Boolean(edicao))}: <strong>{moeda(c.totalPrevisto ?? 0)}</strong></p>
    <ul>{rascunho.itens.map((i, n) => {
      const produto = catalogo.find(p => p.sku === (i.variacaoId ? i.cardapioItemId + '~' + i.variacaoId : i.cardapioItemId))
      const atual = c.selecao.find(p => p.cardapioItemId === i.cardapioItemId && (p.variacaoId ?? null) === (i.variacaoId ?? null))
      const nome = produto?.nome ?? atual?.nome ?? 'Prato indisponível'
      const chave = i.cardapioItemId + ':' + i.variacaoId
      return <li key={chave}>
        <div className={css.linhaCompartilhada}>
        <span><strong>{nome}</strong><small>{moeda(i.qtd * (atual?.preco ?? produto?.preco ?? 0))}</small></span>
        {c.podeEditar ? <>
          <span className={css.contador}>
            <button type="button" disabled={ocupado} aria-label={'Tirar uma unidade de ' + nome} onClick={() => passarUm(n, i.qtd - 1)}>−</button>
            <input type="text" inputMode="numeric" autoComplete="off" disabled={ocupado} aria-label={'Quantidade de ' + nome}
              value={emBranco(chave, i.qtd) ? digitacao.texto : i.qtd}
              onChange={e => digitarQuantidade(n, chave, i.qtd, e.target.value)} onBlur={() => sairDaQuantidade(n, chave, i.qtd)}
              onFocus={e => e.target.select()} onMouseUp={e => e.preventDefault()} />
            <button type="button" disabled={ocupado || i.qtd >= LIMITE_UNIDADES_DA_EQUIPE} aria-label={'Adicionar uma unidade de ' + nome} onClick={() => passarUm(n, i.qtd + 1)}>+</button>
          </span>
        </> : <b>{i.qtd}×</b>}
        </div>
        {c.podeEditar ? <details className={css.anotacaoCompartilhada}>
          <summary>Observação do prato{i.observacao && <small className={css.apontamento}>{i.observacao}</small>}</summary>
          <label className={css.observacaoCompartilhada}>Observação de {nome}
            <input value={i.observacao ?? ''} disabled={ocupado} onChange={e => mudarItem(n, { observacao: e.target.value })}
              aria-invalid={erroDoLimite(i.observacao, LIMITE_OBSERVACAO_ITEM) ? true : undefined}
              aria-describedby={erroDoLimite(i.observacao, LIMITE_OBSERVACAO_ITEM) ? `${c.linkId}-obs-${n}-limite` : undefined} />
          </label>
          {erroDoLimite(i.observacao, LIMITE_OBSERVACAO_ITEM) && <p id={`${c.linkId}-obs-${n}-limite`} className={campo.erro}>{erroDoLimite(i.observacao, LIMITE_OBSERVACAO_ITEM)}</p>}
          <AnuncioDoLimite limite={LIMITE_OBSERVACAO_ITEM} passou={Boolean(erroDoLimite(i.observacao, LIMITE_OBSERVACAO_ITEM))} />
        </details> : i.observacao && <small className={css.apontamento}>{i.observacao}</small>}
      </li>
    })}</ul>
    {c.podeEditar ? <>
      <div className={css.adicionarCompartilhado}>
        <label>Adicionar prato
          <select value={prato} disabled={ocupado} onChange={e => setPrato(e.target.value)}>
            <option value="">Escolha um prato</option>
            {itensDoDia(catalogo).map(p => <option key={p.sku} value={p.sku}>{p.nome} · {moeda(p.preco)}</option>)}
          </select>
        </label>
        <Botao disabled={ocupado || !prato} onClick={adicionar}>Adicionar</Botao>
      </div>
      <details className={css.anotacaoCompartilhada}>
      <summary>Observação do pedido{rascunho.observacoes && <small>{rascunho.observacoes}</small>}</summary>
      <label className={css.observacaoCompartilhada}>Observação para a cozinha
        <textarea value={rascunho.observacoes ?? ''} disabled={ocupado}
          aria-invalid={erroDoLimite(rascunho.observacoes, LIMITE_OBSERVACAO_PEDIDO) ? true : undefined}
          aria-describedby={erroDoLimite(rascunho.observacoes, LIMITE_OBSERVACAO_PEDIDO) ? `${c.linkId}-obs-pedido-limite` : undefined}
          onChange={e => editar({ ...rascunho, observacoes: e.target.value })}
          onFocus={sugestao.aoFocar} onBlur={sugestao.aoSair} onKeyDown={sugestao.aoTeclar} />
      </label>
      {erroDoLimite(rascunho.observacoes, LIMITE_OBSERVACAO_PEDIDO) && <p id={`${c.linkId}-obs-pedido-limite`} className={campo.erro}>{erroDoLimite(rascunho.observacoes, LIMITE_OBSERVACAO_PEDIDO)}</p>}
      <AnuncioDoLimite limite={LIMITE_OBSERVACAO_PEDIDO} passou={Boolean(erroDoLimite(rascunho.observacoes, LIMITE_OBSERVACAO_PEDIDO))} />
      <SugestaoDeTexto sugestao={sugestao} />
      </details>
      {!c.pedido && <details className={css.entregaDaSelecao} open={!janela || c.entregaACombinar || c.freteCombinado == null}>
      <summary>Entrega e horário{rotuloJanela && ` · ${rotuloJanela}`}</summary>
      {enderecoCompartilhado}
      {c.freteCombinado != null && <p>Frete combinado: {moeda(c.freteCombinado)}.</p>}
      <SeletorJanelaApi key={c.revisao} editavel={!ocupado}
        pedido={{ itens: rascunho.itens.map(i => ({ sku: i.cardapioItemId })), janela }}
        dataInicial={c.rascunho.dataEntrega ?? ''} aoLerJanelas={setJanelas}
        aoEscolher={valor => { const escolhida = janelaDoId(valor); editar({ ...rascunho, janelaId: escolhida?.janelaId ?? null, dataEntrega: escolhida?.data ?? null }) }} />
      <details className={css.transporteCompartilhado} open={c.entregaACombinar}>
        <summary>Combinar entrega</summary>
        {!c.entregaACombinar && c.freteCombinado == null && <>
          <Botao disabled={ocupado || Boolean(edicao) || !c.rascunho.endereco || !c.rascunho.itens.length}
            onClick={() => encaminharEntrega(c)}>Combinar entrega dos itens</Botao>
          {!c.rascunho.endereco ? <p>Peça o endereço ao cliente e registre na Ficha.</p>
            : !c.rascunho.itens.length && <p>Adicione e salve os pratos antes de combinar a entrega.</p>}
        </>}
        {c.entregaACombinar && <form className={css.freteCompartilhado} onSubmit={e => { e.preventDefault(); combinarFrete(c, Number(frete)) }}>
          <p>Confira o transporte e combine o frete com o cliente.</p>
          <label>Frete combinado (R$) <input type="number" min="0" max="100000" step="0.01" required value={frete}
            disabled={ocupado} onChange={e => setFrete(e.target.value)} /></label>
          <Botao tipo="submit" disabled={ocupado || Boolean(edicao) || frete === ''} variante="primario">Confirmar frete combinado</Botao>
        </form>}
        {edicao && <p>Salve os ajustes dos itens antes de combinar a entrega.</p>}
      </details>
      </details>}
      {edicao && <div className={css.salvarCompartilhado}>
        <Botao disabled={ocupado} onClick={limparEdicao}>{conflito ? 'Usar itens atuais' : 'Descartar minha edição'}</Botao>
        {conflito ? <Botao disabled={ocupado || rascunho.pedidoId !== c.rascunho.pedidoId} onClick={() => setEdicao({ revisao: c.revisao, base: c.rascunho,
          rascunho: rascunhoMantendoEdicao(c.rascunho, rascunho, edicao.base) })}>Manter minha edição para conferir</Botao>
          : <Botao variante="primario" disabled={ocupado || passaDoLimite} motivo={passaDoLimite ? 'Encurte as observações que passam do limite.' : undefined} onClick={persistir}>Salvar itens</Botao>}
      </div>}
      {edicao && <output className={css.avisoCompartilhado}>Alterações ainda não salvas. Salvar itens atualiza o link{c.pedido ? ', sem alterar o pedido atual.' : ', sem criar um pedido.'}</output>}
      {!c.pedido && !edicao && <div className={css.confirmarCompartilhado}>
        <Botao variante="primario" disabled={ocupado || Boolean(faltaConfirmar)}
          onClick={() => setConfirmacao({ comanda: c, janela: rotuloJanela })}>Revisar e criar pedido</Botao>
        {faltaConfirmar && <p>{faltaConfirmar}</p>}
      </div>}
    </> : c.rascunho.observacoes && <p>Observação: {c.rascunho.observacoes}</p>}
    {c.pedido && <p>{c.podeEditar || pendente ? 'Após aprovar a alteração: ' + resumoSaldo : resumoSaldo}</p>}
    <AcertoDaComanda comanda={c} />
    {exigeGerente && !podeDevolver && <p>A dona ou um gerente precisa conferir esta devolução. Avise pelo atendimento.</p>}
    {pendente && <div>
      <Botao disabled={ocupado} onClick={() => confirmar(c.linkId, false)}>Manter pedido original</Botao>
      <Botao variante="primario" disabled={ocupado || exigeGerente && !podeDevolver} onClick={() => confirmar(c.linkId, true)}>Confirmar alteração</Botao>
    </div>}
    {c.envio?.situacao === 'estorno_pendente' && <Botao disabled={ocupado || !podeDevolver} onClick={() => confirmar(c.linkId, true)}>Conferir devolução</Botao>}
    {confirmacao && <ConfirmacaoPedidoCompartilhado {...confirmacao} ocupado={ocupado} erro={erro}
      desatualizado={confirmacao.comanda.revisao !== c.revisao || !c.podeEditar || Boolean(c.pedido)}
      aoFechar={() => setConfirmacao(null)} aoConfirmar={async () => { if (await confirmarPedido(confirmacao.comanda)) setConfirmacao(null) }} />}
  </section>
}

// #1761 (L10): pedido vazio eram três textos em dois blocos. Fica um bloco: o título, "Adicionar
// itens" no topo (`acaoMontar`, que a Ficha entrega) e uma frase.
function ComandaCompacta({ pedido, visiveis, erro, carregando, dados, acaoCompartilhar, acaoMontar, ocupado, selecaoDe, nomeCliente, atualizar }) {
  const [linkAberto, setLinkAberto] = useState(null)
  if (pedido && !visiveis.length && !erro) return null
  const aberta = visiveis.find(c => c.linkId === linkAberto)
  return <section className={css.clienteCompartilhado} aria-label="Pedido compartilhado com o cliente">
    <div className={css.adicionarCompartilhado}><h3>Link do cliente</h3>{acaoCompartilhar}</div>
    {erro && !aberta && <><p role="alert">{erro}</p><Botao onClick={atualizar} disabled={ocupado || carregando}>Atualizar pedido</Botao></>}
    {carregando && !dados.length ? <output className={css.avisoCompartilhado}>Consultando o pedido…</output> : <>
      {acaoMontar}
      {!visiveis.length && !erro && !pedido && <p>O cliente também pode escolher pelo cardápio enviado.</p>}
      {visiveis.map(c => {
        const etapa = etapaDaSelecao(c)
        const quantidade = c.selecao.reduce((soma, item) => soma + item.qtd, 0)
        return <div key={c.linkId} className={css.resumoCompartilhado}>
          <strong>{etapa.titulo}</strong>
          <span className={css.estadoDaSelecao}>{etapa.estado}</span>
          {!c.pedidoEncerrado && (!c.pedido || c.podeEditar || c.envio?.situacao === 'alteracao_aguardando_confirmacao') && <p>
            {quantidade} {quantidade === 1 ? 'item' : 'itens'}{c.totalPrevisto != null && ` · ${c.pedido ? 'Proposta' : 'Itens'}: ${moeda(c.totalPrevisto)}`}
          </p>}
          {c.ajudaSolicitada && <p>Cliente pediu ajuda</p>}
          {c.entregaACombinar && <p>Falta combinar a entrega</p>}
          <Botao largo aria-haspopup="dialog" onClick={() => setLinkAberto(c.linkId)}>
            {etapa.acao}
          </Botao>
        </div>
      })}
    </>}
    {aberta && <Modal titulo={`${etapaDaSelecao(aberta).titulo}${nomeCliente ? ` · ${nomeCliente}` : ''}`} largura="md"
      aoFechar={ocupado ? undefined : () => setLinkAberto(null)}>
      {erro && <><p role="alert">{erro}</p><Botao onClick={atualizar} disabled={ocupado || carregando}>Atualizar pedido</Botao></>}
      {selecaoDe(aberta)}
    </Modal>}
  </section>
}

export function ComandaDoCliente({ conversaId, numeroComanda, ativo, acaoCompartilhar, acaoMontar = null, pedido = null, aoMudarEscolha, compacta = false, nomeCliente }) {
  const { dados, erro, ocupado, carregando, confirmar, salvar, combinarFrete, encaminharEntrega, confirmarPedido, atualizar } = useComandasCliente(conversaId, ativo)
  const { cardapio } = useCatalogo()
  const { acoes } = useAcessoModulos()
  const escolhendo = clienteEscolhendoPeloLink(dados, pedido)
  useEffect(() => { aoMudarEscolha?.(escolhendo ? conversaId : null) }, [aoMudarEscolha, escolhendo, conversaId])
  if (!ativo) return null
  const visiveis = dados.filter(c => c.podeEditar || ['alteracao_aguardando_confirmacao', 'estorno_pendente', 'estorno_recusado'].includes(c.envio?.situacao)
    || c.linkId === dados[0]?.linkId && c.envio)
  const selecaoDe = c => <SelecaoCompartilhada key={c.linkId} conversaId={conversaId} comanda={c} ocupado={ocupado} erro={erro} salvar={salvar} confirmar={confirmar}
    combinarFrete={combinarFrete} encaminharEntrega={encaminharEntrega} confirmarPedido={confirmarPedido} cardapio={cardapio} podeDevolver={acoes.estornarPagamentoOnline === true}
    numeroComanda={numeroComanda} nomeCliente={nomeCliente} />
  if (compacta) return <ComandaCompacta pedido={pedido} visiveis={visiveis} erro={erro} carregando={carregando} dados={dados}
    acaoCompartilhar={acaoCompartilhar} acaoMontar={acaoMontar} ocupado={ocupado} selecaoDe={selecaoDe} nomeCliente={nomeCliente} atualizar={atualizar} />
  return <section className={css.clienteCompartilhado} aria-label="Pedido compartilhado com o cliente">
    <div className={css.adicionarCompartilhado}>
      <h3>{tituloDaComanda(pedido, { temLinkComPedido: visiveis.some(c => c.pedido) })}<small>{numeroComanda ? 'Pedido ' + numeroComanda : 'Itens compartilhados'}</small></h3>
      {acaoCompartilhar}
    </div>
    {erro && <p role="alert">{erro}</p>}
    {acaoMontar}
    {!visiveis.length && !erro && !pedido?.pedidoId && <p>Envie o cardápio ao cliente ou adicione os itens.</p>}
    {visiveis.map(c => {
      const pendente = (!c.pedidoEncerrado || c.envio?.situacao !== 'alteracao_aguardando_confirmacao')
        && ['alteracao_aguardando_confirmacao', 'estorno_pendente', 'estorno_recusado'].includes(c.envio?.situacao)
      const selecao = selecaoDe(c)
      return c.pedido || c.pedidoEncerrado ? <details key={c.linkId} className={css.historicoCompartilhado} open={c.podeEditar || pendente}>
        <summary>{pendente ? 'Ajuste para conferir' : c.podeEditar ? 'Itens em edição' : 'Histórico do link'}</summary>
        {selecao}
      </details> : selecao
    })}
  </section>
}
