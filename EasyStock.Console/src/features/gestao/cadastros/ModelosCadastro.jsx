import { useEffect, useId, useRef, useState } from 'react'
import { aprovarModeloCadastro, definirEtiquetaPadrao, duplicarEtiquetaCadastro, editarEtiquetaCadastro, obterCadastro, previaModeloCadastro, salvarCadastro, useContextoVisualCadastro, useListaCadastros, variaveisDoModeloCadastro } from '../../../aplicacao/cadastros'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { useRascunhoDoAjuste } from '../../../aplicacao/rascunhosDosAjustes'
import { BarraDeAbas } from '../../../componentes/BarraDeAbas'
import { BarraDeFiltros } from '../../../componentes/BarraDeFiltros'
import { BotaoIcone } from '../../../componentes/BotaoIcone'
import { Linha, Linhas } from '../../../componentes/Linhas'
import { MenuDeAcoes } from '../../../componentes/MenuDeAcoes'
import { Secao } from '../../../componentes/Secao'
import { TopoDaTela } from '../../../componentes/TopoDaTela'
import { Botao } from '../../../componentes/Botao'
import { CampoArea, CampoTexto } from '../../../componentes/Campo'
import { Combobox } from '../../../componentes/Combobox'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { Modal } from '../../../componentes/Modal'
import { Pilula } from '../../../componentes/Pilula'
import { Vazio } from '../../../componentes/Vazio'
import { dicaDasVariaveis } from '../../../dominio/variaveisDoModelo'
import { EVENTOS_MODELO, MENSAGEM_CADASTRO_REPETIDO, NOMES_CANAIS_MODELO, novoModeloCadastro, temProximaPagina } from '../../../dominio/cadastros'
import { CONTINUA_AQUI, falhaDeEscrita, semConfirmacao } from '../../../dominio/falha'
import css from './cadastros.module.css'

// Limite do nome no servidor; o editor avisa enquanto se digita e explica o botão parado.
const LIMITE_NOME = 150
// T9: o nome da aba é o que a tela de Atendimento e o Composer chamam de respostas prontas.
const NOME_ABA_RESPOSTAS = 'Respostas prontas'
const problemasDoModelo = (d) => ({
  nome: !d.nome?.trim() ? 'Informe o nome do modelo.' : d.nome.length > LIMITE_NOME ? `Use até ${LIMITE_NOME} caracteres. Agora tem ${d.nome.length}.` : undefined,
  codigo: d.id ? undefined : !d.codigo?.trim() ? 'Informe a identificação do modelo.' : !/^[a-zA-Z0-9_-]+$/.test(d.codigo) ? 'Use só letras, números, hífen e sublinhado, sem espaços.' : undefined,
  corpo: !d.corpoTemplate?.trim() ? 'Escreva a mensagem.' : undefined,
})
// T16: os campos entre chaves que o desenho da etiqueta usa (a API entrega só o desenho, sem prévia).
const camposDoDesenho = (desenho) => [...new Set(desenho.elements.flatMap(e => [...String(e.content ?? '').matchAll(/\{(\w+)\}/g)].map(m => `{${m[1]}}`)))].sort((a, b) => a.localeCompare(b, 'pt-BR'))

const CANAIS = [{ valor: '', rotulo: 'Todos os canais' }, { valor: 'Email', rotulo: 'E-mail' }, { valor: 'Sms', rotulo: 'SMS' }, { valor: 'WhatsApp', rotulo: 'WhatsApp' }]
export function ModelosCadastro({ contexto, respostas, impressao }) {
  const { acoes } = useAcessoModulos()
  const [memoria, guardar] = useContextoVisualCadastro('cadastros:modelos', contexto.identidade, { aba: 'respostas' })
  const aba = memoria?.aba ?? 'respostas'
  const abas = [{ id: 'respostas', rotulo: NOME_ABA_RESPOSTAS }, ...(acoes.verModelosNotificacao ? [{ id: 'notificacoes', rotulo: 'E-mail e SMS' }] : []), ...(acoes.verCadastrosEtiquetas ? [{ id: 'etiquetas', rotulo: 'Etiquetas' }] : []), { id: 'impressao', rotulo: 'Impressão' }]
  const atual = abas.find(a => a.id === aba)?.id ?? abas[0].id
  const abasNomeadas = abas.map(a => ({ ...a, nome: a.rotulo }))
  return <section className={css.painel} aria-label="Modelos">
    <TopoDaTela titulo="Modelos" />
    <BarraDeAbas className={css.abasDaTela} rotulo="Tipos de modelo" abas={abasNomeadas} ativa={atual} aoTrocar={id => guardar({ ...memoria, aba: id })} idPainel="modelos-painel" prefixoId="modelos-aba" />
    <div id="modelos-painel" role="tabpanel" aria-labelledby={`modelos-aba-${atual}`}>
      {atual === 'respostas' && respostas}
      {atual === 'impressao' && impressao}
      {atual === 'notificacoes' && <ListaModelos contexto={contexto} />}
      {atual === 'etiquetas' && <EtiquetasCadastro contexto={contexto} />}
    </div>
  </section>
}

