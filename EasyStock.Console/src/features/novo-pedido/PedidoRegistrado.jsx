import { Botao } from '../../componentes/Botao'
import { ImprimirPedido } from '../../componentes/ImprimirPedido'
import { Modal } from '../../componentes/Modal'
import { Tooltip } from '../../componentes/Tooltip'
import { impressaoDoPedido } from '../../aplicacao/impressos'
import { TENTAR_DE_NOVO } from '../../aplicacao/novoPedidoAvisos'
import { janelaDoId } from '../../dominio/agendaDeEntrega'
import { dataIsoNoFuso, moeda } from '../../dominio/formato'
import { destinoNaCozinha } from '../../dominio/novoPedido'
import css from './pedidoRegistrado.module.css'

const UM_DIA = 86400000
// #3537 F12: com o lançamento no ar nenhuma saída esconde o resultado. O motivo aparece uma vez no topo e no bloco
// Pagamento; os botões só apontam para ele (`aria-describedby`), sem repetir o texto na tela.
const LANCANDO = 'Lançando o pagamento no caixa…'
const ID_DO_PAGAMENTO = 'situacao-do-pagamento'
const diaCurto = (iso) => iso.split('-').reverse().slice(0, 2).join('/')
const NA_COZINHA = {
  producao: 'Na produção', agenda: 'Na agenda, aguardando pagamento', a_confirmar: 'Falta confirmar o pagamento',
  aprovacao: 'Aguardando aprovação, ainda fora da cozinha',
}

// Pagamento "Pago agora": o estado vem da aplicação (`receberAgora`); sem resposta ainda, a tela diz que está lançando.
// #3537 F9: o valor é o lançado (saldo relido da API), nunca o total da tela; já pago na releitura, nada é lançado.
function textoDoPagamento(pagamento) {
  if (pagamento?.estado === 'pago') return pagamento.valor == null ? 'O pedido já consta como pago. Nada foi lançado agora.' : `Pagamento de ${moeda(pagamento.valor)} lançado no caixa.`
  if (pagamento?.estado === 'pendente') return `Pagamento pendente: ${pagamento.mensagem} O pedido segue criado.`
  if (pagamento?.estado === 'parado') return `Pagamento não lançado: ${pagamento.mensagem}`
  return LANCANDO
}

