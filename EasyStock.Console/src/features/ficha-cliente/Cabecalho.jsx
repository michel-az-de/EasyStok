import { horaCurta } from '../../dominio/formato'
import { numeroCurto } from '../../dominio/pedido'
import { apresentacaoDoNome } from '../../dominio/nomeDoContato'
import css from './comanda.module.css'

// Cabeçalho da comanda, reusado pelo canhoto (mesmo desenho, seção 7): o
// título muda de contexto por fora (Modal "Via da cozinha NNNN"), aqui dentro é
// sempre "Comanda" + número.
//
// #1474: `numero` nulo é a comanda do modo API antes de o pedido existir (sem número
// inventado); `semJanela` avisa no cabeçalho que a janela de entrega ainda falta.
export function Cabecalho({ numero, nomeCliente, faixa, enviadaEm, semJanela = false }) {
  return (
    <header className={css.cabecalho}>
      <div className={css.linhaCabecalho}>
        <h2>Pedido</h2>
        <span className={css.numero}>{numero == null ? 'Rascunho' : `Nº ${numeroCurto(numero)}`}</span>
      </div>
      <p className={css.subCabecalho}>
        {/* #1474: só a janela escolhida; sem escolha, o aviso "Sem janela". */}
        {/* #2258 (T4): o mesmo nome do cartão e dos botões "Abrir". */}
        {apresentacaoDoNome(nomeCliente).rotulo}{faixa && ` · Janela ${faixa}`}
        {!faixa && semJanela && <span className={css.semJanela}> · Sem janela</span>}
        {enviadaEm != null && ` · Enviada ${horaCurta(enviadaEm)}`}
      </p>
    </header>
  )
}
