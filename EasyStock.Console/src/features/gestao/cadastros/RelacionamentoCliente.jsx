import { useEffect, useId, useRef, useState } from 'react'
import { adicionarNotaCadastro, adicionarTagCadastro, removerTagCadastro } from '../../../aplicacao/cadastros'
import { envioDaNota, envioQueSobra, exigirChaveNoPrazo, falhaDaNota } from '../../../aplicacao/envioDaNota'
import { useGravacaoDoAjuste, useRascunhoDoAjuste } from '../../../aplicacao/rascunhosDosAjustes'
import { useAvisoDaNota } from '../../../componentes/avisoDaNota'
import { FalhaDoEnvio } from '../../../componentes/FalhaDoEnvio'
import { Botao } from '../../../componentes/Botao'
import { CampoArea, CampoTexto } from '../../../componentes/Campo'
import { Chip } from '../../../componentes/Chip'
import { Icone } from '../../../componentes/Icone'
import { Modal } from '../../../componentes/Modal'
import { Vazio } from '../../../componentes/Vazio'
import { ehRestricao, ordenarTags, ROTULO_RESTRICAO, rotuloDaTag } from '../../../dominio/cliente'
import { semConfirmacao } from '../../../dominio/falha'
import { previaDasNotas } from '../../../dominio/ficha'
import { AvisoDeFalha } from './AvisoDeFalha'
import { avisoDasNotas, erroDaNota, erroDaTag, LIMITE_DA_NOTA, LIMITE_DA_TAG, mensagemDaFicha } from '../../../dominio/fichaCliente'
import { plural } from '../../../dominio/formato'
import css from './cadastros.module.css'

// #2734: o cadastro mostra o que a Ficha do Atendimento mostra da mesma pessoa: bloqueio, notas internas e tags,
// com as mesmas palavras. Nota e tag gravam sozinhas, fora do formulário: não marcam o cadastro como alterado.
const TITULO = { nota: 'Nota interna', tag: 'Nova tag', tirarTag: 'Tirar tag?' }
const CONFIRMAR = { nota: 'Fixar nota', tag: 'Adicionar tag', tirarTag: 'Tirar tag' }
const SUCESSO = { nota: 'Nota adicionada.', tag: 'Tag adicionada.', tirarTag: 'Tag tirada.' }
const TAG_REPETIDA = 'Esta tag já existe.'
const pedirFechamento = (evento) => evento.currentTarget.closest('dialog')?.dispatchEvent(new Event('cancel', { cancelable: true }))

