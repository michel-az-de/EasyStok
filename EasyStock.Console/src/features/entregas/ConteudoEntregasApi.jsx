import { useEffect, useId, useMemo, useRef, useState } from 'react'
import { Botao } from '../../componentes/Botao'
import { Icone } from '../../componentes/Icone'
import { CampoArea, CampoSelecao, CampoTexto } from '../../componentes/Campo'
import { EsqueletoDeLista } from '../../componentes/Esqueleto'
import { Pilula } from '../../componentes/Pilula'
import { TopoDaTela } from '../../componentes/TopoDaTela'
import { hashDoModulo } from '../../dominio/modulos'
import { useEntregasApi } from '../../aplicacao/useEntregasApi'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { podeAjustarEntrega } from '../../dominio/acessoModulos'
import { chaveDaEntrega, chaveDaSaida } from '../../aplicacao/envioComDesfazer'
import { DesfazerComPrazo } from '../../componentes/DesfazerComPrazo'
import { METODOS_NA_PORTA, metodoSugeridoNaPorta } from '../../aplicacao/recebimentoNaEntrega'
import {
  EMPRESAS_ENTREGADOR, ENTREGA_PROPRIA, TIPOS_ENTREGADOR, confirmacaoDaRecusa, motivoDaAprovacao, motivoDeSaida,
  opcoesDeEntregador, paineisDeEntregas, rotuloSituacaoViagem, situacaoDaLista, viagensConcluidasNoDia,
} from '../../dominio/entregasApi'
import { horaCurta, moeda } from '../../dominio/formato'
import { algumPassaDoLimite } from '../../componentes/limiteDoCampo'
import { nomeDoPedido } from '../../dominio/pedido'
import { paradaDaViagem, roteiroDoDia, trocoDaPorta } from '../../dominio/roteiroDoDia'
import { CadastroEntregaApi } from './CadastroEntregaApi'
import { CorridasDaViagem } from './CorridasDaViagem'
import { Endereco, EntregasDoDia } from './EntregasDoDia'
import css from './entregasApi.module.css'

// Entregas no modo API (F04, issue #1221). Mesmo conteúdo na gaveta e na
// janela própria: aprovação da exceção (S12/S14), prontos para despachar,
// viagens (S44, RN-32), entregadores, chamados e o cadastro da loja (S45). Desde a #1440
// "Entregas de hoje" vem organizada por janela do dia, com o roteiro para imprimir.
// A máquina de estados e as regras são da API; a tela só mostra e chama.
// #2258 (auditoria E1): nomes únicos. A aba da operação é "Painel do dia" ("Hoje" é só o botão que escolhe o dia)
// e a do cadastro tem o nome do menu de Gestão, "Janelas de entrega".
const ABAS = [['hoje', 'Painel do dia'], ['entregadores', 'Entregadores'], ['cadastro', 'Janelas de entrega']]

