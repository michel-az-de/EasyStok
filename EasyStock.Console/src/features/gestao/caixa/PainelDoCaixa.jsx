// #3574: o painel do Caixa do dia. Responde de relance o que a dona pergunta antes de abrir a lista: o dia está bom
// perto dos outros? quando o dinheiro entra? por onde entra? quanto saiu e para quê? Todos os números são conta do
// domínio (`painelDoCaixa.js`) sobre o mesmo dia da API e batem com a linha "Hoje" da tabela dos 7 dias.
// Clicar numa hora do ritmo ou numa forma de pagamento filtra a lista de lançamentos logo abaixo.
import { Icone } from '../../../componentes/Icone'
import { diaMes, horaCurta, moeda, plural } from '../../../dominio/formato'
import { SEM_FORMA, rotuloDaHora } from '../../../dominio/painelDoCaixa'
import css from './painelDoCaixa.module.css'

// A data do dia vem pura (AAAA-MM-DD): `diaMes` a lê como meia-noite UTC e mostraria o dia anterior no fuso da loja.
const diaDaData = (data) => `${data.slice(8, 10)}/${data.slice(5, 7)}`
const pct = (parte) => `${Math.round(parte * 100)}%`
const COR_DA_FORMA = { pix: 'pix', dinheiro: 'dinheiro', credito: 'credito', debito: 'debito', [SEM_FORMA]: 'semForma' }

// Quatro números lado a lado, separados por linha neutra de 1px (o desenho da faixa de Pedidos, #3294).
export function FaixaDoCaixa({ linha, comparacao, pagamentos, saida, depoisDoFechamento = 0 }) {
  const resultadoTom = linha.saldo < 0 ? css.perigo : linha.saldo > 0 ? css.bom : ''
  return (
    <section className={css.faixa} aria-label="Indicadores do dia">
      <div className={css.grupo}>
        <h3>Entrou</h3>
        <strong className={css.numero}>{moeda(linha.entrou)}</strong>
        <small className={comparacao.tom === 'ok' ? css.bom : comparacao.tom === 'perigo' ? css.perigo : undefined}>
          {comparacao.variacao != null && Math.abs(comparacao.variacao) >= 0.05 && (
            <Icone nome={comparacao.variacao > 0 ? 'arrow-up' : 'arrow-down'} tamanho={14} className={css.seta} />
          )}
          {comparacao.texto}
        </small>
        {depoisDoFechamento !== 0 && <small>{moeda(Math.abs(depoisDoFechamento))} {depoisDoFechamento > 0 ? 'entrou' : 'saiu'} depois de fechar</small>}
      </div>
      <div className={css.grupo}>
        <h3>Saiu</h3>
        <strong className={`${css.numero} ${linha.saiu > 0 ? css.perigo : css.zero}`}>{linha.saiu > 0 ? `− ${moeda(linha.saiu)}` : moeda(0)}</strong>
        <small>{saida ? `Maior: ${saida.categoria}, ${moeda(saida.valor)}` : 'Nenhuma despesa lançada'}</small>
        <small>Sem suprimento e sangria, que só trocam o dinheiro de lugar</small>
      </div>
      <div className={css.grupo}>
        <h3>Resultado do dia</h3>
        <strong className={`${css.numero} ${resultadoTom}`}>{moeda(linha.saldo)}</strong>
        <small>{linha.entrou > 0 ? `${pct(Math.max(0, linha.saldo) / linha.entrou)} do que entrou ficou` : 'Entrou menos saiu'}</small>
      </div>
      <div className={css.grupo}>
        <h3>Pagamentos</h3>
        <strong className={css.numero}>{pagamentos.quantos}</strong>
        <small>{pagamentos.quantos ? `Valor médio ${moeda(pagamentos.ticketMedio)}` : 'Nenhum pagamento ainda'}</small>
      </div>
    </section>
  )
}

