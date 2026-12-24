import { useCallback, useEffect, useId, useMemo, useRef, useState } from 'react'
import { PainelMovel, usePainelMovel } from '../../componentes/PainelMovel'
import { BotaoIcone } from '../../componentes/BotaoIcone'
import { Icone } from '../../componentes/Icone'
import { Botao } from '../../componentes/Botao'
import { MenuDeAcoes } from '../../componentes/MenuDeAcoes'
import { lerPosicaoPostit } from '../../aplicacao/posicoesDosPostits'
import { paginaNotasDaMesa } from '../../aplicacao/mesaDeNotas'
import { previaDasNotas } from '../../dominio/ficha'
import { plural } from '../../dominio/formato'
import { useMesaDeNotas } from './MesaDeNotas'
import { focarNotasDaConversa } from './focarCampoDaFicha'
import css from './NotasDoCliente.module.css'
const SEM_NOTAS = []
// #2734: a nota diz quem escreveu e quando, como em Cadastros.
const rotuloDaNota = (nota) => [nota.autor, nota.em].filter(Boolean).join(' · ') || 'Nota'
// #4071: destacar fica no menu da nota, não à vista.
const MenuDaNota = ({ aoDestacar, idTexto, ...resto }) => <span className={css.menuDaNota} tabIndex={-1} {...resto}>
  <MenuDeAcoes rotulo="Opções da nota" aria-describedby={idTexto} itens={[{ chave: 'destacar', rotulo: 'Destacar nota', icone: 'nota', aoEscolher: aoDestacar }]} />
</span>

function NotaDoCliente({ conversaId, nota, indice }) {
  const controle = usePainelMovel(conversaId, `nota:${nota.id}`, { posicaoInicial: () => lerPosicaoPostit(conversaId, nota.id) })
  const [focar, setFocar] = useState(false)
  const botao = useRef(null)
  // O menu se repete a cada nota: a descrição diz de qual nota é o botão.
  const idTexto = useId()
  const artigo = useRef(null)
  function soltar() {
    const r = artigo.current.getBoundingClientRect()
    setFocar(true)
    controle.soltar(Number.isFinite(controle.x) && Number.isFinite(controle.y) ? {} : { x: r.left + (indice % 6) * 12, y: r.top })
  }
  return <>
    <article ref={artigo} className={controle.solto ? css.referencia : css.nota}>
      {controle.solto ? <><Icone nome="nota" tamanho={20} /><span>Nota solta{nota.autor ? ` · ${nota.autor.trim().split(/\s+/)[0]}` : ''}</span></>
        : <><small>{rotuloDaNota(nota)}</small><p id={idTexto} className={css.texto}>{nota.texto}</p></>}
      {/* #4003: um botão só para os dois estados. Trocar de elemento desmonta o que tem o foco, e o teclado cai no body. */}
      {nota.id && !controle.solto && <MenuDaNota idTexto={idTexto} aoDestacar={soltar} />}
      {nota.id && controle.solto && (
        <BotaoIcone ref={botao} className={css.recolher} rotulo="Recolher nota à ficha" icone="arrow-left" onClick={() => controle.recolher()} />
      )}
      {controle.erro && !controle.solto && <output className={css.erro}>{controle.erro}</output>}
    </article>
    <PainelMovel controle={{ ...controle, devolverFoco: () => controle.devolverFoco?.() || focarNotasDaConversa(conversaId) }} titulo={nota.autor ? `Nota · ${nota.autor}` : 'Nota'} larguraInicial={280}
      className={css.solto} classeCorpo={css.corpo} focar={focar} atributos={{ 'data-postit-solto': nota.id }}
      aoRecolher={() => requestAnimationFrame(() => botao.current?.focus({ preventScroll: true }))}>
      <p className={css.texto}>{nota.texto}</p>{nota.em && <small>{nota.em}</small>}
    </PainelMovel>
  </>
}

