import { useState } from 'react'
import { Botao } from '../../componentes/Botao'
import { BotaoIcone } from '../../componentes/BotaoIcone'
import { CampoSelecao, CampoTexto } from '../../componentes/Campo'
import { CampoReais } from '../../componentes/CampoReais'
import { useCorridasDaViagem } from '../../aplicacao/useCorridasDaViagem'
import {
  EMPRESAS_DE_CORRIDA, corpoCorrida, corridaDaApi, corridaEmCurso, custoDasCorridas, empresaPadraoDaCorrida, erroDoFormularioCorrida,
  formularioDaCorrida, motivoSemChamada, resumoDaCorrida,
} from '../../dominio/entregasApi'
import { centavosDoTexto, lerMoeda, moeda, textoDosCentavos } from '../../dominio/formato'
import { algumPassaDoLimite } from '../../componentes/limiteDoCampo'
import { ChamadaLalamove } from './ChamadaLalamove'
import { CorridaLalamove } from './CorridaLalamove'
import css from './entregasApi.module.css'

// Corrida pedida por fora (I9.2, #1691): a atendente chama a 99 ou a Uber pelo app e anota aqui a
// empresa, o custo e o motorista. Três toques: abrir, digitar o custo, salvar. A Lalamove, com a loja
// conectada, é chamada daqui pela API (#2162): cotar, chamar, e o status passa a vir sozinho.
// `pedido`: o pedido da parada, quando a tela o conhece, para não oferecer a Lalamove antes de ele ficar pronto.
export function CorridasDaViagem({ viagem, entregadores, ocupado, pedido = null }) {
  const {
    corridas, conectada, erro, erroLeitura, enviando, atualizadaEm, semResposta, recarregar, atualizarAgora,
    registrar, fecharRegistro, corrigir, cotar, chamar, cancelar, gorjeta, liberar,
  } = useCorridasDaViagem(viagem.id)
  // null = fechado; { id: null, ... } = corrida nova; { id, ... } = corrigindo.
  const [form, setForm] = useState(null)
  const [aviso, setAviso] = useState(null)
  const travado = ocupado || enviando
  const campo = (k) => ({ value: form[k], disabled: travado, onChange: (e) => { setForm({ ...form, [k]: e.target.value }); setAviso(null) } })

  // #2792: sem `maxLength`; o motorista passa de 120 e o Salvar fica parado, com a frase no campo.
  const motoristaLongo = form ? algumPassaDoLimite([form.motorista, 120]) : false

  const trocarFormulario = (novo) => { setAviso(null); fecharRegistro(); setForm(novo) }
  // Relê antes de anotar outra: o envio que ainda processava no Cancelar pode ter entrado depois.
  const abrirNova = () => {
    trocarFormulario({ id: null, chave: crypto.randomUUID(), empresa: empresaPadraoDaCorrida(viagem, entregadores), custo: '', motorista: '' })
    recarregar()
  }
  const abrirCorrecao = (corrida) => trocarFormulario({ id: corrida.id, ...formularioDaCorrida(corrida) })
  const salvar = (e) => {
    e.preventDefault()
    if (motoristaLongo) return
    const motivo = erroDoFormularioCorrida(form)
    if (motivo) { setAviso(motivo); return }
    const corpo = corpoCorrida(form)
    const envio = form.id
      ? corrigir(form.id, { custoCentavos: corpo.custoCentavos, motorista: corpo.motorista })
      : registrar(corpo, form.chave)
    envio.then((ok) => { if (ok) setForm(null) })
  }

  const total = custoDasCorridas(corridas)
  const motivo = corridas === null ? null : motivoSemChamada(viagem, corridas, conectada, pedido)
  return (
    <section className={css.secao} aria-label="Corridas desta viagem">
      {erroLeitura && (
        <div className={css.linha} role="alert">
          <span className={`${css.erroCampo} ${css.cresce}`}>{erroLeitura}</span>
          <Botao variante="secundario" icone="refresh-cw" onClick={recarregar}>{corridas === null ? 'Tentar de novo' : 'Reler a lista'}</Botao>
        </div>
      )}
      {(corridas ?? []).length > 0 && (
        <ul className={css.lista}>
          {corridas.map((corrida) => corridaDaApi(corrida) ? (
            <CorridaLalamove key={corrida.id} corrida={corrida} paradas={viagem.paradas?.length} travado={travado} atualizadaEm={atualizadaEm} semResposta={semResposta}
              cancelar={cancelar} gorjeta={gorjeta} liberar={liberar} atualizarAgora={atualizarAgora} />
          ) : (
            <li key={corrida.id} className={`${css.cartao} ${css.linha}`}>
              <span className={css.cresce}>{resumoDaCorrida(corrida)}</span>
              <BotaoIcone rotulo={`Corrigir corrida ${resumoDaCorrida(corrida)}`} dica="Corrigir" icone="lapis" disabled={travado} onClick={() => abrirCorrecao(corrida)} />
            </li>
          ))}
        </ul>
      )}
      {(corridas ?? []).length > 1 && <p className={css.apoio}>Custo das corridas desta viagem: <strong>{moeda(total / 100)}</strong></p>}
      {erro && <p className={css.erroCampo} role="alert">{erro}</p>}

      {!form && motivo === '' && (
        <ChamadaLalamove travado={travado} cotar={cotar} chamar={chamar} destino={viagem.paradas?.[0]?.endereco} />
      )}
      {!form && motivo && <p className={css.apoio}>{motivo}</p>}

      {form ? (
        <form className={css.formulario} onSubmit={salvar} noValidate>
          <CampoSelecao rotulo="Empresa" opcoes={EMPRESAS_DE_CORRIDA} {...campo('empresa')} disabled={travado || Boolean(form.id)} />
          <CampoReais rotulo="Custo (R$)" autoFocus centavos={centavosDoTexto(form.custo)} ler={lerMoeda} mostrarZero disabled={travado}
            aoMudar={(centavos) => { setForm({ ...form, custo: textoDosCentavos(centavos) }); setAviso(null) }} />
          <CampoTexto rotulo="Motorista (opcional)" limite={120} {...campo('motorista')} />
          <div className={css.linha}>
            <Botao tipo="submit" variante="primario" disabled={travado || motoristaLongo} motivo={motoristaLongo ? 'Encurte o nome do motorista para salvar.' : undefined}>{form.id ? 'Salvar correção' : 'Salvar corrida'}</Botao>
            <Botao variante="texto" disabled={travado} onClick={() => trocarFormulario(null)}>Cancelar</Botao>
          </div>
          {aviso && <p className={css.erroCampo} role="alert">{aviso}</p>}
        </form>
      ) : !corridaEmCurso(corridas) && (
        // Com a Lalamove a caminho, anotar outra corrida à mão só confunde o custo da viagem.
        <div className={css.linha}>
          <Botao variante="secundario" icone="plus" disabled={travado || corridas === null} onClick={abrirNova}>Registrar corrida</Botao>
          {corridas !== null && corridas.length === 0 && <span className={css.apoio}>Chamou 99 ou Uber pelo app? Anote o custo aqui.</span>}
        </div>
      )}
    </section>
  )
}
