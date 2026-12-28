// Trilho lateral do desktop (#3004): o mesmo no Início, no Atendimento e nos módulos. A lista e a ordem vêm
// de `dominio/trilhoDoConsole.js`; aqui só o desenho. #3419: só lugares, e todo item é link que navega (o atual
// também, marcado como a página atual). A conta (Tema, Ajuda e Sair) fecha o trilho, fora da rolagem, para ficar sempre à vista.
import { Icone } from '../../componentes/Icone'
import { Marca } from '../../componentes/Marca'
import { MenuDaConta } from '../../componentes/MenuDaConta'
import { BotaoIcone } from '../../componentes/BotaoIcone'
import { rotuloDoSair } from '../../componentes/contaDoMenu'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { NOME_INICIO } from '../../dominio/modulos'
import { itensDoTrilho } from '../../dominio/trilhoDoConsole'
import { IconeDoModulo } from './IconeDoModulo'
import css from './trilhoDoConsole.module.css'

// #3419: o lugar atual segue link, marcado como página atual, mas sai da ordem de Tab: quem está nele não precisa parar ali a
// caminho da fila (S1a da #3363, no máximo 25 paradas até o campo).
function ItemDeLink({ item, aoNavegar }) {
  return (
    <a href={item.href} onClick={aoNavegar} className={`${css.item} ${item.atual ? css.atual : ''}`} aria-current={item.atual ? 'page' : undefined}
      tabIndex={item.atual ? -1 : undefined} title={item.nome} aria-label={item.rotulo === item.nome ? undefined : item.nome}
      data-atalho={item.telaId ? '' : undefined}>
      <IconeDoModulo modulo={item.modulo} telaId={item.telaId} tamanho={24} /><span>{item.rotulo}</span>
    </a>
  )
}

export function TrilhoDoConsole({
  onde, fonteApi = false, rotuloNav = 'Navegação', aoNavegar, aoAbrirAjuda, atendente = null, emModal = false, telasAcima = false,
}) {
  const { permite, acoes, aoSair, sessaoPersistente, conta } = useAcessoModulos()
  // `telasAcima`: o menu do celular já acende a tela aberta na lista de cima; o atalho igual, embaixo, não acende de novo.
  const itens = itensDoTrilho({ permite, acoes, fonteApi, onde }).map((item) => (telasAcima && item.telaId ? { ...item, atual: false } : item))
  return (
    <nav className={`${css.trilho} ${emModal ? css.emModal : ''}`} aria-label={rotuloNav}>
      <div className={css.itens}>
        {itens.map((item) => {
          if (item.id === 'inicio') {
            return <a key={item.id} className={css.inicio} href={item.href} onClick={aoNavegar} aria-current={item.atual ? 'page' : undefined} aria-label={`Ir para o ${NOME_INICIO}`} title={NOME_INICIO}>
              {emModal ? <Icone nome="house" tamanho={24} /> : <Marca compacta />}<span>{NOME_INICIO}</span>
            </a>
          }
          return <ItemDeLink key={item.id} item={item} aoNavegar={aoNavegar} />
        })}
      </div>
      <div className={css.conta}>
        {/* #3386 (r6, H10): a Ajuda à vista no trilho, com o mesmo destino da Ajuda do tablet (aoAbrirAjuda). */}
        {aoAbrirAjuda && (
          <BotaoIcone rotulo="Ajuda" icone="ajuda" tamanhoIcone={24} className={css.ajuda} aria-haspopup="dialog" onClick={aoAbrirAjuda} />
        )}
        <MenuDaConta nome={atendente ?? conta?.nome} detalhe={conta?.casa} aoSair={aoSair} aoAbrirAjuda={aoAbrirAjuda}
          rotuloSair={rotuloDoSair(sessaoPersistente)}
          tituloSair={sessaoPersistente ? 'Este aparelho permanece conectado ao fechar o navegador. Saia ao trocar de pessoa.' : undefined} />
      </div>
    </nav>
  )
}
