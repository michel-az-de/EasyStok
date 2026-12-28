import { BotaoIcone } from '../../componentes/BotaoIcone'
import { CampoTexto } from '../../componentes/Campo'
import { Pilula } from '../../componentes/Pilula'
import { TopoDaTela } from '../../componentes/TopoDaTela'
import { Vazio } from '../../componentes/Vazio'
import { faixaDeHorarios } from '../../dominio/entrega'
import { nomeDoPedido } from '../../dominio/pedido'
import { rotuloDaSituacao } from '../../dominio/pedidosCadastro'
import { janelaEncerrada, nomeDaJanela } from '../../dominio/agendaDeEntrega'
import { rotuloDaData } from '../../dominio/roteiroDoDia'
import { useAgendaEncomendasApi } from '../../aplicacao/useAgendaEncomendasApi'
import { ocupacaoNaTela } from './EntregasDoDia'
import css from './entregasApi.module.css'

const hora = (valor) => String(valor).slice(0, 5)
const diaDaSemana = (data) => new Date(`${data}T12:00:00Z`).toLocaleDateString('pt-BR', { weekday: 'short', timeZone: 'UTC' })
const diaDoMes = (data) => new Date(`${data}T12:00:00Z`).toLocaleDateString('pt-BR', { day: '2-digit', month: '2-digit', timeZone: 'UTC' })

export function AgendaEncomendasApi() {
  const { hoje, inicio, fim, agenda, erro, voltar, avancar, mudarInicio, atualizar } = useAgendaEncomendasApi()
  const agora = Date.now()
  const semLoja = Boolean(agenda) && !agenda.lojaDisponivel

  return (
    <div className={`${css.conteudo} ${css.agenda}`}>
      {!semLoja && <TopoDaTela><BotaoIcone rotulo="Atualizar agenda" icone="refresh-cw" onClick={atualizar} /></TopoDaTela>}
      {!semLoja && <section className={css.periodoAgenda} aria-label="Período da agenda">
        <div className={css.controlesAgenda} data-filtros>
          <BotaoIcone rotulo="Semana anterior" icone="chevron-right" className={css.passoSemana} disabled={inicio <= hoje} onClick={voltar} />
          <CampoTexto rotulo="Primeiro dia" rotuloOculto tipo="date" value={inicio} min={hoje} onChange={(e) => { if (e.target.value) mudarInicio(e.target.value) }} />
          <BotaoIcone rotulo="Próximos 7 dias" icone="chevron-right" onClick={avancar} />
        </div>
        <p className={css.intervaloAgenda}>De <time dateTime={inicio}>{diaDoMes(inicio)}</time> a <time dateTime={fim}>{diaDoMes(fim)}/{fim.slice(0, 4)}</time></p>
      </section>}

      {erro && <p role="alert" className={css.faixa}>{erro}</p>}
      {!agenda && !erro && <output className={css.vazio}>Carregando a agenda…</output>}
      {semLoja && <Vazio icone="globo" titulo="A loja online ainda não está ligada">A loja online desta empresa ainda não está ligada. Peça ao suporte do EasyStok para ligar.</Vazio>}
      <div className={css.semanaAgenda}>
      {agenda?.dias.map((dia) => {
        const ocupadas = dia.janelas.reduce((total, janela) => total + janela.ocupadas, 0)
        return (
          <section key={dia.data} className={css.diaAgenda} aria-label={rotuloDaData(dia.data)} aria-current={dia.data === hoje ? 'date' : undefined}>
            <header className={css.cabecalhoAgenda}>
              <h2><span>{diaDaSemana(dia.data)}</span><time dateTime={dia.data}>{diaDoMes(dia.data)}</time></h2>
              {ocupadas > 0 && <p className={css.apoio} title="Vagas ocupadas vêm das reservas ativas.">{ocupadas} {ocupadas === 1 ? 'vaga ocupada' : 'vagas ocupadas'}</p>}
            </header>
            <div className={css.janelasAgenda}>
            {dia.bloqueio && <p className={css.estadoAgenda}><Pilula tom="aviso">Dia fechado</Pilula><span>{dia.bloqueio}</span></p>}
            {dia.janelas.length === 0 && !dia.bloqueio && <p className={css.vazioAgenda}>Sem janela<span className="sr"> cadastrada</span></p>}
            {/* Dia fechado: só o motivo, para ninguém prometer entrega nele; pedido já marcado continua à vista. */}
            {dia.janelas.filter((janela) => !dia.bloqueio || janela.pedidos.length > 0).map((janela) => {
              const nome = nomeDaJanela(janela.label, janela.inicio, janela.fim)
              return (
              <div key={janela.janelaId} className={`${css.janelaAgenda} ${janelaEncerrada({ data: dia.data, fim: janela.fim }, agora) ? css.encerrada : ''}`}>
                <div className={css.tituloJanelaAgenda}>
                  <h3>{faixaDeHorarios(hora(janela.inicio), hora(janela.fim))}</h3>
                  {nome && <span className={css.rotuloJanelaAgenda}>{nome}</span>}
                  {!dia.bloqueio && <span className={css.ocupacaoAgenda}>{ocupacaoNaTela(janela.ocupadas, janela.capacidade)}</span>}
                </div>
                {janelaEncerrada({ data: dia.data, fim: janela.fim }, agora) && <p className={css.estadoAgenda}>Encerrada</p>}
                {!janela.ativa && <p className={css.estadoAgenda}><Pilula tom="aviso">Janela inativa</Pilula></p>}
                {janela.bloqueio && !dia.bloqueio && <p className={css.estadoAgenda}><Pilula tom="aviso">Bloqueada</Pilula><span>{janela.bloqueio}</span></p>}
                {janela.pedidos.length > 0 && <ul className={css.pedidosAgenda}>
                  {janela.pedidos.map((pedido) => <li key={pedido.pedidoId}>
                    <strong title={nomeDoPedido(pedido).titulo || undefined}>{nomeDoPedido(pedido).principal}{nomeDoPedido(pedido).referencia && <small className={css.referencia}>{nomeDoPedido(pedido).referencia}</small>}</strong>
                    <span>{pedido.clienteNome || 'Cliente sem nome'}</span>
                    <span className={css.apoio}>{rotuloDaSituacao(pedido.status)}</span>
                  </li>)}
                </ul>}
              </div>
              )
            })}
            </div>
          </section>
        )
      })}
      </div>
    </div>
  )
}
