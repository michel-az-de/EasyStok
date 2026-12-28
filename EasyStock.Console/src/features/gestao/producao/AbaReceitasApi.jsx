import { useState } from 'react'
import { Modal } from '../../../componentes/Modal'
import { Botao } from '../../../componentes/Botao'
import { TopoDaTela } from '../../../componentes/TopoDaTela'
import { BotaoIcone } from '../../../componentes/BotaoIcone'
import { MenuDeAcoes } from '../../../componentes/MenuDeAcoes'
import { Explicacao } from '../../../componentes/Explicacao'
import { Vazio } from '../../../componentes/Vazio'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { ligarVoltarDaJanela } from '../../../aplicacao/historicoDaJanela'
import { useReceitasApi } from '../../../aplicacao/useReceitasApi'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { progressoDasReceitas, temReceita, textoDoProgresso } from '../../../aplicacao/receitas'
import { EditorReceita } from './EditorReceita'
import { useVistaDasReceitas } from './useVistaDasReceitas'
import { CelulasDaAnalise, FiltrosDasReceitas, ResumoDasReceitas } from './PainelDasReceitas'
import { analisarReceitas, filtrarAnalises, ordenarAnalises, resumoDasReceitas, VISTA_INICIAL } from '../../../dominio/analiseDeReceitas'
import { irmaoParaCopiar, proximoSemReceita } from '../../../dominio/decisaoDaReceita'
import { hashDoModulo } from '../../../dominio/modulos'
import css from '../cardapio/abaCardapio.module.css'
import tabela from './tabelaProducao.module.css'

// M2 › Receitas (M2.4a, #1498). Por prato do cardápio ligado ao estoque: quanto rende e os insumos
// com quantidade e unidade. O custo por porção vem do EasyStok, com a unidade convertida (a receita
// pode pedir 1,2 kg de um molho que custa por grama). Na API "ficha técnica" é a nutricional; aqui
// é a receita. Gravar é do Gerente. D-M2-01 (#1499): o prato marcado baixa os insumos ao produzir.
// M1.4e (#1552): a receita pode render em porções ou em peso; em peso, a baixa acompanha o tamanho da porção.
// #2235 (banca A1-A3): todo prato do cardápio aparece; o ainda sem estoque é ligado ao salvar a receita.
// #3555: a lista traz venda, custo e margem (`dominio/analiseDeReceitas`), com resumo, busca, filtro e ordem.
// #3556: a janela é o `EditorReceita`; o Voltar do navegador a fecha e a lista guarda a vista no histórico.

