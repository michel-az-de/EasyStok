import { Children, cloneElement, createContext, useContext, useEffect, useId, useRef, useState } from 'react'
import { Botao } from './Botao'
import { BotaoIcone } from './BotaoIcone'
import { Icone } from './Icone'
import { Popover } from './Popover'
import { Tooltip } from './Tooltip'
import { useSaida } from '../hooks/useSaida'
import css from './MenuDeAcoes.module.css'

// #2185 (plano balcao-ux, princípio 3 e seção 3.2): o menu ⋮, um só. Eram 7 implementações, com 5
// rótulos e 3 ícones: "Mais ações" escrito, ⋯, ⋮ pequeno e grande. Fecha ao escolher, no Esc e ao
// clicar fora, e devolve o foco ao gatilho (tudo do Popover); no celular vira folha no pé da tela.
//
// `rotulo` é o nome acessível e a dica: "Mais opções" + o contexto ("da conversa", "do pedido").
// `itens`: { chave, rotulo, icone, aoEscolher, tom: 'perigo', desabilitado, motivo, detalhe, abreJanela,
// marcado }. `motivo` diz por que não dá; `detalhe`, o que o item aceita ou faz (o primeiro manda).
// Condição falsa (`cond && {...}`) fica de fora, e sem item nenhum o gatilho não existe:
// menu que não leva a lugar nenhum não aparece. `marcado` (booleano) faz do item uma chave de ligar.
// `grupos`/`aoEscolherGrupo` é a lista com título e detalhe do Popover, para o menu do topo, que no
// celular abre como folha inferior de largura cheia (#2232, M4).
// `texto` põe o nome visível no gatilho, como o "Ações" da Ficha (#2232, F1); `ocupado` anuncia a espera
// (aria-busy) enquanto um item ainda trabalha depois de o menu fechar.
export function MenuDeAcoes({
  rotulo = 'Mais opções', itens, grupos, aoEscolherGrupo, icone = 'ellipsis-vertical', tom = 'texto', alinhamento = 'direita', dica, refGatilho,
  texto, ocupado = false, ...resto
}) {
  const [aberto, setAberto] = useState(false)
  const { montado, saindo } = useSaida(aberto)
  const prefixo = useId()
  const menuDoTopo = useContext(NoMenuDoTopo)
  const lista = (itens ?? []).filter(Boolean)
  const vazio = !lista.length && !grupos?.length
  // Menu aberto que ficou sem itens fecha de verdade: sem isto, reabria sozinho quando os itens voltassem.
  useEffect(() => { if (vazio) setAberto(false) }, [vazio])
  if (vazio) return null
  const fechar = () => setAberto(false)
  // Dentro do menu do topo (celular) os itens viram linhas dele, sem um segundo ⋮.
  if (menuDoTopo) return lista.map((item) => (
    <Botao key={item.chave} variante="texto" icone={item.icone} disabled={item.desabilitado} motivo={item.motivo}
      onClick={() => { menuDoTopo.fechar(); item.aoEscolher() }}>{item.rotulo}</Botao>
  ))
  const gatilho = {
    'aria-haspopup': 'menu', 'aria-expanded': aberto, 'aria-busy': ocupado || undefined, onClick: () => setAberto((v) => !v), ...resto,
  }

  return (
    <span className={css.menu}>
      {texto
        ? (
          <Tooltip texto={dica}>
            <Botao ref={refGatilho} variante="secundario" icone={icone} aria-label={rotulo} {...gatilho}>{texto}</Botao>
          </Tooltip>
        )
        : <BotaoIcone ref={refGatilho} rotulo={rotulo} dica={dica} icone={icone} tom={tom} {...gatilho} />}
      {montado && (
        <Popover
          saindo={saindo} rotulo={rotulo} posicao="abaixo" alinhamento={alinhamento} largura={grupos ? undefined : LARGURA} portal aoFechar={fechar}
          folha={Boolean(grupos)} grupos={grupos} aoEscolher={grupos ? (item) => { fechar(); aoEscolherGrupo?.(item) } : undefined}
        >
          {grupos ? undefined : (
            <div className={css.lista}>
              {lista.map((item, n) => {
                const explicacao = item.motivo ?? item.detalhe
                const idMotivo = explicacao ? `${prefixo}-${item.chave}` : undefined
                const chave = typeof item.marcado === 'boolean'
                return (
                  <div key={item.chave}>
                    {item.secao && item.secao !== lista[n - 1]?.secao && <p role="presentation" className={css.secao}>{item.secao}</p>}
                    <button
                      type="button" role={chave ? 'menuitemcheckbox' : 'menuitem'} tabIndex={-1}
                      className={[css.item, item.tom === 'perigo' ? css.perigo : ''].filter(Boolean).join(' ')}
                      disabled={item.desabilitado} aria-checked={chave ? item.marcado : undefined}
                      aria-haspopup={item.abreJanela ? 'dialog' : undefined} aria-describedby={idMotivo}
                      onClick={() => { fechar(); item.aoEscolher() }}
                    >
                      {item.icone && <Icone nome={item.icone} tamanho={20} />}
                      <span className={css.rotulo}>{item.rotulo}</span>
                      {item.marcado && <Icone nome="check" tamanho={20} />}
                    </button>
                    {explicacao && <p id={idMotivo} className={css.motivo}>{explicacao}</p>}
                  </div>
                )
              })}
            </div>
          )}
        </Popover>
      )}
    </span>
  )
}

