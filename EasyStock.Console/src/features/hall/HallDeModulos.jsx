import { useEffect, useRef, useState } from 'react'
import { DndContext, DragOverlay } from '@dnd-kit/core'
import { rectSortingStrategy, SortableContext, useSortable } from '@dnd-kit/sortable'
import { CSS } from '@dnd-kit/utilities'
import { MarcaIcone } from '../../componentes/MarcaIcone'
import { Marca } from '../../componentes/Marca'
import { CampoTexto } from '../../componentes/Campo'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { chaveDasPreferenciasHall, gravarPreferenciasHall, lerPreferenciasHall } from '../../aplicacao/preferenciasHall'
import { Botao } from '../../componentes/Botao'
import { MenuDaConta } from '../../componentes/MenuDaConta'
import { rotuloDoSair } from '../../componentes/contaDoMenu'
import { pedirAjuda } from '../../aplicacao/pedirAjuda'
import { TrilhoDoConsole } from './TrilhoDoConsole'
import { MenuDoTrilho } from './MenuDoTrilho'
import { Vazio } from '../../componentes/Vazio'
import { NOME_INICIO, atalhosDiretos, buscarDestinosDoConsole, filtrarModulos, modulosDoHall, tituloDoHall } from '../../dominio/modulos'
import {
  alternarFavoritoDoHall, favoritosDoHall, moverModuloDoHall, moverPainelDoHall,
  ordenarModulosDoHall, ordenarPaineisDoHall, FOCOS_DO_HALL,
} from '../../dominio/preferenciasHall'
import {
  colunasDaGrade, comOrdemPorUso, estadoDoCartao, favoritosPrimeiroPorUso, MODULOS_NO_RODAPE, restaurarOrdemPorUso,
} from '../../dominio/estadoDoHall'
import { usePulsoDoHall } from '../../aplicacao/usePulsoDoHall'
import { IconeDoModulo } from './IconeDoModulo'
import { alcaDoLink, transicaoDoArrasto, useCliqueAposArrasto, useSensoresDoHall } from './arrastoDoHall'
import { colisoesDoHall } from './colisoesDoHall'
import { FaixaDeAtalhos } from './FaixaDeAtalhos'
import { PulsoDoHall } from './PulsoDoHall'
import { ResumoDoDia } from './ResumoDoDia'
import { PersonalizarHall } from './PersonalizarHall'
import { MesaDoDia } from './MesaDoDia'
import { RostosDaFila } from './RostosDaFila'
import { resumoDoAtalho } from '../../dominio/pulsoDoHall'
import { rostosDeQuemEspera } from '../../dominio/rostosDoHall'
import css from './hall.module.css'

// #3459: o número da linha sai maior; o texto lido continua o mesmo ("6 conversas precisam de você").
function LinhaComNumero({ linha }) {
  if (!linha.numero || !linha.texto.startsWith(linha.numero)) return linha.texto
  return <><strong className={css.numero}>{linha.numero}</strong>{linha.texto.slice(linha.numero.length)}</>
}

// #4069: um nome só para a fila do Atendimento.
const linhaDoCartao = (id, linha) => (id !== 'atendimento' ? linha
  : { ...linha, texto: linha.numero ? `${linha.numero} aguardando atendimento` : 'Ninguém esperando agora' })

