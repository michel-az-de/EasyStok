import { useEffect, useRef } from 'react'
import { Botao } from '../../../componentes/Botao'
import { CampoTexto } from '../../../componentes/Campo'
import { Icone } from '../../../componentes/Icone'
import { Esqueleto } from '../../../componentes/Esqueleto'
import { mascaraCep, soDigitos } from '../../../dominio/formato'
import { mesmaRuaECidade, paraOForm, rotuloDaSugestao, ruaParaOFormulario, selosDeCompletude, resumoDeCompletude } from '../../../dominio/buscaDeEndereco.js'
import { MapaDoPonto } from './MapaDoPonto'
import { BuscaDeEndereco } from './BuscaDeEndereco'
import css from './novoEndereco.module.css'

// #4043: o Novo endereço da ficha. Três etapas: buscar (CEP ou rua), confirmar (mapa, cartão e número) e o
// formulário completo de 8 campos (o de antes), que também serve de "Preencher à mão". Quem grava é a FichaCliente,
// pelo `form` e pelo botão do rodapé; a escolha e a conferência do CEP sobem para lá, para o botão saber esperar.
const CAMPOS_ENDERECO = [
  ['logradouro', 'Rua ou avenida', true], ['numero', 'Número'], ['complemento', 'Complemento'], ['bairro', 'Bairro'],
  ['cidade', 'Cidade'], ['estado', 'UF'], ['cep', 'CEP'], ['referencia', 'Ponto de referência'],
]
const AVISO_DO_CEP = 'Não confirmei o CEP desta rua. Confira.'
const localDaRua = (f) => [f.bairro, f.cidade && f.estado ? `${f.cidade} - ${f.estado}` : (f.cidade || f.estado)].filter(Boolean).join(' · ')
const VAZIO = { logradouro: '', numero: '', bairro: '', cidade: '', estado: '', cep: '' }
// Complemento e Ponto de referência não fazem um rascunho.
const temEndereco = (f) => Object.keys(VAZIO).some(chave => String(f[chave] ?? '').trim())

