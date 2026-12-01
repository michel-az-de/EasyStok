import { useEffect, useState } from 'react'
import { Modal } from '../../../componentes/Modal'
import { Botao } from '../../../componentes/Botao'
import { Vazio } from '../../../componentes/Vazio'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { CampoSelecao, CampoTexto } from '../../../componentes/Campo'
import { useReceitasApi } from '../../../aplicacao/useReceitasApi'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { lerReceita, orientacoesDaReceita, progressoDasReceitas, receitaEmBranco, rotuloDoRendimento, temReceita, textoDoProgresso, UNIDADES_RECEITA, UNIDADES_RENDIMENTO } from '../../../aplicacao/receitas'
import { lerInsumos, rotuloDaUnidade } from '../../../aplicacao/insumos'
import { custoDoRascunho, rascunhoDaSugestao } from '../../../aplicacao/calculosReceita'
import { PesquisaReceitaIa } from './PesquisaProducao'
import { CelulasDaAnalise, FiltrosDasReceitas, ResumoDasReceitas } from './PainelDasReceitas'
import { analisarReceitas, filtrarAnalises, ordenarAnalises, resumoDasReceitas, VISTA_INICIAL } from '../../../dominio/analiseDeReceitas'
import { moeda } from '../../../dominio/formato'
import { hashDoModulo } from '../../../dominio/modulos'
import css from '../cardapio/abaCardapio.module.css'
import tabela from './tabelaProducao.module.css'
import botaoCss from '../../../componentes/Botao.module.css'

// M2 › Receitas (M2.4a, #1498). Por prato do cardápio ligado ao estoque: quanto rende e os insumos
// com quantidade e unidade. O custo por porção vem do EasyStok, com a unidade convertida (a receita
// pode pedir 1,2 kg de um molho que custa por grama). Na API "ficha técnica" é a nutricional; aqui
// é a receita. Gravar é do Gerente. D-M2-01 (#1499): o prato marcado baixa os insumos ao produzir.
// M1.4e (#1552): a receita pode render em porções ou em peso; em peso, a baixa acompanha o tamanho da porção.
// #2235 (banca A1-A3): todo prato do cardápio aparece; o ainda sem estoque é ligado ao salvar a receita.
// #3555: a lista traz venda, custo e margem (`dominio/analiseDeReceitas`), com resumo, busca, filtro e ordem.