function NotaRegistrada({ mesa, conversaId, clienteId, clienteNome, nota }) {
  const solta = mesa.estaSolta(clienteId, nota.id)
  const idTexto = useId()
  const artigo = useRef(null)
  // #4070: o botão some no clique; o foco segue para o menu da nota, que só volta depois que o React redesenha.
  function recolher() {
    mesa.recolher(clienteId, nota.id)
    requestAnimationFrame(() => requestAnimationFrame(() => artigo.current?.querySelector('[data-foco-reserva]')?.focus({ preventScroll: true })))
  }
  return <article ref={artigo} className={solta ? css.referencia : css.nota}>
    {solta ? <><Icone nome="nota" tamanho={20} /><span>Nota solta{nota.autor ? ` · ${nota.autor.trim().split(/\s+/)[0]}` : ''}</span></>
      : <><small>{rotuloDaNota(nota)}</small><p id={idTexto} className={css.texto}>{nota.texto}</p></>}
    {nota.id && !solta && <MenuDaNota idTexto={idTexto} data-foco-reserva={mesa.chaveDeFoco(clienteId, nota.id)}
      aoDestacar={() => mesa.soltar({ conversaId, clienteId, clienteNome, nota }, { currentTarget: artigo.current })} />}
    {nota.id && solta && (
      <BotaoIcone className={css.recolher} data-foco-reserva={mesa.chaveDeFoco(clienteId, nota.id)} rotulo="Recolher nota à ficha" icone="arrow-left" onClick={recolher} />
    )}
  </article>
}

// #2734: recolhida, cada nota mostra 2 linhas. Diz se alguma ficou cortada, para a Ficha oferecer o texto inteiro
// quando não há nota escondida (só a observação longa, por exemplo). Mede pelo observador, que avisa na montagem
// e a cada mudança de tamanho; `chave` refaz a medida quando o texto muda sem mudar a altura. `parado` guarda a
// última medida enquanto a lista está aberta: aberta, nada fica cortado, e o cabeçalho ainda precisa recolher.
function useTextoCortado(lista, chave, parado) {
  const [cortado, definir] = useState(false)
  useEffect(() => {
    const alvo = lista.current
    if (parado || !alvo || typeof ResizeObserver === 'undefined') return undefined
    const medir = () => definir([...alvo.querySelectorAll(`.${css.nota} .${css.texto}`)].some(p => p.scrollHeight > p.clientHeight + 1))
    const observador = new ResizeObserver(medir)
    observador.observe(alvo)
    return () => observador.disconnect()
  }, [lista, chave, parado])
  return cortado
}

