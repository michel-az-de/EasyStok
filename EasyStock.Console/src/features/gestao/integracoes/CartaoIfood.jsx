import { useState } from 'react'
import { useConexaoIfood } from '../../../aplicacao/useConexaoIfood'
import { identificadorDoIfoodValido, situacaoDoIfood } from '../../../dominio/conexaoIfood'
import { Botao } from '../../../componentes/Botao'
import { CampoTexto } from '../../../componentes/Campo'
import { Modal } from '../../../componentes/Modal'
import { Pilula } from '../../../componentes/Pilula'
import css from './AbaIntegracoes.module.css'

// F1.10 (#3866), fatia 1: vínculo da loja com o iFood. O identificador é o UUID do merchant. O estado vem
// só da API; testar e a saúde entram com a F1.2, então aqui não há botão Testar. Se a leitura falha, o
// cartão mostra só o erro: nunca "Desconectado" no lugar de um estado que não se conhece.
export function CartaoIfood() {
  const { carregado, conexao, erro, falhouLeitura, ocupado, conectar, desconectar, tentarDeNovo } = useConexaoIfood()
  const [editando, setEditando] = useState(false)
  const [confirmando, setConfirmando] = useState(false)
  const [identificador, setIdentificador] = useState('')
  if (!carregado) return null
  const fechar = () => { setIdentificador(''); setEditando(false) }

  if (falhouLeitura) {
    return (
      <li className={css.cartao}>
        <div className={css.cabecalho}><strong className={css.nomeProvedor}>iFood</strong></div>
        <p className={css.motivo} role="alert">Não foi possível ler a conexão com o iFood. {erro}</p>
        <div className={css.rodapeCartao}><Botao variante="texto" onClick={tentarDeNovo}>Tentar de novo</Botao></div>
      </li>
    )
  }

  const situacao = situacaoDoIfood(conexao)
  return (
    <li className={css.cartao}>
      <div className={css.cabecalho}>
        <strong className={css.nomeProvedor}>iFood</strong>
        <Pilula tom={situacao.pilula.tom} fina>{situacao.pilula.texto}</Pilula>
      </div>
      {situacao.avisos.map((a) => <p key={a.texto} className={css.motivo}>{a.texto}</p>)}
      <div className={css.credencial}>
        <p className={css.motivo}>
          {situacao.podeConectar
            ? 'Vincule a loja ao iFood com o identificador da loja no iFood (UUID).'
            : `Loja no iFood ${conexao.identificadorExterno}`}
        </p>
        {erro && <p className={css.motivo} role="alert">{erro}</p>}
        {situacao.podeConectar && !editando && (
          <Botao variante="texto" onClick={() => setEditando(true)}>Vincular ao iFood</Botao>
        )}
        {editando && (
          <div className={css.formularioCredencial}>
            <CampoTexto rotulo="Identificador da loja no iFood" autoComplete="off" value={identificador}
              onChange={(e) => setIdentificador(e.target.value)} />
            <div className={css.botoesCredencial}>
              <Botao variante="primario" disabled={!identificadorDoIfoodValido(identificador) || ocupado}
                onClick={async () => { if (await conectar(identificador)) fechar() }}>Vincular</Botao>
              <Botao variante="texto" onClick={fechar}>Cancelar</Botao>
            </div>
          </div>
        )}
      </div>
      {situacao.podeDesconectar && (
        <div className={css.rodapeCartao}>
          <Botao variante="texto" onClick={() => setConfirmando(true)} disabled={ocupado}>Desconectar o iFood</Botao>
        </div>
      )}
      {confirmando && (
        <Modal titulo="Desconectar o iFood?" aoFechar={ocupado ? undefined : () => setConfirmando(false)} segurarFechamento={ocupado}
          rodape={<>
            <Botao disabled={ocupado} onClick={() => setConfirmando(false)}>Cancelar</Botao>
            <Botao variante="perigo" disabled={ocupado}
              onClick={async () => { await desconectar(); setConfirmando(false) }}>{ocupado ? 'Desconectando…' : 'Desconectar'}</Botao>
          </>}>
          <p>A loja deixa de estar vinculada ao iFood. {conexao.modo === 'somenteConsulta'
            ? 'Sem pedido aberto, a conexão é desligada e o identificador fica livre para outra loja.'
            : 'Com pedido aberto do iFood, a conexão fica só para consulta até o último terminar; sem pedido aberto, é desligada e o identificador fica livre.'}</p>
        </Modal>
      )}
    </li>
  )
}
