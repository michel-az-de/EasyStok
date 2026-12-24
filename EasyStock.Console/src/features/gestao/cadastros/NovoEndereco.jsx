import { useEffect, useRef } from 'react'
import { Botao } from '../../../componentes/Botao'
import { CampoTexto } from '../../../componentes/Campo'
import { Icone } from '../../../componentes/Icone'
import { Esqueleto } from '../../../componentes/Esqueleto'
import { mascaraCep, soDigitos } from '../../../dominio/formato'
import { mesmaRuaECidade, paraOForm, pareceRua, rotuloDaSugestao, selosDeCompletude, resumoDeCompletude } from '../../../dominio/buscaDeEndereco.js'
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

export function NovoEndereco({ etapa, irPara, preencher, busca, aoMudarBusca, form, mudar, erros, ocupado, contexto, escolhida, escolher, conferencia, formId, formRef, aoEnviar }) {
  const buscaRef = useRef(null), numeroRef = useRef(null), primeiroRef = useRef(null)
  // O operador que mexer no CEP depois da escolha não tem o valor trocado pela conferência que chega depois.
  const cepMexido = useRef(false)
  const mudarCep = (valor) => { cepMexido.current = true; mudar('cep', valor) }
  // O rascunho manual é o formulário como a pessoa o deixou ao voltar à busca; só 'Preencher à mão' o usa.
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
    const campos = { ...paraOForm(sugestao), ...manter }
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
    const doRascunho = rascunho.current ?? { ...VAZIO, logradouro: pareceRua(busca) ? busca.trim() : '' }
    irPara('formulario', { ...doRascunho, complemento: form.complemento, referencia: form.referencia })
  }
  // Sair do formulário manual guarda o rascunho; o formulário aberto por sugestão ("Editar campos") não vira rascunho.
  const sairDoFormulario = () => { if (manual.current) rascunho.current = { ...form }; irPara('buscar') }
  const selos = selosDeCompletude(form)
  const conferido = conferencia.estado === 'conferido' && soDigitos(form.cep) === soDigitos(conferencia.cep)
  const avisoDoCep = conferencia.estado === 'nao' && !soDigitos(form.cep) ? AVISO_DO_CEP : undefined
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
      <CampoTexto ref={numeroRef} rotulo="Número" value={form.numero ?? ''} erro={erros.numero} disabled={ocupado} onChange={e => mudar('numero', e.target.value)} />
      <CampoTexto rotulo="Complemento" value={form.complemento ?? ''} erro={erros.complemento} disabled={ocupado} onChange={e => mudar('complemento', e.target.value)} />
      <div>
        <CampoTexto rotulo="CEP" value={mascaraCep(form.cep)} erro={erros.cep} aviso={avisoDoCep} disabled={ocupado} inputMode="numeric" autoComplete="postal-code"
          onChange={e => mudarCep(e.target.value)} />
        {conferido && <p className={css.conferido}><Icone nome="check" tamanho={16} />CEP desta rua. Confira pelo número.</p>}
        {conferencia.estado === 'conferindo' && <Esqueleto forma="linha" largura="8ch" />}
      </div>
      <div className={css.campoLargo}>
        <CampoTexto rotulo="Ponto de referência" value={form.referencia ?? ''} erro={erros.referencia} disabled={ocupado} onChange={e => mudar('referencia', e.target.value)} />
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
        erro={erros[chave]} disabled={ocupado} inputMode={chave === 'cep' ? 'numeric' : undefined} autoComplete={chave === 'cep' ? 'postal-code' : undefined}
        onChange={e => (chave === 'cep' ? mudarCep(e.target.value) : mudar(chave, e.target.value))} />)}
    </div>
  </form>
}