// #2734: a nota nasce à vista. Recolhida, a coluna mostra a prévia (as 2 notas mais recentes, 2 linhas cada); aberta,
// todas, com o texto inteiro. Antes a lista nascia escondida e o cliente com nota parecia não ter nenhuma.
// `observacao` é o campo Observações do cadastro: fica fixo no topo e não entra na contagem.
export function NotasDoCliente({ conversaId, clienteId, clienteNome, fonteApi = false, notas = SEM_NOTAS, observacao = null, aoCriarNota, podeCriarNota = true }) {
  const mesa = useMesaDeNotas()
  const [abertas, setAbertas] = useState(false)
  const [pagina, setPagina] = useState({ clienteId, itens: [], proximaPagina: 1, temMais: true, carregando: false, erro: null })
  const pedido = useRef(null)
  const identidade = mesa?.identidade ?? null
  const carregar = useCallback(async (numero) => {
    if (!fonteApi || !clienteId) return
    pedido.current?.abort()
    const controle = new AbortController(); pedido.current = controle
    setPagina(antes => ({ ...(numero === 1 ? { clienteId, itens: [], proximaPagina: 1, temMais: true } : antes), carregando: true, erro: null }))
    try {
      const resultado = await paginaNotasDaMesa(clienteId, numero, { sinal: controle.signal, identidadeEsperada: identidade })
      if (!controle.signal.aborted) setPagina(antes => ({ clienteId, itens: [...(numero === 1 ? [] : antes.itens), ...resultado.itens],
        proximaPagina: resultado.proximaPagina, temMais: resultado.temMais, carregando: false, erro: null }))
    } catch (erro) {
      if (!controle.signal.aborted) setPagina(antes => ({ ...antes, carregando: false, erro: erro.message || 'Não foi possível carregar as notas.' }))
    }
  }, [clienteId, fonteApi, identidade])
  useEffect(() => {
    carregar(1)
    return () => pedido.current?.abort()
  }, [carregar])
  const carregadas = pagina.clienteId === clienteId ? pagina.itens : SEM_NOTAS
  const lista = useMemo(() => [...new Map([...notas, ...carregadas].map(n => [n.id, n])).values()]
    .sort((a, b) => (Date.parse(b.criadoEm) || 0) - (Date.parse(a.criadoEm) || 0) || String(b.id).localeCompare(String(a.id))), [notas, carregadas])
  const atualizar = mesa?.atualizar
  useEffect(() => { atualizar?.(clienteId, clienteNome, lista, conversaId) }, [atualizar, clienteId, clienteNome, conversaId, lista])
  const previa = previaDasNotas(lista, abertas)
  const haNoServidor = fonteApi && pagina.temMais && lista.length > 0
  const haMaisNotas = previa.escondidas > 0 || haNoServidor
  const caixa = useRef(null)
  const cortado = useTextoCortado(caixa, `${observacao ?? ''}|${previa.visiveis.map(n => n.texto).join('|')}`, abertas)
  // #2734: o cabeçalho só abre e recolhe quando há o que mostrar a mais (nota escondida ou texto cortado). Sem isso
  // ele segue como título e como destino do foco, mas não se oferece para alternar o que já está inteiro na tela.
  const podeAlternar = abertas || haMaisNotas || cortado
  return <section className={css.coluna} data-destino-nota={conversaId} aria-label="Notas internas do cliente">
    <header className={css.cabecalho}>
      {/* #2792: sem o que abrir, "Notas" é título (heading), não botão inerte; com o que abrir, segue botão com aria-expanded.
          Os dois levam `data-voltar-notas`: é o destino do foco da conversa (focarNotasDaConversa). */}
      {podeAlternar
        ? <button type="button" data-voltar-notas={conversaId} className={css.abrirNotas}
          aria-expanded={abertas} aria-controls={`notas-${conversaId}`} onClick={() => setAbertas(v => !v)}>
          Notas {lista.length > 0 && <span>{lista.length}{fonteApi && pagina.temMais ? '+' : ''}</span>}<Icone nome="chevron-down" tamanho={16} />
        </button>
        : <h3 data-voltar-notas={conversaId} tabIndex={-1} className={css.tituloNotas}>
          Notas {lista.length > 0 && <span>{lista.length}{fonteApi && pagina.temMais ? '+' : ''}</span>}
        </h3>}
      {aoCriarNota && <Botao variante="texto" icone="plus" className={css.adicionar} onClick={aoCriarNota} disabled={!podeCriarNota}
        motivo="Cadastre o cliente para adicionar uma nota.">Adicionar nota</Botao>}
    </header>
    {fonteApi && pagina.erro && <output className={css.erro}>{pagina.erro}</output>}
    <div ref={caixa} className={css.lista} id={`notas-${conversaId}`} data-aberta={abertas || undefined}>
    {observacao && <article className={css.nota} data-observacao-do-cadastro><small>Observações do cadastro</small><p className={css.texto}>{observacao}</p></article>}
    {previa.visiveis.map((nota, indice) => mesa
      ? <NotaRegistrada key={nota.id ?? indice} mesa={mesa} conversaId={conversaId} clienteId={clienteId} clienteNome={clienteNome} nota={nota} />
      : <NotaDoCliente key={nota.id ?? indice} conversaId={conversaId} nota={nota} indice={indice} />)}
    {!abertas && haMaisNotas && <button type="button" className={css.soltar} onClick={() => setAbertas(true)}>
      {previa.escondidas > 0 && !haNoServidor ? `Ver mais ${plural(previa.escondidas, 'nota', 'notas')}` : 'Ver todas as notas'}</button>}
    {!abertas && !haMaisNotas && cortado && <button type="button" className={css.soltar} onClick={() => setAbertas(true)}>Ver texto inteiro</button>}
    {abertas && fonteApi && pagina.temMais && <button type="button" className={css.soltar} disabled={pagina.carregando}
      onClick={() => carregar(pagina.proximaPagina ?? 1)}>{pagina.carregando ? 'Carregando notas…' : pagina.erro ? 'Tentar de novo' : 'Carregar mais notas'}</button>}
    </div>
  </section>
}
