import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { Botao } from '../../../componentes/Botao'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { CampoSelecao, CampoTexto } from '../../../componentes/Campo'
import { lerReceita, orientacoesDaReceita, receitaEmBranco, rotuloDoRendimento, UNIDADES_RENDIMENTO } from '../../../aplicacao/receitas'
import { criarGestaoInsumos, lerInsumos, rotuloDaUnidade } from '../../../aplicacao/insumos'
import { avisoDoNumero, custoDoRascunho, numeroDaReceita, quantidadeDaReceita, rascunhoDaSugestao } from '../../../aplicacao/calculosReceita'
import { copiaDaReceita, decisaoDaReceita, linhaVazia, receitasQueOEstoquePermite, unidadeAoEscolher, unidadesDaFamilia } from '../../../dominio/decisaoDaReceita'
import { decimalBr, moeda } from '../../../dominio/formato'
import { PesquisaReceitaIa } from './PesquisaProducao'
import { NovoInsumoDaReceita } from './NovoInsumoDaReceita'
import { DecisaoDaReceita } from './DecisaoDaReceita'
import css from '../cardapio/abaCardapio.module.css'

// #3556: a janela da receita de um prato. As contas são do domínio; aqui ficam o rascunho e o que se grava.
const INSUMO_NOVO = { nome: '', unidade: 'G', preco: '', quantidade: '', unidadeCompra: 'Kg', saldo: '', embalagem: false }

// A chave é da linha, e não do insumo: escolher o insumo não remonta a linha nem tira o foco.
let sequencia = 0
const comChave = (linha) => ({ ...linha, chave: `linha-${(sequencia += 1)}` })
const emBranco = () => comChave({ insumoId: '', quantidade: '', unidade: 'G', custo: null })
const noCampo = (linha) => comChave({ ...linha, quantidade: decimalBr(linha.quantidade) })
const naLinha = (chave, resto = 'select') => `[data-linha="${chave}"] ${resto}`
// O que conta como alteração: a linha pronta e vazia não conta.
const assinatura = (rendimento, unidade, linhas) => JSON.stringify([rendimento, unidade,
  linhas.filter((l) => !linhaVazia(l)).map((l) => [l.insumoId, l.insumo ?? '', l.quantidade, l.unidade])])