function ListaModelos({ contexto }) {
  const [editor, guardarEditor] = useRascunhoDoAjuste('cadastros:modelos:notificacoes')
  const [visuais, guardar] = useContextoVisualCadastro('cadastros:modelos:notificacoes', contexto.identidade, { filtro: '', pagina: 1 })
  const memoria = { ...visuais, editor }
  const consulta = useListaCadastros('modelos', memoria, contexto)
  const [erro, falhar] = useState(null)
  const [ocupado, ocupar] = useState(false)
  const [sucesso, avisar] = useState(null)
  const emVoo = useRef(false)
  const mudar = (campos) => {
    const { editor: proximoEditor, ...valores } = campos
    if (Object.hasOwn(campos, 'editor')) guardarEditor(proximoEditor)
    if (Object.keys(valores).length) guardar({ ...visuais, ...valores })
  }
  async function abrir(item) {
    if (emVoo.current) return
    emVoo.current = true; ocupar(true); falhar(null)
    try { const dados = await obterCadastro('modelos', item.id, contexto); mudar({ editor: { dados, inicial: dados } }) }
    catch (e) { falhar(e.message) } finally { emVoo.current = false; ocupar(false) }
  }
  async function aprovar(item) {
    if (emVoo.current) return
    emVoo.current = true; ocupar(true); falhar(null)
    try { await aprovarModeloCadastro(item.id, contexto); avisar('Modelo aprovado na loja.'); consulta.recarregar() }
    catch (e) { falhar(e.message) } finally { emVoo.current = false; ocupar(false) }
  }
  const novo = () => { const dados = novoModeloCadastro(); mudar({ editor: { dados, inicial: dados } }) }
  // A lista só muda quando chega resposta: voltar o canal para "Todos" não prova que não há modelo nenhum.
  const [resposta, anotarResposta] = useState({ itens: null, semCanal: false })
  if (resposta.itens !== consulta.itens) anotarResposta({ itens: consulta.itens, semCanal: !memoria.filtro })
  const nenhum = !consulta.carregando && !consulta.erro && consulta.itens.length === 0 && !memoria.filtro && resposta.semCanal
  const botaoNovo = <Botao variante="primario" icone="mais" onClick={novo}>Novo modelo</Botao>
  return <Secao titulo="E-mail e SMS" contagem={consulta.total || null} acoes={nenhum ? null : botaoNovo}>
    {!nenhum && <BarraDeFiltros><Combobox rotulo="Canal" valor={memoria.filtro} opcoes={CANAIS} aoMudar={filtro => mudar({ filtro, pagina: 1 })} /></BarraDeFiltros>}
    {sucesso && <p role="status" className={css.sucesso}>{sucesso}</p>}
    {(erro || consulta.erro) && <div role="alert" className={css.erro}>{erro || consulta.erro}<Botao onClick={() => { falhar(null); consulta.recarregar() }}>Tentar de novo</Botao></div>}
    {/* #3016: na recarga a lista fica (aria-busy); o esqueleto é só da primeira carga. */}
    {consulta.carregando && consulta.itens.length === 0 ? <EsqueletoDeLista linhas={3}>Carregando modelos…</EsqueletoDeLista>
      : nenhum ? <Vazio titulo="Nenhum modelo de e-mail ou SMS" icone="conversa" centro acao={botaoNovo} />
      : consulta.itens.length === 0 ? <Vazio titulo="Nenhum modelo neste canal">Escolha outro canal.</Vazio>
      : <Linhas className={css.linhasDeModelo} aria-busy={consulta.carregando}>{consulta.itens.map(m => <Linha key={m.id} nivel="h3" titulo={m.nome}
        apoio={<><span className={css.amostra}>{NOMES_CANAIS_MODELO[m.canal] ?? m.canal} · versão {m.versao} · {m.assuntoTemplate || m.corpoTemplate}</span>{m.aprovado ? <span className={css.situacao}>Aprovado na loja</span> : <Pilula tom="aviso">Aguardando revisão</Pilula>}</>}
        acoes={<>{!m.aprovado && <Botao disabled={ocupado} onClick={() => aprovar(m)}>Aprovar na loja</Botao>}<BotaoIcone rotulo="Editar" icone="lapis" disabled={ocupado} onClick={() => abrir(m)} /></>} />)}</Linhas>}
    {(memoria.pagina > 1 || temProximaPagina(memoria.pagina, consulta.total)) && <div className={css.acoes}><Botao disabled={memoria.pagina <= 1 || consulta.carregando} onClick={() => mudar({ pagina: memoria.pagina - 1 })}>Anterior</Botao><span>Página {memoria.pagina}</span><Botao disabled={!temProximaPagina(memoria.pagina, consulta.total) || consulta.carregando} onClick={() => mudar({ pagina: memoria.pagina + 1 })}>Próxima</Botao></div>}
    {memoria.editor && <EditorModelo contexto={contexto} editor={memoria.editor} aoMudar={editor => mudar({ editor })} aoFechar={(conferir) => { mudar({ editor: null }); if (conferir) consulta.recarregar() }} aoSalvo={() => { mudar({ editor: null }); avisar('Modelo salvo para revisão.'); consulta.recarregar() }} />}
  </Secao>
}

