import { useState } from 'react'
import { AcoesPdf } from '../../componentes/AcoesPdf'
import { Botao } from '../../componentes/Botao'
import { CampoSelecao, CampoTexto } from '../../componentes/Campo'
import { Chip } from '../../componentes/Chip'
import { Icone } from '../../componentes/Icone'
import { Pilula } from '../../componentes/Pilula'
import { EsqueletoDeLista } from '../../componentes/Esqueleto'
import { Vazio } from '../../componentes/Vazio'
import { complementoNaTela, dataIsoNoFuso, listaEmPortugues, plural } from '../../dominio/formato'
import { pdfDoRoteiro } from '../../dominio/impressao'
import { SEM_JANELA, confirmacaoDoCliente, resumoDoRoteiro, rotuloDoDiaPorExtenso, situacaoDoPagamento, textoDeQuemLeva } from '../../dominio/roteiroDoDia'
import { useMidia } from '../../hooks/useMidia'
import { useRelogio } from '../../hooks/useRelogio'
import css from './entregasApi.module.css'
import { ModalAlterarAgendamentoApi } from './ModalAlterarAgendamento'
import { ModalFrete } from '../../componentes/ModalFrete'
import { useFretesApi, useLogisticaDeDemonstracao } from '../../aplicacao/useFretesApi'

// Entregas do dia por janela (issue #1440): para cada janela, os pedidos com a situação, o
// endereço, quem leva e o que falta para sair. O roteiro impresso sai do mesmo dado
// (`dominio/roteiroDoDia.js`), em A4 ou na bobina de 80 mm.
const PAPEIS = [{ valor: 'a4', rotulo: 'Folha A4' }, { valor: 'bobina', rotulo: 'Bobina 80 mm' }]
const UM_DIA_MS = 86400000

// A mesma conta se escreve igual no Painel e na Agenda.
export const ocupacaoNaTela = (ocupadas, capacidade) => `${ocupadas} de ${capacidade} ocupadas`

export function Endereco({ texto }) {
  return (
    <p className={`${css.linha} ${css.apoio}`}>
      <Icone nome="map-pin" tamanho={16} /> {texto?.trim() || 'Sem endereço no pedido'}
    </p>
  )
}

const tomDaEtapa = (p) => {
  if (p.etapa === 'saiu' || p.etapa === 'entregue') return 'ok'
  if (p.etapa === 'pagamento' || p.etapa === 'aprovacao' || p.etapa === 'pronto') return 'aviso'
  return 'neutro'
}

function EscolhaDoDia({ dia, mudarDia }) {
  // #1584: hoje e amanhã saem do relógio que anda. Congelados na montagem, com a tela aberta
  // de um dia para o outro o chip "Hoje" abria ontem.
  const agora = useRelogio(null, undefined, { real: true })
  const hoje = dataIsoNoFuso(agora)
  const amanha = dataIsoNoFuso(agora + UM_DIA_MS)
  return (
    <div className={`${css.linha} ${css.escolhaDoDia}`}>
      <div className={css.linha} role="radiogroup" aria-label="Dia das entregas">
        <Chip papel="escolha" ativo={dia === hoje} onClick={() => mudarDia(hoje)}>Hoje</Chip>
        <Chip papel="escolha" ativo={dia === amanha} onClick={() => mudarDia(amanha)}>Amanhã</Chip>
      </div>
      <div className={css.campoData} data-filtros>
        <CampoTexto rotulo="Outro dia" rotuloOculto tipo="date" value={dia} onChange={(e) => mudarDia(e.target.value)} />
      </div>
    </div>
  )
}

// #2658: com dois pedidos na mesma janela, os botões de cada cartão dizem de quem é a entrega.
const quemRecebe = (pedido) => pedido.cliente || pedido.identificacao?.principal || pedido.numero

