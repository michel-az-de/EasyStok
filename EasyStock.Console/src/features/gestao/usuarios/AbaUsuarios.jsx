// Configurações › Usuários (#1753, M7.2, só no modo API): quem tem acesso à casa, com que perfil,
// e o que se faz com isso: convidar, trocar o perfil, desativar, reativar e (#2070) marcar a dona.
// Convite é por link no e-mail: ninguém define a senha de ninguém (DM7-3).
// #2070: os botões de cada linha são as `acoes` que a API calcula pela hierarquia; a tela não decide.
import { useCallback, useEffect, useId, useMemo, useRef, useState } from 'react'
import { useAtendimento } from '../../../aplicacao/contextos'
import {
  convidarUsuario, desativarUsuario, gerarCodigoDeAcesso, listarPerfis, listarUsuarios, marcarDona, reativarUsuario,
  reenviarConvite, trocarPerfil,
} from '../../../aplicacao/usuarios'
import { Botao } from '../../../componentes/Botao'
import { BotaoIcone } from '../../../componentes/BotaoIcone'
import { Linha, Linhas } from '../../../componentes/Linhas'
import { MenuDeAcoes } from '../../../componentes/MenuDeAcoes'
import { TopoDaTela } from '../../../componentes/TopoDaTela'
import { CampoSelecao, CampoTexto } from '../../../componentes/Campo'
import { Pilula } from '../../../componentes/Pilula'
import { Vazio } from '../../../componentes/Vazio'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { haQuantoTempo } from '../../../dominio/formato'
import { useMidia } from '../../../hooks/useMidia'
import {
  AVISO_DE_VERSAO_ANTIGA, CONVITE_VAZIO, DICA_DO_EMAIL_DO_CONVITE, MINIMO_DO_MOTIVO, SITUACAO, confirmacaoDaMarcaDeDona, controlesDaPessoa,
  ehDona, ehSuporteDaSessao, mudaOEstado, erroDoMotivo, estadoDoConvite, falhaDoConvite, fraseDeFalha, fraseDeRetorno, instanteDaApi,
  listaDeVersaoAntiga, opcoesDoPerfilDaPessoa, ordenarPerfis, podeGerarCodigo, situacaoDoUsuario,
} from '../../../dominio/usuarios'
import css from './usuarios.module.css'

const ultimoAcesso = (ms, agora) => {
  if (!ms) return 'Nunca entrou'
  const tempo = haQuantoTempo(ms, agora)
  return tempo === 'agora' ? 'Entrou agora há pouco' : `Último acesso há ${tempo}`
}
// "Gerar código" fica de fora: cada código novo revoga o anterior, e um Enter repetido cairia nele.
const primeiroControle = (elemento) => elemento?.querySelector('select:not(:disabled), button:not(:disabled):not([data-gera-codigo])')
// O que a dona lê no menu da linha; trocar o perfil é o lápis.
const ROTULO_DO_CONTROLE = {
  reenviarConvite: 'Reenviar convite', marcarDona: 'Marcar como dona', desmarcarDona: 'Tirar a marca de dona', desativar: 'Desativar', reativar: 'Reativar',
}
const ICONE_DO_CONTROLE = { reenviarConvite: 'email', marcarDona: 'estrela', desmarcarDona: 'estrela', desativar: 'bloqueio', reativar: 'undo-2' }

