// Moldura do módulo (#1447): barra fina com a volta ao hall, o nome do módulo e
// o menu próprio dele (as telas do catálogo). O módulo e a tela vêm da rota
// (ADR-0046 D1); nada aqui guarda estado. Não lê contexto do Atendimento porque
// também envolve a fila da Cozinha e o painel de Entregas, que montam fora dele.
//
// `operacao`: tela de trabalho (Cozinha, Entregas) ocupa a altura toda; tela de
// ajuste ganha título e coluna de leitura. Módulo sem tela mostra "Em breve".
import { useEffect, useRef, useState } from 'react'
import { Icone } from '../../componentes/Icone'
import { MarcaIcone } from '../../componentes/MarcaIcone'
import { BotaoIcone } from '../../componentes/BotaoIcone'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { pedirAjuda } from '../../aplicacao/pedirAjuda'
import { rotuloDoSair } from '../../componentes/contaDoMenu'
import { Vazio } from '../../componentes/Vazio'
import { Modal } from '../../componentes/Modal'
import { MenuDaConta } from '../../componentes/MenuDaConta'
import { RotuloCurto } from '../../componentes/RotuloCurto'
import { HASH_HALL } from '../../dominio/rota'
import { NOME_INICIO, TELA_OPERACAO, hashDoModulo, moduloPorId, telasDoMenu } from '../../dominio/modulos'
import { ehJanelaAvulsa, origemForaDoBalcao } from '../../dominio/janelaAvulsa'
import { MenuDosModulos } from './MenuDosModulos'
import css from './moldura.module.css'
import { LimiteDeErro } from '../../componentes/LimiteDeErro'
import { AjudaDoTopo, LugarDasAcoes } from '../../componentes/TopoDaTela'

const MODULO_DO_BALCAO = 'atendimento'
const HASH_BALCAO = hashDoModulo(MODULO_DO_BALCAO, 'balcao')

// A janela que abriu esta (o Balcão), se ainda estiver aberta.
function janelaDeOrigem() {
  try {
    const origem = window.opener
    return origem && !origem.closed ? origem : null
  } catch { return null }
}

// #1616: na janela avulsa a volta é para o Balcão que já está aberto, não um segundo Balcão
// aqui dentro. Se a origem saiu do Balcão, volta para ele; se fechou, esta janela assume.
function voltarAoBalcao(fonteApi) {
  const origem = janelaDeOrigem()
  if (!origem) { window.location.hash = HASH_BALCAO; return }
  try {
    if (origemForaDoBalcao(origem.location.hash, { fonteApi })) origem.location.hash = HASH_BALCAO
  } catch { /* origem em outro endereço: só vem para a frente */ }
  origem.focus()
  // Aba de tablet e navegador que não troca de janela deixam o foco aqui: fechar esta janela
  // devolve a pessoa ao Balcão.
  setTimeout(() => { if (document.hasFocus()) window.close() }, 250)
}