export function NovoEndereco({ etapa, irPara, preencher, busca, aoMudarBusca, form, mudar, erros, ocupado, contexto, escolhida, escolher, conferencia, formId, formRef, aoEnviar }) {
  const buscaRef = useRef(null), numeroRef = useRef(null), primeiroRef = useRef(null)
  // O operador que mexer no CEP depois da escolha não tem o valor trocado pela conferência que chega depois.
  const cepMexido = useRef(false)
  // O que a pessoa digitou: o número (acompanha a troca de sugestão) e os campos do formulário completo (rascunho).
  const numeroDigitado = useRef(false), digitados = useRef(new Set())
  const digitar = (chave, valor) => {
    if (chave === 'cep') cepMexido.current = true
    if (chave === 'numero') numeroDigitado.current = true
    if (etapa === 'formulario') digitados.current.add(chave)
    mudar(chave, valor)
  }
  // O rascunho é o que a pessoa deixou ao voltar à busca; só 'Preencher à mão' o usa. O manual (busca: null) vale
  // sempre; o de "Editar campos" é de um endereço só: vale para o mesmo texto de busca e nunca troca um manual.
  const rascunho = useRef(null), manual = useRef(false)

  // Se a pessoa trocou a rua ou a cidade enquanto a conferência corria, a resposta é de outro endereço: ignora.
  const ruaDaConferencia = Boolean(escolhida) && mesmaRuaECidade(form, escolhida)
  useEffect(() => {
    if (conferencia.estado === 'conferido' && conferencia.cep && !cepMexido.current && ruaDaConferencia) preencher({ cep: conferencia.cep })
  }, [conferencia.estado, conferencia.cep, preencher, ruaDaConferencia])

  // O foco acompanha a etapa: a busca, o número (o que falta na confirmação) ou o primeiro campo do formulário.
  useEffect(() => {
    const alvo = etapa === 'buscar' ? buscaRef.current : etapa === 'confirmar' ? numeroRef.current : primeiroRef.current
    alvo?.focus()
  }, [etapa])

  // Trocar e voltar à busca mantêm Complemento e Ponto de referência já digitados.
  const manter = { complemento: form.complemento, referencia: form.referencia }
  const escolherSugestao = (sugestao) => {
    cepMexido.current = false
    manual.current = false
    digitados.current.clear()
    if (rascunho.current?.busca != null) rascunho.current = null
    const campos = { ...paraOForm(sugestao), ...manter }
    // O número digitado só acompanha a mesma rua e cidade; o que veio de outra sugestão não.
    numeroDigitado.current = numeroDigitado.current && !campos.numero && Boolean(sugestao.logradouro) && mesmaRuaECidade(form, sugestao)
    if (numeroDigitado.current) campos.numero = form.numero
    // Sem rua (cidade de CEP único), o cartão não tem o que confirmar: vai ao formulário completo.
    if (!sugestao.logradouro) { escolher(null); irPara('formulario', campos); return }
    escolher(sugestao)
    irPara('confirmar', campos)
  }
  // "Preencher à mão" abre o rascunho manual ou vazio. Dado de sugestão nunca entra; a rua vem do texto da busca só
  // quando parece rua. Complemento e Ponto de referência são os de agora, em todos os caminhos.
  const preencherAMao = () => {
    escolher(null)
    manual.current = true
    digitados.current.clear()
    const guardado = rascunho.current
    const doRascunho = guardado && (guardado.busca === null || guardado.busca === busca) ? guardado.campos : { ...VAZIO, logradouro: ruaParaOFormulario(busca) }
    numeroDigitado.current = Boolean(doRascunho.numero)
    irPara('formulario', { ...doRascunho, complemento: form.complemento, referencia: form.referencia })
  }
  // Do formulário manual guarda tudo; do aberto por sugestão ("Editar campos"), só o que a pessoa digitou ali.
  const sairDoFormulario = () => {
    // Formulário manual só olhado, sem campo de endereço digitado ali, deixa o rascunho como estava.
    const digitouEndereco = Object.keys(VAZIO).some(chave => digitados.current.has(chave))
    if (manual.current) { if (digitouEndereco) rascunho.current = temEndereco(form) ? { campos: { ...form }, busca: null } : null }
    else if (rascunho.current?.busca !== null) {
      const digitado = Object.fromEntries([...digitados.current].map(chave => [chave, form[chave]]))
      if (temEndereco(digitado)) rascunho.current = { campos: { ...VAZIO, logradouro: ruaParaOFormulario(busca), ...digitado }, busca }
    }
    irPara('buscar')
  }
  const selos = selosDeCompletude(form)
  const conferido = conferencia.estado === 'conferido' && soDigitos(form.cep) === soDigitos(conferencia.cep)
  const avisoDoCep = ruaDaConferencia && conferencia.estado === 'nao' && !soDigitos(form.cep) ? AVISO_DO_CEP : undefined
  const temMapa = Number.isFinite(escolhida?.lat) && Number.isFinite(escolhida?.lng)

  if (etapa === 'buscar') return <div key="buscar" className={`${css.etapa} ${css.etapaBusca}`}>
    <BuscaDeEndereco busca={busca} aoMudarBusca={aoMudarBusca} aoEscolher={escolherSugestao} aoPreencherAMao={preencherAMao} contexto={contexto} campoRef={buscaRef} />
  </div>

  const selosDeCima = <>
    <ul className={css.selos} aria-label="Dados do endereço">
      {selos.map(s => <li key={`${s.chave}-${s.preenchido}`} className={s.preenchido ? `${css.selo} ${css.seloAceso}` : css.selo}>
        {s.preenchido && <Icone nome="check" tamanho={16} />}{s.rotulo}
      </li>)}
    </ul>
    <p className="sr" role="status">{resumoDeCompletude(selos)}</p>
  </>

  if (etapa === 'confirmar' && escolhida) return <form key="confirmar" id={formId} ref={formRef} onSubmit={aoEnviar} className={css.etapa} noValidate>
    <div className={css.peca}>
      {temMapa
        ? <MapaDoPonto lat={escolhida.lat} lng={escolhida.lng} rua={rotuloDaSugestao(escolhida)} />
        : <p className={css.semMapa}>Sem mapa para este endereço.</p>}
      <div className={css.cartao}>
        <span className={css.pinDoCartao} aria-hidden="true"><Icone nome="map-pin" tamanho={20} /></span>
        <span className={css.textoDoCartao}><strong>{form.logradouro}</strong><small>{localDaRua(form)}</small></span>
        <span className={css.acoesDoCartao}>
          <Botao variante="texto" onClick={() => irPara('buscar')} disabled={ocupado}>Trocar</Botao>
          <Botao variante="texto" onClick={() => irPara('formulario')} disabled={ocupado}>Editar campos</Botao>
        </span>
      </div>
    </div>
    {selosDeCima}
    <div className={css.campos}>
      <CampoTexto ref={numeroRef} rotulo="Número" value={form.numero ?? ''} erro={erros.numero} disabled={ocupado} onChange={e => digitar('numero', e.target.value)} />
      <CampoTexto rotulo="Complemento" value={form.complemento ?? ''} erro={erros.complemento} disabled={ocupado} onChange={e => digitar('complemento', e.target.value)} />
      <div>
        <CampoTexto rotulo="CEP" value={mascaraCep(form.cep)} erro={erros.cep} aviso={avisoDoCep} disabled={ocupado} inputMode="numeric" autoComplete="postal-code"
          onChange={e => digitar('cep', e.target.value)} />
        {conferido && <p className={css.conferido}><Icone nome="check" tamanho={16} />CEP desta rua. Confira pelo número.</p>}
        {conferencia.estado === 'conferindo' && <Esqueleto forma="linha" largura="8ch" />}
      </div>
      <div className={css.campoLargo}>
        <CampoTexto rotulo="Ponto de referência" value={form.referencia ?? ''} erro={erros.referencia} disabled={ocupado} onChange={e => digitar('referencia', e.target.value)} />
      </div>
    </div>
  </form>

  return <form key="formulario" id={formId} ref={formRef} onSubmit={aoEnviar} className={`${css.etapa} ${css.formulario}`} noValidate>
    <div>
      <Botao variante="texto" onClick={sairDoFormulario} disabled={ocupado}>Voltar à busca</Botao>
    </div>
    {selosDeCima}
    <div className={css.campos}>
      {CAMPOS_ENDERECO.map(([chave, rotulo, obrigatorio], i) => <CampoTexto key={chave} ref={i === 0 ? primeiroRef : undefined} rotulo={rotulo} obrigatorio={obrigatorio}
        value={chave === 'cep' ? mascaraCep(form.cep) : (form[chave] ?? '')}
        erro={erros[chave]} aviso={chave === 'cep' ? avisoDoCep : undefined} disabled={ocupado} inputMode={chave === 'cep' ? 'numeric' : undefined} autoComplete={chave === 'cep' ? 'postal-code' : undefined}
        onChange={e => digitar(chave, e.target.value)} />)}
    </div>
  </form>
}