// #2096: o cliente confirmou a encomenda? Selo quando sim; botão enquanto ela ainda vai acontecer.
function ConfirmacaoDoCliente({ pedido, agora, ocupado, acoes }) {
  const situacao = confirmacaoDoCliente(pedido, agora)
  const quem = quemRecebe(pedido)
  if (situacao === 'confirmada') return (
    <div className={css.linha}>
      <Pilula tom="ok">Cliente confirmou</Pilula>
      <Botao variante="texto" disabled={ocupado} aria-label={`Desfazer confirmação da entrega de ${quem}`}
        onClick={() => acoes.desfazerConfirmacaoDoCliente(pedido.id)}>Desfazer confirmação</Botao>
    </div>
  )
  if (situacao === 'pendente') return (
    <Botao variante="secundario" icone="check" disabled={ocupado} aria-label={`Cliente confirmou a entrega de ${quem}`}
      onClick={() => acoes.confirmarPeloCliente(pedido.id)}>Cliente confirmou</Botao>
  )
  return null
}

export function PedidoDoDia({ pedido, agora, montando, ocupado, acoes, aoVerViagens, aoReagendar }) {
  const pagamento = situacaoDoPagamento(pedido)
  const detalhes = [
    // O selo já diz "Pago, agendado": a linha não repete o "Pago".
    pagamento === 'Pago' && pedido.rotulo.startsWith('Pago') ? null : pagamento,
    pedido.entregador ? `Leva ${textoDeQuemLeva(pedido.entregador)}` : null,
    pedido.falta,
  ].filter(Boolean).join(' · ')
  const temAcoes = pedido.podePorNaViagem || confirmacaoDoCliente(pedido, agora) != null
  return (
    <li className={`${css.cartao} ${css.pedido}`}>
      <div className={`${css.linha} ${css.quem}`}>
        <span className={css.numero} title={pedido.identificacao?.titulo || undefined}>{pedido.identificacao?.principal ?? pedido.numero}{pedido.identificacao?.referencia && <small className={css.referencia}>{pedido.identificacao.referencia}</small>}</span>
        <span className={css.cresce}>{[pedido.cliente, complementoNaTela(pedido.apto)].filter(Boolean).join(' · ')}</span>
        <Pilula tom={tomDaEtapa(pedido)}>{pedido.rotulo}</Pilula>
        {detalhes && <span className={css.apoio}>{detalhes}</span>}
      </div>
      <div className={css.onde}>
        <Endereco texto={pedido.endereco} />
      </div>
      {!['entregue', 'cancelado'].includes(pedido.status) && (
        <Botao variante="texto" icone="calendar-clock" title="Alterar agendamento" className={css.reagendar} disabled={ocupado}
          aria-label={`Alterar agendamento da entrega de ${quemRecebe(pedido)}`} onClick={() => aoReagendar(pedido)}><span className="sr">Alterar agendamento</span></Botao>
      )}
      {temAcoes && <div className={css.fim}>
        <div className={`${css.linha} ${css.acoesPedido}`}>
          <ConfirmacaoDoCliente pedido={pedido} agora={agora} ocupado={ocupado} acoes={acoes} />
          {pedido.podePorNaViagem && <>
            {montando.length === 0 && <Botao variante="texto" onClick={aoVerViagens}>Ver viagens</Botao>}
            {montando.map((v, i) => (
              <Botao key={v.id} variante="texto" disabled={ocupado} aria-label={`Pôr na viagem ${i + 1} a entrega de ${quemRecebe(pedido)}`}
                onClick={() => acoes.incluirParada(v.id, pedido.id)}>
                Pôr na viagem {i + 1}
              </Botao>
            ))}
          </>}
        </div>
      </div>}
    </li>
  )
}

// #2418: cada janela é um cartão com o ícone do período, a faixa e as vagas livres.
function iconeDaJanela(grupo) {
  if (grupo.chave === SEM_JANELA || !grupo.inicio) return 'relogio'
  const hora = Number(grupo.inicio.slice(0, 2))
  return hora < 12 ? 'sun' : hora < 18 ? 'sunset' : 'moon'
}