const LARGURA = 280

// Quem está dentro do menu do topo recebe `fechar` e `avisar`: ali a explicação abre no lugar e o menu da tela vira
// linhas, porque uma camada aberta sobre a outra fecharia a de baixo. `avisar` escreve sob o ⋮ a falha de uma ação
// cuja linha já sumiu com o menu.
export const NoMenuDoTopo = createContext(null)

// O ⋮ do topo da tela no celular: guarda os próprios botões da tela, um por linha, com o nome escrito ao lado do ícone.
export function MenuDoTopo({ children }) {
  const [aberto, abrir] = useState(false)
  const [falha, avisar] = useState(null)
  const [gerando, marcarGerando] = useState(false)
  const gatilho = useRef(null)
  // O foco volta ao gatilho antes da ação: a janela que ela abrir guarda dali para onde voltar.
  const fechar = () => { gatilho.current?.focus(); abrir(false) }
  const comoLinha = (acao) => acao.props.onClick
    ? cloneElement(acao, { onClick: (evento) => { fechar(); acao.props.onClick(evento) } }) : acao
  // O menu fecha no toque: a ação que segue trabalhando marca o ⋮. A que só existe com o menu aberto (Excel) avisa por `marcarGerando`.
  const ocupado = gerando || Children.toArray(children).some((acao) => acao.props?.ocupado)
  return (
    <span className={css.menu}>
      <BotaoIcone ref={gatilho} rotulo="Mais opções da tela" icone="ellipsis-vertical" aria-haspopup="dialog" aria-expanded={aberto} aria-busy={ocupado || undefined} onClick={() => { if (!aberto) avisar(null); abrir(!aberto) }} />
      {falha && <span className={css.falha} role="alert">{falha}<BotaoIcone rotulo="Fechar aviso" icone="x" onClick={() => { gatilho.current?.focus(); avisar(null) }} /></span>}
      {aberto && <Popover rotulo="Mais opções da tela" papel="dialog" portal posicao="abaixo" largura={LARGURA} aoFechar={() => abrir(false)}>
        <NoMenuDoTopo.Provider value={{ fechar, avisar, gerando, marcarGerando }}><div className={css.linhas}>{Children.map(children, comoLinha)}</div></NoMenuDoTopo.Provider>
      </Popover>}
    </span>
  )
}