// #2418: `topo(selo)` é a moldura de quem chama (o cabeçalho da gaveta) com o selo "Ao vivo" dentro, e as
// abas internas continuam. Na janela própria não há abas: o selo fica na linha do dia, "Entregadores" é um
// botão na barra e "Janelas de entrega" é a aba do módulo.
export function ConteudoEntregasApi({ topo } = {}) {
  const [aba, setAba] = useState('hoje')
  const id = useId()
  const abasRef = useRef({})
  // #1921: "Janelas de entrega" é da policy Admin; a atendente não vê a aba nem faz as leituras dela.
  const comVitrine = podeAjustarEntrega(useAcessoModulos().acoes)
  const abas = comVitrine ? ABAS : ABAS.filter(([chave]) => chave !== 'cadastro')
  const {
    pedidos, viagens, entregadores, chamados, erro, aviso, aoVivo, ocupado, acoes, limparErro, limparAviso, dia, mudarDia, doDia,
  } = useEntregasApi({ comVitrine })
  const situacao = situacaoDaLista(pedidos, erro)
  const trocarAba = (proxima) => {
    // #1577: o roteiro não relê mais janelas e bloqueios a cada evento de pedido; o que ela
    // mexeu em "Janelas de entrega" volta para ele na saída da aba.
    if (aba === 'cadastro' && proxima !== 'cadastro') acoes.recarregar()
    setAba(proxima)
    abasRef.current[proxima]?.focus()
  }
  const navegarAbas = (evento, indice) => {
    const destino = { ArrowRight: (indice + 1) % abas.length, ArrowLeft: (indice + abas.length - 1) % abas.length, Home: 0, End: abas.length - 1 }[evento.key]
    if (destino === undefined) return
    evento.preventDefault()
    trocarAba(abas[destino][0])
  }

  const selo = (
    <output className={css.seloAoVivo}>
      <Pilula tom={aoVivo ? 'ok' : 'neutro'} className={aoVivo ? css.vivo : undefined}>{aoVivo ? 'Ao vivo' : 'Atualizando a cada 15 s'}</Pilula>
    </output>
  )

  // Sem gaveta, o atalho do cadastro leva à aba do módulo.
  const abrirCadastro = () => (topo ? trocarAba('cadastro') : (window.location.hash = hashDoModulo('entregas', 'janelas')))
  const nosEntregadores = aba === 'entregadores'

  return (
    <>
    {topo?.(selo)}
    {!topo && (
      <TopoDaTela>
        <Botao variante="secundario" icone={nosEntregadores ? 'arrow-left' : 'usuarios'} onClick={() => setAba(nosEntregadores ? 'hoje' : 'entregadores')}>
          {nosEntregadores ? 'Voltar ao painel' : 'Entregadores'}
        </Botao>
      </TopoDaTela>
    )}
    <div className={css.conteudo}>
      {topo && <div className={css.navegacao}>
        <div className={css.abas} role="tablist" aria-label="Seções de entregas">
          {abas.map(([chave, rotulo], indice) => (
            <Botao key={chave} ref={(elemento) => { abasRef.current[chave] = elemento }}
              id={`${id}-${chave}`} role="tab" aria-selected={aba === chave} aria-controls={`${id}-painel`}
              tabIndex={aba === chave ? 0 : -1} variante="texto" className={css.abaInterna}
              onKeyDown={(evento) => navegarAbas(evento, indice)} onClick={() => trocarAba(chave)}>
              {rotulo}
            </Botao>
          ))}
        </div>
      </div>}
      {erro && (
        <p className={css.faixa} role="alert">
          <Icone nome="circle-x" tamanho={16} /> <span className={css.cresce}>{erro}</span>
          <Botao variante="secundario" disabled={ocupado} onClick={acoes.recarregar}>Atualizar entregas</Botao>
          {pedidos !== null && <Botao variante="texto" onClick={limparErro}>Fechar aviso</Botao>}
        </p>
      )}
      {aviso && (
        <output className={css.faixa}>
          <span className={css.cresce}>{aviso}</span>
          <Botao variante="texto" onClick={limparAviso}>Fechar aviso</Botao>
        </output>
      )}
      <div {...(topo
        ? { id: `${id}-painel`, role: 'tabpanel', 'aria-labelledby': `${id}-${aba}`, tabIndex: 0 }
        : { role: 'region', 'aria-label': nosEntregadores ? 'Entregadores' : 'Painel do dia' })} className={css.painel}>
        {aba === 'hoje' && situacao === 'carregando' && <EsqueletoDeLista linhas={3} altura="calc(var(--toque) * 2)">Carregando as entregas…</EsqueletoDeLista>}
        {aba === 'hoje' && situacao === 'falhou' && <p className={css.vazio}>Não foi possível carregar as entregas.</p>}
        {aba === 'hoje' && situacao === 'pronta' && <Hoje {...{ pedidos, viagens, entregadores, chamados, ocupado, acoes, dia, mudarDia, doDia }} aoAbrirCadastro={comVitrine ? abrirCadastro : null} selo={topo ? null : selo} />}
        {aba === 'entregadores' && <Entregadores entregadores={entregadores} ocupado={ocupado} acoes={acoes} />}
        {aba === 'cadastro' && comVitrine && <CadastroEntregaApi naGaveta />}
      </div>
    </div>
    </>
  )
}

