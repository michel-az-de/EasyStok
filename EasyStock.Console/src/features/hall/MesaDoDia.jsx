import { useEffect, useRef } from 'react'
import { Botao } from '../../componentes/Botao'
import { Esqueleto } from '../../componentes/Esqueleto'
import { MarcaIcone } from '../../componentes/MarcaIcone'
import { itensDoRadar } from '../../dominio/radarDoHall'
import css from './mesaDoDia.module.css'

// #3435: Mesa do dia, abaixo da grade do Início. Um painel só com duas colunas: o Radar da casa (o que ficou de dias
// e o botão Perguntar à casa, e o Início fica no teto de 20 controles; campo, sugestões e resposta só existem depois
export function MesaDoDia({ fontes, verPedidos = false, aoTentarDeNovo }) {
  if (!verPedidos) return null
  const radar = itensDoRadar({ parados: fontes?.parados })
  return (
    <section className={css.mesa} aria-label="Mesa do dia" data-colunas={1}>
      <RadarDaCasa radar={radar} aoTentarDeNovo={aoTentarDeNovo} />
    </section>
  )
}

// O foco saiu do controle: se ele ainda está na página e não é mais o ativo, a pessoa foi para outro lugar (Tab, clique
// numa área vazia) e a trava desarma. Se ele foi removido (o botão sumiu), ou continua ativo porque só a janela perdeu o
// foco (Alt+Tab), a trava fica armada para o efeito levar o foco adiante.
const desarmarSeFicou = (trava) => (evento) => {
  const controle = evento.currentTarget
  requestAnimationFrame(() => { if (controle.isConnected && !controle.contains(document.activeElement)) trava.current = false })
}

function Selo({ severidade, icone }) {
  return <span className={css.selo} data-severidade={severidade} aria-hidden="true"><MarcaIcone nome={icone} tamanho={20} /></span>
}

function RadarDaCasa({ radar, aoTentarDeNovo }) {
  // O botão some quando a leitura recomeça: o foco vai para o título da coluna, não cai no body.
  const titulo = useRef(null)
  // Quando a releitura sozinha (ciclo de 60 s ou volta à janela) tira o controle que tinha o foco (o Tentar de novo
  // ou, #3457, o link do aviso quando o radar fica calmo), o foco vai para o título. Só se estava nele: quem não
  // focou nada (ou lê com leitor de tela) não é puxado para o radar.
  const focoNoControle = useRef(false)
  const anterior = useRef(radar.estado)
  useEffect(() => {
    if (anterior.current !== radar.estado) {
      if (focoNoControle.current && document.activeElement === document.body) titulo.current?.focus({ preventScroll: true })
      focoNoControle.current = false
    }
    anterior.current = radar.estado
  }, [radar.estado])
  const armar = () => { focoNoControle.current = true }
  const desarmar = desarmarSeFicou(focoNoControle)
  return (
    <div className={css.coluna}>
      <h2 ref={titulo} tabIndex={-1} className={css.titulo}>O que merece atenção</h2>
      {radar.estado === 'carregando' && (
        <output className={css.linhaEsqueleto} aria-busy="true">
          <Esqueleto forma="circulo" largura="calc(var(--e-6) + var(--e-2))" altura="calc(var(--e-6) + var(--e-2))" />
          <span className={css.texto}><Esqueleto forma="linha" largura="26ch" /><Esqueleto forma="linha" largura="18ch" /></span>
          <span className="sr">Conferindo o que ficou de dias anteriores…</span>
        </output>
      )}
      {radar.itens.length > 0 && (
        <ul className={css.radar}>
          {radar.itens.map((item) => (
            <li key={item.id}>
              <a className={css.linha} href={item.href} onFocus={armar} onBlur={desarmar}>
                <Selo severidade={item.severidade} icone="atencao" />
                <span className={css.texto}>
                  <span className={css.frase}><strong className={css.numero}>{item.numero}</strong> {item.frase}</span>
                  <span className={css.apoio}>{item.apoio}</span>
                  <span className={css.acao}>{item.acao}<MarcaIcone nome="proximo" tamanho={16} /></span>
                </span>
              </a>
            </li>
          ))}
        </ul>
      )}
      {radar.estado === 'calmo' && <p className={css.aviso}><Selo severidade="ok" icone="confirmar" />Nada ficou de dias anteriores.</p>}
      {radar.estado === 'falhou' && (
        <div className={css.falha}>
          <p className={css.aviso}><Selo severidade="erro" icone="informacao" />O radar não carregou.</p>
          <Botao variante="texto" className={css.alvo} onFocus={armar} onBlur={desarmar}
            onClick={() => { titulo.current?.focus(); aoTentarDeNovo?.() }}>Tentar de novo</Botao>
        </div>
      )}
    </div>
  )
}