export function MolduraDoModulo({ moduloId, telaId, fonteApi, operacao = false, ajuda, children }) {
  const { permite, aoSair, sessaoPersistente, notificacoes, busca, acoes, conta } = useAcessoModulos()
  const modulo = moduloPorId(moduloId)
  const telas = telasDoMenu(modulo, { fonteApi, acoes })
  const tela = telas.find((t) => t.id === telaId) ?? null
  const abasRef = useRef(null)
  useEffect(() => {
    const faixa = abasRef.current
    if (!faixa) return
    const revelar = () => faixa.querySelector('[aria-current="page"]')?.scrollIntoView({ block: 'nearest', inline: 'center' })
    revelar()
    const observador = new ResizeObserver(revelar)
    observador.observe(faixa)
    return () => observador.disconnect()
  }, [moduloId, tela?.id])
  const telaSemAcesso = !tela && Boolean(telaId) && telasDoMenu(modulo, { fonteApi }).some((t) => t.id === telaId)
  // #1921: a rota direta para a tela que o perfil não abre cai na primeira tela viva do módulo.
  const primeiraViva = telaSemAcesso ? telas[0]?.id ?? null : null
  useEffect(() => {
    if (primeiraViva) window.location.replace(hashDoModulo(moduloId, primeiraViva))
  }, [primeiraViva, moduloId])
  const [menuAberto, setMenuAberto] = useState(false)
  const [lugarDasAcoes, setLugarDasAcoes] = useState(null)
  // #1870: módulo de trabalho (Entregas, Cozinha, Atendimento) tem poucas telas e abas próprias;
  // o menu lateral de 216 px deixava ~650 px vazios. As telas vão para a barra, ao lado do nome.
  const telasNaBarra = telas.length > 1 && telas.some((t) => t.tipo === TELA_OPERACAO)
  // #2258 (auditoria K2): módulo com uma tela só no menu filtrado não ganha menu lateral (era um item solto).
  const semMenu = telasNaBarra || telas.length <= 1
  const avulsa = ehJanelaAvulsa({ nome: window.name, origemAberta: janelaDeOrigem() !== null })
  // Na tela de trabalho o título é o do módulo: quem diz a tela são as abas da barra.
  const nomeNaBarra = operacao || telasNaBarra || !tela ? modulo.nome : tela.rotulo

  return (
    <LugarDasAcoes value={lugarDasAcoes}><AjudaDoTopo value={pedirAjuda}>
    <div className={css.moldura} data-conteudo-console>
      <aside className={css.lateral}>
        <MenuDosModulos moduloId={moduloId} telaId={telaId} fonteApi={fonteApi} semMenu={semMenu} />
      </aside>
      <div className={css.areaTrabalho}>
      <header className={css.barra}>
        <div className={css.contexto}>
          <BotaoIcone className={css.abrirMenu} icone="menu" tamanhoIcone={24} rotulo={`Menu de ${modulo.nome}`} aria-haspopup="dialog" aria-expanded={menuAberto} onClick={() => setMenuAberto(true)} />
          {avulsa ? (
            <button type="button" className={`${css.voltar} ${css.voltarBotao}`} onClick={() => voltarAoBalcao(fonteApi)}>
              <MarcaIcone nome="anterior" tamanho={20} /> <span>Voltar às conversas</span>
            </button>
          ) : (
            <>
              <a className={css.voltar} href={HASH_HALL} title={NOME_INICIO} aria-label={NOME_INICIO}><Icone nome="house" tamanho={20} /></a>
              {/* #1474: quem veio da barra lateral do Balcão volta para ele num toque. */}
              {modulo.id !== MODULO_DO_BALCAO && permite(MODULO_DO_BALCAO) && (
                <a className={css.voltar} href={HASH_BALCAO} title="Atendimento" aria-label="Atendimento"><MarcaIcone nome="mensagem" tamanho={20} /></a>
              )}
            </>
          )}
          <div className={css.nomes}>
            <h1 className={css.titulo}>{nomeNaBarra}{telasNaBarra && tela && <span className="sr">: {tela.rotulo}</span>}</h1>
            {tela?.apoio && !telasNaBarra && <span className={css.apoio}>{tela.apoio}</span>}
          </div>
          {telasNaBarra && (
            <nav className={css.telasNaBarra} aria-label={`Telas de ${modulo.nome}`} ref={abasRef}>
              {telas.map((item) => <a key={item.id} href={hashDoModulo(modulo.id, item.id)} className={`${css.telaNaBarra} ${item.id === telaId ? css.telaAtiva : ''}`} aria-current={item.id === telaId ? 'page' : undefined}><RotuloCurto curto={item.curto}>{item.rotulo}</RotuloCurto></a>)}
            </nav>
          )}
        </div>
        <div className={css.acoesDaTela} ref={setLugarDasAcoes} />
        <div className={css.acoes}>
          {busca}
          {ajuda}
          {notificacoes && <div className={css.avisos}>{notificacoes}</div>}
          {/* #2258 (auditoria A9, G4), #3004: Tema, Ajuda e Sair moram só atrás do avatar. Com o trilho à vista
              (a partir de 1101 px) o avatar é o do trilho e este não aparece. */}
          <div className={css.contaNaBarra}>
            <MenuDaConta nome={conta?.nome} detalhe={conta?.casa} aoSair={aoSair} lado="abaixo" aoAbrirAjuda={pedirAjuda}
              rotuloSair={rotuloDoSair(sessaoPersistente)}
              tituloSair={sessaoPersistente ? 'Este aparelho permanece conectado ao fechar o navegador. Saia ao trocar de pessoa.' : undefined} />
          </div>
        </div>
      </header>
      {operacao
        ? <main className={css.operacao} tabIndex={-1} data-inicio-tela id="conteudo-principal" aria-label={tela?.rotulo ?? modulo.nome}><LimiteDeErro parte={tela?.rotulo ?? modulo.nome}>{children}</LimiteDeErro></main>
        : (
          <main className={css.ajuste} tabIndex={-1} data-inicio-tela id="conteudo-principal" data-area-do-pedido aria-label={tela?.rotulo ?? modulo.nome}>
            <div className={css.folha}>
              {tela ? (
                <div className={css.conteudo} key={tela.id}><LimiteDeErro parte={tela.rotulo}>{children}</LimiteDeErro></div>
              ) : (
                <div className={css.conteudo}>
                  {/* #1921: a tela existe, mas a matriz do perfil não a libera (ex.: Janelas de entrega). */}
                  {telaSemAcesso ? (
                    <Vazio titulo="Seu perfil não abre esta tela" acao={<a className={css.link} href={HASH_HALL}>Voltar ao {NOME_INICIO}</a>}>
                      Para acessar esta área, peça à administração da loja para revisar seu perfil.
                    </Vazio>
                  ) : (
                    <Vazio titulo={`${modulo.nome}: em breve`} acao={<a className={css.link} href={HASH_HALL}>Voltar ao {NOME_INICIO}</a>}>
                      Esta área ainda não está disponível.
                    </Vazio>
                  )}
                </div>
              )}
            </div>
          </main>
        )}
      </div>
      {menuAberto && <Modal titulo={`Menu de ${modulo.nome}`} aoFechar={() => setMenuAberto(false)} largura="min(600px, calc(100vw - 24px))">
        <div className={css.menuModal}><MenuDosModulos moduloId={moduloId} telaId={telaId} fonteApi={fonteApi} semMenu={semMenu} aoNavegar={(evento) => { if (evento.target.closest('a')) setMenuAberto(false) }} /></div>
      </Modal>}
    </div>
    </AjudaDoTopo></LugarDasAcoes>
  )
}