export function AbaReceitasApi() {
  const { acoes } = useAcessoModulos()
  const podeEditar = acoes.editarProducao === true
  const gestao = useReceitasApi()
  const [editando, setEditando] = useState(null)
  const [salvando, setSalvando] = useState(false)
  const [avisoDaEdicao, setAvisoDaEdicao] = useState(null)
  const avisoNoEditor = editando !== null && editando === avisoDaEdicao
  const progresso = progressoDasReceitas(gestao.receitas)
  const [copiarAoAbrir, setCopiarAoAbrir] = useState(false)
  const [alterado, setAlterado] = useState(false)
  const [ocupado, setOcupado] = useState(false)
  const [vista, setVista, raiz] = useVistaDasReceitas({
    pronta: gestao.estado !== 'carregando' && gestao.cardapio.estado !== 'carregando', comJanela: editando !== null,
  })
  const analises = analisarReceitas(gestao.receitas, gestao.cardapio.pratos)
  const resumo = resumoDasReceitas(analises)
  const visiveis = ordenarAnalises(filtrarAnalises(analises, vista), vista.ordem)
  const aberta = gestao.receitas.find((r) => r.sku === editando)
  const mudarVista = (mudanca) => setVista((atual) => ({ ...atual, ...mudanca }))

  const irmaoDe = (sku) => irmaoParaCopiar(sku, gestao.receitas, gestao.cardapio.pratos)
  const proxima = aberta ? proximoSemReceita(gestao.receitas, aberta.sku) : null

  const trocarEditor = (sku, copiar = false) => {
    setAvisoDaEdicao(null)
    setAlterado(false)
    setOcupado(false)
    setCopiarAoAbrir(copiar)
    setEditando(sku)
  }

  const salvarReceita = async (...args) => {
    gestao.fecharAviso()
    setAvisoDaEdicao(editando)
    setSalvando(true)
    try { return await gestao.salvar(...args) } finally { setSalvando(false) }
  }

  const topo = (
    <TopoDaTela titulo="Receitas">
      <BotaoIcone rotulo="Atualizar" icone="refresh-cw" onClick={() => { gestao.recarregar(); gestao.recarregarCardapio() }} />
      <Explicacao rotulo="Para que serve a receita">
        Monte a receita de cada prato do cardápio (rendimento e insumos) para calcular o custo por porção e poder baixar os insumos ao produzir.
      </Explicacao>
    </TopoDaTela>
  )
  // A busca, a ordem e os filtros já aparecem na abertura: quem sabe o prato não espera a lista.
  if (gestao.estado === 'carregando') {
    return (
      <div className={css.aba}>
        {topo}
        <div className={tabela.painel}>
          <FiltrosDasReceitas analises={[]} semContagem vista={vista} aoMudar={mudarVista} />
          <EsqueletoDeLista linhas={5} altura="calc(var(--toque) * 2)">Carregando as receitas…</EsqueletoDeLista>
        </div>
      </div>
    )
  }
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
    <div className={css.aba} ref={raiz}>
      {gestao.estado === 'erro' && <p className={css.aviso} role="alert">
        As receitas não foram atualizadas. A lista abaixo pode estar desatualizada. {gestao.erro}
        {' '}<Botao variante="texto" icone="refresh-cw" onClick={gestao.recarregar}>Recarregar receitas</Botao>
      </p>}
      {topo}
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
        <Vazio icone="panela" titulo="Nenhum prato no cardápio">
          Cadastre os pratos em <a className={css.link} href={hashDoModulo('cardapio', 'itens')}>Itens do cardápio</a> e volte para montar a receita de cada um.
        </Vazio>
      ) : (
        // #2439: tabela com os números alinhados em colunas. #3555: venda, custo e margem, com resumo e filtros acima.
        <div className={tabela.painel}>
          {/* #3490: o andamento é anunciado; na tela, o resumo já mostra o número. */}
          <div className={tabela.faixaDoResumo}>
            {/* Sem nenhuma receita o resumo só mostraria zero. */}
            {resumo.comReceita > 0 && <ResumoDasReceitas resumo={resumo} aoAplicar={(mudanca) => setVista({ ...VISTA_INICIAL, ...mudanca })} />}
            <p className={`${css.descricao} ${css.comContagem} ${resumo.receitasBase < resumo.total ? '' : tabela.soLeitor}`}>
              {progresso.total > 0 && <strong className={tabela.soLeitor} aria-live="polite">{textoDoProgresso(progresso)} </strong>}
              {resumo.receitasBase < resumo.total && `${resumo.receitasBase} ${resumo.receitasBase === 1 ? 'receita-base cobre' : 'receitas-base cobrem'} os ${resumo.total} pratos.`}
            </p>
          </div>
          <FiltrosDasReceitas analises={analises} vista={vista} aoMudar={mudarVista} />
          {visiveis.length === 0 ? (
            <Vazio variante="linha" role="status" titulo="Nenhum prato com essa busca ou filtro."
              acao={<Botao variante="texto" icone="x" onClick={() => setVista(VISTA_INICIAL)}>Limpar busca e filtro</Botao>} />
          ) : (
            <div className={`${tabela.moldura} ${tabela.solta} ${tabela.receitas}`}>
              <table className={`${tabela.tabela} ${tabela.cabecaDiscreta}`} aria-label="Receitas por prato">
                <thead><tr>
                  <th scope="col">Prato</th><th scope="col" className={tabela.numero}>Venda</th><th scope="col" className={tabela.numero}>Custo</th>
                  <th scope="col" className={tabela.numero} title="Preço de venda menos o custo dos insumos">Margem <span className={tabela.soInsumos}>(só insumos)</span></th>
                  <th scope="col" className={tabela.colunaAcoes}>Ações</th>
                </tr></thead>
                <tbody>
                  {visiveis.map((analise) => {
                    const r = analise.receita
                    const irmao = podeEditar && !temReceita(r) ? irmaoDe(r.sku) : null
                    return (
                      <tr key={r.sku}>
                        <CelulasDaAnalise analise={analise} cardapioPendente={gestao.cardapio.estado === 'carregando'} />
                        <td className={tabela.colunaAcoes}>
                          <div className={tabela.acoes}>
                            {/* #3556: o prato sem receita com outro tamanho já montado oferece a cópia ao lado de "Montar receita". */}
                            {irmao && <button type="button" className={tabela.copiar} aria-haspopup="dialog" disabled={salvando}
                              aria-label={`Copiar de ${irmao.tamanho} para ${analise.nome}`} onClick={() => trocarEditor(r.sku, true)}>Copiar de {irmao.tamanho}</button>}
                            {temReceita(r) ? (
                              <BotaoIcone rotulo={`${podeEditar ? 'Editar receita' : 'Ver receita'} de ${r.nome}`} dica={podeEditar ? 'Editar receita' : 'Ver receita'}
                                disabled={salvando} icone={podeEditar ? 'lapis' : 'nota'} aria-haspopup="dialog" onClick={() => trocarEditor(r.sku)} />
                            ) : podeEditar && (
                              <Botao icone="mais" aria-label={`Montar receita de ${r.nome}`} disabled={salvando} aria-haspopup="dialog" onClick={() => trocarEditor(r.sku)}>Montar</Botao>
                            )}
                            {podeEditar && temReceita(r)
                              ? <MenuDeAcoes rotulo={`Mais opções de ${r.nome}`} itens={[{
                                chave: 'baixa', icone: 'package', desabilitado: salvando,
                                rotulo: r.baixaAutomatica ? 'Parar de baixar insumos' : 'Baixar insumos ao produzir',
                                aoEscolher: () => { setAvisoDaEdicao(null); gestao.marcarBaixa(r.produtoId, !r.baixaAutomatica) },
                              }]} />
                              : podeEditar && <span className={tabela.vaga} aria-hidden="true" />}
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
        <Modal titulo={`Receita de ${aberta.nome}`} aoFechar={salvando || ocupado ? undefined : () => trocarEditor(null)}
          confirmarDescarte={alterado} voltarFecha={ligarVoltarDaJanela} largura="min(900px, calc(100vw - 24px))">
          <EditorReceita key={aberta.sku} prato={aberta} aoSalvar={salvarReceita} aoFechar={() => trocarEditor(null)} podeEditar={podeEditar}
            pratoDoCardapio={gestao.cardapio.pratos.find((p) => p.sku === aberta.sku)} irmao={podeEditar ? irmaoDe(aberta.sku) : null}
            copiarAoAbrir={copiarAoAbrir} aoProxima={podeEditar && proxima ? () => trocarEditor(proxima) : null}
            aviso={avisoNoEditor ? gestao.aviso : null} aoFecharAviso={gestao.fecharAviso} aoMudarRascunho={setAlterado} aoOcupar={setOcupado} />
        </Modal>
      )}
    </div>
  )
}