function Hoje({ pedidos, viagens, entregadores, chamados, ocupado, acoes, dia, mudarDia, doDia, aoAbrirCadastro, selo }) {
  const viagensRef = useRef(null)
  const p = paineisDeEntregas(pedidos, viagens)
  const roteiro = useMemo(() => (doDia ? roteiroDoDia({ ...doDia, viagens, entregadores }) : null), [doDia, viagens, entregadores])
  // Prontos que o dia escolhido não mostra (de outro dia), para nenhum ficar sem viagem.
  const prontosFora = roteiro ? p.prontos.filter((x) => !roteiro.ids.has(x.id)) : []
  // #2007: a viagem pode levar pedido do dia escolhido que não está entre os prontos e em rota de hoje.
  const pedidoPorId = new Map([...(doDia?.pedidos ?? []), ...pedidos].map((x) => [x.id, x]))
  // #1474 (R7): recusar cancela, estorna e avisa o cliente; confirma em linha antes.
  const [recusando, setRecusando] = useState(null)
  // #2762: a confirmação inline leva o foco (teclado e leitor de tela percebem que ela abriu); em ação
  // destrutiva o foco cai no lado seguro, "Manter pedido".
  const manterRef = useRef(null)
  useEffect(() => { if (recusando) manterRef.current?.focus() }, [recusando])
  const concluidas = viagensConcluidasNoDia(viagens, dia)

  return (
    <div className={css.painelDia}>
      {p.aprovacao.length > 0 && (
        <section className={css.secao} aria-label="Aguardando sua aprovação">
          <h3>Aguardando sua aprovação</h3>
          <ul className={css.lista}>
            {p.aprovacao.map((x) => (
              <li key={x.id} className={css.cartao}>
                <div className={css.linha}>
                  <span className={css.numero} title={nomeDoPedido(x).titulo || undefined}>{nomeDoPedido(x).principal}{nomeDoPedido(x).referencia && <small className={css.referencia}>{nomeDoPedido(x).referencia}</small>}</span>
                  <span className={css.cresce}>{x.clienteNome}</span>
                  <span className={css.apoio}>{motivoDaAprovacao(x.motivoRequerAprovacao)}</span>
                </div>
                <Endereco texto={x.endereco} />
                {recusando === x.id ? (
                  <div role="alertdialog" aria-label={`Recusar ${nomeDoPedido(x).frase}`}>
                    <p>{confirmacaoDaRecusa(nomeDoPedido(x).frase, x.clienteNome)}</p>
                    <div className={css.linha}>
                      <Botao ref={manterRef} variante="texto" disabled={ocupado} onClick={() => setRecusando(null)}>Manter pedido</Botao>
                      <Botao variante="perigo" disabled={ocupado} aria-busy={ocupado} onClick={() => { setRecusando(null); acoes.recusar(x.id) }}>
                        Recusar e devolver
                      </Botao>
                    </div>
                  </div>
                ) : (
                  <div className={css.linha}>
                    <Botao variante="primario" disabled={ocupado} onClick={() => acoes.aprovar(x.id)}>Aprovar</Botao>
                    <Botao variante="texto" disabled={ocupado} onClick={() => setRecusando(x.id)}>Recusar</Botao>
                  </div>
                )}
              </li>
            ))}
          </ul>
        </section>
      )}

      <EntregasDoDia dia={dia} mudarDia={mudarDia} roteiro={roteiro} montando={p.montando} ocupado={ocupado} acoes={acoes}
        aoAbrirCadastro={aoAbrirCadastro} selo={selo} aoVerViagens={() => viagensRef.current?.focus()} />

      {prontosFora.length > 0 && (
        <section className={css.secao} aria-label="Prontos de outro dia">
          <h3>Prontos de outro dia</h3>
          <ul className={css.lista}>
            {prontosFora.map((x) => (
              <li key={x.id} className={css.cartao}>
                <div className={css.linha}>
                  <span className={css.numero} title={nomeDoPedido(x).titulo || undefined}>{nomeDoPedido(x).principal}{nomeDoPedido(x).referencia && <small className={css.referencia}>{nomeDoPedido(x).referencia}</small>}</span>
                  <span className={css.cresce}>{[x.clienteNome, x.clienteApt].filter(Boolean).join(' · ')}</span>
                  {x.janela && <span className={css.apoio}>{x.janela.label}</span>}
                </div>
                <Endereco texto={x.endereco} />
                {p.montando.length > 0 && <div className={css.linha}>
                  {p.montando.map((v, i) => (
                    <Botao key={v.id} variante="texto" disabled={ocupado} onClick={() => acoes.incluirParada(v.id, x.id)}>
                      Pôr na viagem {i + 1}
                    </Botao>
                  ))}
                </div>}
              </li>
            ))}
          </ul>
        </section>
      )}

      <section ref={viagensRef} tabIndex={-1} className={css.secao} aria-label="Viagens">
        <div className={css.linha}>
          <h3 className={css.cresce}>Viagens</h3>
          <Botao variante="secundario" icone="plus" disabled={ocupado} onClick={() => acoes.criarViagem(null)}>Nova viagem</Botao>
        </div>
        {p.montando.length + p.emRota.length === 0 && (
          <div className={css.vazioCartao}>
            <Icone nome="caminhao" tamanho={32} />
            <div className={css.cresce}>
              <p className={css.tituloCartao}>Nenhuma viagem em andamento</p>
              <p className={css.apoio}>Organize as próximas saídas em uma viagem.</p>
            </div>
          </div>
        )}
      </section>

      {[...p.montando, ...p.emRota].map((v, i) => (
        <Viagem
          key={v.id} viagem={v} indice={i + 1} pedidoPorId={pedidoPorId}
          entregadores={entregadores} ocupado={ocupado} acoes={acoes}
        />
      ))}

      {concluidas.length > 0 && (
        <section className={css.secao} aria-label="Viagens concluídas">
          <h3>Viagens concluídas</h3>
          <p className={css.apoio}>O preço da corrida mudou no fim? Anote ou corrija aqui.</p>
          {concluidas.map((v) => (
            <div key={v.id} className={css.cartao}>
              <p className={css.cresce}>
                {v.paradas.length === 1 ? '1 entrega' : `${v.paradas.length} entregas`}
                {v.paradas[0]?.entregadorNome ? ` · ${v.paradas[0].entregadorNome}` : ''}
              </p>
              <CorridasDaViagem viagem={v} entregadores={entregadores} ocupado={ocupado} />
            </div>
          ))}
        </section>
      )}

      <Chamados chamados={chamados} ocupado={ocupado} acoes={acoes} />
    </div>
  )
}

