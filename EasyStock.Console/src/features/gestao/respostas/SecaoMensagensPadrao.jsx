import { useEffect, useId, useMemo, useRef, useState } from 'react'
import { BarraDeFiltros } from '../../../componentes/BarraDeFiltros'
import { Botao } from '../../../componentes/Botao'
import { BotaoIcone } from '../../../componentes/BotaoIcone'
import { Linha, Linhas } from '../../../componentes/Linhas'
import { Secao } from '../../../componentes/Secao'
import { Vazio } from '../../../componentes/Vazio'
import { CampoArea, CampoTexto } from '../../../componentes/Campo'
import { useAtendimento } from '../../../aplicacao/contextos'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { useMensagensPadraoGestao } from '../../../aplicacao/useMensagensPadraoGestao'
import { respostasEditaveis } from '../../../dominio/acessoModulos'
import { plural } from '../../../dominio/formato'
import {
  CABECALHO_MAXIMO, CORPO_MAXIMO, RODAPE_MAXIMO, SUGESTOES,
  acrescentarCampo, corpoParaApi, nomeTecnico, previaDoCorpo, temErro, tituloDoNome, validarMensagemPadrao,
} from './mensagemPadrao'
import css from './abaRespostas.module.css'

// #3206: mensagem padrão é o que dá para enviar quando o cliente ficou mais de 24 horas sem escrever. Idioma (pt_BR)
// e categoria (UTILITY) são fixos: não aparecem na tela.
function FormMensagemPadrao({ inicial, aoSalvar, aoCancelar }) {
  const idSugestoes = useId()
  const idPrevia = useId()
  const [titulo, setTitulo] = useState(inicial ? tituloDoNome(inicial.nome) : '')
  const [cabecalho, setCabecalho] = useState(inicial?.cabecalho ?? '')
  const [corpo, setCorpo] = useState(inicial?.corpo ?? '')
  const [rodape, setRodape] = useState(inicial?.rodape ?? '')
  const [tentou, setTentou] = useState(false)
  const [salvando, setSalvando] = useState(false)
  const [erroDoServidor, setErroDoServidor] = useState('')
  const campos = { titulo, cabecalho, corpo, rodape }
  const erros = validarMensagemPadrao(campos)
  const ver = (campo) => (tentou ? erros[campo] : undefined)
  const nome = inicial && titulo === tituloDoNome(inicial.nome) ? inicial.nome : nomeTecnico(titulo)

  function sugerir(s) { setTitulo(s.titulo); setCorpo(s.corpo); setRodape(s.rodape); setCabecalho(''); setErroDoServidor('') }

  async function salvar(evento) {
    evento.preventDefault()
    if (salvando) return
    setTentou(true)
    if (temErro(erros)) return
    setSalvando(true); setErroDoServidor('')
    const retorno = await aoSalvar({ ...corpoParaApi(campos), nome })
    setSalvando(false)
    if (!retorno.ok) setErroDoServidor(retorno.erro)
  }

  return (
    <form className={css.form} onSubmit={salvar} noValidate aria-label={inicial ? 'Editar mensagem padrão' : 'Nova mensagem padrão'}>
      {!inicial && (
        <div className={css.sugestoes}>
          <p className={css.rotuloPrevia} id={idSugestoes}>Sugestões prontas</p>
          <div className={css.acoes} role="group" aria-labelledby={idSugestoes}>
            {SUGESTOES.map((s) => <Botao key={s.id} disabled={salvando} onClick={() => sugerir(s)}>{s.titulo}</Botao>)}
          </div>
        </div>
      )}
      <CampoTexto rotulo="Nome da mensagem" value={titulo} disabled={salvando || Boolean(inicial)} autoFocus
        erro={ver('titulo')} onChange={(e) => setTitulo(e.target.value)}
        dica={nome ? `Nome técnico: ${nome}` : 'O nome técnico aparece aqui.'} />
      <CampoTexto rotulo="Cabeçalho (opcional)" value={cabecalho} disabled={salvando} limite={CABECALHO_MAXIMO}
        erro={ver('cabecalho')} onChange={(e) => setCabecalho(e.target.value)} />
      <CampoArea rotulo="Texto da mensagem" rows={4} value={corpo} disabled={salvando} limite={CORPO_MAXIMO}
        erro={ver('corpo')} onChange={(e) => setCorpo(e.target.value)}
        dica="Use Inserir campo para o nome do cliente, o número do pedido e outros dados que mudam." />
      <div className={css.acoes}>
        <Botao icone="plus" disabled={salvando} onClick={() => setCorpo((c) => acrescentarCampo(c))}>Inserir campo</Botao>
      </div>
      <CampoTexto rotulo="Rodapé (opcional)" value={rodape} disabled={salvando} limite={RODAPE_MAXIMO}
        erro={ver('rodape')} onChange={(e) => setRodape(e.target.value)} />
      <div className={css.previaMensagem}>
        <p className={css.rotuloPrevia} id={idPrevia}>Prévia, com exemplos no lugar dos campos</p>
        <div className={css.balao} role="group" aria-labelledby={idPrevia}>
          {cabecalho.trim() && <strong>{previaDoCorpo(cabecalho)}</strong>}
          <span>{corpo.trim() ? previaDoCorpo(corpo) : 'O texto aparece aqui.'}</span>
          {rodape.trim() && <small>{previaDoCorpo(rodape)}</small>}
        </div>
      </div>
      {erroDoServidor && <p className={css.alerta} role="alert">{erroDoServidor}</p>}
      <div className={css.acoes}>
        <Botao variante="primario" tipo="submit" icone="check" disabled={salvando}>{salvando ? 'Salvando…' : 'Salvar'}</Botao>
        <Botao variante="texto" disabled={salvando} onClick={aoCancelar}>Cancelar</Botao>
      </div>
    </form>
  )
}