function EditorReceita({ prato, aoSalvar, aoFechar, podeEditar, aviso, aoFecharAviso }) {
  const [detalhe, setDetalhe] = useState(null)
  const [insumos, setInsumos] = useState([])
  const [rendimento, setRendimento] = useState('')
  const [unidade, setUnidade] = useState('Un')
  const [linhas, setLinhas] = useState([])
  const [salvando, setSalvando] = useState(false)
  const [erro, setErro] = useState(null)
  const [tentativa, setTentativa] = useState(0)
  // A receita é lida uma vez, pelo produto que o prato tinha ao abrir. Se o salvar ligar o prato e
  // falhar, a lista relida traz o produto novo sem apagar o que já foi digitado aqui.
  const [produtoAoAbrir] = useState(prato.produtoId)

  useEffect(() => {
    let vivo = true
    const receita = produtoAoAbrir ? lerReceita(produtoAoAbrir) : Promise.resolve(receitaEmBranco({ nome: prato.nome }))
    Promise.all([receita, podeEditar ? lerInsumos() : []]).then(([d, i]) => {
      if (!vivo) return
      setDetalhe(d)
      setInsumos(i)
      setRendimento(String(d.rendimento))
      setUnidade(d.unidadeRendimento)
      setLinhas(d.linhas.map((l) => ({ ...l, quantidade: String(l.quantidade) })))
    }).catch((e) => { if (vivo) setErro(e.message) })
    return () => { vivo = false }
  }, [prato.sku, prato.nome, produtoAoAbrir, podeEditar, tentativa])

  if (erro) return <div className={css.aba} role="alert">
    <p className={css.descricao}>Não foi possível carregar a receita{podeEditar ? ' e os insumos' : ''}. {erro}</p>
    <div className={css.acoesReceita}>
      <Botao icone="refresh-cw" onClick={() => { setErro(null); setTentativa((n) => n + 1) }}>Tentar de novo</Botao>
      <Botao variante="texto" onClick={aoFechar}>Fechar receita</Botao>
    </div>
  </div>

  if (!detalhe) return <EsqueletoDeLista linhas={3} altura="calc(var(--toque) * 2)">Carregando a receita…</EsqueletoDeLista>

  if (!podeEditar) return (
    <section className={css.aba} aria-label={`Receita de ${prato.nome}`}>
      <p className={css.nome}>Rende {detalhe.rendimento} {detalhe.unidadeRendimento === 'Un' && Number(detalhe.rendimento) === 1 ? 'porção' : rotuloDoRendimento(detalhe.unidadeRendimento)}</p>
      {detalhe.linhas.length === 0 ? <p className={css.descricao}>Receita ainda sem insumos cadastrados.</p> : (
        <ul className={css.lista}>
          {detalhe.linhas.map((l) => <li key={l.insumoId} className={css.linha}>
            <span className={css.nome}>{l.insumo}</span>
            <span>{l.quantidade} {rotuloDaUnidade(l.unidade)}</span>
          </li>)}
        </ul>
      )}
      <Botao variante="texto" onClick={aoFechar}>Fechar receita</Botao>
    </section>
  )

  const mudar = (i, campo) => (e) => setLinhas((atual) => atual.map((l, j) => (j === i ? { ...l, [campo]: e.target.value } : l)))
  const salvar = (evento) => {
    evento.preventDefault()
    if (salvando) return
    setSalvando(true)
    Promise.resolve(aoSalvar(prato.produtoId, {
      rendimento, unidadeRendimento: unidade, unidadeMedidaBase: detalhe.unidadeMedidaBase, linhas,
    }, prato)).then((ok) => { if (ok !== false) aoFechar() }).finally(() => setSalvando(false))
  }
  // A receita que já rende em litro ou mililitro mantém a unidade dela na lista.
  const unidadesDoRendimento = UNIDADES_RENDIMENTO.some((u) => u.valor === unidade)
    ? UNIDADES_RENDIMENTO
    : [...UNIDADES_RENDIMENTO, { valor: unidade, rotulo: unidade || 'Conferir unidade do rendimento' }]
  const semInsumos = insumos.length === 0
  const orientacoes = orientacoesDaReceita({ prato, unidadeRendimento: unidade, linhas, insumos })
  const referencias = detalhe.linhas.filter((l) => !insumos.some((s) => s.id === l.insumoId))
    .map((l) => ({ id: l.insumoId, unidade: l.unidadeDoInsumo, custo: l.custoReferencia }))
  const custos = custoDoRascunho({ linhas, rendimento, unidadeRendimento: unidade }, [...insumos, ...referencias])
  const aplicarSugestao = (sugestao) => {
    const rascunho = rascunhoDaSugestao(sugestao, insumos)
    setRendimento(rascunho.rendimento); setUnidade(rascunho.unidadeRendimento); setLinhas(rascunho.linhas)
    aoFecharAviso()
  }

  return (
    <><PesquisaReceitaIa nome={prato.nome} aoAplicar={aplicarSugestao} disabled={salvando} />
    <form className={`${css.aba} ${css.editorReceita}`} onSubmit={salvar} aria-label={`Receita de ${prato.nome}`}>
      <div className={`${css.campos} ${css.rendimentoDaReceita}`}>
        <CampoTexto rotulo="Rendimento" dica={`Quanto a receita rende, em ${rotuloDoRendimento(unidade)}`}
          disabled={salvando} inputMode="decimal" value={rendimento} onChange={(e) => setRendimento(e.target.value)}
                onFocus={(e) => e.target.select()} />
        <CampoSelecao rotulo="Rende em" dica="Em peso, a baixa acompanha o tamanho da porção"
          disabled={salvando} value={unidade} onChange={(e) => setUnidade(e.target.value)}
          opcoes={unidadesDoRendimento} />
      </div>
      {orientacoes.map((texto) => <p key={texto} className={css.aviso}>{texto}</p>)}
      <section aria-label="Custo estimado do rascunho">
        <p className={css.descricao}>{custos.total == null ? 'Custo incompleto: escolha os insumos e confira as quantidades, unidades e custos cadastrados.' : `Custo estimado da receita: ${moeda(custos.total)}`}
          {custos.porRendimento != null && ` · ${moeda(custos.porRendimento)} por ${unidade === 'Un' ? 'porção' : rotuloDoRendimento(unidade)}`}</p>
      </section>
      <ul className={css.listaFormularios}>
        {linhas.map((l, i) => (
          <li key={`${l.insumoId}-${i}`} className={`${css.campos} ${css.formulario} ${css.linhaReceita}`}>
            <CampoSelecao disabled={salvando} rotulo={l.insumo && !l.insumoId ? `Insumo para ${l.insumo}` : 'Insumo'} value={l.insumoId} onChange={mudar(i, 'insumoId')}
              opcoes={[{ valor: '', rotulo: 'Escolha o insumo' }, ...insumos.map((s) => ({ valor: s.id, rotulo: s.nome })),
                ...(l.insumoId && !insumos.some((s) => s.id === l.insumoId) ? [{ valor: l.insumoId, rotulo: l.insumo }] : [])]} />
            <CampoTexto disabled={salvando} rotulo="Quantidade" inputMode="decimal" value={l.quantidade} onChange={mudar(i, 'quantidade')} />
            <CampoSelecao disabled={salvando} rotulo="Unidade" value={l.unidade} onChange={mudar(i, 'unidade')}
              opcoes={[{ valor: '', rotulo: 'Conferir unidade' }, ...UNIDADES_RECEITA.map((u) => ({ valor: u, rotulo: rotuloDaUnidade(u) }))]} />
            <div className={css.rodapeForm}>
              <span className={css.detalhe}>{custos.custos[i] == null ? 'Custo não conhecido' : `Custo estimado: ${moeda(custos.custos[i])}`}</span>
              <Botao variante="texto" icone="lixeira" disabled={salvando} aria-label={`Remover insumo ${i + 1} da receita`} onClick={() => setLinhas((atual) => atual.filter((_, j) => j !== i))}>Remover insumo</Botao>
            </div>
          </li>
        ))}
      </ul>
      {aviso && <p className={css.aviso} role="alert">
        Não foi possível salvar a receita. {aviso}
        {' '}<Botao variante="texto" onClick={aoFecharAviso}>Fechar aviso</Botao>
      </p>}
      {semInsumos && <p className={css.descricao}>Para montar a receita, cadastre primeiro os insumos.</p>}
      <div className={css.acoesReceita}>
        <Botao icone="plus" disabled={salvando} onClick={() => setLinhas((atual) => [...atual, { insumoId: '', quantidade: '', unidade: 'G', custo: null }])}>Mais um insumo</Botao>
        <Botao variante="texto" disabled={salvando} onClick={aoFechar}>Cancelar</Botao>
        {/* #2362: sem insumo, salvar não leva a nada; a ação principal é ir cadastrá-los. */}
        {semInsumos && <a className={`${botaoCss.botao} ${botaoCss.primario} ${css.linkBotao}`} href={hashDoModulo('producao', 'insumos')}>Cadastrar insumos</a>}
        <Botao tipo="submit" variante={semInsumos ? 'secundario' : 'primario'} icone="check" disabled={salvando}>{salvando ? 'Salvando…' : 'Salvar receita'}</Botao>
      </div>
    </form></>
  )
}

