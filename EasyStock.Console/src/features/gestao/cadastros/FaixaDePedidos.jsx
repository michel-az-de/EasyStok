// #3294: a faixa de indicadores de Pedidos. Quatro perguntas da dona lado a lado: quanto vendi, quanto falta receber,
// o que pede ação agora e quem voltou a comprar. Os números vêm da API sobre os filtros da lista, sem a situação; os que
// são uma situação filtram a lista ao clicar (e clicar de novo tira o filtro). Falhar aqui não derruba a lista.
import { useState } from 'react'
import { Botao } from '../../../componentes/Botao'
import { Explicacao } from '../../../componentes/Explicacao'
import { Icone } from '../../../componentes/Icone'
import { moeda, plural } from '../../../dominio/formato'
import { useMidia } from '../../../hooks/useMidia'
import { clientesQueVoltaram, textoDoItem, variacaoDoVendido } from '../../../dominio/pedidosCadastro'
import css from './faixaDePedidos.module.css'

const ROTULO = 'Indicadores dos pedidos'
const FOLGADA = '(min-width: 1101px) and (min-height: 761px)'

// Abaixo de 1100 px e em tela baixa (#3490) a faixa começa recolhida numa linha (vendido, a receber, atrasados) para a lista
// aparecer sem rolar; com folga fica aberta. Quem abre ou fecha manda até a tela cruzar um desses limites.
export function FaixaDePedidos({ resumo, carregando, erro, recorte, periodo, situacao, aoFiltrar, aoTentar, listaFalhou, atrasadosLigado, aoVerAtrasados }) {
  const folgada = useMidia(FOLGADA, true)
  const [escolha, escolher] = useState({ folgada, aberta: folgada })
  const aberta = escolha.folgada === folgada ? escolha.aberta : folgada
  if (!resumo) {
    // #4124: com a lista também fora, o aviso dela basta e o botão dela recarrega os dois.
    if (erro && listaFalhou) return null
    return <section className={css.faixa} aria-label={ROTULO} aria-busy={carregando}>
      {erro ? <div className={css.falha} role="alert"><p>Os números dos pedidos não carregaram. A lista abaixo continua valendo.</p><Botao onClick={aoTentar}>Tentar de novo</Botao></div>
        : <p className={css.recorte}>Calculando os indicadores…</p>}
    </section>
  }
  const variacao = variacaoDoVendido(resumo, periodo)
  const voltaram = clientesQueVoltaram(resumo)
  const maisVendidos = Array.isArray(resumo.maisVendidos) ? resumo.maisVendidos : []
  const aReceber = resumo.aReceber ?? { valor: 0, pedidos: 0 }
  const cancelados = resumo.cancelados ?? { valor: 0, pedidos: 0 }
  const filtro = { situacao, aoFiltrar }
  // Recolhida, o recorte vai na própria linha do resumo em vez de gastar uma só dele.
  const doRecorte = <>{recorte} · <strong>{plural(resumo.pedidos, 'pedido', 'pedidos')}</strong></>
  return <section className={css.faixa} aria-label={ROTULO} aria-busy={carregando}>
    {aberta && <div className={css.recorte}><span>{doRecorte}</span>
      <Explicacao rotulo="Como estes números são contados" alinhamento="esquerda"><p>Vendido e valor médio contam só compras: sem cancelado, rascunho e aguardando pagamento.</p><p>A receber é o saldo das compras ainda não quitadas; o Financeiro conta pelo vencimento.</p><p>Estes números não mudam com o filtro de situação.</p></Explicacao></div>}
    <details className={css.detalhes} open={aberta} onToggle={(e) => { if (e.currentTarget.open !== aberta) escolher({ folgada, aberta: e.currentTarget.open }) }}>
    <summary className={css.resumoMovel}>
      {aberta ? <span>Indicadores</span> : <>
        <span><span className="sr">Indicadores: </span>{moeda(resumo.vendido)} vendido · {moeda(aReceber.valor)} a receber</span>
        {/* #4133: o botão filtra sem abrir o painel (o `preventDefault` segura o `summary`). */}
        {(resumo.atrasados > 0 || atrasadosLigado) && <button type="button" className={`${css.perigo} ${css.atalho}`} aria-pressed={atrasadosLigado}
          onClick={(e) => { e.preventDefault(); aoVerAtrasados(!atrasadosLigado) }}><span>{resumo.atrasados === 1 ? '1 atrasado' : `${resumo.atrasados} atrasados`}</span></button>}
        <span className={css.recorte}>{doRecorte}</span>
      </>}
      <span className={css.abrir}>{aberta ? 'Fechar' : 'Ver tudo'}<Icone nome={aberta ? 'chevron-up' : 'chevron-down'} tamanho={16} /></span>
    </summary>
    <div className={css.grupos}>
      <div className={css.grupo}>
        <h3>Vendido</h3>
        <strong className={css.numero}>{moeda(resumo.vendido)}</strong>
        <small>{resumo.vendas ? `${plural(resumo.vendas, 'venda', 'vendas')} · valor médio ${moeda(resumo.ticketMedio)}` : 'Nenhuma venda neste recorte'}</small>
        {variacao && <small className={css[variacao.tom]}>{variacao.texto}</small>}
      </div>
      <div className={css.grupo}>
        <h3>A receber</h3>
        <strong className={`${css.numero} ${aReceber.valor > 0 ? css.atencao : ''}`.trim()}>{moeda(aReceber.valor)}</strong>
        <small>{aReceber.pedidos ? plural(aReceber.pedidos, 'compra com saldo', 'compras com saldo') : 'Nenhuma compra com saldo'}</small>
        <Filtro {...filtro} valor="cancelado" quantidade={cancelados.pedidos}>
          {cancelados.pedidos === 1 ? 'cancelado' : 'cancelados'}
        </Filtro>
      </div>
      <div className={css.grupo}>
        <h3>Pede ação agora</h3>
        <ul className={css.acao}>
          <li><Filtro {...filtro} valor="aguardando_pagamento" quantidade={resumo.aguardandoPagamento} tom="atencao">aguardando pagamento</Filtro></li>
          <li><Filtro {...filtro} valor="aguardando_aprovacao_baba" quantidade={resumo.aguardandoAprovacao} tom="atencao">aguardando aprovação</Filtro></li>
          <li><Filtro ligado={atrasadosLigado} aoClicar={() => aoVerAtrasados(!atrasadosLigado)} dica="Mostrar os mais atrasados primeiro" quantidade={resumo.atrasados} tom="perigo">{resumo.atrasados === 1 ? 'atrasado' : 'atrasados'}</Filtro></li>
          <li className={resumo.emAndamento > 0 ? undefined : css.zero}><span className={css.n}>{resumo.emAndamento}</span> na cozinha ou na rua</li>
        </ul>
      </div>
      <div className={css.grupo}>
        <h3>Clientes e itens</h3>
        {voltaram ? <>
          <strong className={css.numero}>{voltaram.percentual}%</strong>
          <small>voltaram: {voltaram.voltaram} de {voltaram.voltaram + voltaram.primeira} compras · {voltaram.primeira} na 1ª compra</small>
        </> : <small>Nenhuma compra com cliente neste recorte</small>}
        {maisVendidos.length > 0 && <small className={css.itens}>Mais pedidos: {maisVendidos.map(textoDoItem).join(', ')}</small>}
      </div>
    </div>
    </details>
  </section>
}

// Número que é situação: filtra a lista. Zero não filtra (a lista viria vazia), salvo para tirar o filtro já ligado.
function Filtro({ valor, situacao, aoFiltrar, quantidade = 0, tom, children, ligado = situacao === valor, aoClicar = () => aoFiltrar(ligado ? '' : valor), dica = 'Mostrar só estes na lista' }) {
  const classes = [css.filtro, quantidade > 0 && tom ? css[tom] : '', quantidade > 0 ? '' : css.zero].filter(Boolean).join(' ')
  return <button type="button" className={classes} aria-pressed={ligado} disabled={!quantidade && !ligado}
    title={ligado ? 'Mostrar todas as situações' : dica} onClick={aoClicar}>
    <span className={css.n}>{quantidade}</span> {children}
  </button>
}
