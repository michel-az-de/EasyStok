import { TrilhoDoConsole } from './TrilhoDoConsole'
import { pedirAjuda } from '../../aplicacao/pedirAjuda'
import { MODULOS, hashDoModulo, secoesDoMenu, telasDoMenu } from '../../dominio/modulos'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { IconeDoModulo } from './IconeDoModulo'
import css from './moldura.module.css'

export function MenuDosModulos({ moduloId, telaId, fonteApi, aoNavegar, semMenu = false }) {
  const { acoes } = useAcessoModulos()
  const modulo = MODULOS.find((item) => item.id === moduloId)
  // No modal (abaixo de 1180 px) as telas do módulo aberto vêm antes dos lugares da loja: é o que a pessoa procura.
  const lugares = <TrilhoDoConsole key="lugares" onde={{ moduloId, telaId }} fonteApi={fonteApi} rotuloNav="Módulos da loja" aoNavegar={aoNavegar}
    aoAbrirAjuda={pedirAjuda} emModal={Boolean(aoNavegar)} telasAcima={Boolean(aoNavegar) && !semMenu} />
  const telas = !semMenu && <nav key="telas" className={css.menu} aria-label={`Telas de ${modulo.nome}`}>
    {/* No modal o título da janela já diz de que módulo é o menu. */}
    {!aoNavegar && <p className={css.nomeMenu}><IconeDoModulo modulo={modulo} />{modulo.nome}</p>}
    {/* #3393: o subtítulo do grupo é texto, não link (as provas contam os links do menu contra `telasDoMenu`). */}
    {secoesDoMenu(telasDoMenu(modulo, { fonteApi, acoes })).map((secao) => [
      secao.rotulo && <p key={`grupo-${secao.rotulo}`} className={css.grupoMenu}>{secao.rotulo}</p>,
      ...secao.telas.map((item) => <a key={item.id} href={hashDoModulo(modulo.id, item.id)} onClick={aoNavegar} className={`${css.item} ${item.id === telaId ? css.itemAtivo : ''}`} aria-current={item.id === telaId ? 'page' : undefined}>
        <IconeDoModulo modulo={modulo} telaId={item.id} /><span>{item.rotulo}{fonteApi && item.indisponivelNaApi && <small className={css.preparacao}>Em preparação</small>}</span>
      </a>),
    ])}
  </nav>
  // #3004: o trilho é o mesmo do Início e do Balcão (`TrilhoDoConsole`); aqui só a rota atual.
  return aoNavegar ? [telas, lugares] : [lugares, telas]
}