// Barras por hora (o dia de hoje) com a marca tracejada da média dos dias anteriores na mesma hora.
// Cada barra é um botão: filtra a lista pela hora; clicar de novo tira o filtro.
export function RitmoDoDia({ ritmo, horaEscolhida, aoEscolherHora }) {
  if (ritmo.desde) {
    return (
      <section className={css.bloco} aria-label="Ritmo do dia">
        <h3 className={css.tituloBloco}>Ritmo do dia</h3>
        <p className={css.nota}>A sessão está aberta desde {diaMes(ritmo.desde)} e soma mais de um dia: o ritmo por hora volta no caixa de hoje.</p>
      </section>
    )
  }
  if (ritmo.horas.length === 0) {
    return (
      <section className={css.bloco} aria-label="Ritmo do dia">
        <h3 className={css.tituloBloco}>Ritmo do dia</h3>
        <p className={css.nota}>Nada entrou ainda. As barras aparecem com o primeiro pagamento.</p>
      </section>
    )
  }
  const escala = ritmo.maximo || 1
  const media = ritmo.diasDaMedia > 0
  return (
    <section className={css.bloco} aria-label="Ritmo do dia">
      <header className={css.cabecaBloco}>
        <h3 className={css.tituloBloco}>Ritmo do dia</h3>
        <p className={css.destaques}>
          {ritmo.pico && <span>Pico <strong>{rotuloDaHora(ritmo.pico.hora)}</strong>, {moeda(ritmo.pico.valor)}</span>}
          {ritmo.ultima && <span>Última entrada <strong>{horaCurta(ritmo.ultima.em)}</strong></span>}
        </p>
      </header>
      <fieldset className={css.ritmo} aria-label="Entradas por hora. Escolha uma hora para filtrar os lançamentos.">
        {ritmo.horas.map((h) => {
          const escolhida = horaEscolhida === h.hora
          const dica = `${rotuloDaHora(h.hora)}: ${moeda(h.valor)}${h.quantos ? `, ${plural(h.quantos, 'entrada', 'entradas')}` : ''}${h.media != null ? `. Média ${moeda(h.media)}` : ''}`
          return (
            <button
              key={h.hora}
              type="button"
              className={`${css.coluna} ${h.hora === ritmo.atual ? css.agora : ''} ${h.hora === ritmo.pico?.hora ? css.pico : ''}`}
              aria-pressed={escolhida}
              aria-label={dica}
              disabled={h.quantos === 0 && !escolhida}
              onClick={() => aoEscolherHora(escolhida ? null : h.hora)}
              style={{ '--valor': h.valor / escala, '--media': (h.media ?? 0) / escala }}
            >
              <span className={css.trilho} aria-hidden="true">
                {h.valor > 0 && <i className={css.barra} />}
                {h.media > 0 && <i className={css.marcaMedia} />}
              </span>
              <span className={css.dica} aria-hidden="true">{dica}</span>
              <span className={css.hora} aria-hidden="true">{h.hora === ritmo.atual ? 'agora' : rotuloDaHora(h.hora)}</span>
            </button>
          )
        })}
      </fieldset>
      <p className={css.legenda}>
        <span className={css.chaveBarra} aria-hidden="true" /> Hoje
        {media && <><span className={css.chaveMedia} aria-hidden="true" /> Média de {plural(ritmo.diasDaMedia, 'dia anterior', 'dias anteriores')} com movimento</>}
      </p>
    </section>
  )
}

// Uma barra empilhada com a parte de cada forma e a lista com valor e porcentagem. Cada forma filtra a lista.
export function ComoEntrou({ formas, meioEscolhido, aoEscolherMeio }) {
  return (
    <section className={css.bloco} aria-label="Como entrou">
      <h3 className={css.tituloBloco}>Como entrou</h3>
      {formas.length === 0 ? <p className={css.nota}>Sem entrada no dia.</p> : (
        <>
          <div className={css.empilhada} aria-hidden="true">
            {formas.map((f) => (
              <i key={f.meio} className={`${css.fatia} ${css[COR_DA_FORMA[f.meio] ?? 'outro']} ${meioEscolhido && meioEscolhido !== f.meio ? css.apagada : ''}`} style={{ flexGrow: f.parte }} />
            ))}
          </div>
          <ul className={css.formas}>
            {formas.map((f) => {
              const escolhida = meioEscolhido === f.meio
              return (
                <li key={f.meio}>
                  <button type="button" className={css.forma} aria-pressed={escolhida} onClick={() => aoEscolherMeio(escolhida ? null : f.meio)}>
                    <span className={`${css.pontoForma} ${css[COR_DA_FORMA[f.meio] ?? 'outro']}`} aria-hidden="true" />
                    <span className={css.nomeForma}>{f.rotulo}</span>
                    <span className={css.parteForma}>{pct(f.parte)}</span>
                    <strong className={css.valorForma}>{moeda(f.valor)}</strong>
                  </button>
                </li>
              )
            })}
          </ul>
          {formas.some((f) => f.meio === SEM_FORMA) && <p className={css.nota}>Sem forma de pagamento pode ter sido dinheiro: confira antes de fechar.</p>}
        </>
      )}
    </section>
  )
}