function JanelaDoDia({ grupo, agora, montando, ocupado, acoes, aoVerViagens, aoReagendar, aoCotar }) {
  const n = grupo.pedidos.length
  const soFaixa = grupo.chave === SEM_JANELA || grupo.label === grupo.faixa
  const titulo = soFaixa ? grupo.faixa : `${grupo.faixa} · ${grupo.label}`
  const livres = grupo.capacidade ? Math.max(grupo.capacidade - n, 0) : null
  return (
    <section className={css.janelaDoDia} aria-label={`Janela ${titulo}`}>
      <div className={css.topoCartao}>
        <span className={css.iconeJanela}><Icone nome={iconeDaJanela(grupo)} tamanho={20} /></span>
        <h4>{soFaixa ? grupo.faixa : grupo.label}</h4>
        {!soFaixa && <span className={css.faixaHoras}>{grupo.faixa}</span>}
        <span className={css.apoio}>{grupo.capacidade ? ocupacaoNaTela(n, grupo.capacidade) : plural(n, 'entrega', 'entregas')}</span>
        {livres === 0 && <Pilula tom="aviso" className={css.selo}>Lotada</Pilula>}
        {grupo.bloqueio && <><Pilula tom="aviso">Bloqueada</Pilula><span className={css.apoio}>{grupo.bloqueio}</span></>}
        {n > 0 && <span className={css.apoio}>Quem leva: {grupo.quemLeva.length ? listaEmPortugues(grupo.quemLeva) : 'a definir'}</span>}
        {n > 0 && aoCotar && <Botao variante="secundario" className={css.cotar} disabled={ocupado} onClick={() => aoCotar(grupo)}>Cotar esta janela</Botao>}
      </div>
      {n > 0 && (
        <ul className={css.lista}>
          {grupo.pedidos.map((p) => <PedidoDoDia key={p.id} pedido={p} agora={agora} montando={montando} ocupado={ocupado} acoes={acoes} aoVerViagens={aoVerViagens} aoReagendar={aoReagendar} />)}
        </ul>
      )}
    </section>
  )
}

// No celular, janelas vazias seguidas viram uma linha só; a bloqueada continua com a linha dela.
function emBlocos(grupos) {
  const blocos = []
  for (const g of grupos) {
    const vazia = g.pedidos.length === 0 && !g.bloqueio && Boolean(g.inicio)
    const ultimo = blocos.at(-1)
    if (vazia && ultimo?.vazias) ultimo.vazias.push(g)
    else blocos.push(vazia ? { chave: g.chave, vazias: [g] } : { chave: g.chave, grupo: g })
  }
  return blocos.map((b) => (b.vazias?.length === 1 ? { chave: b.chave, grupo: b.vazias[0] } : b))
}