function Viagem({ viagem, indice, pedidoPorId, entregadores, ocupado, acoes }) {
  const montando = viagem.situacao === 'Montando'
  const motivo = montando ? motivoDeSaida(viagem) : null
  const n = viagem.paradas.length
  // #1776 (item 19): entregar com saldo a receber pede confirmação. A tela pergunta pelo saldo que já
  // conhece; se ele mudou desde a leitura, a API recusa com o valor certo e a pergunta aparece igual.
  // J2 (#1990): ali mesmo ela lança o que recebeu ("Recebi R$ X") e a entrega sai marcada.
  const [confirmando, setConfirmando] = useState(null) // { pedidoId, valor }
  const receberRef = useRef(null)
  useEffect(() => { if (confirmando) receberRef.current?.focus() }, [confirmando])
  const [metodoNaPorta, setMetodoNaPorta] = useState('')
  const perguntar = (parada, valor) => {
    setMetodoNaPorta(metodoSugeridoNaPorta(paradaDaViagem(parada, pedidoPorId?.get(parada.pedidoId)).observacoes))
    setConfirmando({ pedidoId: parada.pedidoId, valor })
  }
  const marcarEntregue = (parada, confirmado = false) => acoes.entregue(viagem.id, parada.pedidoId, confirmado)
    .then((r) => (r?.confirmar ? perguntar(parada, r.confirmar) : setConfirmando(null)))
  const receberEEntregar = (parada) => acoes.receberEEntregar(viagem.id, parada.pedidoId, confirmando.valor, metodoNaPorta)
    .then((r) => { if (r) setConfirmando(null) })

  return (
    <section className={css.secao} aria-label={`Viagem ${indice}`}>
      <div className={css.linha}>
        <h3 className={css.cresce}>Viagem {indice} · {rotuloSituacaoViagem(viagem.situacao)}</h3>
        {viagem.rotaUrl && <a href={viagem.rotaUrl} target="_blank" rel="noreferrer">Rota no Maps</a>}
      </div>
      {montando && (
        <CampoSelecao
          rotulo="Entregador" opcoes={opcoesDeEntregador(entregadores)} value={viagem.entregadorId ?? ''} disabled={ocupado}
          onChange={(e) => (e.target.value === ENTREGA_PROPRIA ? acoes.usarEntregaPropria(viagem.id)
            : acoes.definirEntregador(viagem.id, e.target.value))}
        />
      )}
      {n === 0 && <p className={css.vazio}>Adicione um pedido pronto à viagem.</p>}
      <ul className={css.lista}>
        {viagem.paradas.map((parada) => {
          // J2 (#1990): dinheiro na entrega diz ao entregador quanto receber e quanto troco levar. #2007: com o
          // pedido fora da lista lida, valem as observações e o número do dia que a parada traz.
          const { identificacao, aReceber, observacoes, troco, semSaldo } = paradaDaViagem(parada, pedidoPorId?.get(parada.pedidoId))
          return (
          <li key={parada.pedidoId} className={css.cartao}>
            <div className={css.linha}>
              <span className={css.numero} title={identificacao.titulo || undefined}>{parada.ordem}. {identificacao.principal}{identificacao.referencia && <small className={css.referencia}>{identificacao.referencia}</small>}</span>
              <span className={css.cresce}>{parada.clienteNome}</span>
              {parada.entregueEm && <span className={css.apoio}><Icone nome="check" tamanho={16} /> Entregue</span>}
            </div>
            <Endereco texto={parada.endereco} />
            {parada.entregadorNome && (
              <p className={css.apoio}>{[parada.entregadorNome, parada.veiculo, parada.placa].filter(Boolean).join(' · ')}</p>
            )}
            {!parada.entregueEm && aReceber > 0 && <p className={css.linha}><strong>Receber {moeda(aReceber)} na entrega</strong></p>}
            {!parada.entregueEm && (aReceber > 0 || semSaldo) && troco && <p className={css.apoio}>{troco}</p>}
            {acoes.adiadoAte(chaveDaEntrega(viagem.id, parada.pedidoId)) ? (
              <DesfazerComPrazo className={css.linha} ate={acoes.adiadoAte(chaveDaEntrega(viagem.id, parada.pedidoId))}
                texto={`Marca entregue e avisa ${parada.clienteNome}`}
                aoDesfazer={() => acoes.desfazerEnvio(chaveDaEntrega(viagem.id, parada.pedidoId))} />
            ) : confirmando?.pedidoId === parada.pedidoId ? (
              <div className={css.linha} role="alertdialog" aria-label={`Confirmar a entrega: ${identificacao.frase}`}>
                <span className={`${css.apoio} ${css.cresce}`}>
                  Falta receber {moeda(confirmando.valor)}. Recebeu na porta? Diga como e o pagamento entra junto com a entrega.
                  {trocoDaPorta(observacoes, confirmando.valor) && <> {trocoDaPorta(observacoes, confirmando.valor)}.</>}
                </span>
                <CampoSelecao rotulo="Como recebeu" rotuloOculto opcoes={METODOS_NA_PORTA} value={metodoNaPorta}
                  disabled={ocupado} onChange={(e) => setMetodoNaPorta(e.target.value)} />
                <Botao ref={receberRef} variante="primario" disabled={ocupado || !metodoNaPorta} aria-busy={ocupado} onClick={() => receberEEntregar(parada)}>
                  Recebi {moeda(confirmando.valor)}
                </Botao>
                <Botao variante="secundario" disabled={ocupado} onClick={() => marcarEntregue(parada, true)}>Entregue sem receber</Botao>
                <Botao variante="texto" disabled={ocupado} onClick={() => setConfirmando(null)}>Voltar</Botao>
              </div>
            ) : (
            <div className={css.linha}>
              {montando && parada.ordem > 1 && (
                <Botao variante="texto" disabled={ocupado} onClick={() => acoes.reordenar(viagem.id, parada.pedidoId, parada.ordem - 1)}>Subir na rota</Botao>
              )}
              {montando && parada.ordem < n && (
                <Botao variante="texto" disabled={ocupado} onClick={() => acoes.reordenar(viagem.id, parada.pedidoId, parada.ordem + 1)}>Descer na rota</Botao>
              )}
              {montando && (
                <Botao variante="texto" disabled={ocupado} onClick={() => acoes.retirarParada(viagem.id, parada.pedidoId)}>Retirar da viagem</Botao>
              )}
              {!montando && !parada.entregueEm && (
                <Botao variante="primario" disabled={ocupado} onClick={() => (aReceber > 0
                  ? perguntar(parada, aReceber)
                  : marcarEntregue(parada))}>Marcar entregue</Botao>
              )}
            </div>
            )}
          </li>
          )
        })}
      </ul>
      <CorridasDaViagem viagem={viagem} entregadores={entregadores} ocupado={ocupado}
        pedido={n === 1 ? pedidoPorId?.get(viagem.paradas[0].pedidoId) ?? null : null} />
      {montando && acoes.adiadoAte(chaveDaSaida(viagem.id)) && (
        <DesfazerComPrazo className={css.linha} ate={acoes.adiadoAte(chaveDaSaida(viagem.id))}
          texto="A viagem sai e os clientes são avisados" aoDesfazer={() => acoes.desfazerEnvio(chaveDaSaida(viagem.id))} />
      )}
      {montando && !acoes.adiadoAte(chaveDaSaida(viagem.id)) && (
        <div className={css.linha}>
          <Botao variante="primario" icone="moto" disabled={ocupado || !!motivo} onClick={() => acoes.sair(viagem.id)}>
            Saiu para entrega
          </Botao>
          <Botao variante="texto" disabled={ocupado} onClick={() => acoes.desfazer(viagem.id)}>Desfazer viagem</Botao>
          {motivo && <span className={css.apoio}>{motivo}</span>}
        </div>
      )}
    </section>
  )
}

