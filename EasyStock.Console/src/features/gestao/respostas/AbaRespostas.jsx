import { useEffect, useMemo, useRef, useState } from 'react'
import { BarraDeFiltros } from '../../../componentes/BarraDeFiltros'
import { Botao } from '../../../componentes/Botao'
import { BotaoIcone } from '../../../componentes/BotaoIcone'
import { Explicacao } from '../../../componentes/Explicacao'
import { Linha, Linhas } from '../../../componentes/Linhas'
import { TopoDaTela } from '../../../componentes/TopoDaTela'
import { Vazio } from '../../../componentes/Vazio'
import { FormResposta } from '../../../componentes/FormResposta'
import { CampoTexto } from '../../../componentes/Campo'
import { useAcoes, useAtendimento, useCatalogo } from '../../../aplicacao/contextos'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { respostasEditaveis } from '../../../dominio/acessoModulos'
import { plural } from '../../../dominio/formato'
import { REGRAS_DO_FORM, categoriasUsadas, normalizarBusca } from '../../../dominio/respostas'
import { SecaoMensagensPadrao } from './SecaoMensagensPadrao'
import css from './abaRespostas.module.css'

// Mesmo editor na janela contextual do Balcão e na rota direta de Atendimento.

// A ação do modo API devolve `false` quando não gravou (o aviso já foi para a faixa);
// a da demonstração não devolve nada. Nos dois casos sem `false`, o formulário fecha.
const depois = (resultado, fechar) => Promise.resolve(resultado).then((ok) => { if (ok !== false) fechar() })