// Entrou e saiu dos 7 dias em barras pareadas, do mais antigo para hoje, com a média tracejada. A tabela abaixo
// traz os mesmos números (é ela que o leitor de tela lê; o gráfico é a leitura de relance).
export function GraficoDaSemana({ linhas, media }) {
  const dias = [...linhas].reverse()
  const escala = Math.max(1, ...dias.map((l) => Math.max(l.entrou, l.saiu)), media ?? 0)
  return (
    <figure className={css.semana} aria-hidden="true">
      <div className={css.semanaBarras} style={{ '--media': (media ?? 0) / escala }}>
        {media > 0 && <i className={css.linhaMedia}><span>média {moeda(media)}</span></i>}
        {dias.map((l, i) => (
          <div key={l.data} className={`${css.dia} ${i === dias.length - 1 ? css.hoje : ''}`}>
            <span className={css.valorDia}>{l.entrou > 0 ? moeda(l.entrou).replace(/,\d{2}$/, '') : ''}</span>
            <span className={css.par}>
              <i className={css.entrou} style={{ '--valor': l.entrou / escala }} />
              <i className={css.saiu} style={{ '--valor': l.saiu / escala }} />
            </span>
            <span className={css.rotuloDia}>{l.desde ? `desde ${diaMes(l.desde)}` : i === dias.length - 1 ? 'Hoje' : diaDaData(l.data)}</span>
          </div>
        ))}
      </div>
      <figcaption className={css.legenda}>
        <span className={css.chaveEntrou} /> Entrou <span className={css.chaveSaiu} /> Saiu
      </figcaption>
    </figure>
  )
}

const FILTROS = [['todos', 'Todos'], ['entradas', 'Entradas'], ['saidas', 'Saídas'], ['pedidos', 'Pedidos'], ['estornados', 'Estornados']]

// Abas de tipo com a contagem, e os filtros que vieram do gráfico (hora, forma) como pílulas que se tiram.
export function FiltroDosLancamentos({ contagem, filtro, rotuloDoMeio, aoMudar, mostrando }) {
  const tipo = filtro.tipo ?? 'todos'
  const extras = filtro.hora != null || filtro.meio
  return (
    <div className={css.filtros}>
      <fieldset className={css.tipos} aria-label="Tipo de lançamento">
        {FILTROS.map(([id, rotulo]) => (
          contagem[id] > 0 || id === 'todos' ? (
            <button key={id} type="button" className={css.tipo} aria-pressed={tipo === id} onClick={() => aoMudar({ ...filtro, tipo: id === 'todos' ? null : id })}>
              {rotulo} <span className={css.contagem}>{contagem[id]}</span>
            </button>
          ) : null
        ))}
      </fieldset>
      {extras && (
        <p className={css.ativos}>
          <span>{plural(mostrando, 'lançamento', 'lançamentos')}</span>
          {filtro.hora != null && (
            <button type="button" className={css.pilulaFiltro} onClick={() => aoMudar({ ...filtro, hora: null })} aria-label={`Tirar o filtro das ${rotuloDaHora(filtro.hora)}`}>
              {rotuloDaHora(filtro.hora)} <Icone nome="fechar" tamanho={14} />
            </button>
          )}
          {filtro.meio && (
            <button type="button" className={css.pilulaFiltro} onClick={() => aoMudar({ ...filtro, meio: null })} aria-label={`Tirar o filtro de ${rotuloDoMeio(filtro.meio)}`}>
              {rotuloDoMeio(filtro.meio)} <Icone nome="fechar" tamanho={14} />
            </button>
          )}
        </p>
      )}
    </div>
  )
}