// #2658: cada chamado se nomeia pelo pedido (o começo do texto basta para distinguir os cartões).
const resumoDoChamado = (c) => { const t = c.texto ?? ''; return t.length > 60 ? t.slice(0, 59).trimEnd() + '…' : t }

// #2658: o aviso aponta para a lista abaixo; sem chamado aberto não há lista, e o aviso sai.
export function AvisoDoChamado({ texto, abertos }) {
  if (!texto || abertos === 0) return null
  return <output className={`${css.apoio} ${css.bloco}`}>{texto}</output>
}

// #2418: "Chamar entregador" é um cartão próprio; os chamados abertos vêm abaixo, um cartão por chamado.
export function Chamados({ chamados, ocupado, acoes }) {
  const [texto, setTexto] = useState('')
  const [confirmacao, setConfirmacao] = useState(null)
  // #2792: sem `maxLength` (cortava o texto colado); acima de 500 o Chamar fica parado.
  const textoLongo = algumPassaDoLimite([texto, 500])
  const abrir = (e) => {
    e.preventDefault()
    if (!texto.trim() || textoLongo) return
    setConfirmacao(null)
    acoes.abrirChamado(texto.trim(), null).then((ok) => { if (ok) { setTexto(''); setConfirmacao('Chamado aberto. Acompanhe o atendimento na lista abaixo.') } })
  }
  return (
    <>
      <section className={`${css.secao} ${css.cartaoChamar}`} aria-label="Chamar entregador">
        <h3>Chamar entregador</h3>
        <p className={css.apoio}>Descreva o que precisa e envie um chamado.</p>
        <form className={css.formChamado} onSubmit={abrir}>
          <CampoArea rotulo="O que você precisa?" value={texto} onChange={(e) => setTexto(e.target.value)} limite={500}
            rows={2} disabled={ocupado} placeholder="Ex.: buscar um pedido ou realizar uma entrega" />
          <Botao tipo="submit" variante="primario" icone="enviar" disabled={ocupado || !texto.trim() || textoLongo} motivo={textoLongo ? 'Encurte o texto para chamar.' : ocupado ? 'Aguarde o envio terminar' : 'Escreva o que precisa para enviar'}>Chamar entregador</Botao>
        </form>
        <AvisoDoChamado texto={confirmacao} abertos={chamados.length} />
      </section>
      {chamados.length > 0 && (
        <section className={css.secao} aria-label="Chamados de entregador">
          <h3>Chamados</h3>
          <ul className={css.listaCartoes}>
            {chamados.map((c) => (
              <li key={c.id} className={css.cartaoChamado}>
                <div className={css.topoCartao}>
                  <div className={css.cresce}>
                    <p className={css.tituloCartao}>{c.texto}</p>
                    {horaCurta(c.abertoEm) && <p className={css.apoio}>Aberto às {horaCurta(c.abertoEm)}</p>}
                  </div>
                  <Pilula tom="aviso" className={css.selo}>Em aberto</Pilula>
                </div>
                <div className={css.acoesCartao}>
                  <Botao variante="texto" className={css.acaoPerigo} disabled={ocupado} aria-label={`Cancelar chamado: ${resumoDoChamado(c)}`}
                    onClick={() => acoes.cancelarChamado(c.id)}>Cancelar chamado</Botao>
                  <Botao variante="secundario" icone="check" disabled={ocupado} aria-label={`Concluir chamado: ${resumoDoChamado(c)}`}
                    onClick={() => acoes.atenderChamado(c.id)}>Concluir chamado</Botao>
                </div>
              </li>
            ))}
          </ul>
        </section>
      )}
    </>
  )
}