function SecaoRespostas() {
  const { respostasProntas } = useCatalogo()
  const { incluirRespostaPronta, editarRespostaPronta, alternarArquivamentoRespostaPronta } = useAcoes()
  const { fonteApi } = useAtendimento()
  const { acoes } = useAcessoModulos()
  // #1992: criar, editar e arquivar é da gerência (a API recusa o Operador); a atendente usa pelo / no campo.
  const editavel = respostasEditaveis({ fonteApi, acoes })
  const [busca, setBusca] = useState('')
  const buscaRef = useRef(null)
  const [verArquivadas, setVerArquivadas] = useState(false)
  // 'nova', o id da resposta em edição, ou null.
  const [editando, setEditando] = useState(null)
  const listaRef = useRef(null)
  const novaRef = useRef(null)
  // Quem fechou o formulário ('nova' ou o id): ao fechar, o foco volta ao botão dele, não ao início da página.
  const voltarFoco = useRef(null)
  const fechar = (id) => { voltarFoco.current = id; setEditando(null) }
  // Arquivar e restaurar gravam pela API: um por vez, com retorno para quem lê só a tela.
  const [gravando, setGravando] = useState(null)
  const [aviso, setAviso] = useState('')

  useEffect(() => {
    if (editando !== null || voltarFoco.current === null) return
    const id = voltarFoco.current
    voltarFoco.current = null
    const alvo = id === 'nova' ? novaRef.current : listaRef.current?.querySelector(`[data-editar="${id}"]`)
    alvo?.focus()
  }, [editando])

  // #2734: enquanto grava, o botão fica desabilitado e perde o foco; arquivada, a linha ainda sai da lista. Ao fim,
  // o foco volta ao botão da linha, ou a "Nova resposta" quando a linha saiu. Quem já foi a outro controle fica lá.
  const focoAlternado = useRef(null)
  useEffect(() => {
    const id = focoAlternado.current
    if (id === null || gravando !== null) return
    focoAlternado.current = null
    const ativo = document.activeElement
    if (ativo && ativo !== document.body && !ativo.disabled) return
    const alvo = listaRef.current?.querySelector(`[data-alternar="${id}"]`) ?? novaRef.current
    alvo?.focus()
  })

  function alternarArquivo(r) {
    if (gravando) return
    setGravando(r.id); setAviso(''); focoAlternado.current = r.id
    Promise.resolve(alternarArquivamentoRespostaPronta(r.id))
      .then((ok) => { if (ok !== false) setAviso(`Resposta ${r.titulo} ${r.arquivada ? 'restaurada' : 'arquivada'}.`) })
      .finally(() => setGravando(null))
  }

  const lista = useMemo(() => {
    const alvo = normalizarBusca(busca)
    return (respostasProntas ?? [])
      .filter((r) => verArquivadas || !r.arquivada)
      .filter((r) => !alvo || [r.titulo, r.atalho, r.texto, r.categoria].some((c) => normalizarBusca(c).includes(alvo)))
      .sort((a, b) => Number(a.arquivada) - Number(b.arquivada) || a.titulo.localeCompare(b.titulo, 'pt-BR'))
  }, [respostasProntas, busca, verArquivadas])
  const categorias = useMemo(() => categoriasUsadas(respostasProntas), [respostasProntas])
  const ativas = (respostasProntas ?? []).filter((r) => !r.arquivada).length

  // Nada cadastrado: sem filtros, e o único botão de criar fica no próprio vazio.
  const semNada = (respostasProntas ?? []).length === 0
  const botaoNova = editavel && <Botao ref={novaRef} variante="primario" icone="plus" onClick={() => setEditando('nova')} disabled={editando !== null}>Nova resposta</Botao>
  const limpar = () => { setBusca(''); buscaRef.current?.focus() }

  return (
    <section className={css.secao} aria-label="Respostas prontas">
      <TopoDaTela>
        <Explicacao rotulo="Como usar as respostas prontas">
          <p>No Atendimento, digite / no campo da mensagem ou toque em Mensagens.</p>
        </Explicacao>
        {!semNada && botaoNova}
      </TopoDaTela>
      {!editavel && <p className={css.descricao}>Somente a gerência pode criar, editar e arquivar respostas prontas.</p>}

      {!semNada && <BarraDeFiltros>
        <CampoTexto ref={buscaRef} disabled={editando !== null} tipo="search" data-lupa rotulo="Buscar resposta pronta"
          placeholder="Título, atalho ou trecho" value={busca} onChange={(e) => setBusca(e.target.value)} />
        <label className={css.chave}>
          <input type="checkbox" aria-label="Mostrar arquivadas nas respostas prontas" disabled={editando !== null} checked={verArquivadas} onChange={(e) => setVerArquivadas(e.target.checked)} />
          Mostrar arquivadas
        </label>
        {busca
          ? <span className={css.retornoBusca}>
            <output className={css.contagem}>{plural(lista.length, 'resposta encontrada', 'respostas encontradas')}</output>
            <Botao variante="texto" icone="circle-x" disabled={editando !== null} onClick={limpar}>Limpar busca</Botao>
          </span>
          : <span className={css.contagem}>{plural(ativas, 'resposta ativa', 'respostas ativas')}</span>}
      </BarraDeFiltros>}
      <p className={css.retorno} role="status">{aviso}</p>

      {editando === 'nova' && (
        <FormResposta
          className={css.form} regras={REGRAS_DO_FORM} categorias={categorias}
          aoSalvar={(dados) => depois(incluirRespostaPronta(dados), () => fechar('nova'))}
          aoCancelar={() => fechar('nova')}
        />
      )}

      {lista.length === 0 ? (
        editando === null && <Vazio icone={busca ? 'search' : 'respostas'} titulo={busca ? 'Nada com essa busca' : semNada ? 'Nenhuma resposta pronta ainda' : 'Nenhuma resposta ativa'}
          acao={semNada ? botaoNova || null : null}>
          {busca ? 'Busque outro título, atalho ou trecho.' : !editavel ? 'Peça à gerência para cadastrar respostas prontas.' : 'Salve aqui as mensagens frequentes.'}
        </Vazio>
      ) : (
        <Linhas className={css.lista} ref={listaRef}>
          {lista.map((r) => editando === r.id ? (
            <li key={r.id} className={css.editando}>
              <FormResposta
                className={css.form} regras={REGRAS_DO_FORM} categorias={categorias}
                inicial={r}
                aoSalvar={(dados) => depois(editarRespostaPronta(r.id, dados), () => fechar(r.id))}
                aoCancelar={() => fechar(r.id)}
              />
            </li>
          ) : (
            <Linha key={r.id} nivel="h3" titulo={r.titulo} className={`${css.linha} ${r.arquivada ? css.arquivada : ''}`}
              apoio={<>{[r.atalho, r.categoria].filter(Boolean).join(' · ')}{r.arquivada && <> · <span>arquivada</span></>}</>}
              acoes={editavel && <>
                {!r.arquivada && <BotaoIcone rotulo={`Editar resposta ${r.titulo}`} icone="lapis" data-editar={r.id} disabled={editando !== null || gravando !== null} onClick={() => setEditando(r.id)} />}
                <BotaoIcone rotulo={`${r.arquivada ? 'Restaurar' : 'Arquivar'} resposta ${r.titulo}`} icone={r.arquivada ? 'undo-2' : 'archive'} data-alternar={r.id}
                  disabled={editando !== null || gravando !== null} onClick={() => alternarArquivo(r)} />
              </>}>
              <p className={css.texto}>{r.texto}</p>
            </Linha>
          ))}
        </Linhas>
      )}
    </section>
  )
}

export function AbaRespostas() {
  return (
    <div className={css.aba}>
      <SecaoRespostas />
      <SecaoMensagensPadrao />
    </div>
  )
}