export function Convite({ perfis, aoConvidar, aoCancelar }) {
  const id = useId()
  const formulario = useRef(null)
  const [campos, setCampos] = useState(CONVITE_VAZIO)
  // `{ campo, texto }`: o campo errado (null quando a recusa é da API) fica marcado e recebe o foco.
  const [erro, setErro] = useState(null)
  const [enviando, setEnviando] = useState(false)
  // Digitar em qualquer campo tira o erro: ele falava do que estava escrito antes.
  const trocar = (campo) => (evento) => { setErro(null); setCampos((atual) => ({ ...atual, [campo]: evento.target.value })) }
  const trocarDona = (evento) => { setErro(null); setCampos((atual) => ({ ...atual, dona: evento.target.checked })) }
  const estado = estadoDoConvite(campos, perfis)
  const idDoErro = `${id}-erro`
  // O campo errado diz ao leitor de tela que está errado e por quê.
  const marcaDoErro = (campo) => (erro?.campo === campo ? { 'aria-invalid': true, 'aria-describedby': idDoErro } : {})

  useEffect(() => { formulario.current?.querySelector('input')?.focus() }, [])
  // Cada envio recusado leva o foco ao campo a corrigir (um objeto novo por envio: repete no mesmo campo).
  useEffect(() => {
    if (erro?.campo) formulario.current?.querySelector('input[aria-invalid="true"], select[aria-invalid="true"]')?.focus()
  }, [erro])

  async function enviar(evento) {
    evento.preventDefault()
    if (enviando) return
    // Vale a marca que a tela mostra: trocar para um perfil sem a opção tira a marca de dona.
    const pedido = { ...campos, dona: estado.comoDona }
    const invalido = falhaDoConvite(pedido)
    if (invalido) { setErro(invalido); return }
    setErro(null)
    setEnviando(true)
    try {
      // Deu certo: quem chamou fecha o formulário, então não há mais estado para mexer aqui.
      await aoConvidar(pedido)
    } catch (falha) {
      setErro({ campo: null, texto: fraseDeFalha('convite', falha) })
      setEnviando(false)
    }
  }

  return (
    <form ref={formulario} className={css.convite} onSubmit={enviar} aria-label="Convidar pessoa" aria-busy={enviando} noValidate>
      <CampoTexto rotulo="Nome" autoComplete="off" value={campos.nome} onChange={trocar('nome')} readOnly={enviando} {...marcaDoErro('nome')} />
      <CampoTexto
        rotulo="E-mail" tipo="email" autoComplete="off" value={campos.email} onChange={trocar('email')} readOnly={enviando}
        dica={DICA_DO_EMAIL_DO_CONVITE} {...marcaDoErro('email')}
      />
      <CampoSelecao
        rotulo="Perfil" opcoes={estado.opcoes} value={campos.perfilId} onChange={trocar('perfilId')} disabled={enviando}
        dica={estado.resumo} {...marcaDoErro('perfilId')}
      />
      {estado.ofereceDona && (
        <div className={css.dona}>
          <div className={css.opcaoDona}>
            <label className={css.marcarDona}>
              <input type="checkbox" checked={estado.comoDona} onChange={trocarDona} disabled={enviando} aria-describedby={`${id}-dona`} />
              Convidar como dona
            </label>
            <p id={`${id}-dona`} className={css.dicaDona}>Quem é dona pode tudo, inclusive marcar outras donas. Use um e-mail que ainda não tenha conta.</p>
          </div>
          {estado.pedeEmailDeNovo && (
            <CampoTexto
              rotulo="Confirme o e-mail" tipo="email" autoComplete="off" value={campos.emailDeNovo} onChange={trocar('emailDeNovo')}
              readOnly={enviando} dica="Digite o mesmo e-mail mais uma vez." {...marcaDoErro('emailDeNovo')}
            />
          )}
        </div>
      )}
      <div className={css.botoesDoConvite}>
        <Botao variante="primario" tipo="submit" disabled={enviando}>{enviando ? 'Enviando…' : 'Enviar convite'}</Botao>
        <Botao variante="texto" disabled={enviando} onClick={aoCancelar}>Cancelar</Botao>
      </div>
      {erro && <p id={idDoErro} className={css.erroDoConvite} role="alert">{erro.texto}</p>}
    </form>
  )
}

