import { nomeDoMeio } from '../../dominio/cobranca'
import { horaCurta, moeda } from '../../dominio/formato'
import { extratoDoPedido } from '../../dominio/pagamento'
import css from './ficha.module.css'

const quando = (ms) => {
  const iso = new Date(ms).toISOString()
  return `${new Date(ms).toLocaleDateString('pt-BR', { day: '2-digit', month: '2-digit', timeZone: 'America/Sao_Paulo' })} ${horaCurta(iso)}`
}

// #1839: extrato do pedido no topo da modal Pagamento: itens, frete, cada pagamento e o saldo.
// J2 (#1990): pedido cancelado com recebimento diz quanto falta devolver (`aDevolver` do EasyStok).
export function ExtratoDoPedido({ pedido, aDevolver = 0 }) {
  const extrato = extratoDoPedido(pedido, { aDevolver })
  if (!extrato) return null
  return (
    <section className={css.extrato} aria-label="Extrato do pedido">
      <h3>Extrato</h3>
      <dl>
        <div><dt>Itens</dt><dd>{moeda(extrato.itens)}</dd></div>
        {extrato.frete > 0 && <div><dt>Frete</dt><dd>{moeda(extrato.frete)}</dd></div>}
        {extrato.desconto > 0 && <div><dt>Desconto primeiro pedido</dt><dd>- {moeda(extrato.desconto)}</dd></div>}
        <div className={css.extratoTotal}><dt>{extrato.cancelado ? 'Total original' : 'Total'}</dt><dd>{moeda(extrato.total)}</dd></div>
        {extrato.pagamentos.map((p) => (
          <div key={p.id}><dt>{p.em ? quando(p.em) : 'Pagamento'} · {nomeDoMeio(p.meio)}{p.autorNome && <> · {p.autorNome}</>}</dt><dd>− {moeda(p.valor)}</dd></div>
        ))}
        {extrato.ajuste !== 0 && <div><dt>Ajuste de saldo</dt><dd>{extrato.ajuste < 0 ? '+ ' : '− '}{moeda(Math.abs(extrato.ajuste))}</dd></div>}
        {extrato.cancelado && extrato.pago > 0 && <div><dt>Saldo em pagamentos e créditos</dt><dd>{moeda(extrato.pago)}</dd></div>}
        {extrato.aDevolver > 0
          ? <div className={css.extratoTotal}><dt>Cancelado · a devolver</dt><dd>{moeda(extrato.aDevolver)}</dd></div>
          : <div className={css.extratoTotal}><dt>{extrato.cancelado ? 'Cancelado · nada a cobrar' : extrato.saldo > 0 ? 'A receber' : 'Quitado'}</dt><dd>{moeda(extrato.saldo)}</dd></div>}
      </dl>
    </section>
  )
}
