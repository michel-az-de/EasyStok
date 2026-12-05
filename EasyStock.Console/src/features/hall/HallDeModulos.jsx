import { useRef, useState } from 'react'
import { DndContext, DragOverlay, KeyboardSensor, MouseSensor, TouchSensor, useSensor, useSensors } from '@dnd-kit/core'
import { rectSortingStrategy, SortableContext, sortableKeyboardCoordinates, useSortable } from '@dnd-kit/sortable'
import { CSS } from '@dnd-kit/utilities'
import { MarcaIcone } from '../../componentes/MarcaIcone'
import { Marca } from '../../componentes/Marca'
import { CampoTexto } from '../../componentes/Campo'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { chaveDasPreferenciasHall, gravarPreferenciasHall, lerPreferenciasHall } from '../../aplicacao/preferenciasHall'
import { Botao } from '../../componentes/Botao'
import { InterruptorTema } from '../../componentes/InterruptorTema'
import { Vazio } from '../../componentes/Vazio'
import { buscarDestinosDoConsole, filtrarModulos, hashDoModulo, modulosDoHall, saudacaoDoHall } from '../../dominio/modulos'
import {
  alternarFavoritoDoHall, favoritosDoHall, favoritosPrimeiroNoHall, moverModuloDoHall,
  ordenarModulosDoHall, ordenarPaineisDoHall, restaurarOrdemDoHall, FOCOS_DO_HALL,
} from '../../dominio/preferenciasHall'
import { IconeDoModulo } from './IconeDoModulo'
import { colisoesDoHall } from './colisoesDoHall'
import { PulsoDoHall } from './PulsoDoHall'
import { PersonalizarHall } from './PersonalizarHall'
import css from './hall.module.css'