export function AbaReceitasApi() {
  const { acoes } = useAcessoModulos()
  const podeEditar = acoes.editarProducao === true
  const gestao = useReceitasApi()
  const [editando, setEditando] = useState(null)
  const [salvando, setSalvando] = useState(false)
  const [avisoDaEdicao, setAvisoDaEdicao] = useState(null)
  const avisoNoEditor = editando !== null && editando === avisoDaEdicao
  const progresso = progressoDasReceitas(gestao.receitas)
  const [vista, setVista] = useState(VISTA_INICIAL)
  const analises = analisarReceitas(gestao.receitas, gestao.cardapio.pratos)
  const resumo = resumoDasReceitas(analises)
  const visiveis = ordenarAnalises(filtrarAnalises(analises, vista), vista.ordem)
  const aberta = gestao.receitas.find((r) => r.sku === editando)
  const mudarVista = (mudanca) => setVista((atual) => ({ ...atual, ...mudanca }))

  const trocarEditor = (sku) => {
    setAvisoDaEdicao(null)
    setEditando(sku)
  }

  const salvarReceita = async (...args) => {
    gestao.fecharAviso()
    setAvisoDaEdicao(editando)
    setSalvando(true)
    try { return await gestao.salvar(...args) } finally { setSalvando(false) }
  }

  if (gestao.estado === 'carregando') return <EsqueletoDeLista linhas={5} altura="calc(var(--toque) * 2)">Carregando as receitas…</EsqueletoDeLista>
  if (gestao.estado === 'erro' && gestao.receitas.length === 0) {
    if (gestao.semLoja) {
      return <Vazio icone="cardapio" role="alert" titulo="As receitas esperam a loja online">A loja online desta empresa ainda não está ligada. Peça ao suporte do EasyStok para ligar.</Vazio>
    }
    return (
      <Vazio icone="alerta" role="alert" titulo="Não foi possível carregar as receitas"
        acao={<Botao icone="refresh-cw" onClick={gestao.recarregar}>Tentar de novo</Botao>}>
        {gestao.erro}
      </Vazio>
    )
  }

  return (
    <div className={css.aba}>
      {gestao.estado === 'erro' && <p className={css.aviso} role="alert">
        As receitas não foram atualizadas. A lista abaixo pode estar desatualizada. {gestao.erro}
        {' '}<Botao variante="texto" icone="refresh-cw" onClick={gestao.recarregar}>Recarregar receitas</Botao>
      </p>}
      {/* #3490: contagem e explicação na mesma linha: a lista começa mais alto. */}
      <p className={`${css.descricao} ${css.comContagem}`}>
        {progresso.total > 0 && <strong aria-live="polite">{textoDoProgresso(progresso)} </strong>}
        Monte a receita de cada prato do cardápio (rendimento e insumos) para calcular o custo por porção e poder baixar os insumos ao produzir.
        {resumo.receitasBase < resumo.total && ` ${resumo.receitasBase} ${resumo.receitasBase === 1 ? 'receita-base cobre' : 'receitas-base cobrem'} os ${resumo.total} pratos.`}
      </p>
      {gestao.cardapio.estado === 'erro' && gestao.receitas.length > 0 && <p className={css.aviso} role="alert">
        Preço e tamanho dos pratos não carregaram, e a venda e a margem podem faltar. {gestao.cardapio.erro}
        {' '}<Botao variante="texto" icone="refresh-cw" onClick={gestao.recarregarCardapio}>Tentar de novo</Botao>
      </p>}
      {!podeEditar && <p className={css.descricao}>Seu perfil permite apenas consultar as receitas.</p>}
      {gestao.aviso && !avisoNoEditor && (
        <p className={css.aviso} role="alert">
          {gestao.aviso} <Botao variante="texto" onClick={gestao.fecharAviso}>Fechar</Botao>
        </p>
      )}
      {gestao.receitas.length === 0 ? (
        <Vazio icone="nota" titulo="Nenhum prato no cardápio">
          Cadastre os pratos em <a className={css.link} href={hashDoModulo('cardapio', 'itens')}>Itens do cardápio</a> e volte para montar a receita de cada um.
        </Vazio>
      ) : (
        // #2439: tabela com os números alinhados em colunas. #3555: venda, custo e margem, com resumo e filtros acima.
        <div className={tabela.painel}>
          <ResumoDasReceitas resumo={resumo} aoAplicar={(mudanca) => setVista({ ...VISTA_INICIAL, ...mudanca })} />
          <FiltrosDasReceitas analises={analises} vista={vista} aoMudar={mudarVista} />
          {visiveis.length === 0 ? (
            <Vazio variante="linha" role="status" titulo="Nenhum prato com essa busca ou filtro."
              acao={<Botao variante="texto" icone="x" onClick={() => setVista(VISTA_INICIAL)}>Limpar busca e filtro</Botao>} />
          ) : (
            <div className={`${tabela.moldura} ${tabela.receitas}`}>
              <table className={tabela.tabela} aria-label="Receitas por prato">
                <thead><tr>
                  <th scope="col">Prato</th><th scope="col" className={tabela.numero}>Venda</th><th scope="col" className={tabela.numero}>Custo</th>
                  <th scope="col" className={tabela.numero} title="Preço de venda menos o custo dos insumos">Margem <span className={tabela.soInsumos}>(só insumos)</span></th>
                  <th scope="col" className={tabela.colunaAcoes}>Ações</th>
                </tr></thead>
                <tbody>
                  {visiveis.map((analise) => {
                    const r = analise.receita
                    return (
                      <tr key={r.sku}>
                        <CelulasDaAnalise analise={analise} cardapioPendente={gestao.cardapio.estado === 'carregando'} />
                        <td className={tabela.colunaAcoes}>
                          <div className={`${tabela.acoes} ${tabela.acoesFixas}`}>
                            {(podeEditar || temReceita(r)) && (
                              <Botao variante={podeEditar && r.sku === progresso.proximo ? 'primario' : 'secundario'} disabled={salvando}
                                icone={!podeEditar ? 'nota' : temReceita(r) ? 'lapis' : 'mais'} aria-haspopup="dialog"
                                aria-label={`${!podeEditar ? 'Ver receita' : temReceita(r) ? 'Editar receita' : 'Montar receita'} de ${r.nome}`}
                                onClick={() => trocarEditor(r.sku)}>
                                {!podeEditar ? 'Ver receita' : temReceita(r) ? 'Editar receita' : 'Montar receita'}
                              </Botao>
                            )}
                            {podeEditar && temReceita(r) && (
                              <Botao variante="texto" disabled={salvando} onClick={() => { setAvisoDaEdicao(null); gestao.marcarBaixa(r.produtoId, !r.baixaAutomatica) }}>
                                {r.baixaAutomatica ? 'Parar de baixar insumos' : 'Baixar insumos ao produzir'}
                              </Botao>
                            )}
                          </div>
                        </td>
                      </tr>
                    )
                  })}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}
      {/* #3555: uma janela só, fora da tabela: não herda o alinhamento da coluna de ações nem fecha com o filtro. */}
      {aberta && (
        <Modal key={aberta.sku} titulo={`Receita de ${aberta.nome}`} aoFechar={salvando ? undefined : () => trocarEditor(null)} largura="min(900px, calc(100vw - 24px))">
          <EditorReceita prato={aberta} aoSalvar={salvarReceita} aoFechar={() => trocarEditor(null)} podeEditar={podeEditar}
            aviso={avisoNoEditor ? gestao.aviso : null} aoFecharAviso={gestao.fecharAviso} />
        </Modal>
      )}
    </div>
  )
}