// `aoRascunhar` avisa quem abre o cadastro de que há nota ou tag sendo escrita: o atalho por endereço espera
// (PainelCadastros), em vez de trocar de pessoa com o texto na tela. O editor monta este bloco com `key` da pessoa.
// `restricoes` chega por propriedade (o bloco também abre fora do Atendimento): a restrição vem primeiro e com alerta.
export function RelacionamentoCliente({ clienteId, nome, relacionamento, contexto, podeEditar, aoGravar, aoRascunhar, restricoes = [] }) {
  const ids = { notas: useId(), tags: useId(), form: useId() }
  const { dados, erro: erroDeLeitura, conferindo, desatualizado, recarregar, conferir, aplicar } = relacionamento
  const [abertas, abrirNotas] = useState(false)
  const [intencao, escolher] = useState(null)
  const [valor, definirValor] = useState('')
  const [erroDoCampo, recusar] = useState(null)
  const [erro, falhar] = useState(null)
  const [ocupado, ocupar] = useState(false)
  const [sucesso, avisar] = useState(null)
  const emVoo = useRef(false)
  // #4174: a nota que saiu e não foi confirmada (texto, chave e falha) fica na memória da visita: sair da tela não a perde.
  const [pendente, guardarPendente] = useRascunhoDoAjuste(`nota-clientes:${clienteId}`)
  const [notaACaminho, iniciarNota] = useGravacaoDoAjuste(`nota-clientes:${clienteId}`)
  // Quem volta com ela a caminho tem na tela a lista de antes: terminado o envio, relê.
  const releAoTerminar = useRef(notaACaminho)
  useEffect(() => {
    if (notaACaminho || !releAoTerminar.current) return
    releAoTerminar.current = false
    recarregar()
  }, [notaACaminho, recarregar])
  // Descartada, a chave ainda vale enquanto a ficha está aberta: escrever o mesmo de novo não duplica.
  const envioDescartado = useRef(null)
  const avisarFora = useAvisoDaNota()
  const formRef = useRef(null)
  const montado = useRef(true)
  useEffect(() => { montado.current = true; return () => { montado.current = false } }, [])
  const comRascunho = Boolean(intencao && intencao.acao !== 'tirarTag' && valor.trim())
  useEffect(() => { aoRascunhar?.(comRascunho); return () => aoRascunhar?.(false) }, [comRascunho, aoRascunhar])
  // #2734: tirada a tag, o chip que tinha o foco sai da tela. O foco vai para "Adicionar tag", na mesma seção; sem
  // isto ele caía no X do cadastro. Roda depois da limpeza do Modal, que devolve o foco antes.
  const botaoTag = useRef(null)
  const focoPendente = useRef(false)
  useEffect(() => {
    if (!focoPendente.current) return
    focoPendente.current = false
    botaoTag.current?.focus()
  })

  if (!dados) {
    return <div className={css.relacionamento}>
      {/* #4168: o aviso com "Tentar de novo" é um só, a faixa acima das colunas. */}
      <p className={css.legenda}>{erroDeLeitura ? 'As notas e as tags não carregaram.' : 'Carregando notas e tags…'}</p>
    </div>
  }

  const { bloqueio, notas, tags } = dados
  const previa = previaDasNotas(notas, abertas)
  const limite = intencao?.acao === 'nota' ? LIMITE_DA_NOTA : LIMITE_DA_TAG
  const tamanho = valor.trim().length
  const acimaDoLimite = tamanho > limite ? (intencao?.acao === 'nota' ? erroDaNota(valor) : erroDaTag(valor)) : null
  const focarCampo = () => requestAnimationFrame(() => formRef.current?.querySelector('textarea, input')?.focus())

  const abrir = (acao, alvo = null) => {
    const nota = acao === 'nota' ? pendente : null
    falhar(nota?.falha ?? null); avisar(null); recusar(null); definirValor(nota?.texto ?? ''); escolher({ acao, alvo })
  }
  const fechar = () => {
    if (emVoo.current) return
    if (intencao?.acao === 'nota' && pendente) { envioDescartado.current = pendente.envio; guardarPendente(null) }
    escolher(null)
  }
  const mudar = (texto) => { definirValor(texto); recusar(null) }

  async function confirmar(evento, repetindo = false) {
    evento?.preventDefault()
    if (emVoo.current || !intencao) return
    const { acao, alvo } = intencao
    const problema = acao === 'nota' ? erroDaNota(valor) : acao === 'tag' ? erroDaTag(valor, tags) : null
    if (problema) { recusar(problema); focarCampo(); return }
    const concluirNota = acao === 'nota' ? iniciarNota() : null
    if (acao === 'nota' && !concluirNota) return
    emVoo.current = true; ocupar(true)
    if (!repetindo) falhar(null)
    const envio = acao === 'nota' ? envioDaNota(pendente?.envio ?? envioDescartado.current, valor.trim(), clienteId) : null
    // Daqui em diante quem a guarda é o rascunho: vencida, mandaria conferir a cada toque.
    if (envio) envioDescartado.current = null
    try {
      exigirChaveNoPrazo(envio)
      const gravado = envio ? await adicionarNotaCadastro(envio.clienteId, envio.texto, contexto, envio.chave)
        : acao === 'tag' ? await adicionarTagCadastro(clienteId, valor.trim(), contexto)
        : await removerTagCadastro(clienteId, alvo, contexto)
      // A Ficha do Atendimento relê a pessoa mesmo que este editor já tenha fechado, e também sem resposta: pode ter entrado.
      aoGravar?.()
      if (envio) guardarPendente(null)
      if (!montado.current) return
      // O que o servidor devolveu entra na lista na hora; a releitura do dossiê só confirma.
      // #4174: a resposta repetida traz a nota que a releitura já pode ter listado.
      if (acao === 'nota' && gravado) aplicar(atual => (atual.notas.some(n => n.id === gravado.id) ? atual : { ...atual, notas: [gravado, ...atual.notas] }))
      if (acao === 'tag' && gravado) aplicar(atual => ({ ...atual, tags: atual.tags.includes(gravado) ? atual.tags : [...atual.tags, gravado] }))
      if (acao === 'tirarTag') { aplicar(atual => ({ ...atual, tags: atual.tags.filter(t => t !== alvo) })); focoPendente.current = true }
      escolher(null); avisar(SUCESSO[acao]); recarregar()
    } catch (e) {
      if (semConfirmacao(e)) aoGravar?.()
      const falha = envio ? { ...falhaDaNota(e), de: envio.texto } : { texto: mensagemDaFicha(acao, e) }
      if (envio) guardarPendente({ texto: valor, envio: envioQueSobra(envio, e), falha })
      if (!montado.current) { if (envio) avisarFora(nome, falha); return }
      // A tag que outra pessoa acabou de pôr volta como 409: o motivo fica no campo e a lista é relida.
      if (acao === 'tag' && e.status === 409) { recusar(TAG_REPETIDA); recarregar(); focarCampo() }
      else { falhar(falha); if (semConfirmacao(e)) conferir() }
    } finally { emVoo.current = false; concluirNota?.(); if (montado.current) ocupar(false) }
  }

  const digitando = intencao && intencao.acao !== 'tirarTag'
  return <div className={css.relacionamento}>
    {/* #2734: a região de aviso fica sempre na tela; o leitor de tela só anuncia o que muda dentro dela. */}
    <div role="status" className={css.vivo}>{sucesso && <p className={css.sucesso}>{sucesso}</p>}{!intencao && conferindo && <p className={css.legenda}>Conferindo as notas e as tags…</p>}</div>
    {!intencao && desatualizado && <AvisoDeFalha oQue="Não deu para atualizar as notas e as tags." erro={desatualizado} aoRepetir={conferir} />}
    {bloqueio && <div className={css.avisoBloqueio}>
      <p className={css.tituloBloqueio}><Icone nome="bloqueio" tamanho={20} /><strong>Cadastro bloqueado</strong><span>vale em todos os canais</span></p>
      <p>{bloqueio.motivo}</p>
      <p className={css.legenda}>O desbloqueio é feito na Ficha do Atendimento.</p>
    </div>}
    <div className={css.notasETags}>
      <section aria-labelledby={ids.notas}>
        <div className={css.barra}><h3 id={ids.notas}>Notas internas</h3>{podeEditar && <Botao icone="mais" disabled={notaACaminho} motivo={notaACaminho ? 'A nota anterior ainda está sendo salva.' : undefined} onClick={() => abrir('nota')}>Adicionar nota</Botao>}</div>
        {notas.length === 0 ? <Vazio variante="linha" titulo="Nenhuma nota interna." />
          : <ul className={css.notas}>{previa.visiveis.map(n => <li key={n.id}>
            <p>{n.texto}</p>
            <small>{[n.autor, n.em].filter(Boolean).join(' · ')}</small>
          </li>)}</ul>}
        {previa.escondidas > 0 && <Botao variante="texto" onClick={() => abrirNotas(true)}>Ver mais {plural(previa.escondidas, 'nota', 'notas')}</Botao>}
        {abertas && notas.length > previaDasNotas(notas).visiveis.length && <Botao variante="texto" onClick={() => abrirNotas(false)}>Mostrar só as mais recentes</Botao>}
        {abertas && avisoDasNotas(notas.length) && <p className={css.legenda}>{avisoDasNotas(notas.length)}</p>}
      </section>
      <section aria-labelledby={ids.tags}>
        <div className={css.barra}><h3 id={ids.tags}>Tags</h3>{podeEditar && <Botao ref={botaoTag} icone="mais" onClick={() => abrir('tag')}>Adicionar tag</Botao>}</div>
        {tags.length === 0 ? <Vazio variante="linha" titulo="Nenhuma tag." />
          : <ul className={css.tags}>{ordenarTags(tags, restricoes).map(t => { const restricao = ehRestricao(t, restricoes); return <li key={t}>
            <Chip papel="tag" icone={restricao ? 'alerta' : undefined} rotuloIcone={restricao ? ROTULO_RESTRICAO : undefined} className={restricao ? css.tagRestricao : undefined}
              onRemover={podeEditar ? () => abrir('tirarTag', t) : undefined} rotuloRemover={`Tirar tag ${rotuloDaTag(t)}`}>{rotuloDaTag(t)}</Chip>
          </li> })}</ul>}
      </section>
    </div>
    {intencao && <Modal titulo={TITULO[intencao.acao]} descricao={intencao.acao === 'nota' ? 'Só a equipe vê. O cliente não recebe.' : undefined} largura="sm" focarCampo={Boolean(digitando)}
      aoFechar={ocupado ? undefined : fechar} segurarFechamento={ocupado} confirmarDescarte={Boolean(digitando) && Boolean(valor.trim()) && !ocupado}
      rodape={<><Botao disabled={ocupado} onClick={digitando ? pedirFechamento : fechar}>Cancelar</Botao>
        <Botao variante={digitando ? 'primario' : 'perigo'} disabled={ocupado} {...(digitando ? { tipo: 'submit', form: ids.form } : { onClick: confirmar })}>{ocupado ? 'Salvando…' : CONFIRMAR[intencao.acao]}</Botao></>}>
      {digitando && <form id={ids.form} ref={formRef} onSubmit={confirmar} noValidate>
        {intencao.acao === 'nota'
          ? <CampoArea rotulo="Texto da nota" rows={4} placeholder="Ex.: prefere a massa mais al dente." value={valor} disabled={ocupado} data-foco-inicial
            erro={erroDoCampo} aviso={acimaDoLimite} dica={`${tamanho} de ${LIMITE_DA_NOTA} caracteres`} onChange={e => mudar(e.target.value)} />
          : <CampoTexto rotulo="Tag" placeholder="Ex.: sem lactose" value={valor} disabled={ocupado} data-foco-inicial autoComplete="off"
            erro={erroDoCampo} aviso={acimaDoLimite} dica="Uma palavra ou expressão curta." onChange={e => mudar(e.target.value)} />}
      </form>}
      {intencao.acao === 'tirarTag' && <p>A tag <strong>{rotuloDaTag(intencao.alvo)}</strong> sai do cadastro e da Ficha do Atendimento.</p>}
      {erro && <FalhaDoEnvio falha={erro} enviado={erro.de} digitado={valor} className={css.faixaDaNota} classeDoTexto={css.erro} ocupado={ocupado} aoRepetir={() => confirmar(null, true)} />}
    </Modal>}
  </div>
}
