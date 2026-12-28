import { useEffect, useRef, useState } from 'react'
import { BarraDeFiltros } from '../../../componentes/BarraDeFiltros'
import { Botao } from '../../../componentes/Botao'
import { BotaoIcone } from '../../../componentes/BotaoIcone'
import { CampoTexto } from '../../../componentes/Campo'
import { Explicacao } from '../../../componentes/Explicacao'
import { Pilula } from '../../../componentes/Pilula'
import { Vazio } from '../../../componentes/Vazio'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { useCatalogo } from '../../../aplicacao/contextos'
import { assinaturaDoPlano, comprasGuardadas, erroDasPorcoes, gerarCompras, guardarCompras, itensDeCompra, lerSugestao, levarParaProducao, motivosDosPendentes, planejar } from '../../../aplicacao/planejamento'
import { lerInsumos, rotuloDaUnidade } from '../../../aplicacao/insumos'
import { lojaDesligada } from '../../../aplicacao/planoDeSincronizacao'
import { hashDoModulo } from '../../../dominio/modulos'
import { moeda } from '../../../dominio/formato'
import css from '../cardapio/abaCardapio.module.css'
import tabela from './tabelaProducao.module.css'

// M2 › Planejamento (M2.5, #1502). O EasyStok sugere quanto produzir por prato até a data:
// mínimo + pedidos agendados + descoberto − saldo (D-M2-05). Ela muda as porções, calcula os
// insumos e as faltas (mesma conta da calculadora do PWA), gera a lista de compras e leva as
// porções para a Produção do dia. Nada aqui mexe no estoque.
const qtd = (n) => Number(n ?? 0).toLocaleString('pt-BR', { maximumFractionDigits: 3 })
// #2439: o saldo tem coluna própria; o apoio diz só de onde vem a sugestão.
const porQue = (p) => [
  p.sugestao > 0 ? `sugestão ${qtd(p.sugestao)}` : null,
  p.minimo ? `mínimo ${qtd(p.minimo)}` : null,
  p.agendados ? `${qtd(p.agendados)} ${p.agendados === 1 ? 'porção agendada' : 'porções agendadas'}` : null,
  p.descoberto ? `${qtd(p.descoberto)} ${p.descoberto === 1 ? 'porção vendida sem saldo' : 'porções vendidas sem saldo'}` : null,
].filter(Boolean).join(' · ').replace(/^./, (c) => c.toUpperCase())