// #2201: mostrado uma vez. A dona copia e manda pelo WhatsApp; a pessoa cola em "Entrar com código de acesso".
// #2672: o painel abre no topo da lista; quem gerou numa linha de baixo não o via e o foco ficava na linha.
// O foco vai para o código e o painel entra na tela (o `key` da chave refaz isso a cada código novo).
function CodigoGerado({ codigo, aoCopiar, aoFechar }) {
  const painel = useRef(null)
  const campo = useRef(null)
  const validade = new Date(codigo.expiraEm).toLocaleDateString('pt-BR')
  useEffect(() => {
    painel.current?.scrollIntoView?.({ block: 'nearest' })
    campo.current?.focus({ preventScroll: true })
    campo.current?.select()
  }, [])
  async function copiar() {
    try { await navigator.clipboard.writeText(codigo.chave); aoCopiar() }
    catch { campo.current?.select() }
  }
  return (
    <section ref={painel} className={css.convite} aria-label={`Código de acesso de ${codigo.nome}`}>
      <CampoTexto
        ref={campo} rotulo={`Código de acesso de ${codigo.nome}`} readOnly value={codigo.chave}
        autoComplete="off" spellCheck={false} onFocus={(e) => e.target.select()}
        dica={`Vale uma vez, até ${validade}. Envie só para ${codigo.nome}. Ele não aparece de novo.`}
      />
      <div className={css.botoesDoConvite}>
        <Botao variante="primario" onClick={copiar}>{codigo.copiado ? 'Copiado' : 'Copiar código'}</Botao>
        <Botao variante="texto" onClick={aoFechar}>Fechar</Botao>
      </div>
    </section>
  )
}

