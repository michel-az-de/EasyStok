import { useEffect, useRef, useState } from 'react'
import { AvatarAssistente } from '../../componentes/AvatarAssistente'
import { Botao } from '../../componentes/Botao'
import { CampoTexto } from '../../componentes/Campo'
import { Esqueleto } from '../../componentes/Esqueleto'
import { MarcaIcone } from '../../componentes/MarcaIcone'
import { useAssistenteDaCasa } from '../../aplicacao/assistenteDaCasa'
import { indicadoresDoHall } from '../../dominio/pulsoDoHall'
import { itensDoRadar, LIMITE_PEDIDO_DA_CASA, retratoDoDia, SUGESTOES_DA_CASA } from '../../dominio/radarDoHall'
import css from './mesaDoDia.module.css'

// #3435: Mesa do dia, abaixo da grade do Início. Um painel só com duas colunas: o Radar da casa (o que ficou de dias
// anteriores) e o Assistente da casa. Na primeira vista soma o link do radar (#3457, a lista de Pedidos já filtrada)
// e o botão Perguntar à casa, e o Início fica no teto de 20 controles; campo, sugestões e resposta só existem depois
// de aberto. Sem sinal nem assistente, some.
export function MesaDoDia({ fontes, idsDoPulso = [], verPedidos = false, assistente = false, movimentos = true, aoTentarDeNovo }) {
  if (!verPedidos && !assistente) return null
  const radar = verPedidos ? itensDoRadar({ parados: fontes?.parados }) : null
  // O retrato é montado no clique, com os números que estão na tela naquele instante.
  const retrato = () => retratoDoDia(indicadoresDoHall(fontes ?? {}, idsDoPulso), radar, Date.now())
  return (
    <section className={css.mesa} aria-label="Mesa do dia" data-colunas={radar && assistente ? 2 : 1}>
      {radar && <RadarDaCasa radar={radar} aoTentarDeNovo={aoTentarDeNovo} />}
      {assistente && <AssistenteDaCasa retrato={retrato} movimentos={movimentos} />}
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

function AssistenteDaCasa({ retrato, movimentos }) {
  const [aberto, setAberto] = useState(false)
  const [texto, setTexto] = useState('')
  const [copia, setCopia] = useState('')
  const campo = useRef(null)
  // Botão que some ou fica desabilitado no clique leva o foco junto: ele vai para o campo ou para a resposta.
  const resposta = useRef(null)
  const casa = useAssistenteDaCasa()
  const pensando = casa.fase === 'pensando'
  useEffect(() => { if (aberto) campo.current?.focus() }, [aberto])
  // A resposta, o erro ou o teto de 15 s chegam sozinhos e tiram o Cancelar: se o foco estava nele, vai para a resposta.
  const focoNaEspera = useRef(false)
  useEffect(() => {
    if ((casa.fase === 'pronto' || casa.fase === 'erro') && focoNaEspera.current && document.activeElement === document.body) resposta.current?.focus({ preventScroll: true })
    if (casa.fase !== 'pensando') focoNaEspera.current = false
  }, [casa.fase])

  const enviar = (rotulo, pedido) => { setCopia(''); casa.perguntar(rotulo, pedido, retrato()) }
  const aoEnviar = (evento) => {
    evento.preventDefault()
    if (pensando) return
    // #2792: acima do limite o campo já mostra a frase; o envio espera, nada é cortado em silêncio.
    if (!texto.trim() || texto.length > LIMITE_PEDIDO_DA_CASA) { campo.current?.focus(); return }
    enviar(texto.trim(), texto)
    setTexto('')
    campo.current?.focus()
  }
  const copiar = async () => {
    try { await navigator.clipboard.writeText(casa.resposta); setCopia('Resposta copiada.') } catch { setCopia('Não deu para copiar. Selecione o texto e copie.') }
  }
  const novaPergunta = () => { casa.limpar(); setCopia(''); campo.current?.focus() }

  return (
    <div className={css.coluna}>
      <div className={css.cabecaAssistente}>
        <AvatarAssistente tamanho={40} decorativo />
        <div className={css.texto}>
          <h2 className={css.titulo}>Assistente da casa</h2>
          <p className={css.apoio}>Lê os números desta tela e sugere o próximo passo.</p>
        </div>
      </div>
      {!aberto ? (
        <Botao variante="secundario" className={[css.alvo, css.abrir].join(' ')} onClick={() => setAberto(true)}>Perguntar à casa</Botao>
      ) : (
        <>
          <form className={css.pergunta} onSubmit={aoEnviar}>
            <CampoTexto ref={campo} rotulo="Peça algo à casa" value={texto} limite={LIMITE_PEDIDO_DA_CASA}
              placeholder="Ex.: o que está mais atrasado?" autoComplete="off" enterKeyHint="send" className={css.alvo}
              onChange={(evento) => setTexto(evento.target.value)} />
            <Botao tipo="submit" variante="primario" className={css.alvo} disabled={pensando}>Perguntar</Botao>
          </form>
          <div className={css.sugestoes}>
            {SUGESTOES_DA_CASA.map((sugestao) => (
              <Botao key={sugestao.id} variante="secundario" className={[css.alvo, css.sugestao].join(' ')} disabled={pensando}
                onClick={() => { resposta.current?.focus(); enviar(sugestao.rotulo, sugestao.pedido) }}>{sugestao.rotulo}</Botao>
            ))}
          </div>
          <div ref={resposta} tabIndex={-1} className={css.resposta} aria-live="polite">
            {casa.fase === 'ocioso' && <p className={css.dica}>Escreva um pedido ou toque numa sugestão.</p>}
            {pensando && (
              <div className={css.pensando} aria-busy="true" onFocus={() => { focoNaEspera.current = true }}
                onBlur={desarmarSeFicou(focoNaEspera)}>
                <Esqueleto forma="linha" largura="92%" />
                <Esqueleto forma="linha" largura="64%" />
                <div className={css.acoes}>
                  <p className={css.dica}>Pensando…</p>
                  <Botao variante="texto" className={css.alvo} onClick={() => { casa.cancelar(); campo.current?.focus() }}>Cancelar</Botao>
                </div>
              </div>
            )}
            {casa.fase === 'pronto' && (
              <div className={[css.pronto, movimentos ? css.revelar : ''].filter(Boolean).join(' ')}>
                <p className={css.pedido}>Você pediu: {casa.rotulo}</p>
                <p className={css.textoResposta}>{casa.resposta}</p>
                <div className={css.acoes}>
                  <Botao variante="texto" className={css.alvo} onClick={copiar}>Copiar</Botao>
                  <Botao variante="texto" className={css.alvo} onClick={novaPergunta}>Nova pergunta</Botao>
                  <output className={css.dica}>{copia}</output>
                </div>
              </div>
            )}
            {casa.fase === 'erro' && (
              <div className={css.falha}>
                <p className={css.aviso}><Selo severidade="erro" icone="informacao" />{casa.erro}</p>
                <Botao variante="texto" className={css.alvo} onClick={() => { resposta.current?.focus(); casa.tentarDeNovo(retrato()) }}>Tentar de novo</Botao>
              </div>
            )}
          </div>
        </>
      )}
      <p className={css.rodape}>Usa os números desta tela. Nada é enviado a clientes. A assistente sugere; quem faz é você.</p>
    </div>
  )
}