function CartaoModulo({ modulo, favorito, organizar, arrastavel, movimentos, indice, total, pendencia, rostos, aoFavoritar, aoMover }) {
  const { attributes, listeners, setNodeRef, setActivatorNodeRef, transform, transition, isDragging } = useSortable({
    id: modulo.id, disabled: !arrastavel,
    transition: movimentos ? transicaoDoArrasto() : null,
  })
  // #1839 D: fora do modo Organizar o próprio link é a alça; dentro dele, o botão Mover.
  const alcaNoLink = arrastavel && !organizar ? { ref: setActivatorNodeRef, ...alcaDoLink(attributes, listeners) } : { draggable: false }
  const mover = (direcao, evento) => {
    aoMover(modulo.id, direcao)
    // O botão pode ficar desabilitado depois de chegar à ponta da grade.
    evento.currentTarget.closest('li')?.querySelector('[data-alca-modulo]')?.focus()
  }
  return (
    <li ref={setNodeRef} data-modulo={modulo.id}
      className={[css.cartao, !modulo.disponivel && css.emBreve, isDragging && css.arrastando, organizar && css.organizando].filter(Boolean).join(' ')}
      style={{ transform: CSS.Transform.toString(transform), transition: arrastavel ? transition : undefined }}>
      <span className={css.iconeCartao} aria-hidden="true"><IconeDoModulo modulo={modulo} tamanho={24} /></span>
      {organizar && <div className={css.cabecaCartao}>
        <div className={css.controlesCartao}>
          {organizar && modulo.disponivel && <button type="button" className={css.favoritar} aria-pressed={favorito}
            aria-label={`${favorito ? 'Remover' : 'Adicionar'} ${modulo.nome} ${favorito ? 'dos' : 'aos'} favoritos`}
            onClick={() => aoFavoritar(modulo.id)}>
            <MarcaIcone nome={favorito ? 'confirmar' : 'adicionar'} tamanho={16} />
            <span>{favorito ? 'Favorito' : 'Favoritar'}</span>
          </button>}
        </div>
      </div>}
      {modulo.disponivel ? <>
        {/* #2258 (C1/P1): com pendência a ser resolvida o cartão leva ao ponto exato; sem ela, ao módulo. */}
        <a className={css.abrir} href={pendencia?.href ?? modulo.href} {...alcaNoLink}>
          <span className={css.nome}>{modulo.nome}</span>
        </a>
        {/* #2232 (H7): o cartão inteiro é o link, então não leva seta. (H8): todo cartão tem linha de estado. */}
        {pendencia ? <span className={css.pendencia} data-atencao={pendencia.atencao || undefined}><LinhaComNumero linha={linhaDoCartao(modulo.id, pendencia)} /></span>
          : <span className={css.pendencia}>{modulo.resumo}</span>}
        {rostos && !organizar && <RostosDaFila rostos={rostos} />}
        {/* #1810: as telas de cada área ficam na busca e no menu do módulo; o cartão só leva à área. */}
      </> : <>
        <span className={css.nome}>{modulo.nome}</span>
        <span className={css.resumo}>{modulo.resumo}</span>
        <span className={css.selo}><MarcaIcone nome="bloqueado" tamanho={20} /> Em breve</span>
      </>}
      {organizar && <div className={css.movimento}>
        <button ref={setActivatorNodeRef} type="button" data-alca-modulo={modulo.id}
          className={css.alca} {...attributes} {...listeners} aria-label={`Mover ${modulo.nome}`}>
          <MarcaIcone nome="ordenar" tamanho={20} /> Mover
        </button>
        <span className={css.posicao}>{indice + 1} de {total}</span>
        <button type="button" className={css.mover} aria-label={`Subir ${modulo.nome}`}
          disabled={indice === 0} onClick={(evento) => mover(-1, evento)}><MarcaIcone nome="acima" tamanho={20} /></button>
        <button type="button" className={css.mover} aria-label={`Descer ${modulo.nome}`}
          disabled={indice === total - 1} onClick={(evento) => mover(1, evento)}><MarcaIcone nome="abaixo" tamanho={20} /></button>
      </div>}
    </li>
  )
}

