import { useState } from 'react'
import { useConexaoIfood } from '../../../aplicacao/useConexaoIfood'
import { identificadorDoIfoodValido, situacaoDoIfood } from '../../../dominio/conexaoIfood'
import { Botao } from '../../../componentes/Botao'
import { CampoTexto } from '../../../componentes/Campo'
import { Pilula } from '../../../componentes/Pilula'
import css from './AbaIntegracoes.module.css'

// F1.10 (#3866), fatia 1: conexão da loja com o iFood. O identificador é o UUID do merchant. O estado vem
// só da API; testar e a saúde entram com a F1.2, então aqui não há botão Testar.
export function CartaoIfood() {
  const { carregado, conexao, erro, ocupado, conectar, desconectar } = useConexaoIfood()
  const [editando, setEditando] = useState(false)
  const [identificador, setIdentificador] = useState('')
  if (!carregado) return null
  const situacao = situacaoDoIfood(conexao)
  const fechar = () => { setIdentificador(''); setEditando(false) }

  return (
    <li className={css.cartao}>
      <div className={css.cabecalho}>
        <strong className={css.nomeProvedor}>iFood</strong>
        <Pilula tom={situacao.pilula.tom} fina>{situacao.pilula.texto}</Pilula>
      </div>
      {situacao.avisos.map((a) => <Pilula key={a.texto} tom={a.tom} fina>{a.texto}</Pilula>)}
      <div className={css.credencial}>
        <p className={css.motivo}>
          {situacao.podeConectar
            ? 'Receba os pedidos do iFood no EasyStok. Informe o identificador da loja no iFood (UUID).'
            : `Loja no iFood ${conexao.identificadorExterno}`}
        </p>
        {erro && <p className={css.motivo} role="alert">{erro}</p>}
        {situacao.podeConectar && !editando && (
          <Botao variante="texto" onClick={() => setEditando(true)}>Conectar o iFood</Botao>
        )}
        {editando && (
          <div className={css.formularioCredencial}>
            <CampoTexto rotulo="Identificador da loja no iFood" autoComplete="off" value={identificador}
              onChange={(e) => setIdentificador(e.target.value)} />
            <div className={css.botoesCredencial}>
              <Botao variante="primario" disabled={!identificadorDoIfoodValido(identificador) || ocupado}
                onClick={async () => { if (await conectar(identificador)) fechar() }}>Conectar</Botao>
              <Botao variante="texto" onClick={fechar}>Cancelar</Botao>
            </div>
          </div>
        )}
      </div>
      {situacao.podeDesconectar && (
        <div className={css.rodapeCartao}>
          <Botao variante="texto" onClick={desconectar} disabled={ocupado}>Desconectar o iFood</Botao>
        </div>
      )}
    </li>
  )
}