// Texto longo fica em duas linhas, com "ver tudo" para abrir.
function TextoRecolhido({ texto }) {
  const [aberto, abrir] = useState(false)
  return (
    <>
      <p className={aberto ? css.textoInteiro : css.texto}>{texto}</p>
      {texto.length > 140 && <button type="button" className={css.verTudo} aria-expanded={aberto} onClick={() => abrir(!aberto)}>{aberto ? 'ver menos' : 'ver tudo'}</button>}
    </>
  )
}

export function SecaoMensagensPadrao() {
  const { fonteApi } = useAtendimento()
  const { acoes } = useAcessoModulos()
  const editavel = respostasEditaveis({ fonteApi, acoes })
  const { itens, erroDaLista, criar, editar, arquivar } = useMensagensPadraoGestao(fonteApi)
  const [verArquivadas, setVerArquivadas] = useState(false)
  const [editando, setEditando] = useState(null)
  const [gravando, setGravando] = useState(null)
  const [aviso, setAviso] = useState('')
  const novaRef = useRef(null)
  const voltarFoco = useRef(false)

  useEffect(() => {
    if (editando === null && voltarFoco.current) { voltarFoco.current = false; novaRef.current?.focus() }
  }, [editando])

  const lista = useMemo(() => (itens ?? [])
    .filter((m) => verArquivadas || !m.arquivado)
    .sort((a, b) => Number(a.arquivado) - Number(b.arquivado) || a.nome.localeCompare(b.nome, 'pt-BR')), [itens, verArquivadas])
  const ativas = (itens ?? []).filter((m) => !m.arquivado).length

  if (!fonteApi) return null

  const fechar = () => { voltarFoco.current = true; setEditando(null) }
  async function alternar(m) {
    if (gravando) return
    setGravando(m.id); setAviso('')
    const retorno = await arquivar(m.id, !m.arquivado)
    setAviso(retorno.ok ? `Mensagem ${tituloDoNome(m.nome)} ${m.arquivado ? 'restaurada' : 'arquivada'}.` : retorno.erro)
    setGravando(null)
  }

  const semNada = itens !== null && itens.length === 0
  const botaoNova = editavel && <Botao ref={novaRef} icone="plus" aria-label="Nova mensagem padrão" onClick={() => setEditando('nova')} disabled={editando !== null}>Nova mensagem</Botao>

  return (
    <Secao titulo="Mensagens padrão" nivel="h3" contagem={plural(ativas, 'mensagem ativa', 'mensagens ativas')}
      apoio="Para quando o cliente ficou mais de 24 horas sem escrever." acoes={!semNada && botaoNova}>
      {!editavel && <p className={css.descricao}>Somente a gerência pode criar, editar e arquivar mensagens padrão.</p>}
      {!semNada && <BarraDeFiltros>
        <label className={css.chave}>
          <input type="checkbox" aria-label="Mostrar arquivadas nas mensagens padrão" disabled={editando !== null} checked={verArquivadas} onChange={(e) => setVerArquivadas(e.target.checked)} />
          Mostrar arquivadas
        </label>
      </BarraDeFiltros>}
      <p className={css.retorno} role="status">{aviso}</p>
      {erroDaLista && <p className={css.alerta} role="alert">{erroDaLista}</p>}

      {editando === 'nova' && (
        <FormMensagemPadrao aoSalvar={async (dados) => { const r = await criar(dados); if (r.ok) fechar(); return r }} aoCancelar={fechar} />
      )}

      {itens !== null && lista.length === 0 ? (
        editando === null && <Vazio icone="respostas" titulo="Nenhuma mensagem padrão ainda" acao={semNada ? botaoNova || null : null}>
          {editavel ? 'Cadastre a primeira ou comece por uma sugestão pronta.' : 'Peça à gerência para cadastrar mensagens padrão.'}
        </Vazio>
      ) : (
        <Linhas className={css.lista}>
          {lista.map((m) => editando === m.id ? (
            <li key={m.id} className={css.editando}>
              <FormMensagemPadrao inicial={m}
                aoSalvar={async (dados) => { const r = await editar(m.id, dados); if (r.ok) fechar(); return r }} aoCancelar={fechar} />
            </li>
          ) : (
            <Linha key={m.id} nivel="h4" titulo={tituloDoNome(m.nome)} className={`${css.linha} ${m.arquivado ? css.arquivada : ''}`}
              apoio={<>{m.nome}{m.arquivado && <> · <span>Arquivada</span></>}</>}
              acoes={editavel && <>
                {!m.arquivado && <BotaoIcone rotulo={`Editar mensagem padrão ${tituloDoNome(m.nome)}`} icone="lapis" disabled={editando !== null || gravando !== null} onClick={() => setEditando(m.id)} />}
                <BotaoIcone rotulo={`${m.arquivado ? 'Restaurar' : 'Arquivar'} mensagem padrão ${tituloDoNome(m.nome)}`} icone={m.arquivado ? 'undo-2' : 'archive'}
                  disabled={editando !== null || gravando !== null} onClick={() => alternar(m)} />
              </>}>
              <TextoRecolhido texto={previaDoCorpo(m.corpo)} />
            </Linha>
          ))}
        </Linhas>
      )}
    </Secao>
  )
}
