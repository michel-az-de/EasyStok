import { useEffect, useId, useRef, useState } from 'react'
import { Botao } from '../../../componentes/Botao'
import { CampoTexto } from '../../../componentes/Campo'
import { Modal } from '../../../componentes/Modal'
import { pesquisarReceitaIa } from '../../../aplicacao/calculosReceita'
import { combinarSinais } from '../../../aplicacao/sinais'
import { algumPassaDoLimite } from '../../../componentes/limiteDoCampo'
import { decimalBr } from '../../../dominio/formato'
import css from './pesquisaProducao.module.css'
// #2792: o limite de 100 (espelha o servidor) vira aviso no campo e trava o Buscar, em vez de cortar o texto colado.

function Fontes({ fontes }) {
  return <ul className={css.fontes}>{fontes.map((fonte) => <li key={fonte.url}><a href={fonte.url} target="_blank" rel="noopener noreferrer">{fonte.titulo}</a> · consultada em {new Date(fonte.consultadaEm).toLocaleDateString('pt-BR')}</li>)}</ul>
}

export function PesquisaReceitaIa({ nome, aoAplicar, disabled }) {
  const [aberto, setAberto] = useState(false)
  return <><Botao icone="lupa" aria-haspopup="dialog" disabled={disabled} onClick={() => setAberto(true)}>Buscar receita</Botao>
    {aberto && <ModalPesquisaReceita nome={nome} aoAplicar={(sugestao) => { aoAplicar(sugestao); setAberto(false) }} aoFechar={() => setAberto(false)} />}
  </>
}

function ModalPesquisaReceita({ nome, aoAplicar, aoFechar }) {
  const [termo, setTermo] = useState(nome)
  const [resultado, setResultado] = useState(null)
  const [erro, setErro] = useState(null)
  const [ocupado, setOcupado] = useState(false)
  const controle = useRef(null)
  const formId = useId()
  useEffect(() => () => controle.current?.abort(), [])
  const pesquisar = async (evento) => {
    evento.preventDefault()
    evento.stopPropagation()
    if (controle.current) return
    const atual = new AbortController()
    controle.current = atual
    setOcupado(true); setResultado(null); setErro(null)
    try {
      const dados = await pesquisarReceitaIa(termo.trim(), combinarSinais([atual.signal, AbortSignal.timeout(90000)]))
      if (!atual.signal.aborted) setResultado(dados)
    } catch (e) { if (!atual.signal.aborted) setErro(e.message) }
    finally { if (!atual.signal.aborted) { controle.current = null; setOcupado(false) } }
  }
  return <Modal titulo="Buscar receita" aoFechar={aoFechar} largura="min(900px, calc(100vw - 24px))" rodape={<>
    <Botao onClick={aoFechar}>Cancelar</Botao>
    <Botao tipo="submit" form={formId} disabled={ocupado || termo.trim().length < 3 || algumPassaDoLimite([termo, 100])}>{ocupado ? 'Buscando…' : 'Buscar'}</Botao>
    {resultado && <Botao variante="primario" onClick={() => aoAplicar(resultado)}>Aplicar ao rascunho</Botao>}
  </>}>
    <form id={formId} onSubmit={pesquisar}><CampoTexto rotulo="Nome para buscar" value={termo} limite={100} disabled={ocupado} onChange={(e) => { setTermo(e.target.value); setResultado(null) }} /></form>
    <p>A IA busca no Livro de receitas do Wikilivros. Aplicar substitui os insumos do rascunho; a receita só é gravada em Salvar receita.</p>
    {erro && <p role="alert">{erro}</p>}
    {resultado && <section aria-label="Receita sugerida">
      <p>Rendimento: {resultado.rendimento == null ? 'não informado pela fonte' : `${decimalBr(resultado.rendimento)} ${resultado.unidadeRendimento ?? '(unidade a conferir)'}`}</p>
      <ul className={css.ingredientes}>{resultado.linhas.map((linha, indice) => <li key={indice}><strong>{linha.nome}</strong> · {linha.quantidade == null ? 'quantidade a conferir' : decimalBr(linha.quantidade)} {linha.unidade ?? 'unidade a conferir'}</li>)}</ul>
      <p>{resultado.observacoes}</p>
      <p>Vincule cada ingrediente ao seu insumo e confira as medidas. Custo, estoque e validade usam os seus cadastros.</p>
      <Fontes fontes={resultado.fontes} />
      <p>Referências públicas do Wikilivros, sob licença <a href="https://creativecommons.org/licenses/by-sa/4.0/" target="_blank" rel="noopener noreferrer">CC BY-SA</a>.</p>
    </section>}
  </Modal>
}