// #2870: atalho para uma tela (Clientes, Pedidos), com o mesmo desenho do cartão de área e a linha do que ela tem.
function CartaoAtalho({ atalho, resumo }) {
  return (
    <li data-atalho={atalho.id} className={css.cartao}>
      <span className={css.iconeCartao} aria-hidden="true"><IconeDoModulo modulo={atalho.modulo} telaId={atalho.telaId} tamanho={24} /></span>
      <a className={css.abrir} href={atalho.href} draggable={false}><span className={css.nome}>{atalho.nome}</span></a>
      {/* #3459: com a leitura, o número da tela de destino; sem ela (demonstração, falha, 403), o resumo de sempre. */}
      <span className={css.pendencia}>{resumo ? <LinhaComNumero linha={resumo} /> : atalho.resumo}</span>
      {resumo?.apoio && <span className={css.apoioAtalho}>{resumo.apoio}</span>}
    </li>
  )
}

export function HallDeModulos(props) {
  const chavePreferencia = chaveDasPreferenciasHall(props.sessao)
  return <HallPersonalizado key={chavePreferencia ?? 'visita'} {...props} chavePreferencia={chavePreferencia} />
}

function HallPersonalizado({ fonteApi = false, sessao = null, agora, ajuda, painel = null, painelFinal = null, chavePreferencia }) {
  const { permite, aoSair, notificacoes, busca: buscaDaCasa, conta, acoes } = useAcessoModulos()
  const [busca, setBusca] = useState('')
  const [organizar, setOrganizar] = useState(false)
  const [preferenciaSalva, setPreferencia] = useState(() => lerPreferenciasHall(chavePreferencia))
  // #2232 (H10): quem nunca mexeu na ordem vê as áreas na ordem de uso, não na do catálogo.
  const preferencia = comOrdemPorUso(preferenciaSalva)
  const [anterior, setAnterior] = useState(null)
  const [mensagem, setMensagem] = useState('')
  const [arrastando, setArrastando] = useState(null)
  const [personalizando, setPersonalizando] = useState(false)
  const buscaRef = useRef(null)
  const organizarRef = useRef(null)
  const ajustarRef = useRef(null)
  // #1810: entrar e sair da organização troca os botões de lugar; o foco segue para o novo.
  const focoAposOrganizar = useRef(null)
  useEffect(() => {
    const alvo = focoAposOrganizar.current
    focoAposOrganizar.current = null
    if (alvo === 'ajustar') ajustarRef.current?.focus()
    else if (alvo === 'organizar') document.querySelector('[data-alca-modulo]')?.focus()
  }, [organizar])
  const modulosPermitidos = modulosDoHall({ fonteApi, acoes }).filter((modulo) => permite(modulo.id))
  const todos = ordenarModulosDoHall(modulosPermitidos, preferencia)
  // #2232 (H10): Configurações não é área de trabalho do dia; vira link de rodapé e deixa a grade sem órfão.
  // Se for a única área do perfil, fica na grade. A busca continua achando as telas dela.
  const noRodape = todos.filter((modulo) => MODULOS_NO_RODAPE.includes(modulo.id) && modulo.disponivel)
  const daGrade = noRodape.length < todos.length ? todos.filter((modulo) => !noRodape.includes(modulo)) : todos
  const linksDoRodape = daGrade === todos ? [] : noRodape
  // Favorito e posição anunciada contam só o que está na grade: o link do rodapé não tem botão de favoritar.
  const permitidosDaGrade = modulosPermitidos.filter((modulo) => !linksDoRodape.some((link) => link.id === modulo.id))
  const modulos = filtrarModulos(daGrade, busca)
  const moduloArrastando = modulos.find((modulo) => modulo.id === arrastando)
  // #2870: Clientes e Pedidos entram na grade como cartões fixos, depois das áreas. Não arrastam nem viram favorito.
  const atalhos = organizar ? [] : atalhosDiretos({ fonteApi, acoes, permite })
  const favoritos = favoritosDoHall(permitidosDaGrade, preferencia)
  const buscando = Boolean(busca.trim())
  const destinos = buscarDestinosDoConsole(todos, busca)
  // #3637: Enter abre o primeiro resultado, menos o Enter que só fecha a composição de um acento.
  const abrirPrimeiro = (evento) => {
    if (evento.key !== 'Enter' || evento.nativeEvent?.isComposing || evento.keyCode === 229 || !destinos.length) return
    evento.preventDefault()
    window.location.hash = destinos[0].href
  }
  const foco = FOCOS_DO_HALL.find((item) => item.id === preferencia.foco)
  const idsDoPulso = ordenarPaineisDoHall(preferencia, modulosPermitidos.map((modulo) => modulo.id))
  const podeOrganizar = organizar && !buscando
  const sensores = useSensoresDoHall()
  const clique = useCliqueAposArrasto()
  // #1839 D: uma leitura só alimenta os números de cima e a linha viva de cada cartão.
  const permitido = (id) => modulosPermitidos.some((modulo) => modulo.id === id)
  // #3435: o Radar da Mesa do dia lê pedidos só onde o atalho Pedidos aparece (mesma regra, mesmo perfil).
  const verPedidos = fonteApi && atalhosDiretos({ fonteApi, acoes, permite }).some((atalho) => atalho.id === 'pedidos')
  // #3459: os números do atalho Clientes só para quem vê o atalho (mesma regra do Radar com Pedidos).
  const verClientes = fonteApi && atalhosDiretos({ fonteApi, acoes, permite }).some((atalho) => atalho.id === 'clientes')
  const { fontes, atualizar: atualizarPulso } = usePulsoDoHall({
    ativo: fonteApi, atendimento: permitido('atendimento'), pedidos: permitido('cozinha') || permitido('entregas'),
    financeiro: permitido('financeiro'), cardapio: permitido('cardapio'), producao: permitido('producao'), parados: verPedidos,
    clientes: verClientes, vendas: verPedidos,
  })
  const gravar = (proxima, texto, guardarAnterior = true) => {
    if (guardarAnterior && JSON.stringify(proxima) !== JSON.stringify(preferencia)) setAnterior(preferencia)
    setPreferencia(proxima)
    const persistiu = gravarPreferenciasHall(chavePreferencia, proxima)
    setMensagem(`${texto}${persistiu ? '' : chavePreferencia ? ' A personalização vale só nesta visita.' : ' A personalização vale só nesta tela.'}`)
  }
  const desfazer = (foco) => {
    gravar(anterior, 'Personalização anterior restaurada.', false)
    setAnterior(null)
    if (foco.current && !foco.current.disabled) foco.current.focus()
    else buscaRef.current?.focus()
  }
  const favoritar = (id) => {
    const modulo = modulosPermitidos.find((item) => item.id === id && item.disponivel)
    if (!modulo) return
    const proxima = alternarFavoritoDoHall(preferencia, id)
    gravar(proxima, `${modulo.nome} ${proxima.favoritos.includes(id) ? 'adicionado aos' : 'removido dos'} favoritos.`)
  }
  const mover = (id, destino) => {
    if (buscando || !modulos.some((modulo) => modulo.id === id) || !modulos.some((modulo) => modulo.id === destino) || id === destino) return
    const proxima = moverModuloDoHall(preferencia, id, destino)
    const ordenados = ordenarModulosDoHall(permitidosDaGrade, proxima)
    gravar(proxima, `${ordenados.find((modulo) => modulo.id === id).nome} movido para a posição ${ordenados.findIndex((modulo) => modulo.id === id) + 1} de ${ordenados.length}.`)
  }
  const moverPorBotao = (id, direcao) => {
    const destino = modulos[modulos.findIndex((modulo) => modulo.id === id) + direcao]?.id
    if (destino) mover(id, destino)
  }
  const moverPainel = (id, destino) => {
    const proxima = moverPainelDoHall(preferencia, id, destino)
    const ordem = ordenarPaineisDoHall(proxima, modulosPermitidos.map((modulo) => modulo.id))
    gravar(proxima, `Número movido para a posição ${ordem.indexOf(id) + 1} de ${ordem.length}.`)
  }
  const anuncio = (id) => modulos.find((modulo) => modulo.id === id)?.nome ?? 'Módulo'
  return (
    <div className={css.raiz}>
    <aside className={css.lateral}><TrilhoDoConsole onde="hall" fonteApi={fonteApi} rotuloNav="Navegação" aoAbrirAjuda={pedirAjuda} /></aside>
    <div className={[css.hall, !preferencia.movimentos && css.semMovimentos].filter(Boolean).join(' ')}>
      <header className={css.topo}>
        {/* #2232 (H1): uma marca só no canto, a da loja. #3417: sem o trilho, o Menu abre o trilho num modal. */}
        <div className={css.inicioDoTopo}><MenuDoTrilho onde="hall" fonteApi={fonteApi} aoAbrirAjuda={pedirAjuda} /><Marca compacta /></div>
        {/* O topo dos módulos: título e apoio à esquerda, ícones à direita. #2232 (M3): o resumo do dia saiu do menu do
            Atendimento e mora aqui. */}
        <div className={css.cabeca}>
          <h1 className={css.titulo}>{tituloDoHall(agora)}</h1>
          {fonteApi && <ResumoDoDia fontes={fontes} ids={idsDoPulso} />}
        </div>
        <div className={css.acoes}>
          {buscaDaCasa}
          {ajuda}
          {notificacoes && <div className={css.avisos}>{notificacoes}</div>}
          {/* #1870: o Sair fica atrás do avatar, como no pé do trilho do Balcão e dos módulos.
              #2232 (H2): o tema mora no mesmo menu, como no Balcão, e sai do topo do Início. */}
          <div className={css.contaNoTopo}>
            <MenuDaConta lado="abaixo" nome={conta?.nome ?? sessao?.usuario?.nome} detalhe={conta?.casa} aoSair={aoSair} aoAbrirAjuda={pedirAjuda}
              rotuloSair={rotuloDoSair(sessao?.persistente)}
              tituloSair={sessao?.persistente ? 'Este aparelho permanece conectado ao fechar o navegador. Saia ao trocar de pessoa.' : undefined} />
          </div>
        </div>
      </header>
      <main className={css.conteudo} tabIndex={-1} data-inicio-tela id="conteudo-principal" aria-label={NOME_INICIO}>
        {modulos.length === 0 && !busca && <output>Seu perfil não tem módulos liberados. Peça à administração da loja para revisar seu acesso.</output>}
        {/* #2232 (H4): a lupa é decorativa; o rótulo do campo continua sendo o nome. #2258 (A10): sem resultado o aviso traz o
            único botão de limpar. #3012: com resultado, o X do campo limpa. */}
        <div className={css.campoBusca}>
          <CampoTexto ref={buscaRef} rotulo="Buscar módulo ou tela" rotuloOculto tipo="search" className={css.entradaBusca}
            placeholder="Buscar módulo ou tela" value={busca}
            onChange={(evento) => setBusca(evento.target.value)} onKeyDown={abrirPrimeiro} />
          <MarcaIcone nome="buscar" tamanho={20} className={css.lupa} />
        </div>
        {/* #3013: no celular os módulos ficam logo abaixo da busca, com a linha de estado do cartão. */}
        {!buscando && !organizar && <FaixaDeAtalhos modulos={modulos} estadoDe={(id) => { const linha = estadoDoCartao(id, fontes); return linha && linhaDoCartao(id, linha) }} />}
        {!buscando && fonteApi && <PulsoDoHall ids={idsDoPulso} foco={foco.nome} fontes={fontes} movimentos={preferencia.movimentos}
          podeFecharCaixa={acoes?.gerenciarCaixa === true} aoMover={moverPainel} />}
        {/* #1608: o que fazer agora vem antes da lista de módulos. Quem compõe é o App. */}
        {!buscando && painel}
        {!buscando && !organizar && fonteApi && <MesaDoDia fontes={fontes} verPedidos={verPedidos} aoTentarDeNovo={atualizarPulso} />}
        {!buscando && favoritos.length > 0 && <nav className={css.rotina} aria-label="Favoritos da sua rotina">
          <div className={css.cabecaRotina}><span className={css.rotinaTitulo}>Favoritos</span></div>
          <ul className={css.linksRotina}>{favoritos.map((modulo) => <li key={modulo.id}>
            <a className={css.linkRotina} href={modulo.href}><IconeDoModulo modulo={modulo} tamanho={24} /> {modulo.nome}<MarcaIcone nome="proximo" tamanho={16} /></a>
          </li>)}</ul>
        </nav>}
        {!buscando && organizar && <div className={css.organizacao}>
          <div className={css.instrucoes}>
            <h2 className={css.subtitulo}>Organizar áreas</h2>
            {/* #2258 (H8): a dica de arrastar mora aqui, no modo de ajuste, e não no rodapé do Início. */}
            <p>Arraste pelo botão Mover ou use as setas de cada cartão.{fonteApi && ' Os números do painel também arrastam.'} Favorite as áreas da sua rotina.</p>
          </div>
          <div className={css.ferramentas}>
            {anterior && <Botao variante="texto" onClick={() => desfazer(organizarRef)}>Desfazer</Botao>}
            <Botao ref={organizarRef} variante="primario" onClick={() => { setOrganizar(false); setMensagem(''); focoAposOrganizar.current = 'ajustar' }}>
              <MarcaIcone nome="confirmar" tamanho={20} />Concluir organização
            </Botao>
          </div>
        </div>}
        {podeOrganizar && <div className={css.opcoesOrdem}>
          <Botao variante="texto" disabled={favoritos.length === 0} onClick={() => gravar(favoritosPrimeiroPorUso(preferencia), 'Favoritos primeiro. As outras áreas seguem a ordem original.')}>Favoritos primeiro</Botao>
          <Botao variante="texto" onClick={() => gravar(restaurarOrdemPorUso(preferencia),'Ordem original restaurada. Seus favoritos foram mantidos.')}>Restaurar ordem original</Botao>
          <span>Teclado: Espaço para pegar, setas para mover, Espaço para soltar ou Esc para cancelar.</span>
        </div>}
        <output className={css.resultado} aria-live="polite">
          {buscando ? (destinos.length === 0 ? '' : destinos.length === 1 ? '1 tela encontrada.' : `${destinos.length} telas encontradas.`) : mensagem}
        </output>
        {buscando ? <section aria-label="Resultados da busca">
          {destinos.length > 0 ? <ul className={css.destinos}>
            {destinos.map(({ modulo, tela, href }) => <li key={href}>
              <a className={css.destino} href={href}>
                <IconeDoModulo modulo={modulo} telaId={tela.id} tamanho={24} />
                <span className={css.textoDestino}><strong>{tela.rotulo}</strong><span>{modulo.nome}{fonteApi && tela.indisponivelNaApi && ' · Em preparação'}</span></span>
                <MarcaIcone nome="proximo" tamanho={20} />
              </a>
            </li>)}
          </ul> : <Vazio como="output" titulo="Nenhum módulo ou tela encontrado" acao={<Botao onClick={() => { setBusca(''); buscaRef.current?.focus() }}>Ver todos os módulos</Botao>}>
            Tente o nome de uma área ou tela, como insumos, caixa ou entregas.
          </Vazio>}
        </section> : <DndContext sensors={sensores} collisionDetection={colisoesDoHall}
          onDragStart={({ active }) => { clique.aoComecar(); setArrastando(active.id) }}
          onDragCancel={() => { clique.aoTerminar(); setArrastando(null) }}
          accessibility={{
            screenReaderInstructions: { draggable: 'Enter abre o módulo. Para mudar a ordem, pressione Espaço, use as setas para escolher a posição, Espaço de novo para soltar ou Escape para cancelar.' },
            announcements: {
              onDragStart: ({ active }) => `${anuncio(active.id)} selecionado para mover.`,
              onDragOver: ({ active, over }) => over ? `${anuncio(active.id)} sobre a posição ${modulos.findIndex((modulo) => modulo.id === over.id) + 1} de ${modulos.length}.` : `${anuncio(active.id)} fora da grade.`,
              onDragEnd: ({ active, over }) => over ? `${anuncio(active.id)} solto na posição ${modulos.findIndex((modulo) => modulo.id === over.id) + 1} de ${modulos.length}.` : 'Movimento cancelado. A ordem foi mantida.',
              onDragCancel: () => 'Movimento cancelado. A ordem foi mantida.',
            },
          }} onDragEnd={({ active, over }) => { clique.aoTerminar(); setArrastando(null); if (over) mover(active.id, over.id) }}>
          <SortableContext items={modulos.map((modulo) => modulo.id)} strategy={rectSortingStrategy}>
            <ul className={css.grade} data-colunas={colunasDaGrade(modulos.length + atalhos.length)} aria-label="Módulos" onClickCapture={clique.onClickCapture}>
              {modulos.map((modulo, indice) => <CartaoModulo key={modulo.id} modulo={modulo}
                favorito={preferencia.favoritos.includes(modulo.id)} organizar={podeOrganizar} arrastavel={!buscando} movimentos={preferencia.movimentos}
                indice={indice} total={modulos.length} pendencia={estadoDoCartao(modulo.id, fontes)}
                rostos={modulo.id === 'atendimento' ? rostosDeQuemEspera(fontes) : null}
                aoFavoritar={favoritar} aoMover={moverPorBotao} />)}
              {atalhos.map((atalho) => <CartaoAtalho key={`atalho-${atalho.id}`} atalho={atalho} resumo={resumoDoAtalho(atalho.id, fontes)} />)}
            </ul>
          </SortableContext>
          <DragOverlay dropAnimation={null}>
            {moduloArrastando && <div className={css.previaArrasto} aria-hidden="true">
              <IconeDoModulo modulo={moduloArrastando} tamanho={32} />
              <strong>{anuncio(arrastando)}</strong>
              <span>Solte na posição desejada</span>
            </div>}
          </DragOverlay>
        </DndContext>}
        {!buscando && !organizar && painelFinal}
        {!buscando && !organizar && todos.length > 0 && <div className={css.rodapeHall}>
          {anterior && <Botao variante="texto" onClick={() => desfazer(ajustarRef)}>Desfazer</Botao>}
          <Botao ref={ajustarRef} variante="texto" icone="ajustar" onClick={() => setPersonalizando(true)}>Ajustar tela inicial</Botao>
          {/* #3457: Respostas prontas saiu daqui. Desde o trilho único (#3004) ela é item do trilho, com a mesma
              regra de acesso, no desktop e no menu do celular; a vaga foi para o link do Radar (teto de 20 controles). */}
          {/* #2232 (H10): Configurações é link de rodapé. */}
          {linksDoRodape.map((modulo) => <a key={modulo.id} className={css.linkRodape} href={modulo.href}>
            <IconeDoModulo modulo={modulo} tamanho={20} />{modulo.nome}
          </a>)}
        </div>}
      </main>
      {personalizando && <PersonalizarHall preferencia={preferencia} modulos={modulosPermitidos} aoFechar={() => setPersonalizando(false)}
        aoOrganizar={todos.length > 0 ? () => { setPersonalizando(false); setOrganizar(true); setMensagem(''); focoAposOrganizar.current = 'organizar' } : null} aoSalvar={(proxima) => { gravar(proxima, 'Painel personalizado.'); setPersonalizando(false) }} />}
    </div>
    </div>
  )
}
