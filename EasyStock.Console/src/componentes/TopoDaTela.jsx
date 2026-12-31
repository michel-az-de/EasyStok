import { Children, cloneElement, createContext, useContext } from 'react'
import { createPortal } from 'react-dom'
import { useMidia } from '../hooks/useMidia'
import { Botao } from './Botao'
import { MenuDoTopo } from './MenuDeAcoes'
import css from './TopoDaTela.module.css'

// O topo de uma tela: título, uma frase de apoio e as ações dela (criar, atualizar, exportar).
// Dentro da moldura o título e o apoio já estão na barra (dominio/modulos.js) e as ações sobem para ela, à direita
// do título: a moldura publica o lugar e a tela escreve as ações onde o estado dela está; uma não conhece a outra.
// Fora da moldura (a mesma tela aberta numa janela) o topo aparece inteiro onde foi escrito.
// `undefined` é tela sem barra; `null` é a barra ainda montando.
const Lugar = createContext(undefined)
export const LugarDasAcoes = Lugar.Provider
// #4168: quem abre a Ajuda também vem da moldura; no celular ela entra no ⋮ da tela, o menu mais perto do dedo.
const Ajuda = createContext(null)
export const AjudaDoTopo = Ajuda.Provider

export function TopoDaTela({ titulo, apoio, children }) {
  const lugar = useContext(Lugar)
  const abrirAjuda = useContext(Ajuda)
  const celular = useMidia('(max-width: 640px)')
  if (lugar) return createPortal(naBarra(Children.toArray(children), celular, abrirAjuda), lugar)
  if (lugar === null) return null
  return (
    <header className={css.topo}>
      <div className={css.nomes}>
        {titulo && <h2>{titulo}</h2>}
        {apoio && <p>{apoio}</p>}
      </div>
      {children && <div className={css.acoes}>{children}</div>}
    </header>
  )
}

// No celular as ações cabem na linha do título: a principal (o botão cheio, ou o que a tela marca com `data-principal`)
// fica só com o ícone e as outras, quando são duas ou mais,
// entram num menu (sozinha, também fica só com o ícone). Ao girar o aparelho só a principal se mantém: as outras
// trocam de pai (a barra ou o menu) e remontam, então o que estava aberto nelas fecha.
const soIcone = (acao) => cloneElement(acao, { className: [acao.props.className, css.soIcone].filter(Boolean).join(' ') })
function naBarra(acoes, celular, abrirAjuda) {
  if (!celular) return acoes
  const principais = acoes.filter((acao) => acao.props?.variante === 'primario' || acao.props?.['data-principal'])
  const outras = acoes.filter((acao) => !principais.includes(acao))
  // A Ajuda só acompanha um menu que já existe: sozinha não cria um.
  const ajuda = abrirAjuda && <Botao key="ajuda" variante="texto" icone="ajuda" aria-haspopup="dialog" onClick={abrirAjuda}>Ajuda</Botao>
  return [
    ...(outras.length > 1 ? [<MenuDoTopo key="mais">{ajuda ? [...outras, ajuda] : outras}</MenuDoTopo>] : outras.map((acao) => (acao.props?.icone && acao.props.children ? soIcone(acao) : acao))),
    ...principais.map(soIcone),
  ]
}
