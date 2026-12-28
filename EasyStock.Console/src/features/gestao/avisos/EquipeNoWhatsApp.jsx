// #2211: quem da equipe recebe no WhatsApp da loja os avisos do grupo "WhatsApp da equipe". Cada marcação
// grava na hora (uma pessoa por vez). Sem telefone confirmado a marcação fica, mas nada chega: a linha avisa.
import { useCallback, useEffect, useRef, useState } from 'react'
import { carregarEquipeAvisada, gravarPessoaAvisada } from '../../../aplicacao/avisosDaOperacao'
import { Botao } from '../../../componentes/Botao'
import { Explicacao } from '../../../componentes/Explicacao'
import { Secao } from '../../../componentes/Secao'
import css from './abaAvisos.module.css'

const AVISOS_DA_EQUIPE = [
  { campo: 'atencao', rotulo: 'Atenção no atendimento' },
  { campo: 'pedido', rotulo: 'Avisos de pedido' },
  { campo: 'pagamento', rotulo: 'Problema no pagamento' },
]

function LinhaDaPessoa({ pessoa, avisarTelefone, aoMudar }) {
  const [situacao, setSituacao] = useState({ estado: 'ocioso' })

  async function marcar(campo, ligado) {
    const proxima = { ...pessoa, [campo]: ligado }
    setSituacao({ estado: 'salvando' })
    try {
      const salva = await gravarPessoaAvisada(pessoa.usuarioId, proxima)
      aoMudar(salva && typeof salva === 'object' ? salva : proxima)
      setSituacao({ estado: 'salvo' })
    } catch (erro) {
      setSituacao({ estado: 'erro', mensagem: erro.message })
    }
  }

  return (
    <tr>
      <th scope="row">
        <span className={css.rotulo}>{pessoa.nome}</span>
        {avisarTelefone && !pessoa.telefoneConfirmado && (
          <p className={css.dica}>Telefone não confirmado: nada chega até a pessoa confirmar o telefone no cadastro.</p>
        )}
        {situacao.estado === 'salvo' && <output className={css.retorno}>Salvo.</output>}
        {situacao.estado === 'erro' && <output className={css.erro} role="alert">Não foi possível salvar. {situacao.mensagem}</output>}
      </th>
      {AVISOS_DA_EQUIPE.map((aviso) => (
        <td key={aviso.campo}>
          <label className={css.marcar}>
            <input
              type="checkbox"
              aria-label={`${aviso.rotulo}, ${pessoa.nome}`}
              checked={pessoa[aviso.campo] === true}
              disabled={situacao.estado === 'salvando'}
              onChange={(evento) => marcar(aviso.campo, evento.target.checked)}
            />
            <span aria-hidden="true">{aviso.rotulo}</span>
          </label>
        </td>
      ))}
    </tr>
  )
}

export function EquipeNoWhatsApp() {
  const [carga, setCarga] = useState({ estado: 'carregando', pessoas: [] })
  const consulta = useRef(0)

  const buscar = useCallback(() => {
    const atual = ++consulta.current
    return carregarEquipeAvisada()
      .then((dados) => { if (atual === consulta.current) setCarga({ estado: 'ok', pessoas: Array.isArray(dados) ? dados : [] }) })
      .catch((erro) => { if (atual === consulta.current) setCarga({ estado: 'erro', mensagem: erro.message, pessoas: [] }) })
  }, [])

  useEffect(() => {
    buscar()
    const leituras = consulta
    return () => { leituras.current++ }
  }, [buscar])

  const trocar = (salva) => setCarga((atual) => ({
    ...atual,
    pessoas: atual.pessoas.map((p) => (p.usuarioId === salva.usuarioId ? { ...p, ...salva } : p)),
  }))

  const ninguemRecebe = carga.estado === 'ok' && carga.pessoas.length > 0 && carga.pessoas.every((p) => !p.telefoneConfirmado)
  return (
    <Secao titulo="Quem recebe no WhatsApp" nivel="h3" role="group" className={css.grupo} acoes={
      <Explicacao rotulo="Como funciona o aviso no WhatsApp">
        <p>Os avisos do grupo &lsquo;WhatsApp da equipe&rsquo; saem pelo número da loja só para quem estiver marcado aqui.</p>
      </Explicacao>
    }>
      {carga.estado === 'carregando' && <p className={css.descricao}>Carregando a equipe…</p>}
      {carga.estado === 'erro' && (
        <div className={css.secao} role="alert">
          <p className={css.erro}>A equipe não carregou: {carga.mensagem}</p>
          <div className={css.acoes}>
            <Botao className={css.toque} onClick={() => { setCarga({ estado: 'carregando', pessoas: [] }); buscar() }}>Tentar de novo</Botao>
          </div>
        </div>
      )}
      {carga.estado === 'ok' && carga.pessoas.length === 0 && <p className={css.descricao}>Nenhuma pessoa ativa na equipe.</p>}
      {ninguemRecebe && <p className={css.erro}>Ninguém recebe ainda: falta confirmar o telefone.</p>}
      {carga.estado === 'ok' && carga.pessoas.length > 0 && (
        <table className={css.equipe}>
          <thead>
            <tr>
              <th scope="col">Pessoa</th>
              {AVISOS_DA_EQUIPE.map((aviso) => <th key={aviso.campo} scope="col">{aviso.rotulo}</th>)}
            </tr>
          </thead>
          <tbody>
            {carga.pessoas.map((pessoa) => <LinhaDaPessoa key={pessoa.usuarioId} pessoa={pessoa} avisarTelefone={!ninguemRecebe} aoMudar={trocar} />)}
          </tbody>
        </table>
      )}
    </Secao>
  )
}