export function AbaPlanejamentoApi({ aoAbrirAba } = {}) {
  const { cardapio } = useCatalogo()
  const [ate, setAte] = useState('')
  // #1510: a data que busca é só a que ela escolhe; a que vem da resposta só preenche o campo
  // (antes disparava uma 2ª busca que apagava as porções já editadas).
  const [consulta, setConsulta] = useState('')
  const [tentativa, setTentativa] = useState(0)
  const [carga, setCarga] = useState({ estado: 'carregando', erro: null })
  const [linhas, setLinhas] = useState([])
  const [plano, setPlano] = useState(null)
  const [aviso, setAviso] = useState(null)
  const [ocupado, setOcupado] = useState(false)
  // #1585: a última lista gerada, com as porções e a data que a pediram.
  const [compras, setCompras] = useState(comprasGuardadas)
  const atualizando = carga.estado === 'atualizando'
  const bloqueado = ocupado || carga.estado !== 'ok'
  // As ações ficam presas no pé: o resultado do cálculo nasce abaixo delas e a tela rola até ele.
  const resultado = useRef(null)
  useEffect(() => { if (plano) resultado.current?.scrollIntoView?.({ block: 'start', behavior: 'smooth' }) }, [plano])

  const consultar = (data) => {
    if (ocupado || atualizando) return
    setAte(data)
    setConsulta(data)
    setTentativa((t) => t + 1)
    setPlano(null)
    setAviso(null)
    setCarga({ estado: 'atualizando', erro: null })
  }

  const tentarNovamente = () => {
    setPlano(null)
    setCarga({ estado: linhas.length ? 'atualizando' : 'carregando', erro: null })
    setTentativa((t) => t + 1)
  }

  useEffect(() => {
    let vivo = true
    lerSugestao(consulta || null)
      .then((r) => {
        if (!vivo) return
        if (r.ate) setAte((atual) => atual || r.ate)
        setLinhas(r.pratos.map((p) => ({ ...p, porcoes: String(p.sugestao) })))
        setPlano(null)
        setCarga({ estado: 'ok', erro: null })
      })
      .catch((e) => { if (vivo) setCarga({ estado: 'erro', erro: e.message, semLoja: lojaDesligada(e) }) })
    return () => { vivo = false }
  }, [consulta, tentativa])

  // #1510: porção mudada invalida o cálculo; a lista de compras não sai com faltas antigas.
  const mudar = (sku) => (e) => {
    if (bloqueado) return
    setLinhas((atual) => atual.map((l) => (l.sku === sku ? { ...l, porcoes: e.target.value } : l)))
    setPlano(null)
  }

  // #2439: − e + mexem uma porção; o vazio ou o texto inválido conta como zero.
  const porcoesDe = (l) => Math.max(0, Number.parseInt(String(l.porcoes).trim(), 10) || 0)
  const somar = (sku, delta) => () => {
    if (bloqueado) return
    setLinhas((atual) => atual.map((l) => (l.sku === sku ? { ...l, porcoes: String(Math.max(0, porcoesDe(l) + delta)) } : l)))
    setPlano(null)
  }

  async function calcular() {
    if (bloqueado) return
    const erro = erroDasPorcoes(linhas)
    if (erro) { setAviso(erro); return }
    setOcupado(true)
    setAviso(null)
    try {
      setPlano(await planejar(linhas, cardapio ?? []))
    } catch (e) {
      setAviso(e.message)
    } finally {
      setOcupado(false)
    }
  }

  async function comprar() {
    if (bloqueado) return
    setOcupado(true)
    const cadastrados = await lerInsumos().catch(() => [])
    const itens = itensDeCompra(plano?.insumos ?? [], cadastrados)
    const r = await gerarCompras(itens, ate)
    setOcupado(false)
    if (r.ok) setCompras(guardarCompras(linhas, ate, { nome: r.nome, itens }))
    setAviso(r.ok ? `Lista "${r.nome ?? 'de compras'}" criada com ${r.itens} ${r.itens === 1 ? 'item' : 'itens'}.` : r.erro)
  }

  function lancar() {
    if (bloqueado) return
    if (levarParaProducao(linhas) === 0) { setAviso('Diga quantas porções de ao menos um prato.'); return }
    if (aoAbrirAba) aoAbrirAba('producao-do-dia')
    else window.location.hash = hashDoModulo('producao', 'producao')
  }

  if (carga.estado === 'carregando') return <EsqueletoDeLista linhas={4} altura="calc(var(--toque) * 2)">Calculando a sugestão…</EsqueletoDeLista>
  if (carga.estado === 'erro' && linhas.length === 0) return (
    <div className={css.aba}>
      {carga.semLoja
        ? <Vazio icone="cardapio" role="alert" titulo="O planejamento espera a loja online">A loja online desta empresa ainda não está ligada. Peça ao suporte do EasyStok para ligar.</Vazio>
        : <Vazio icone="alerta" role="alert" titulo="Não foi possível carregar a sugestão"
          acao={<Botao icone="refresh-cw" onClick={tentarNovamente}>Tentar de novo</Botao>}>{carga.erro}</Vazio>}
    </div>
  )

  const total = linhas.reduce((soma, l) => soma + porcoesDe(l), 0)

  // A lista já gerada vale enquanto as porções e a data forem as mesmas.
  const listaGerada = compras?.assinatura === assinaturaDoPlano(linhas, ate) ? compras : null

  return (
    <div className={css.aba}>
      {/* #2235 (banca A1 e A2): a data usa o mesmo campo das outras telas; a origem da sugestão fica no "?". */}
      <BarraDeFiltros>
        <CampoTexto tipo="date" rotulo="Pedidos até" disabled={ocupado || atualizando} value={ate} onChange={(e) => consultar(e.target.value)} />
        <Explicacao rotulo="Como a sugestão é calculada" alinhamento="esquerda">
          A sugestão soma os pedidos agendados até a data, o estoque mínimo e o que foi vendido sem saldo, e tira o que já está no estoque.
          Zero quer dizer que nada pede produção: o estoque cobre os pedidos e o mínimo, ou o prato não tem pedido nem mínimo cadastrado.
        </Explicacao>
      </BarraDeFiltros>
      {atualizando && <output className={css.descricao}>Atualizando a sugestão para a data escolhida…</output>}
      {carga.estado === 'erro' && <p className={css.aviso} role="alert">
        Não foi possível atualizar a sugestão. As porções abaixo são da consulta anterior. {carga.erro}
        {' '}<Botao icone="refresh-cw" onClick={tentarNovamente}>Tentar de novo</Botao>
      </p>}

      {linhas.length === 0 ? (
        <p className={css.descricao}>Registre a primeira produção em <a className={css.link} href={hashDoModulo('producao', 'producao')}>Produção do dia</a> para planejar os pratos.</p>
      ) : (
        // #2439: a quantidade fica na linha do prato, ao lado do saldo, com − e + para o ajuste de uma porção.
        <div className={`${tabela.moldura} ${tabela.solta}`}>
          <table className={`${tabela.tabela} ${tabela.densa} ${tabela.porcoes}`} aria-label="Porções por prato">
            <thead><tr><th scope="col">Prato</th><th scope="col" className={tabela.numero}>Saldo atual</th><th scope="col" className={tabela.colunaAcoes}>Porções a produzir</th></tr></thead>
            <tbody>
              {linhas.map((l) => (
                <tr key={l.sku}>
                  <td>
                    <span className={tabela.nome}>{l.nome}</span>
                    {porQue(l) && <span className={tabela.apoio}>{porQue(l)}</span>}
                  </td>
                  <td data-rotulo="Saldo atual" className={`${tabela.numero} ${tabela.valor}`}>{qtd(l.saldo)}</td>
                  <td data-rotulo="Porções a produzir" className={tabela.colunaAcoes}>
                    <div className={tabela.contador}>
                      <span className={tabela.rotuloDoContador} aria-hidden="true">Produzir</span>
                      <BotaoIcone tom="secundario" icone="menos" rotulo={`Tirar 1 porção de ${l.nome}`} disabled={bloqueado || porcoesDe(l) <= 0} onClick={somar(l.sku, -1)} />
                      <CampoTexto disabled={bloqueado} rotulo="Porções" rotuloOculto inputMode="numeric" aria-label={`Porções de ${l.nome}`} value={l.porcoes} onChange={mudar(l.sku)} />
                      <BotaoIcone tom="secundario" icone="mais" rotulo={`Somar 1 porção de ${l.nome}`} disabled={bloqueado} onClick={somar(l.sku, 1)} />
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {/* #2235 (banca A3) + #2439: total à esquerda, ações à direita, a principal por último; o erro aparece junto delas. */}
      <div className={tabela.rodapeDoPlano}>
        {aviso && <p className={css.aviso} role="alert">{aviso} <Botao variante="texto" onClick={() => setAviso(null)}>Fechar</Botao></p>}
        <div className={tabela.faixaDoPlano}>
          <p className={tabela.totalDoPlano}>{qtd(total)} {total === 1 ? 'porção' : 'porções'} <small>Calcular insumos não altera o estoque.</small></p>
          <div className={tabela.acoesDoPlano}>
            <Botao variante="secundario" icone="nota" onClick={calcular} disabled={bloqueado || linhas.length === 0}>Calcular insumos</Botao>
            <Botao variante="primario" icone="cooking-pot" onClick={lancar} disabled={bloqueado || linhas.length === 0}>Revisar na produção</Botao>
          </div>
        </div>
      </div>

      {plano && (
        <section ref={resultado} className={`${css.aba} ${tabela.resultadoDoPlano}`} aria-label="Insumos do planejamento">
          {plano.insumos.length === 0 ? (
            <p className={css.descricao}>Os pratos planejados não têm receita. Monte as <a className={css.link} href={hashDoModulo('producao', 'receitas')}>Receitas</a> para calcular os insumos.</p>
          ) : (
            <ul className={css.lista}>
              {plano.insumos.map((i) => (
                <li key={i.insumoId} className={css.linha}>
                  <div className={css.resumo}>
                    <span className={css.nome}>{i.nome}</span>
                    <span className={css.detalhe}>precisa {qtd(i.precisa)} {rotuloDaUnidade(i.unidade)} · tem {qtd(i.saldo)} {rotuloDaUnidade(i.unidadeSaldo)}{i.aviso ? ` · ${i.aviso}` : ''}</span>
                  </div>
                  <div className={css.estados}>
                    {i.falta > 0
                      ? <Pilula tom="aviso" fina>falta {qtd(i.falta)} {rotuloDaUnidade(i.unidade)}</Pilula>
                      : <Pilula tom="ok" fina>tem</Pilula>}
                    {i.custo != null && <span className={css.detalhe}>{moeda(i.custo)}</span>}
                  </div>
                </li>
              ))}
            </ul>
          )}
          {motivosDosPendentes(plano.pendentes, linhas).map((texto) => <p key={texto} className={css.descricao}>{texto}</p>)}
          <div className={css.topo}>
            {plano.custoTotal != null && <span className={css.detalhe}>Custo estimado {moeda(plano.custoTotal)}</span>}
            <Botao icone="shopping-cart" onClick={comprar} disabled={bloqueado || listaGerada !== null}>{listaGerada ? 'Lista de compras gerada' : 'Gerar lista de compras'}</Botao>
          </div>
          {listaGerada && (
            <section className={css.secao} aria-label="Lista de compras gerada">
              <h3 className={css.tituloSecao}>{listaGerada.nome ?? 'Lista de compras'}</h3>
              <ul className={css.lista}>
                {listaGerada.itens.map((i) => (
                  <li key={i.produtoId} className={css.linha}>
                    <div className={css.resumo}>
                      <span className={css.nome}>{i.texto}</span>
                      <span className={css.detalhe}>{i.categoria === 'Mínimo' ? 'repõe o mínimo' : 'falta para a produção'}</span>
                    </div>
                    <span className={css.preco}>{qtd(i.quantidade)} {rotuloDaUnidade(i.unidade)}</span>
                  </li>
                ))}
              </ul>
              <p className={css.descricao}>Para gerar outra lista, mude as porções ou a data.</p>
            </section>
          )}
        </section>
      )}
    </div>
  )
}