const ENTREGADOR_VAZIO = { nome: '', tipo: 'Motoboy', empresa: 'Propria', telefone: '', veiculo: '', placa: '' }

function Entregadores({ entregadores, ocupado, acoes }) {
  const [form, setForm] = useState(ENTREGADOR_VAZIO)
  const [confirmacao, setConfirmacao] = useState(null)
  const campo = (k) => ({ value: form[k], disabled: ocupado, onChange: (e) => setForm({ ...form, [k]: e.target.value }) })
  const salvar = (e) => {
    e.preventDefault()
    if (!form.nome.trim()) return
    setConfirmacao(null)
    acoes.criarEntregador({ ...form, nome: form.nome.trim() }).then((ok) => {
      if (ok) { setForm(ENTREGADOR_VAZIO); setConfirmacao('Entregador cadastrado. Você já pode selecioná-lo nas viagens.') }
    })
  }
  // #2423: formulário em duas colunas (nome e telefone, tipo e empresa, veículo e placa) e a lista
  // de ativos abaixo de uma divisória, com o estado vazio centralizado.
  return (
    <div className={css.abaEntregadores}>
      <section className={css.secao} aria-label="Novo entregador">
        <h3>Novo entregador</h3>
        <form className={css.formEntregador} onSubmit={salvar}>
          <CampoTexto rotulo="Nome" placeholder="Nome do entregador" {...campo('nome')} required />
          <CampoTexto rotulo="Telefone" tipo="tel" placeholder="(00) 00000-0000" {...campo('telefone')} />
          <CampoSelecao rotulo="Tipo" opcoes={TIPOS_ENTREGADOR} {...campo('tipo')} />
          <CampoSelecao rotulo="Empresa" opcoes={EMPRESAS_ENTREGADOR} {...campo('empresa')} />
          <CampoTexto rotulo="Veículo" placeholder="Modelo do veículo" {...campo('veiculo')} />
          <CampoTexto rotulo="Placa" placeholder="Ex.: ABC1D23" {...campo('placa')} />
          <Botao tipo="submit" variante="primario" icone="plus" disabled={ocupado || !form.nome.trim()}>Cadastrar entregador</Botao>
        </form>
        {confirmacao && <output className={`${css.apoio} ${css.bloco}`}>{confirmacao}</output>}
      </section>
      <section className={css.secao} aria-label="Entregadores ativos">
        <h3>Entregadores ativos <span className={css.contagem}>{entregadores.length}</span></h3>
        {entregadores.length === 0 && (
          <div className={css.vazioCentral}>
            <Icone nome="moto" tamanho={32} />
            <p className={css.tituloCartao}>Nenhum entregador cadastrado</p>
            <p className={css.apoio}>Os entregadores cadastrados aparecerão aqui.</p>
          </div>
        )}
        <ul className={css.lista}>
          {entregadores.map((e) => (
            <li key={e.id} className={`${css.cartao} ${css.linha}`}>
              <span className={css.cresce}>{e.nome}</span>
              <span className={css.apoio}>{[e.veiculo, e.placa, e.telefone].filter(Boolean).join(' · ')}</span>
              <Botao variante="texto" disabled={ocupado} onClick={() => acoes.desativarEntregador(e.id)}>Desativar</Botao>
            </li>
          ))}
        </ul>
      </section>
    </div>
  )
}