export function Pessoa({ usuario, perfis, meuId, agora, ocupado, suporte, aoAgir, aoAbrirConfirmacao }) {
  const linha = useRef(null)
  const painel = useRef(null)
  const cancelar = useRef(null)
  const jaAbriu = useRef(false)
  const id = useId()
  const [confirmando, setConfirmando] = useState(false)
  // Escolher no select não troca nada: seta do teclado num select fechado já mudava o perfil e derrubava a sessão da pessoa.
  const [perfilEscolhido, setPerfilEscolhido] = useState(null)
  const [editando, setEditando] = useState(false)
  // Marcar ou tirar a marca de dona: a confirmação ocupa a linha inteira, com o motivo quando é o suporte.
  const [marca, setMarca] = useState(null)
  const situacao = situacaoDoUsuario(usuario)
  const controles = controlesDaPessoa(usuario)
  const eu = usuario.usuarioId === meuId
  const ultimo = instanteDaApi(usuario.ultimoAcessoEm)
  const aberta = confirmando || editando || marca !== null
  const confirmacao = marca ? confirmacaoDaMarcaDeDona(marca.acao, usuario, suporte) : null

  // Teclado: a confirmação abre com o foco no motivo, quando há, ou em quem desiste; ao desistir, o foco volta para a linha.
  // Quando a ação segue, a linha está ocupada (nada habilitado) e quem devolve o foco é a lista.
  useEffect(() => {
    if (aberta) {
      jaAbriu.current = true
      const motivo = painel.current?.querySelector('input') ?? linha.current?.querySelector('select')
      if (motivo) motivo.focus()
      else cancelar.current?.focus()
      return
    }
    if (jaAbriu.current) primeiroControle(linha.current)?.focus()
  }, [aberta])

  function escolherPerfil(evento) {
    const valor = evento.target.value
    setPerfilEscolhido(!valor || valor === usuario.perfilId ? null : valor)
  }

  function fecharPerfil() {
    setEditando(false)
    setPerfilEscolhido(null)
  }

  function abrirMarca(acao) {
    setMarca({ acao, motivo: '', erro: null })
    aoAbrirConfirmacao()
  }

  async function confirmarMarca() {
    const { pedeMotivo } = confirmacao
    const invalido = pedeMotivo ? erroDoMotivo(marca.motivo) : null
    if (invalido) { setMarca((atual) => ({ ...atual, erro: invalido })); return }
    const { acao, motivo } = marca
    // A confirmação só fecha quando a API aceita: recusada, continua aberta (e o motivo do suporte não se perde).
    const feito = await aoAgir(acao, usuario, pedeMotivo ? motivo : null)
    if (feito) setMarca(null)
  }

  const tocar = {
    reenviarConvite: () => aoAgir('reenviar', usuario),
    marcarDona: () => abrirMarca('marcarDona'),
    desmarcarDona: () => abrirMarca('desmarcarDona'),
    desativar: () => { setConfirmando(true); aoAbrirConfirmacao() },
    reativar: () => aoAgir('reativar', usuario),
  }

  // Quem nunca entrou é quem precisa do código: o botão fica na linha; para os demais, no menu.
  const podeCodigo = podeGerarCodigo(usuario, meuId, suporte)
  const codigoNaLinha = podeCodigo && ultimo === null
  const celular = useMidia('(max-width: 640px)')
  const gerarCodigo = () => aoAgir('codigo', usuario)

  const itens = [
    ...controles.filter((controle) => controle !== 'trocarPerfil' && mudaOEstado(controle, usuario)).map((controle) => ({
      chave: controle, rotulo: ROTULO_DO_CONTROLE[controle], icone: ICONE_DO_CONTROLE[controle],
      tom: controle === 'desativar' ? 'perigo' : undefined, aoEscolher: tocar[controle],
    })),
    podeCodigo && !codigoNaLinha && { chave: 'codigo', rotulo: 'Gerar código de acesso', icone: 'lock', aoEscolher: gerarCodigo },
  ]

  // No celular o botão desce para baixo do nome: ao lado dele, o e-mail quebrava no meio.
  const botaoDoCodigo = codigoNaLinha && (
    <Botao variante="secundario" data-gera-codigo disabled={ocupado} aria-label={`Gerar código de acesso de ${usuario.nome}`} onClick={gerarCodigo}>Gerar código</Botao>
  )

  return (
    <Linha
      ref={linha} nivel="h4" className={css.pessoa} data-usuario={usuario.usuarioId} data-desativado={!usuario.ativo || undefined}
      titulo={<>{usuario.nome}{eu && <span className={css.voce}> (você)</span>}{ehDona(usuario) && <> <Pilula tom="marca">Dona</Pilula></>}</>}
      apoio={<span className={css.dados}>
        <span>{usuario.perfil ?? 'Sem perfil'}</span>
        <span className={css.email} title={usuario.email}>{usuario.email}</span>
        <span className={css.acesso}>{ultimoAcesso(ultimo, agora)}</span>
        {situacao !== SITUACAO.ativo && <Pilula tom={situacao.tom} fina ponto>{situacao.rotulo}</Pilula>}
      </span>}
      acoes={!aberta && <>
        {!celular && botaoDoCodigo}
        {controles.includes('trocarPerfil') && (
          <BotaoIcone
            rotulo={`Trocar o perfil de ${usuario.nome}`} icone="lapis" disabled={ocupado}
            onClick={() => { setEditando(true); aoAbrirConfirmacao() }}
          />
        )}
        <MenuDeAcoes rotulo={`Mais opções de ${usuario.nome}`} itens={itens} disabled={ocupado} />
      </>}
    >
      {celular && !aberta && botaoDoCodigo}
      {editando && (
        <div className={css.edicao}>
          <CampoSelecao
            rotulo={`Perfil de ${usuario.nome}`} rotuloOculto
            opcoes={opcoesDoPerfilDaPessoa(usuario, perfis)}
            value={perfilEscolhido ?? usuario.perfilId ?? ''} disabled={ocupado} onChange={escolherPerfil}
          />
          <Botao variante="primario" disabled={ocupado || perfilEscolhido === null} onClick={() => { const perfil = perfilEscolhido; fecharPerfil(); aoAgir('perfil', usuario, perfil) }}>
            Salvar perfil
          </Botao>
          <Botao ref={cancelar} variante="texto" disabled={ocupado} onClick={fecharPerfil}>Cancelar</Botao>
        </div>
      )}
      {confirmando && (
        <div className={css.edicao}>
          <Botao variante="perigo" disabled={ocupado} onClick={() => { setConfirmando(false); aoAgir('desativar', usuario) }}>
            Desativar {usuario.nome.split(' ')[0]}
          </Botao>
          <Botao ref={cancelar} variante="texto" disabled={ocupado} onClick={() => setConfirmando(false)}>Manter</Botao>
        </div>
      )}
      {/* Ao entrar com o foco, o leitor de tela anuncia o que se confirma (a legenda) e o efeito (o texto). */}
      {confirmacao && (
        <fieldset ref={painel} className={css.confirmacao} aria-describedby={`${id}-texto`}>
          <legend className="sr">{confirmacao.confirmar}</legend>
          <p id={`${id}-texto`} className={css.textoDaConfirmacao}>{confirmacao.texto}</p>
          {confirmacao.pedeMotivo && (
            <CampoTexto
              rotulo="Motivo do suporte" autoComplete="off" value={marca.motivo} readOnly={ocupado}
              onChange={(evento) => { const motivo = evento.target.value; setMarca((atual) => ({ ...atual, motivo, erro: null })) }}
              dica={`Fica no histórico da casa. Pelo menos ${MINIMO_DO_MOTIVO} caracteres.`}
              aria-invalid={marca.erro ? true : undefined} aria-describedby={marca.erro ? `${id}-erro` : undefined}
            />
          )}
          {marca.erro && <p id={`${id}-erro`} className={css.erro} role="alert">{marca.erro}</p>}
          <div className={css.botoesDaConfirmacao}>
            <Botao variante="primario" disabled={ocupado} onClick={confirmarMarca}>{confirmacao.confirmar}</Botao>
            <Botao ref={cancelar} variante="texto" disabled={ocupado} onClick={() => setMarca(null)}>Cancelar</Botao>
          </div>
        </fieldset>
      )}
    </Linha>
  )
}

