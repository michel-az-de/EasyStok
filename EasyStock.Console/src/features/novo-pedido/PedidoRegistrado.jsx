import { Botao } from '../../componentes/Botao'
import { ImprimirPedido } from '../../componentes/ImprimirPedido'
import { Modal } from '../../componentes/Modal'
import { impressaoDoPedido } from '../../aplicacao/impressos'
import { janelaDoId } from '../../dominio/agendaDeEntrega'
import { dataIsoNoFuso, moeda } from '../../dominio/formato'
import { destinoNaCozinha } from '../../dominio/novoPedido'
import css from './pedidoRegistrado.module.css'

const UM_DIA = 86400000
const diaCurto = (iso) => iso.split('-').reverse().slice(0, 2).join('/')

// #3537 F4s: o Novo pedido fica aberto com o resultado. Recibo e canhoto são os impressos do Console. O aviso ao
// cliente não sai daqui (é a F5): o campo vazio só marca onde o status vai aparecer.
export function PedidoRegistrado({ registrado, focoDeVolta, aoFechar, aoAbrirConversa }) {
  const { pedidoId, numero, cliente, itens, total, meio, janela, rotuloJanela, em } = registrado
  const hoje = dataIsoNoFuso(em)
  const amanha = dataIsoNoFuso(em + UM_DIA)
  const data = janelaDoId(janela)?.data ?? null
  const destino = destinoNaCozinha({ meio, janela, hoje, amanha })
  const quando = !data ? '' : data === hoje ? 'hoje' : data === amanha ? 'amanhã' : diaCurto(data)
  const impressao = impressaoDoPedido(pedidoId, null, cliente)
  const codigo = numero ?? pedidoId.replace(/-/g, '').slice(0, 8).toUpperCase()
  return (
    <Modal titulo="Pedido registrado" telaCheia focoDeVolta={focoDeVolta} aoFechar={aoFechar}
      rodape={<Botao variante="primario" onClick={aoFechar}>Concluir</Botao>}>
      <div className={css.sucesso}>
        <header className={css.topo}>
          <p className={css.rotulo}>Pedido</p>
          <p className={css.numero}>{codigo}</p>
          <p className={css.cliente}>{cliente}</p>
          <p className={css.total}>{moeda(total)}</p>
        </header>
        <section aria-label="Itens do pedido registrado" className={css.bloco}>
          <ul className={css.lista}>
            {itens.map((l) => <li key={l.chave}>{l.qtd}x {l.nome}</li>)}
          </ul>
        </section>
        <section aria-label="Destino na cozinha" className={destino === 'producao' ? css.producao : css.agenda}>
          <h3 className={css.subtitulo}>{destino === 'producao' ? 'Na produção' : 'Na agenda, aguardando pagamento'}</h3>
          {data && <p className={css.apoio}>Entrega {quando}{rotuloJanela ? ` · ${rotuloJanela}` : ''}</p>}
        </section>
        <section aria-label="Impressos" className={css.acoes}>
          <ImprimirPedido {...impressao} documentoInicial="pedido" rotulo="Ver recibo" />
          <ImprimirPedido {...impressao} documentoInicial="cozinha" rotulo="Imprimir canhoto" />
        </section>
        <section aria-label="Aviso ao cliente" className={css.bloco}>
          <p className={css.rotulo}>Aviso ao cliente</p>
          <p data-aviso-cliente className={css.status} aria-live="polite" />
        </section>
        <p className={css.links}>
          <a href={`#/cozinha/pedido/${pedidoId}`}>Ver na cozinha</a>
          <Botao variante="texto" onClick={aoAbrirConversa}>Abrir a conversa</Botao>
        </p>
      </div>
    </Modal>
  )
}