export function EditorReceita({
  prato, pratoDoCardapio, irmao, copiarAoAbrir = false, aoSalvar, aoFechar, aoProxima, podeEditar, aviso, aoFecharAviso,
  aoMudarRascunho, aoOcupar,
}) {
  const [detalhe, setDetalhe] = useState(null)
  const [insumos, setInsumos] = useState([])
  const [rendimento, setRendimento] = useState('')
  const [unidade, setUnidade] = useState('Un')
  const [linhas, setLinhas] = useState([])
  const [original, setOriginal] = useState('')
  const [salvando, setSalvando] = useState(false)
  const [erro, setErro] = useState(null)
  const [tentativa, setTentativa] = useState(0)
  const [novo, setNovo] = useState(null)
  const [erroDoNovo, setErroDoNovo] = useState(null)
  const [criando, setCriando] = useState(false)
  const [copiando, setCopiando] = useState(false)
  const [pedindoCopia, setPedindoCopia] = useState(false)
  const [notaDaCopia, setNotaDaCopia] = useState(null)
  // A receita é lida uma vez, pelo produto que o prato tinha ao abrir. Se o salvar ligar o prato e
  // falhar, a lista relida traz o produto novo sem apagar o que já foi digitado aqui.
  const [produtoAoAbrir] = useState(prato.produtoId)
  const [copiarDe] = useState(() => (copiarAoAbrir ? irmao : null))
  const raiz = useRef(null)
  // Seletor do campo que recebe o foco assim que aparecer na tela.
  const focoPedido = useRef(null)

  const aplicarCopia = (origem, de, lista) => {
    const copia = copiaDaReceita(origem, de.razao, lista)
    setRendimento(copia.rendimento); setUnidade(copia.unidadeRendimento); setLinhas(copia.linhas.map(comChave))
    setNotaDaCopia(`Copiado de ${de.nome}. Confira antes de salvar.${copia.comEmbalagem ? ' Confira a embalagem: ela não muda com o tamanho.' : ''}`)
  }

  useEffect(() => {
    let vivo = true
    const receita = produtoAoAbrir ? lerReceita(produtoAoAbrir) : Promise.resolve(receitaEmBranco({ nome: prato.nome }))
    const origem = copiarDe ? lerReceita(copiarDe.produtoId).catch((e) => ({ falha: e.message })) : null
    Promise.all([receita, podeEditar ? lerInsumos() : [], origem]).then(([d, i, o]) => {
      if (!vivo) return
      const lidas = d.linhas.map(noCampo)
      const iniciais = podeEditar && lidas.length === 0 ? [emBranco()] : lidas
      setDetalhe(d)
      setInsumos(i)
      setRendimento(decimalBr(d.rendimento))
      setUnidade(d.unidadeRendimento)
      setLinhas(iniciais)
      setOriginal(assinatura(decimalBr(d.rendimento), d.unidadeRendimento, iniciais))
      if (o && !o.falha) aplicarCopia(o, copiarDe, i)
      else {
        if (o) setNotaDaCopia(`Não foi possível copiar. ${o.falha}`)
        if (podeEditar && lidas.length === 0) focoPedido.current = i.length === 0 ? '[data-novo-insumo]' : naLinha(iniciais[0].chave)
      }
    }).catch((e) => { if (vivo) setErro(e.message) })
    return () => { vivo = false }
  }, [prato.sku, prato.nome, produtoAoAbrir, copiarDe, podeEditar, tentativa])

  useEffect(() => {
    const campo = focoPedido.current && raiz.current?.querySelector(focoPedido.current)
    if (!campo) return
    focoPedido.current = null
    campo.focus()
  })

  const novoDigitado = novo != null && [novo.nome, novo.preco, novo.quantidade, novo.saldo].some((v) => v.trim() !== '')
  const alterado = podeEditar && detalhe != null && (assinatura(rendimento, unidade, linhas) !== original || novoDigitado)
  const ocupado = criando || copiando
  // Layout, e não efeito comum: o Voltar logo depois de digitar já precisa achar o rascunho, senão fecha sem perguntar.
  useLayoutEffect(() => { aoMudarRascunho?.(alterado) }, [alterado, aoMudarRascunho])
  useLayoutEffect(() => { aoOcupar?.(ocupado) }, [ocupado, aoOcupar])

  if (erro) return <div className={css.aba} role="alert">
    <p className={css.descricao}>Não foi possível carregar a receita{podeEditar ? ' e os insumos' : ''}. {erro}</p>
    <div className={css.acoesReceita}>
      <Botao icone="refresh-cw" onClick={() => { setErro(null); setTentativa((n) => n + 1) }}>Tentar de novo</Botao>
      <Botao variante="texto" onClick={aoFechar}>Fechar receita</Botao>
    </div>
  </div>

  if (!detalhe) return <EsqueletoDeLista linhas={3} altura="calc(var(--toque) * 2)">Carregando a receita…</EsqueletoDeLista>

  if (!podeEditar) return (
    <section className={`${css.aba} ${css.leituraDaReceita}`} aria-label={`Receita de ${prato.nome}`}>
      <p className={css.nome}>Rende {decimalBr(detalhe.rendimento)} {detalhe.unidadeRendimento === 'Un' && Number(detalhe.rendimento) === 1 ? 'porção' : rotuloDoRendimento(detalhe.unidadeRendimento)}</p>
      {detalhe.linhas.length === 0 ? <p className={css.descricao}>Receita ainda sem insumos cadastrados.</p> : (
        <ul className={css.lista}>
          {detalhe.linhas.map((l) => <li key={l.insumoId} className={css.linha}>
            <span className={css.nome}>{l.insumo}</span>
            <span>{decimalBr(l.quantidade)} {rotuloDaUnidade(l.unidade)}</span>
          </li>)}
        </ul>
      )}
      <Botao variante="texto" onClick={aoFechar}>Fechar receita</Botao>
    </section>
  )

  // Insumo que saiu da lista segue com o custo e a unidade que a receita trouxe.
  const referencias = detalhe.linhas.filter((l) => !insumos.some((s) => s.id === l.insumoId))
    .map((l) => ({ id: l.insumoId, unidade: l.unidadeDoInsumo, custo: l.custoReferencia }))
  const conhecidos = [...insumos, ...referencias]
  const preenchidas = linhas.filter((l) => !linhaVazia(l))
  const custos = custoDoRascunho({ linhas: preenchidas, rendimento, unidadeRendimento: unidade }, conhecidos)
  const custoDa = new Map(preenchidas.map((l, i) => [l.chave, custos.custos[i]]))
  const estoque = receitasQueOEstoquePermite(preenchidas.map((l) => ({ ...l, quantidade: numeroDaReceita(l.quantidade) })), insumos)
  const decisao = decisaoDaReceita({
    prato: pratoDoCardapio, porcoes: prato.porcoes, linhas: preenchidas.length, rendimento: numeroDaReceita(rendimento),
    unidadeRendimento: unidade, custoTotal: custos.total, custoPorRendimento: custos.porRendimento,
  })
  const comEmbalagem = preenchidas.some((l) => insumos.find((s) => s.id === l.insumoId)?.embalagem)
  const orientacoes = orientacoesDaReceita({ prato, unidadeRendimento: unidade, linhas, insumos })
  // A receita que já rende em litro ou mililitro mantém a unidade dela na lista.
  const unidadesDoRendimento = UNIDADES_RENDIMENTO.some((u) => u.valor === unidade)
    ? UNIDADES_RENDIMENTO
    : [...UNIDADES_RENDIMENTO, { valor: unidade, rotulo: unidade || 'Conferir unidade do rendimento' }]
  const semInsumos = insumos.length === 0
  const parado = salvando || ocupado

  const mudar = (chave, campo) => (e) => {
    const valor = e.target.value
    setLinhas((atual) => atual.map((l) => {
      if (l.chave !== chave) return l
      if (campo !== 'insumoId') return { ...l, [campo]: valor }
      return { ...l, insumoId: valor, unidade: unidadeAoEscolher(insumos.find((s) => s.id === valor)?.unidade, l.unidade) }
    }))
  }
  const maisUm = () => {
    const linha = emBranco()
    focoPedido.current = naLinha(linha.chave)
    setLinhas((atual) => [...atual, linha])
  }
  // #4129: o aviso da recusa sai no rodapé, e o foco leva ao primeiro campo em dúvida.
  const salvar = (depois) => {
    if (salvando) return
    setSalvando(true)
    Promise.resolve(aoSalvar(prato.produtoId, {
      rendimento, unidadeRendimento: unidade, unidadeMedidaBase: detalhe.unidadeMedidaBase, linhas: preenchidas.length ? preenchidas : linhas,
    }, prato)).then((ok) => { if (ok !== false) depois(); else focoPedido.current = '[aria-invalid="true"]' }).finally(() => setSalvando(false))
  }
  // O Cancelar passa pela mesma pergunta do Esc: quem decide é a janela.
  const cancelar = (e) => e.currentTarget.closest('dialog').dispatchEvent(new Event('cancel', { cancelable: true }))
  const aplicarSugestao = (sugestao) => {
    const rascunho = rascunhoDaSugestao(sugestao, insumos)
    setRendimento(rascunho.rendimento); setUnidade(rascunho.unidadeRendimento); setLinhas(rascunho.linhas.map(comChave))
    setNotaDaCopia(null)
    aoFecharAviso()
  }
  const copiar = async () => {
    setPedindoCopia(false)
    setCopiando(true)
    try { aplicarCopia(await lerReceita(irmao.produtoId), irmao, insumos) }
    catch (e) { setNotaDaCopia(`Não foi possível copiar. ${e.message}`) }
    finally { setCopiando(false) }
  }

  const fecharNovo = () => { setNovo(null); focoPedido.current = '[data-novo-insumo]' }
  const criarInsumo = async () => {
    if (criando) return
    setCriando(true); setErroDoNovo(null)
    let lista = null, falha = null
    const ok = await criarGestaoInsumos({
      aoErro: (mensagem) => { falha = mensagem },
      recarregar: () => lerInsumos().then((lidos) => { lista = lidos }).catch(() => {}),
    }).criar(novo)
    setCriando(false)
    if (lista) setInsumos(lista)
    if (!ok) { setErroDoNovo(falha); return }
    const criado = lista?.find((s) => s.nome === novo.nome.trim() && !insumos.some((a) => a.id === s.id))
    if (!criado) { setErroDoNovo('O insumo foi criado, mas a lista não recarregou. Feche e abra a receita para usá-lo.'); return }
    // Entra na linha que pedia por ele, ou na primeira sem insumo; sem nenhuma, em uma linha nova.
    const livre = linhas.find((l) => !l.insumoId && l.insumo?.toLowerCase() === criado.nome.toLowerCase()) ?? linhas.find((l) => !l.insumoId)
    const alvo = livre ?? emBranco()
    const usar = (l) => (l.chave === alvo.chave ? { ...l, insumoId: criado.id, unidade: unidadeAoEscolher(criado.unidade, l.unidade) } : l)
    setLinhas((atual) => (livre ? atual : [...atual, alvo]).map(usar))
    focoPedido.current = naLinha(alvo.chave, 'input')
    setNovo(null)
  }

  return (
    <div ref={raiz}>
      <PesquisaReceitaIa nome={prato.nome} aoAplicar={aplicarSugestao} disabled={parado} />
      <form className={`${css.aba} ${css.editorReceita}`} onSubmit={(e) => { e.preventDefault(); salvar(aoFechar) }} aria-label={`Receita de ${prato.nome}`}>
        <div className={`${css.campos} ${css.rendimentoDaReceita}`}>
          <CampoTexto rotulo="Rendimento" erro={avisoDoNumero(rendimento)} dica={`Quanto a receita rende, em ${rotuloDoRendimento(unidade)}`}
            disabled={parado} inputMode="decimal" value={rendimento} onChange={(e) => setRendimento(e.target.value)}
                onFocus={(e) => e.target.select()} />
          <CampoSelecao rotulo="Rende em" dica="Em peso, a baixa acompanha o tamanho da porção"
            disabled={parado} value={unidade} onChange={(e) => setUnidade(e.target.value)}
            opcoes={unidadesDoRendimento} />
        </div>
        {orientacoes.map((texto) => <p key={texto} className={css.aviso}>{texto}</p>)}
        <section aria-label="Custo estimado do rascunho">
          <p className={css.descricao}>{custos.total == null ? 'Custo incompleto: escolha os insumos e confira as quantidades, unidades e custos cadastrados.' : `Custo estimado da receita: ${moeda(custos.total)}`}
            {custos.porRendimento != null && ` · ${moeda(custos.porRendimento)} por ${unidade === 'Un' ? 'porção' : rotuloDoRendimento(unidade)}`}</p>
        </section>
        {preenchidas.length > 0 && <p className={css.descricao}>{!estoque
          ? 'Sem o saldo de todos os insumos, não dá para dizer quantas receitas o estoque permite.'
          : `O estoque ${estoque.quantas === 0 ? 'não permite nenhuma receita' : `permite ${estoque.quantas} ${estoque.quantas === 1 ? 'receita' : 'receitas'}`} · limita: ${estoque.limitante}`}</p>}
        {notaDaCopia && <p className={css.aviso} role="status">{notaDaCopia}</p>}
        <ul className={css.listaFormularios}>
          {linhas.map((l, i) => {
            const insumo = insumos.find((s) => s.id === l.insumoId)
            const custo = custoDa.get(l.chave)
            return (
              <li key={l.chave} data-linha={l.chave} className={`${css.campos} ${css.formulario} ${css.linhaReceita}`}>
                <CampoSelecao disabled={parado} rotulo={l.insumo && !l.insumoId ? `Insumo para ${l.insumo}` : 'Insumo'} value={l.insumoId} onChange={mudar(l.chave, 'insumoId')}
                  opcoes={[{ valor: '', rotulo: 'Escolha o insumo' }, ...insumos.map((s) => ({ valor: s.id, rotulo: s.nome })),
                    ...(l.insumoId && !insumo ? [{ valor: l.insumoId, rotulo: l.insumo }] : [])]} />
                <CampoTexto disabled={parado} rotulo="Quantidade" erro={avisoDoNumero(l.quantidade)} inputMode="decimal" value={l.quantidade} onChange={mudar(l.chave, 'quantidade')} />
                <CampoSelecao disabled={parado} rotulo="Unidade" value={l.unidade} onChange={mudar(l.chave, 'unidade')}
                  opcoes={[...(l.unidade ? [] : [{ valor: '', rotulo: 'Conferir unidade' }]),
                    ...unidadesDaFamilia(conhecidos.find((s) => s.id === l.insumoId)?.unidade, l.unidade).map((u) => ({ valor: u, rotulo: rotuloDaUnidade(u) }))]} />
                <div className={css.rodapeForm}>
                  <span className={`${css.detalhe} ${css.numerosDaLinha}`}>
                    {!linhaVazia(l) && <span>{custo == null ? 'Custo não conhecido' : `Custo estimado: ${moeda(custo)}`}</span>}
                    {custo != null && custos.total > 0 && <span>{(custo / custos.total * 100).toLocaleString('pt-BR', { maximumFractionDigits: 1 })}% do custo</span>}
                    {insumo && <span>{Number.isFinite(insumo.saldo) ? `Em estoque: ${quantidadeDaReceita(insumo.saldo)} ${rotuloDaUnidade(insumo.unidade)}` : 'Saldo não conhecido'}</span>}
                  </span>
                  <Botao variante="texto" icone="lixeira" disabled={parado} aria-label={`Remover insumo ${i + 1} da receita`} onClick={() => setLinhas((atual) => atual.filter((x) => x.chave !== l.chave))}>Remover insumo</Botao>
                </div>
              </li>
            )
          })}
        </ul>
        {semInsumos && <p className={css.descricao}>Nenhum insumo cadastrado ainda. Crie o primeiro aqui para montar a receita.</p>}
        <div className={css.acoesDosInsumos}>
          <Botao icone="plus" disabled={parado} onClick={maisUm}>Mais um insumo</Botao>
          {/* #2362: sem insumo, salvar não leva a nada; a ação principal é criar um, aqui mesmo. */}
          {!novo && <Botao data-novo-insumo variante={semInsumos ? 'primario' : 'secundario'} disabled={parado}
            onClick={() => { setNovo(INSUMO_NOVO); setErroDoNovo(null); focoPedido.current = '[data-grupo-novo] input' }}>Novo insumo</Botao>}
          {irmao && <Botao variante="texto" disabled={parado} onClick={() => { if (preenchidas.length > 0 || alterado) setPedindoCopia(true); else copiar() }}>
            {copiando ? 'Copiando…' : `Copiar de ${irmao.tamanho}`}</Botao>}
        </div>
        {pedindoCopia && <div className={`${css.aviso} ${css.acoesDosInsumos}`} role="alert">
          <span>Substituir o rascunho pela receita de {irmao.nome}?</span>
          <Botao onClick={copiar}>Substituir</Botao>
          <Botao variante="texto" onClick={() => setPedindoCopia(false)}>Manter o rascunho</Botao>
        </div>}
        {novo && <NovoInsumoDaReceita campos={novo} erro={erroDoNovo} criando={criando}
          aoMudar={(mudanca) => setNovo((atual) => ({ ...atual, ...mudanca }))} aoCriar={criarInsumo} aoCancelar={fecharNovo} />}
        <DecisaoDaReceita decisao={decisao} rateada={comEmbalagem && unidade !== 'Un' ? (unidade === 'L' || unidade === 'Ml' ? 'volume' : 'peso') : null}
          aviso={aviso && <p className={css.aviso} role="alert">
            Não foi possível salvar a receita. {aviso}
            {' '}<Botao variante="texto" onClick={aoFecharAviso}>Fechar aviso</Botao>
          </p>}
          cancelar={<Botao variante="texto" disabled={parado} onClick={cancelar}>Cancelar</Botao>}
          proxima={aoProxima && <Botao disabled={parado} onClick={() => salvar(aoProxima)}>Salvar e montar a próxima</Botao>}
          salvar={<Botao tipo="submit" variante={semInsumos ? 'secundario' : 'primario'} icone="check" disabled={parado}>{salvando ? 'Salvando…' : 'Salvar receita'}</Botao>} />
      </form>
    </div>
  )
}