function EditorModelo({ contexto, editor, aoMudar, aoFechar, aoSalvo }) {
  const id = useId(), { dados, inicial } = editor
  const [ocupado, ocupar] = useState(false)
  const [erro, falhar] = useState(null)
  const [previa, mostrarPrevia] = useState(null)
  const [tentou, tentar] = useState(false)
  const [catalogo, catalogar] = useState([])
  const formulario = useRef(null)
  const emVoo = useRef(false)
  // #4124: sem resposta, o modelo pode já ter ganhado versão; no 409, ganhou. Fechar relê a lista.
  const emDuvida = useRef(false)
  const problemas = problemasDoModelo(dados)
  // #2792: as variáveis {{ x }} do evento viram dica da Mensagem; erro ou 403 só deixam o campo sem dica.
  const { empresaId, identidade } = contexto
  useEffect(() => {
    if (!dados.tipoEvento) return undefined
    const controle = new AbortController()
    variaveisDoModeloCadastro(dados.tipoEvento, { empresaId, identidade }, controle.signal).then(v => { if (!controle.signal.aborted) catalogar(v) }, () => { if (!controle.signal.aborted) catalogar([]) })
    return () => controle.abort()
  }, [dados.tipoEvento, empresaId, identidade])
  const nomeLongo = dados.nome?.length > LIMITE_NOME
  const mudar = (campo, valor) => { aoMudar({ ...editor, dados: { ...dados, [campo]: valor } }); mostrarPrevia(null) }
  async function executar(salvar) {
    if (emVoo.current) return
    emVoo.current = true; ocupar(true); falhar(null)
    try {
      if (salvar) { await salvarCadastro('modelos', dados, contexto); aoSalvo() }
      else mostrarPrevia(await previaModeloCadastro(dados, contexto))
    } catch (e) {
      if (salvar && (semConfirmacao(e) || e.status === 409)) emDuvida.current = true
      falhar(e.codigo === 'IDEMPOTENCY_PAYLOAD_MISMATCH' ? MENSAGEM_CADASTRO_REPETIDO
        : salvar ? falhaDeEscrita('O cadastro não foi salvo.', e, { fica: CONTINUA_AQUI, comChave: true }) : e.message)
    } finally { emVoo.current = false; ocupar(false) }
  }
  function enviar(e) {
    e.preventDefault()
    tentar(true)
    if (Object.values(problemas).some(Boolean)) { requestAnimationFrame(() => formulario.current?.querySelector('[aria-invalid="true"]')?.focus()); return }
    executar(true)
  }
  return <Modal titulo={dados.id ? 'Editar modelo' : 'Novo modelo'} largura="lg" focarCampo aoFechar={ocupado ? undefined : () => aoFechar(emDuvida.current)} segurarFechamento={ocupado} confirmarDescarte={JSON.stringify(dados) !== JSON.stringify(inicial)}
    rodape={<><Botao disabled={ocupado} onClick={e => e.currentTarget.closest('dialog')?.dispatchEvent(new Event('cancel', { cancelable: true }))}>Cancelar</Botao><Botao disabled={ocupado || !dados.corpoTemplate?.trim()} onClick={() => executar(false)}>Ver prévia</Botao><Botao variante="primario" tipo="submit" form={id} disabled={ocupado || nomeLongo} motivo={nomeLongo ? `Use até ${LIMITE_NOME} caracteres no nome do modelo.` : undefined}>{ocupado ? 'Aguarde…' : 'Salvar modelo'}</Botao></>}>
    {erro && <p className={css.erro} role="alert">{erro}</p>}
    <form id={id} ref={formulario} noValidate onSubmit={enviar}><fieldset disabled={ocupado} className={css.formulario}>
      <CampoTexto rotulo="Nome do modelo" obrigatorio erro={tentou && !nomeLongo ? problemas.nome : undefined} aviso={nomeLongo ? problemas.nome : undefined} dica={`${dados.nome?.length ?? 0} de ${LIMITE_NOME} caracteres`} value={dados.nome} disabled={Boolean(dados.id)} onChange={e => mudar('nome', e.target.value)} />
      {!dados.id && <><CampoTexto rotulo="Identificação do modelo" dica="Um nome curto, sem espaços, para identificar este modelo." obrigatorio erro={tentou ? problemas.codigo : undefined} value={dados.codigo} onChange={e => mudar('codigo', e.target.value)} /><Combobox rotulo="Canal" valor={dados.canal} aoMudar={v => mudar('canal', v)} opcoes={CANAIS.slice(1)} /><Combobox rotulo="Quando usar" valor={dados.tipoEvento} aoMudar={v => mudar('tipoEvento', v)} opcoes={EVENTOS_MODELO} /></>}
      <div className={css.larguraTotal}><CampoTexto rotulo="Assunto" value={dados.assuntoTemplate ?? ''} onChange={e => mudar('assuntoTemplate', e.target.value)} /></div>
      <div className={css.larguraTotal}><CampoArea rotulo="Mensagem" dica={dados.tipoEvento ? dicaDasVariaveis(catalogo) : undefined} obrigatorio erro={tentou ? problemas.corpo : undefined} rows={9} value={dados.corpoTemplate ?? ''} onChange={e => mudar('corpoTemplate', e.target.value)} /></div>
    </fieldset></form>
    {previa && <section className={css.previa}><h3>Prévia sem envio</h3><p>{previa.assuntoRenderizado}</p>{dados.canal === 'Email' || dados.canal === 1 ? <iframe title="Prévia do modelo" sandbox="" srcDoc={`<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'"><style>body{font-family:system-ui;overflow-wrap:anywhere;padding:12px}</style>${previa.corpoRenderizado}`} /> : <p className={css.previaTexto}>{previa.corpoRenderizado}</p>}<p className={css.apoio}>Dados do cliente e do pedido serão preenchidos no uso do modelo.</p></section>}
  </Modal>
}

