import { useRef, useState } from 'react'
import { useConexaoIfood } from '../../../aplicacao/useConexaoIfood'
import { ACAO_TESTAR, erroDoIdentificadorDoIfood, identificadorDoIfoodValido, situacaoDoIfood, textoDaConfirmacaoDeDesligar } from '../../../dominio/conexaoIfood'
import { Botao } from '../../../componentes/Botao'
import { CampoTexto } from '../../../componentes/Campo'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { Modal } from '../../../componentes/Modal'
import { Pilula } from '../../../componentes/Pilula'
import { CartaoDeIntegracao, ErroDoCartao } from './CartaoDeIntegracao'
import { useFormularioDoCartao } from './useFormularioDoCartao'
import css from './AbaIntegracoes.module.css'

const CLASSE_DO_TOM = { perigo: css.avisoPerigo, aviso: css.avisoAtencao }
const DICA_DO_CODIGO = 'Copie o código da loja no Portal do Parceiro do iFood (parece 3f2b8c1e-5d4a-...).'

// F1.10 (#3866), fatia 1: vínculo da loja com o iFood. O código é o identificador do merchant. O estado vem
// só da API; o Testar de novo aparece só em "Com falha" e "Autorização vencida" (M-8). Se a leitura falha, o
// cartão mostra só o erro: nunca "Desconectado" no lugar de um estado que não se conhece.
export function CartaoIfood() {
  const { carregado, conexao, erro, aviso, falhouLeitura, ocupado, origemDoErro, conectar, desconectar, testar, limparErro, tentarDeNovo } = useConexaoIfood()
  const [confirmando, setConfirmando] = useState(false)
  const botaoAbrir = useRef(null)
  const botaoDesconectar = useRef(null)
  const { editando, valor, setValor, campoRef, abrir, fechar } = useFormularioDoCartao(botaoAbrir, botaoDesconectar)

  if (!carregado) {
    return (
      <CartaoDeIntegracao nome="iFood" icone="shopping-cart">
        <EsqueletoDeLista linhas={1} altura="var(--toque)">Carregando a conexão com o iFood…</EsqueletoDeLista>
      </CartaoDeIntegracao>
    )
  }

  if (falhouLeitura) {
    return (
      <CartaoDeIntegracao nome="iFood" icone="shopping-cart">
        <ErroDoCartao>{erro}</ErroDoCartao>
        <div className={css.rodapeCartao}>
          <Botao variante="secundario" onClick={tentarDeNovo} disabled={ocupado}>{ocupado ? 'Tentando…' : 'Tentar de novo'}</Botao>
        </div>
      </CartaoDeIntegracao>
    )
  }

  const situacao = situacaoDoIfood(conexao)
  const ligada = conexao?.modo === 'producao' || conexao?.modo === 'somenteConsulta'
  const erroDoCampo = erroDoIdentificadorDoIfood(valor) ?? (editando && origemDoErro === 'conectar' ? erro : null)
  return (
    <CartaoDeIntegracao nome="iFood" icone="shopping-cart" pilula={<output><Pilula tom={situacao.pilula.tom} fina ponto>{situacao.pilula.texto}</Pilula></output>}>
      <output className={css.avisos}>
        {situacao.avisos.map((a) => <p key={a.texto} className={[css.motivo, CLASSE_DO_TOM[a.tom]].filter(Boolean).join(' ')}>{a.texto}</p>)}
        {aviso && <p className={css.motivo}>{aviso}</p>}
      </output>
      <div className={css.credencial}>
        <p className={css.motivo}>
          {ligada
            ? <>Loja no iFood <code className={css.codigo} title={conexao.identificadorExterno}>{conexao.identificadorExterno.slice(0, 8)}…</code></>
            : 'Vincule a loja ao iFood.'}
        </p>
        {erro && !editando && <ErroDoCartao>{erro}</ErroDoCartao>}
        {editando && (
          <div className={css.formularioCredencial}>
            <CampoTexto rotulo="Código da loja no iFood" dica={DICA_DO_CODIGO} erro={erroDoCampo} autoComplete="off" ref={campoRef}
              className={css.campoDoCodigo} value={valor} onChange={(e) => setValor(e.target.value)} />
            <div className={css.botoesCredencial}>
              <Botao variante="primario" disabled={!identificadorDoIfoodValido(valor) || ocupado}
                onClick={async () => { if (await conectar(valor)) fechar() }}>Vincular</Botao>
              <Botao variante="texto" onClick={fechar}>Cancelar</Botao>
            </div>
          </div>
        )}
      </div>
      <div className={css.rodapeCartao}>
        {situacao.podeConectar && !editando && (
          <Botao ref={botaoAbrir} variante="secundario" onClick={() => { limparErro(); abrir(ligada ? conexao.identificadorExterno : '') }}>{situacao.acaoDeConectar}</Botao>
        )}
        {situacao.podeDesconectar && <>
          {situacao.podeTestar && <Botao variante="secundario" onClick={testar} disabled={ocupado}>{ocupado ? 'Testando…' : ACAO_TESTAR}</Botao>}
          <Botao ref={botaoDesconectar} variante="texto" onClick={() => { fechar(); setConfirmando(true) }} disabled={ocupado}>Desconectar o iFood</Botao>
        </>}
      </div>
      {confirmando && (
        <Modal titulo="Desconectar o iFood?" aoFechar={ocupado ? undefined : () => setConfirmando(false)} segurarFechamento={ocupado}
          rodape={<>
            <Botao disabled={ocupado} onClick={() => setConfirmando(false)}>Cancelar</Botao>
            <Botao variante="perigo" disabled={ocupado}
              onClick={async () => { await desconectar(); setConfirmando(false) }}>{ocupado ? 'Desconectando…' : 'Desconectar'}</Botao>
          </>}>
          <p>{textoDaConfirmacaoDeDesligar(conexao.modo)}</p>
        </Modal>
      )}
    </CartaoDeIntegracao>
  )
}