function CartaoModulo({ modulo, fonteApi, favorito, organizar, compacto, movimentos, indice, total, aoFavoritar, aoMover }) {
  const { attributes, listeners, setNodeRef, setActivatorNodeRef, transform, transition, isDragging } = useSortable({
    id: modulo.id, disabled: !organizar,
    transition: movimentos ? { duration: 180, easing: 'cubic-bezier(0.2, 0, 0, 1)' } : null,
  })
  const mover = (direcao, evento) => {
    aoMover(modulo.id, direcao)
    // O botão pode ficar desabilitado depois de chegar à ponta da grade.
    evento.currentTarget.closest('li')?.querySelector('[data-alca-modulo]')?.focus()
  }
  return (
    <li ref={setNodeRef} data-modulo={modulo.id}
      className={[css.cartao, !modulo.disponivel && css.emBreve, isDragging && css.arrastando, organizar && css.organizando].filter(Boolean).join(' ')}
      style={{ transform: CSS.Transform.toString(transform), transition: organizar ? transition : undefined }}>
      <div className={css.cabecaCartao}>
        <span className={css.icone}><IconeDoModulo modulo={modulo} tamanho={32} /></span>
        <div className={css.controlesCartao}>
          {modulo.disponivel && <button type="button" className={css.favoritar} aria-pressed={favorito}
            aria-label={`${favorito ? 'Remover' : 'Adicionar'} ${modulo.nome} ${favorito ? 'dos' : 'aos'} favoritos`}
            onClick={() => aoFavoritar(modulo.id)}>
            <MarcaIcone nome={favorito ? 'confirmar' : 'adicionar'} tamanho={16} />
            <span>{favorito ? 'Favorito' : 'Favoritar'}</span>
          </button>}
        </div>
      </div>
      {modulo.disponivel ? <>
        <a className={css.abrir} href={modulo.href}>
          <span className={css.nome}>{modulo.nome}</span>
          <MarcaIcone nome="proximo" tamanho={20} />
        </a>
        <span className={css.resumo}>{modulo.resumo}</span>
        <details className={css.telasRecolhidas} open={!compacto || undefined} key={compacto ? 'compacto' : 'completo'}>
          <summary>{modulo.telas.length === 1 ? '1 tela' : `${modulo.telas.length} telas`} de {modulo.nome}</summary>
          <ul className={css.atalhos} aria-label={`Telas de ${modulo.nome}`}>
          {modulo.telas.map((tela) => <li key={tela.id}>
            <a className={css.atalho} href={hashDoModulo(modulo.id, tela.id)}><span>{tela.rotulo}</span>
              {fonteApi && tela.indisponivelNaApi && <span className={css.estadoTela}>Em preparação</span>}
            </a>
          </li>)}
          </ul>
        </details>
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

export function HallDeModulos(props) {
  const chavePreferencia = chaveDasPreferenciasHall(props.sessao)
  return <HallPersonalizado key={chavePreferencia ?? 'visita'} {...props} chavePreferencia={chavePreferencia} />
}

function HallPersonalizado({ fonteApi = false, sessao = null, agora, ajuda, painel = null, chavePreferencia, rotaInexistente = false }) {
  const { permite, acoes, aoSair, notificacoes } = useAcessoModulos()
  const [busca, setBusca] = useState('')
  const [organizar, setOrganizar] = useState(false)
  const [preferencia, setPreferencia] = useState(() => lerPreferenciasHall(chavePreferencia))
  const [anterior, setAnterior] = useState(null)
  const [mensagem, setMensagem] = useState('')
  const [arrastando, setArrastando] = useState(null)
  const [personalizando, setPersonalizando] = useState(false)
  const buscaRef = useRef(null)
  const organizarRef = useRef(null)
  // #1769: cartões e busca só oferecem a tela que o perfil abre (matriz de ações do servidor).
  const modulosPermitidos = modulosDoHall({ fonteApi, acoes }).filter((modulo) => permite(modulo.id))
  const todos = ordenarModulosDoHall(modulosPermitidos, preferencia)
  const modulos = filtrarModulos(todos, busca)
  const moduloArrastando = modulos.find((modulo) => modulo.id === arrastando)
  const favoritos = favoritosDoHall(modulosPermitidos, preferencia)
  const buscando = Boolean(busca.trim())
  const destinos = buscarDestinosDoConsole(todos, busca)
  const foco = FOCOS_DO_HALL.find((item) => item.id === preferencia.foco)
  const destaque = foco.ordem.map((id) => modulosPermitidos.find((modulo) => modulo.id === id && modulo.disponivel)).find(Boolean) ?? todos.find((modulo) => modulo.disponivel)
  const idsDoPulso = ordenarPaineisDoHall(preferencia, modulosPermitidos.map((modulo) => modulo.id))
  const podeOrganizar = organizar && !buscando
  const sensores = useSensors(
    useSensor(MouseSensor, { activationConstraint: { distance: 6 } }),
    useSensor(TouchSensor, { activationConstraint: { delay: 200, tolerance: 6 } }),
    useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }),
  )
  const gravar = (proxima, texto, guardarAnterior = true) => {
    if (guardarAnterior && JSON.stringify(proxima) !== JSON.stringify(preferencia)) setAnterior(preferencia)
    setPreferencia(proxima)
    const persistiu = gravarPreferenciasHall(chavePreferencia, proxima)
    setMensagem(`${texto}${persistiu ? '' : chavePreferencia ? ' A personalização vale só nesta visita.' : ' A personalização vale só nesta tela.'}`)
  }
  const favoritar = (id) => {
    const modulo = modulosPermitidos.find((item) => item.id === id && item.disponivel)
    if (!modulo) return
    const proxima = alternarFavoritoDoHall(preferencia, id)
    gravar(proxima, `${modulo.nome} ${proxima.favoritos.includes(id) ? 'adicionado aos' : 'removido dos'} favoritos.`)
  }
  const mover = (id, destino) => {
    if (!podeOrganizar || !modulos.some((modulo) => modulo.id === id) || !modulos.some((modulo) => modulo.id === destino) || id === destino) return
    const proxima = moverModuloDoHall(preferencia, id, destino)
    const ordenados = ordenarModulosDoHall(modulosPermitidos, proxima)
    gravar(proxima, `${ordenados.find((modulo) => modulo.id === id).nome} movido para a posição ${ordenados.findIndex((modulo) => modulo.id === id) + 1} de ${ordenados.length}.`)
  }
  const moverPorBotao = (id, direcao) => {
    const destino = modulos[modulos.findIndex((modulo) => modulo.id === id) + direcao]?.id
    if (destino) mover(id, destino)
  }
  const anuncio = (id) => modulos.find((modulo) => modulo.id === id)?.nome ?? 'Módulo'
  return (
    <div className={[css.hall, preferencia.compacto && css.compacto, !preferencia.movimentos && css.semMovimentos].filter(Boolean).join(' ')}>
      <header className={css.topo}>
        <Marca />
        <div className={css.acoes}>
          {ajuda}
          <InterruptorTema />
          {notificacoes && <div className={css.avisos}>{notificacoes}</div>}
          {aoSair && <Botao className={css.sair} variante="texto" onClick={aoSair}>{sessao?.persistente ? 'Sair deste aparelho' : 'Sair'}</Botao>}
        </div>
      </header>
      <main className={css.conteudo}>
        <div className={css.abertura}>
          <div className={css.cabeca}>
            <h1 className={css.titulo} tabIndex={-1} data-inicio-tela id="conteudo-principal">{saudacaoDoHall(agora, sessao?.usuario?.nome)}</h1>
            {sessao?.persistente && <p className={css.apoio}>A Cozinha permanece conectada neste aparelho. Use Sair ao trocar de pessoa.</p>}
            {modulos.length === 0 && !busca && <output>Seu perfil ainda não tem módulos liberados. Peça à dona para revisar seu acesso.</output>}
            {/* #1769: endereço de módulo que não existe caía aqui calado. */}
            {rotaInexistente && <p role="alert">Essa tela não existe. Escolha uma área abaixo.</p>}
          </div>
          <div className={css.busca}>
            <CampoTexto ref={buscaRef} rotulo="Buscar módulo ou tela" tipo="search"
              placeholder="Ex.: insumos, caixa ou entregas" value={busca}
              onChange={(evento) => setBusca(evento.target.value)}
              // #1769: Enter abre o primeiro resultado da busca.
              onKeyDown={(evento) => { if (evento.key === 'Enter' && destinos[0]) { evento.preventDefault(); window.location.hash = destinos[0].href } }} />
            {buscando && <Botao variante="texto" onClick={() => { setBusca(''); buscaRef.current?.focus() }}>Limpar busca</Botao>}
            {!buscando && <Botao variante="texto" onClick={() => setPersonalizando(true)}><MarcaIcone nome="configuracoes" tamanho={20} />Personalizar painel</Botao>}
          </div>
        </div>
        {!buscando && fonteApi && <PulsoDoHall key={idsDoPulso.join(':')} ids={idsDoPulso} foco={foco.nome} />}
        {!buscando && destaque && <section className={css.destaque} aria-labelledby="destaque-hall">
          <div className={css.ilustracao} aria-hidden="true"><IconeDoModulo modulo={destaque} tamanho={40} /></div>
          <div className={css.textoDestaque}><h2 id="destaque-hall">{destaque.nome}</h2></div>
          <a className={css.acaoDestaque} href={destaque.href}>Abrir {destaque.nome}<MarcaIcone nome="proximo" tamanho={22} /></a>
        </section>}
        {/* #1608: o que fazer agora vem antes da lista de módulos. Quem compõe é o App. */}
        {!buscando && painel}
        {!buscando && favoritos.length > 0 && <nav className={css.rotina} aria-label="Favoritos da sua rotina">
          <div className={css.cabecaRotina}><span className={css.rotinaTitulo}>Favoritos</span></div>
          <ul className={css.linksRotina}>{favoritos.map((modulo) => <li key={modulo.id}>
            <a className={css.linkRotina} href={modulo.href}><IconeDoModulo modulo={modulo} tamanho={24} /> {modulo.nome}<MarcaIcone nome="proximo" tamanho={16} /></a>
          </li>)}</ul>
        </nav>}
        {!buscando && todos.length > 0 && <div className={css.organizacao}>
          <div className={css.instrucoes}>
            <h2 className={css.subtitulo}>Todas as áreas</h2>
            {organizar && <p>Arraste pelo botão Mover ou use as setas de cada cartão.</p>}
          </div>
          <div className={css.ferramentas}>
            {anterior && <Botao variante="texto" onClick={() => {
              gravar(anterior, 'Personalização anterior restaurada.', false)
              setAnterior(null)
              if (organizarRef.current?.disabled) buscaRef.current?.focus()
              else organizarRef.current?.focus()
            }}>Desfazer</Botao>}
            <Botao ref={organizarRef} aria-pressed={organizar} variante={organizar ? 'primario' : 'secundario'}
              disabled={!organizar && (buscando || todos.length < 2)} onClick={() => { setOrganizar(!organizar); setMensagem('') }}>
              <MarcaIcone nome={organizar ? 'confirmar' : 'ordenar'} tamanho={20} />{organizar ? 'Concluir organização' : 'Organizar módulos'}
            </Botao>
          </div>
        </div>}
        {podeOrganizar && <div className={css.opcoesOrdem}>
          <Botao variante="texto" disabled={favoritos.length === 0} onClick={() => gravar(favoritosPrimeiroNoHall(preferencia), 'Favoritos primeiro. As outras áreas seguem a ordem original.')}>Favoritos primeiro</Botao>
          <Botao variante="texto" onClick={() => gravar(restaurarOrdemDoHall(preferencia), 'Ordem original restaurada. Seus favoritos foram mantidos.')}>Restaurar ordem original</Botao>
          <span>Teclado: Espaço para pegar, setas para mover, Espaço para soltar ou Esc para cancelar.</span>
        </div>}
        <output className={css.resultado} aria-live="polite">
          {buscando ? (destinos.length === 1 ? '1 tela encontrada.' : `${destinos.length} telas encontradas.`) : mensagem}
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
          </ul> : <Vazio titulo="Nenhum módulo ou tela encontrado" acao={<Botao onClick={() => { setBusca(''); buscaRef.current?.focus() }}>Ver todos os módulos</Botao>}>
            Tente o nome de uma área ou tela, como insumos, caixa ou entregas.
          </Vazio>}
        </section> : <DndContext sensors={sensores} collisionDetection={colisoesDoHall}
          onDragStart={({ active }) => setArrastando(active.id)}
          onDragCancel={() => setArrastando(null)}
          accessibility={{
            screenReaderInstructions: { draggable: 'No botão Mover, pressione Espaço para pegar o módulo, use as setas para escolher a posição, Espaço para soltar ou Escape para cancelar.' },
            announcements: {
              onDragStart: ({ active }) => `${anuncio(active.id)} selecionado para mover.`,
              onDragOver: ({ active, over }) => over ? `${anuncio(active.id)} sobre a posição ${modulos.findIndex((modulo) => modulo.id === over.id) + 1} de ${modulos.length}.` : `${anuncio(active.id)} fora da grade.`,
              onDragEnd: ({ active, over }) => over ? `${anuncio(active.id)} solto na posição ${modulos.findIndex((modulo) => modulo.id === over.id) + 1} de ${modulos.length}.` : 'Movimento cancelado. A ordem foi mantida.',
              onDragCancel: () => 'Movimento cancelado. A ordem foi mantida.',
            },
          }} onDragEnd={({ active, over }) => { setArrastando(null); if (over) mover(active.id, over.id) }}>
          <SortableContext items={modulos.map((modulo) => modulo.id)} strategy={rectSortingStrategy}>
            <ul className={css.grade} aria-label="Módulos">
              {modulos.map((modulo, indice) => <CartaoModulo key={modulo.id} modulo={modulo} fonteApi={fonteApi}
                favorito={preferencia.favoritos.includes(modulo.id)} organizar={podeOrganizar} compacto={preferencia.compacto} movimentos={preferencia.movimentos}
                indice={indice} total={modulos.length} aoFavoritar={favoritar} aoMover={moverPorBotao} />)}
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
      </main>
      {personalizando && <PersonalizarHall preferencia={preferencia} modulos={modulosPermitidos} aoFechar={() => setPersonalizando(false)} aoSalvar={(proxima) => { gravar(proxima, 'Painel personalizado.'); setPersonalizando(false) }} />}
    </div>
  )
}