// `roteiro`: `roteiroDoDia` já montado por quem chama (nulo enquanto o dia carrega).
export function EntregasDoDia({ dia, mudarDia, roteiro, montando, ocupado, acoes, aoAbrirCadastro, aoVerViagens, selo }) {
  const fretes = useFretesApi({ aoAlterado: acoes.recarregar })
  // #2162: a comparação de fretes (ModalFrete) é a da demonstração; a Lalamove de verdade é chamada na viagem.
  const demonstracao = useLogisticaDeDemonstracao(null)
  const agora = useRelogio(null, undefined, { real: true })
  const celular = useMidia('(max-width: 640px)')
  const [papel, setPapel] = useState('a4')
  // #1584: o pedido em reagendamento mora aqui, fora da lista. Quando ele muda de janela (ou
  // de dia) o item dele desmonta; o modal ficava dentro do item e sumia com a frase de resultado.
  const [reagendando, setReagendando] = useState(null) // null | { id, nome }
  const aoReagendar = (pedido) => setReagendando({ id: pedido.id, nome: pedido.cliente })

  return (
    <>
      <section className={css.linhaDoDia} aria-label="Dia das entregas">
        {roteiro && (
          <div className={css.cabecalhoDoDia}>
            <p className={css.dataDoDia}>{rotuloDoDiaPorExtenso(roteiro.data, dataIsoNoFuso(agora))}</p>
            <p className={css.apoio}>{resumoDoRoteiro(roteiro)}</p>
            {selo}
            {roteiro.bloqueioDoDia && <p className={css.linha}><Pilula tom="aviso">Dia bloqueado</Pilula> <span className={css.apoio}>{roteiro.bloqueioDoDia}</span></p>}
          </div>
        )}
        <EscolhaDoDia dia={dia} mudarDia={mudarDia} />
        {demonstracao && <Botao variante="texto" onClick={() => fretes.abrir({ titulo: 'Transportes do dia', dia, selecionarTodos: false, pedidos: roteiro?.grupos.flatMap((g) => g.pedidos) ?? [] })}>Organizar transportes</Botao>}
        {/* #2418: "Roteiro e impressão" abre o papel e o PDF; Escape fecha. */}
        {roteiro?.grupos.length > 0 && (
          // oxlint-disable-next-line jsx-a11y/no-noninteractive-element-interactions -- o details é o único ancestral comum dos campos.
          <details className={css.impressaoDoDia} onKeyDown={(e) => {
            if (e.key !== 'Escape' || !e.currentTarget.open) return
            e.stopPropagation()
            e.currentTarget.open = false
            e.currentTarget.querySelector('summary')?.focus()
          }}>
            <summary title="Roteiro e impressão"><Icone nome="printer" tamanho={20} /> <span className={css.rotuloImpressao}>Roteiro e impressão</span></summary>
            <div className={css.linha}>
              <div className={css.campoData}>
                <CampoSelecao rotulo="Papel" rotuloOculto opcoes={PAPEIS} value={papel} onChange={(e) => setPapel(e.target.value)} />
              </div>
              <AcoesPdf varianteImprimir="secundario" gerar={() => pdfDoRoteiro({ roteiro, papel, agora: Date.now() })} />
            </div>
          </details>
        )}
      </section>
      {!roteiro && <EsqueletoDeLista linhas={2} altura="calc(var(--toque) * 2)">Carregando o dia…</EsqueletoDeLista>}
      {roteiro?.grupos.length === 0 && (
        <Vazio
          icone="moto" titulo="Nenhuma janela neste dia e nenhum pedido marcado."
          acao={aoAbrirCadastro && <Botao variante="secundario" onClick={aoAbrirCadastro}>Cadastrar janelas e frete</Botao>}
        >
          {aoAbrirCadastro ? 'Cadastre as janelas e o frete para organizar as entregas do dia.' : null}
        </Vazio>
      )}
      {roteiro?.grupos.length > 0 && (
        <section className={css.secao} aria-label="Janelas do dia">
          <h3 className="sr">Janelas do dia</h3>
          <div className={css.gradeJanelas}>
            {(celular ? emBlocos(roteiro.grupos) : roteiro.grupos.map((g) => ({ chave: g.chave, grupo: g }))).map(({ chave, grupo: g, vazias }) => vazias
              ? <p key={chave} className={css.semPedidos}>Sem pedidos: {listaEmPortugues(vazias.map((v) => v.faixa))}</p>
              : <JanelaDoDia key={chave} grupo={g} agora={agora} montando={montando} ocupado={ocupado} acoes={acoes} aoVerViagens={aoVerViagens} aoReagendar={aoReagendar}
              aoCotar={demonstracao ? (grupo) => fretes.abrir({ titulo: `Entrega · ${grupo.faixa}`, dia, pedidos: grupo.pedidos }) : null} />)}
          </div>
        </section>
      )}
      <ModalFrete controlador={fretes} />
      {reagendando && <ModalAlterarAgendamentoApi pedidoId={reagendando.id} nome={reagendando.nome}
        aoFechar={() => setReagendando(null)} aoAlterado={acoes.recarregar} />}
    </>
  )
}