const CHAMADA = {
  perfil: (usuario, perfilId) => trocarPerfil(usuario.usuarioId, perfilId),
  reenviar: (usuario) => reenviarConvite(usuario.usuarioId),
  desativar: (usuario) => desativarUsuario(usuario.usuarioId),
  reativar: (usuario) => reativarUsuario(usuario.usuarioId),
  marcarDona: (usuario, motivo) => marcarDona(usuario.usuarioId, { dona: true, motivo }),
  desmarcarDona: (usuario, motivo) => marcarDona(usuario.usuarioId, { dona: false, motivo }),
}

export function AbaUsuarios() {
  const { sessao, agora } = useAtendimento()
  const meuId = sessao?.usuario?.id ?? null
  const suporte = ehSuporteDaSessao(sessao)
  const titulo = useRef(null)
  const lista = useRef(null)
  const botaoConvidar = useRef(null)
  const jaConvidou = useRef(false)
  const [estado, setEstado] = useState({ carregando: true, carregada: false, usuarios: [], perfis: [], erro: null })
  const [retorno, setRetorno] = useState(null)
  const [ocupado, setOcupado] = useState(false)
  const [convidando, setConvidando] = useState(false)
  // Para onde o foco volta depois de uma ação: a linha da pessoa, ou o título quando a linha mudou de lugar.
  const [foco, setFoco] = useState(null)
  // #2201: o código aparece uma vez, só na memória desta tela. Fechar ou sair da aba apaga.
  const [codigo, setCodigo] = useState(null)

  const carregar = useCallback(async (sinal) => {
    try {
      const [usuarios, perfis] = await Promise.all([listarUsuarios(sinal), listarPerfis(sinal)])
      setEstado({ carregando: false, carregada: true, usuarios: usuarios ?? [], perfis: ordenarPerfis(perfis ?? []), erro: null })
    } catch (falha) {
      if (sinal?.aborted) return
      setEstado((atual) => ({ ...atual, carregando: false, erro: falha.message }))
    }
  }, [])

  useEffect(() => {
    const controle = new AbortController()
    carregar(controle.signal)
    return () => controle.abort()
  }, [carregar])

  useEffect(() => {
    if (!foco) return
    const linha = foco.usuarioId && lista.current?.querySelector(`[data-usuario="${foco.usuarioId}"]`)
    const alvo = (linha && primeiroControle(linha)) || titulo.current
    alvo?.focus()
  }, [foco])

  // Fechou o formulário do convite: o foco volta para o botão que o abriu.
  useEffect(() => {
    if (convidando) { jaConvidou.current = true; return }
    if (jaConvidou.current) botaoConvidar.current?.focus()
  }, [convidando])

  const convidar = useCallback(async (campos) => {
    await convidarUsuario(campos)
    setConvidando(false)
    setRetorno({ tom: 'ok', texto: fraseDeRetorno('convite', campos) })
    await carregar()
  }, [carregar])

  // `valor` é o perfil escolhido (trocar perfil) ou o motivo do suporte (marca de dona). Devolve se a API aceitou.
  const agir = useCallback(async (acao, usuario, valor) => {
    setOcupado(true)
    setRetorno(null)
    // #2672: código gerado fica com o foco no painel do código; só a falha devolve o foco à linha.
    let focoNoCodigo = false
    try {
      if (acao === 'codigo') {
        const gerado = await gerarCodigoDeAcesso(usuario.usuarioId)
        setCodigo({ nome: usuario.nome, chave: gerado.chave, expiraEm: gerado.expiraEm, copiado: false })
        focoNoCodigo = true
      } else await CHAMADA[acao](usuario, valor)
      const perfil = estado.perfis.find((p) => p.perfilId === valor)?.nome
      // A lista recarrega antes do aviso: "continua no fim desta lista" só é verdade depois disso.
      await carregar()
      setRetorno({ tom: 'ok', texto: fraseDeRetorno(acao, usuario, perfil) })
      return true
    } catch (falha) {
      await carregar()
      setRetorno({ tom: 'erro', texto: fraseDeFalha(acao, falha) })
      return false
    } finally {
      setOcupado(false)
      // Desativar e reativar mudam a linha de lugar: o foco vai para o título da lista.
      if (!focoNoCodigo) setFoco({ usuarioId: acao === 'desativar' || acao === 'reativar' ? null : usuario.usuarioId })
    }
  }, [carregar, estado.perfis])

  const limparRetorno = useCallback(() => setRetorno(null), [])
  const recarregar = () => { setEstado((a) => ({ ...a, carregando: !a.carregada })); carregar() }

  // Quem pode entrar vem primeiro; desativados ficam no fim, à vista para reativar.
  const pessoas = useMemo(
    () => [...estado.usuarios].sort((a, b) => Number(b.ativo) - Number(a.ativo) || a.nome.localeCompare(b.nome, 'pt-BR')),
    [estado.usuarios],
  )
  const versaoAntiga = listaDeVersaoAntiga(estado)

  if (estado.carregando) return <EsqueletoDeLista linhas={4} altura="calc(var(--e-6) * 2 + var(--e-2))">Carregando as pessoas…</EsqueletoDeLista>
  if (estado.erro && !estado.carregada) {
    return (
      <Vazio titulo="A lista não carregou" role="alert" acao={<Botao onClick={recarregar}>Tentar de novo</Botao>}>
        {estado.erro}
      </Vazio>
    )
  }

  return (
    <div className={css.aba}>
      <TopoDaTela>
        {!convidando && (
          <Botao ref={botaoConvidar} variante="primario" icone="user-plus" disabled={ocupado} onClick={() => setConvidando(true)}>Convidar pessoa</Botao>
        )}
      </TopoDaTela>
      <section className={css.secao} aria-labelledby="titulo-pessoas">
        <h3 id="titulo-pessoas" className={css.tituloDaLista} ref={titulo} tabIndex={-1}>Quem tem acesso</h3>
        {convidando && <Convite perfis={estado.perfis} aoConvidar={convidar} aoCancelar={() => setConvidando(false)} />}
        {codigo && <CodigoGerado key={codigo.chave} codigo={codigo} aoCopiar={() => setCodigo((c) => c && { ...c, copiado: true })} aoFechar={() => setCodigo(null)} />}
        {/* Sempre montado: a região é a que o leitor de tela acompanha. Só ocupa lugar quando tem mensagem. */}
        <output className={retorno ? css.retorno : 'sr'} data-tom={retorno?.tom} role={retorno?.tom === 'erro' ? 'alert' : undefined}>{retorno?.texto}</output>
        {estado.erro && (
          <p className={css.desatualizada} role="alert">
            A lista pode estar desatualizada.
            <Botao variante="texto" onClick={recarregar}>Atualizar</Botao>
          </p>
        )}
        {versaoAntiga && <output className={css.desatualizada}>{AVISO_DE_VERSAO_ANTIGA}</output>}
        <div ref={lista}><Linhas colunas className={css.pessoas}>
          {pessoas.map((usuario) => (
            <Pessoa
              key={usuario.usuarioId} usuario={usuario} perfis={estado.perfis} meuId={meuId} agora={agora} ocupado={ocupado}
              suporte={suporte} aoAgir={agir} aoAbrirConfirmacao={limparRetorno}
            />
          ))}
        </Linhas></div>
      </section>
    </div>
  )
}
