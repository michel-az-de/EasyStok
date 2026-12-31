import { CampoSelecao, CampoTexto } from '../../../componentes/Campo'
import { BarraDeFiltros } from '../../../componentes/BarraDeFiltros'
import { Chip } from '../../../componentes/Chip'
import { Icone } from '../../../componentes/Icone'
import { rotuloDoRendimento } from '../../../aplicacao/receitas'
import { decimalBr, moeda } from '../../../dominio/formato'
import tabela from './tabelaProducao.module.css'

// #3555: o resumo, os filtros e as células de decisão da lista de Receitas. As contas são do domínio.
const FILTROS = [
  { valor: 'todas', rotulo: 'Todas' },
  { valor: 'semReceita', rotulo: 'Sem receita' },
  { valor: 'incompleta', rotulo: 'Custo incompleto' },
  { valor: 'comCusto', rotulo: 'Com custo' },
]
const ORDENS = [
  { valor: 'cardapio', rotulo: 'Ordem do cardápio' },
  { valor: 'menorMargem', rotulo: 'Menor margem' },
  { valor: 'maiorPreco', rotulo: 'Maior preço' },
]
const porcentagem = (valor) => (valor == null ? '-' : `${valor.toLocaleString('pt-BR', { maximumFractionDigits: 1 })}%`)

export function ResumoDasReceitas({ resumo, aoAplicar }) {
  const faltaReceita = resumo.comReceita < resumo.total
  const itens = [
    { rotulo: 'Com receita', valor: `${resumo.comReceita} de ${resumo.total}`, dica: faltaReceita ? 'ver o que falta' : 'ver todas', vista: { filtro: faltaReceita ? 'semReceita' : 'todas' } },
    { rotulo: 'Custo fechado', valor: resumo.custoFechado, dica: 'ver com custo', vista: { filtro: 'comCusto' } },
    { rotulo: 'Incompletos', valor: resumo.incompletos, dica: 'ver pendentes', vista: { filtro: 'incompleta' } },
    resumo.margemMedia != null && { rotulo: 'Margem média', valor: porcentagem(resumo.margemMedia), dica: 'só insumos', vista: { filtro: 'comCusto' } },
    resumo.menorMargem && { rotulo: 'Menor margem', valor: porcentagem(resumo.menorMargem.pct), dica: resumo.menorMargem.nome, vista: { ordem: 'menorMargem' } },
  ].filter(Boolean)
  return (
    <section className={tabela.resumo} aria-label="Resumo das receitas">
      {itens.map((item) => (
        <button key={item.rotulo} type="button" title={item.dica} onClick={() => aoAplicar(item.vista)}>
          <span className={tabela.resumoRotulo}>{item.rotulo}</span>{' '}
          <span className={tabela.resumoValor}>{item.valor}</span>{' '}
          <span className={tabela.resumoDica}>{item.dica}</span>
        </button>
      ))}
    </section>
  )
}

export function FiltrosDasReceitas({ analises, vista, aoMudar, semContagem = false }) {
  const contagem = (filtro) => (filtro === 'todas' ? analises.length : analises.filter((a) => a.situacao === filtro).length)
  return (
    <div className={tabela.filtros}>
      <BarraDeFiltros className={tabela.campos}>
        <CampoTexto rotulo="Buscar prato" rotuloOculto type="search" data-lupa placeholder="Buscar prato" value={vista.busca} onChange={(e) => aoMudar({ busca: e.target.value })} />
        <CampoSelecao rotulo="Ordenar por" rotuloOculto opcoes={ORDENS} value={vista.ordem} onChange={(e) => aoMudar({ ordem: e.target.value })} />
      </BarraDeFiltros>
      <div className={tabela.escolhas} role="radiogroup" aria-label="Filtrar pratos">
        {FILTROS.map((f) => (
          <Chip key={f.valor} papel="escolha" ativo={vista.filtro === f.valor} onClick={() => aoMudar({ filtro: f.valor })}>
            {f.rotulo} {!semContagem && contagem(f.valor)}
          </Chip>
        ))}
      </div>
    </div>
  )
}

const rende = (r) => `${decimalBr(r.rendimento)} ${r.unidadeRendimento === 'Un' && Number(r.rendimento) === 1 ? 'porção' : rotuloDoRendimento(r.unidadeRendimento)}`

function Custo({ analise, motivo }) {
  if (!analise.temReceita) return <span className={`${tabela.situacao} ${tabela.tomNeutro}`}><Icone nome="nota" />Sem receita</span>
  if (analise.custoIncompleto) return <span className={`${tabela.situacao} ${tabela.tomAtencao}`} title="Há insumo sem custo"><Icone nome="alerta" />Custo incompleto</span>
  if (analise.custo == null) return <><span className={tabela.valor}>-</span>{motivo && <span className={tabela.apoio}>{motivo}</span>}</>
  return <><span className={tabela.valor}>{moeda(analise.custo)}</span><span className={tabela.apoio}>{!analise.peloPeso ? 'por porção' : analise.grandeza === 'volume' ? 'pelo volume' : 'pelo peso'}</span></>
}

export function CelulasDaAnalise({ analise, cardapioPendente }) {
  const { receita: r, temReceita, preco, precoPorBase, variosTamanhos, custo, margem, margemPct } = analise
  const motivo = cardapioPendente ? null : analise.motivo
  const semMargem = custo == null
  return (
    <>
      {/* No telefone o `data-rotulo` põe "Rendimento" antes do valor, na linha dos insumos. */}
      <td className={tabela.prato} data-rotulo={temReceita ? 'Rendimento' : undefined}>
        <span className={tabela.nome}>{r.nome}</span>
        {temReceita && <>
          <span className={`${tabela.apoio} ${tabela.detalhe}`}>{`${r.linhas} ${r.linhas === 1 ? 'insumo' : 'insumos'}`}</span>
          <span className={`${tabela.apoio} ${tabela.detalhe} ${tabela.rende}`}>{rende(r)}</span>
        </>}
      </td>
      <td className={`${tabela.numero} ${tabela.metrica} ${tabela.venda}`} data-rotulo={temReceita ? 'Venda' : undefined}>
        <span>
          <span className={tabela.valor}>{preco == null ? '-' : moeda(preco)}</span>
          {precoPorBase && <span className={tabela.porBase}>{`${moeda(precoPorBase.valor)}/${precoPorBase.unidade}`}</span>}
          {preco != null && variosTamanhos && <span className={tabela.porBase}>menor preço</span>}
        </span>
      </td>
      <td className={`${tabela.numero} ${tabela.metrica} ${tabela.custo}`} data-rotulo={temReceita && !analise.custoIncompleto ? 'Custo' : undefined}>
        <span>
          <Custo analise={analise} motivo={motivo} />
          {r.baixaAutomatica && <span className={tabela.apoio}>Baixa insumos ao produzir</span>}
        </span>
      </td>
      <td className={`${tabela.numero} ${tabela.metrica} ${semMargem ? tabela.semValor : ''}`} data-rotulo="Margem">
        <span>
          {margem == null ? <span className="sr">Sem margem</span> : <span className={`${tabela.valor} ${margem < 0 ? tabela.tomPerigo : ''}`}>{moeda(margem)}</span>}
          {margem != null && <span className={tabela.apoio}>{porcentagem(margemPct)}</span>}
          {margem == null && !semMargem && motivo && <span className={tabela.apoio}>{motivo}</span>}
        </span>
      </td>
    </>
  )
}
