import { useEffect, useState } from 'react'
import { Bloco } from '../../componentes/Bloco'
import { Botao } from '../../componentes/Botao'
import { CampoSelecao, CampoTexto } from '../../componentes/Campo'
import { Icone } from '../../componentes/Icone'
import { dataIsoNoFuso, somarDiasIso } from '../../dominio/formato'
import { janelaRecolhidaDePadrao, resumoDaJanela } from '../../dominio/ficha'
import { dataLimpaAJanela, dataNoCampo } from '../../dominio/novoPedido'
import { useAcoes } from '../../aplicacao/contextos'
import { useReagendamentoPedido } from '../../aplicacao/useReagendamentoPedido'
import { EscolhaJanelaPedido } from '../../componentes/EscolhaJanelaPedido'
import css from './ficha.module.css'


// Rascunho escolhe a janela localmente; pedido criado troca a vaga no servidor (M3.4).
// Ambos usam vagas da vitrine que respeitam o prazo de preparo (S16).
// `compacto` (#3537 F17): data e janela lado a lado, com a janela num campo só; a altura não muda com o número de janelas.
export function SeletorJanelaApi({ pedido, editavel, aoEscolher, dataInicial = '', aoLerJanelas, compacto = false }) {
  if (pedido.pedidoId) return <ReagendamentoPedido key={pedido.pedidoId} pedidoId={pedido.pedidoId} aoEscolher={aoEscolher} />
  return <EscolhaRascunho pedido={pedido} editavel={editavel} aoEscolher={aoEscolher} dataInicial={dataInicial} aoLerJanelas={aoLerJanelas} compacto={compacto} />
}

function ReagendamentoPedido({ pedidoId, aoEscolher }) {
  const campos = useReagendamentoPedido(pedidoId, aoEscolher)
  // #1697: pedido criado já tem a vaga; o formulário de troca abre pelo título, que mostra a atual.
  return <Bloco titulo="Janela de entrega" chave="janela-pedido" recolhidoDePadrao={janelaRecolhidaDePadrao(campos)} resumo={resumoDaJanela(campos)}><EscolhaJanelaPedido {...campos} /></Bloco>
}

function EscolhaRascunho({ pedido, editavel, aoEscolher, dataInicial, aoLerJanelas, compacto }) {
  const { carregarJanelasComanda } = useAcoes()
  const [janelas, setJanelas] = useState(null)
  // F10d4: na recarga a lista antiga fica no lugar (aria-busy) para o foco não cair no corpo da página.
  const [lendo, setLendo] = useState(true)
  const [erro, setErro] = useState(null)
  // #3537: `null` = o campo mostra a data da janela escolhida; texto digitado (inclusive vazio) fica aqui à parte.
  const [data, setData] = useState(dataInicial || null)
  // F17: no campo único a seta do teclado já escolhe; a escolha feita nele não troca a busca, senão a lista encolhe ao dia.
  const [escolhaNoCampo, setEscolhaNoCampo] = useState(null)
  const dataBusca = !data && escolhaNoCampo && escolhaNoCampo.id === pedido.janela
    ? escolhaNoCampo.busca
    : dataNoCampo(data ?? '', pedido.janela)
  // #1761: "Janelas não carregaram" não tinha como tentar de novo sem mexer no dia.
  const [naoCarregou, setNaoCarregou] = useState(false)
  const [tentativa, setTentativa] = useState(0)
  const [hoje] = useState(() => dataIsoNoFuso(Date.now()))
  // Recarrega quando muda o que entra no prazo (os itens), não a cada quantidade.
  const skus = [...new Set(pedido.itens.map((l) => l.sku))].sort().join(',')

  useEffect(() => {
    let vivo = true
    setLendo(true)
    setErro(null)
    setNaoCarregou(false)
    aoLerJanelas?.([])
    carregarJanelasComanda(skus ? skus.split(',') : [], dataBusca)
      .then((lidas) => {
        if (!vivo) return
        setLendo(false)
        setJanelas(lidas.janelas)
        aoLerJanelas?.(lidas.janelas)
        setErro(lidas.lojaDisponivel ? null : 'A empresa não tem vitrine ativa para entrega.')
      })
      .catch((e) => { if (vivo) { setLendo(false); setJanelas(null); setErro(`Janelas não carregaram: ${e.message}`); setNaoCarregou(true) } })
    return () => { vivo = false }
  }, [skus, dataBusca, carregarJanelasComanda, aoLerJanelas, tentativa])

  // #1686 (item 9): o motivo "Escolha a janela" da barra traz o foco para cá (a primeira vaga).
  return (
    <div data-campo-ficha="janela" className={css.contents}>
    <Bloco titulo="Janela de entrega">
      <div className={compacto ? css.janelaCompacta : css.contents}>
      <CampoTexto rotulo="Ver janelas do dia" tipo="date" value={data ?? dataNoCampo('', pedido.janela)} disabled={!editavel}
        min={hoje} max={somarDiasIso(hoje, 14)}
        onChange={(e) => {
          const nova = e.target.value
          setData(nova)
          // Só outra data completa desfaz a janela escolhida; digitando o ano, a escolha fica.
          if (dataLimpaAJanela(nova, pedido.janela)) aoEscolher(null)
        }} />
      {compacto && janelas?.length > 0 && (
        <CampoSelecao rotulo="Dia e horário" data-foco-preferido aria-busy={lendo} disabled={!editavel}
          value={janelas.some((j) => j.id === pedido.janela) ? pedido.janela : ''}
          opcoes={[{ valor: '', rotulo: 'Selecione', desabilitada: true },
            ...janelas.map((j) => ({ valor: j.id, rotulo: `${j.rotulo} (${j.vagas} ${j.vagas === 1 ? 'vaga' : 'vagas'})` }))]}
          onChange={(e) => {
            if (lendo) return
            setEscolhaNoCampo({ id: e.target.value, busca: dataBusca })
            aoEscolher(e.target.value)
          }} />
      )}
      </div>
      {(janelas === null || lendo) && !erro && <p className={css.corpoBloco}>Carregando janelas…</p>}
      {janelas?.length === 0 && !erro && !lendo && (
        <p className={css.corpoBloco}>Nenhuma janela com vaga no prazo dos itens. Escolha outro dia.</p>
      )}
      {!compacto && janelas?.length > 0 && (
        <ul className={css.janelas} data-foco-preferido aria-busy={lendo}>
          {janelas.map((janela) => {
            const escolhida = pedido.janela === janela.id
            return (
              <li key={janela.id} className={css.janela}>
                <button
                  type="button"
                  className={css.escolhaJanela}
                  aria-pressed={escolhida}
                  disabled={!editavel}
                  onClick={() => { if (!lendo) aoEscolher(janela.id) }}
                >
                  <span className={css.faixaJanela}>
                    {janela.rotulo}
                    {escolhida && <Icone nome="check" rotulo="Janela escolhida" />}
                  </span>
                  <span className={css.vagas}>
                    {janela.vagas} {janela.vagas === 1 ? 'vaga livre' : 'vagas livres'} de {janela.capacidade}
                  </span>
                </button>
              </li>
            )
          })}
        </ul>
      )}
      {erro && <output className={css.avisoErro} role="alert">{erro}</output>}
      {naoCarregou && <Botao onClick={() => setTentativa((t) => t + 1)}>Tentar de novo</Botao>}
    </Bloco>
    </div>
  )
}