function EtiquetasCadastro({ contexto }) {
  const consulta = useListaCadastros('etiquetas', {}, contexto)
  const [copiar, escolher] = useState(null)
  const [nome, nomear] = useState('')
  const [desenho, desenhar] = useState(null)
  const [edicao, editar] = useState(false)
  const [erro, falhar] = useState(null)
  const [sucesso, avisar] = useState(null)
  const [ocupado, ocupar] = useState(false)
  const emVoo = useRef(false)
  async function executar(item, copia = false) {
    if (emVoo.current) return
    emVoo.current = true; ocupar(true); falhar(null)
    try { if (copia) await (edicao ? editarEtiquetaCadastro : duplicarEtiquetaCadastro)({ ...item, layoutJson: JSON.stringify(desenho) }, nome, contexto); else await definirEtiquetaPadrao(item, contexto); escolher(null); avisar(copia ? 'Modelo salvo.' : 'Modelo padrão atualizado.'); consulta.recarregar() }
    catch (e) { falhar(e.message) } finally { emVoo.current = false; ocupar(false) }
  }
  function abrir(item, existente) {
    try { const layout = JSON.parse(item.layoutJson); if (!layout.size || !Array.isArray(layout.elements)) throw new Error('O desenho desta etiqueta não pôde ser aberto.'); desenhar(layout); escolher(item); editar(existente); nomear(existente ? item.nome : `${item.nome} · loja`); falhar(null) }
    catch { falhar('O desenho desta etiqueta não pôde ser aberto. Atualize a lista e tente de novo.') }
  }
  return <Secao titulo="Etiquetas" contagem={consulta.itens.length || null}
    acoes={<BotaoIcone rotulo="Atualizar" icone="refresh-cw" disabled={consulta.carregando} onClick={consulta.recarregar} />}>
    {sucesso && <p className={css.sucesso} role="status">{sucesso}</p>}
    {(erro || consulta.erro) && <p className={css.erro} role="alert">{erro || consulta.erro}</p>}
    {consulta.carregando && consulta.itens.length === 0 ? <EsqueletoDeLista linhas={3}>Carregando etiquetas…</EsqueletoDeLista> : consulta.itens.length === 0 ? <Vazio titulo="Nenhum modelo de etiqueta disponível" icone="etiqueta" centro />
      : <Linhas className={css.linhasDeModelo} aria-busy={consulta.carregando}>{consulta.itens.map(m => <Linha key={`${m.origem}:${m.id}`} nivel="h3" titulo={m.nome}
        apoio={<><span className={css.amostra}>{[m.origem === 'Sistema' ? 'Modelo de origem' : 'Modelo da loja', m.descricao].filter(Boolean).join(' · ')}</span>{m.isDefault && <span className={css.situacao}>Padrão</span>}</>}
        acoes={<>{m.origem === 'Empresa' && <BotaoIcone rotulo="Editar textos" icone="lapis" disabled={ocupado} onClick={() => abrir(m, true)} />}<Botao disabled={ocupado} onClick={() => abrir(m, false)}>Criar a partir deste</Botao>
          <MenuDeAcoes rotulo={`Mais opções de ${m.nome}`} itens={[!m.isDefault && { chave: 'padrao', rotulo: 'Usar como padrão', icone: 'etiqueta', desabilitado: ocupado, aoEscolher: () => executar(m) }]} /></>} />)}</Linhas>}
    {copiar && <Modal titulo={edicao ? 'Editar modelo de etiqueta' : 'Criar modelo de etiqueta'} largura="md" aoFechar={ocupado ? undefined : () => escolher(null)} segurarFechamento={ocupado} confirmarDescarte={nome !== copiar.nome || JSON.stringify(desenho) !== copiar.layoutJson}
      rodape={<><Botao disabled={ocupado} onClick={e => e.currentTarget.closest('dialog')?.dispatchEvent(new Event('cancel', { cancelable: true }))}>Cancelar</Botao><Botao variante="primario" disabled={ocupado || !nome.trim()} onClick={() => executar(copiar, true)}>{ocupado ? 'Salvando…' : 'Salvar modelo'}</Botao></>}>
      <div className={css.painel}><CampoTexto rotulo="Nome" disabled={ocupado} value={nome} onChange={e => nomear(e.target.value)} /><p>Formato: {desenho.size.w_mm} × {desenho.size.h_mm} mm. Posições e códigos serão preservados.</p>
      {camposDoDesenho(desenho).length > 0 && <p>Campos deste modelo: {camposDoDesenho(desenho).join(', ')}.</p>}
      {desenho.elements.filter(e => e.type === 'text').map((elemento, indice) => <CampoArea key={elemento.id} rotulo={`Texto ${indice + 1}`} dica="Os campos entre chaves serão preenchidos na impressão." disabled={ocupado} erro={elemento.content?.length > 500 ? `Use até 500 caracteres. Agora tem ${elemento.content.length}.` : undefined} value={elemento.content ?? ''} onChange={e => desenhar({ ...desenho, elements: desenho.elements.map(atual => atual.id === elemento.id ? { ...atual, content: e.target.value } : atual) })} />)}
      {erro && <p className={css.erro} role="alert">{erro}</p>}</div>
    </Modal>}
  </Secao>
}