// #3537 F5: o aviso ao cliente tem três casos: o resumo com link (online, sai junto com o pedido), o recibo (pedido
// depois de gerar ou de pagar) e a repetição, que só aparece enquanto o recibo não saiu nem está em envio.
export function PedidoRegistrado({ registrado, pagamento, recibo, enviandoRecibo, focoDeVolta, aoFechar, aoAbrirConversa, aoReceber, aoEnviarRecibo, avisoDaComanda, aoSair, recebendo = false, casca: Casca = Modal }) {
  const { pedidoId, numero, cliente, itens, total, meio, janela, rotuloJanela, em, pagoAgora, avisoOnline, avisoRecibo } = registrado
  const hoje = dataIsoNoFuso(em)
  const amanha = dataIsoNoFuso(em + UM_DIA)
  const data = janelaDoId(janela)?.data ?? null
  const pago = pagamento?.estado === 'pago'
  // #3537 F6d: o destino segue o que a API faz na geração (`destinoNaCozinha`).
  const destino = destinoNaCozinha({
    pagoAgora, baixaPendente: pagoAgora && !pago, baixaParada: pagamento?.estado === 'parado',
    requerAprovacao: registrado.requerAprovacao, meio, janela, hoje, amanha,
  })
  const quando = !data ? '' : data === hoje ? 'hoje' : data === amanha ? 'amanhã' : diaCurto(data)
  const impressao = impressaoDoPedido(pedidoId, null, cliente)
  const codigo = numero ?? pedidoId.replace(/-/g, '').slice(0, 8).toUpperCase()
  const reciboEnviado = Boolean(recibo?.ok)
  const pedirRecibo = Boolean(avisoRecibo) && !reciboEnviado && (recibo ? recibo.podeTentar : true)
  const mostrarRecibo = !avisoOnline && pedirRecibo
  // #3537 F9: com o lançamento no ar não há o que repetir.
  const podeReceberDeNovo = Boolean(pagoAgora && pagamento && !pago && !['parado', 'lancando'].includes(pagamento.estado))
  // #3537 F8c: uma ação principal por estado. Primeiro receber, depois enviar o recibo, depois concluir.
  const principal = podeReceberDeNovo ? 'receber' : mostrarRecibo && !(pagoAgora && !pago) ? 'recibo' : 'concluir'
  const espera = { disabled: recebendo, 'aria-describedby': recebendo ? ID_DO_PAGAMENTO : undefined }
  const variante = (acao) => (principal === acao ? 'primario' : 'secundario')
  return (
    <Casca titulo="Pedido registrado" telaCheia focoDeVolta={focoDeVolta} aoFechar={aoFechar} aoSair={aoSair} segurarFechamento={recebendo} registrando={recebendo} motivoDaEspera={LANCANDO}
      rodape={<Botao variante={variante('concluir')} {...espera} onClick={aoFechar}>Concluir</Botao>}>
      <div className={css.sucesso}>
        <header className={css.topo}>
          <p className={css.rotulo}>Pedido</p>
          <p className={css.numero}>{codigo}</p>
          <p className={css.cliente}>{cliente}</p>
          <p className={css.total}>{moeda(total)}</p>
        </header>
        {avisoDaComanda && <p data-aviso-comanda role="status" className={css.pendente}>{avisoDaComanda}</p>}
        <section aria-label="Itens do pedido registrado" className={css.bloco}>
          <ul className={css.lista}>
            {itens.map((l) => (
              <li key={l.chave}><span>{l.qtd}x {l.nome}</span>{l.valor != null && <span className={css.valor}>{moeda(l.valor)}</span>}</li>
            ))}
          </ul>
        </section>
        <section aria-label="Destino na cozinha" className={destino === 'producao' ? css.producao : css.agenda}>
          <h3 className={css.subtitulo}>{NA_COZINHA[destino]}</h3>
          {destino === 'a_confirmar' && pagamento?.estado !== 'parado' && <p className={css.apoio}>Com o pagamento confirmado, o pedido entra na produção.</p>}
          {data && <p className={css.apoio}>Entrega {quando}{rotuloJanela ? ` · ${rotuloJanela}` : ''}</p>}
        </section>
        <section aria-label="Impressos" className={css.acoes}>
          <ImprimirPedido {...impressao} documentoInicial="pedido" rotulo="Ver recibo" />
          <Tooltip texto="Imprimir via da cozinha"><ImprimirPedido {...impressao} documentoInicial="cozinha" rotulo="Imprimir via" /></Tooltip>
        </section>
        {pagoAgora && (
          <section aria-label="Pagamento" className={css.pagamento}>
            <p className={css.rotulo}>Pagamento</p>
            <p id={ID_DO_PAGAMENTO} role="status" aria-live="polite" className={pago ? css.ok : css.pendente}>{textoDoPagamento(pagamento)}</p>
            {podeReceberDeNovo && <Botao variante={variante('receber')} onClick={aoReceber}>Tentar receber de novo</Botao>}
          </section>
        )}
        <section aria-label="Aviso ao cliente" className={css.bloco}>
          <p className={css.rotulo}>Aviso ao cliente</p>
          {avisoOnline && <p data-aviso-cliente role="status" aria-live="polite" className={css.status}>O resumo com o link de pagamento segue pela conversa junto com o pedido. Se não chegar, veja a conversa no Atendimento.</p>}
          {!avisoOnline && <p data-aviso-cliente role="status" aria-live="polite" className={recibo && !recibo.ok ? css.pendente : css.status}>{reciboEnviado ? recibo.texto : recibo ? recibo.texto : avisoRecibo ? 'O recibo ainda não foi enviado.' : registrado.motivoDoAviso ?? 'A cliente não será avisada.'}</p>}
          {mostrarRecibo && (
            <Botao variante={variante('recibo')} disabled={enviandoRecibo || (pagoAgora && !pago)} aria-disabled={pagoAgora && !pago ? true : undefined}
              motivo={enviandoRecibo ? 'Enviando o recibo' : 'Receba o pagamento antes de enviar o recibo'} onClick={aoEnviarRecibo}>
              {enviandoRecibo ? 'Enviando…' : recibo ? TENTAR_DE_NOVO : 'Enviar recibo pelo WhatsApp'}
            </Botao>
          )}
        </section>
        <p className={css.links}>
          {recebendo
            ? <Botao variante="texto" {...espera}>Ver na cozinha</Botao>
            : <a href={`#/cozinha/pedido/${pedidoId}`}>Ver na cozinha</a>}
          <Botao variante="texto" {...espera} onClick={aoAbrirConversa}>Abrir a conversa</Botao>
        </p>
      </div>
    </Casca>
  )
}
