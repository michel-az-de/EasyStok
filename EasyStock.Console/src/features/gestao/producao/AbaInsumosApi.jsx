import { useRef, useState } from 'react'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { Modal } from '../../../componentes/Modal'
import { Botao } from '../../../componentes/Botao'
import { Vazio } from '../../../componentes/Vazio'
import { CampoSelecao, CampoTexto } from '../../../componentes/Campo'
import { Pilula } from '../../../componentes/Pilula'
import { TopoDaTela } from '../../../componentes/TopoDaTela'
import { BotaoIcone } from '../../../componentes/BotaoIcone'
import { MenuDeAcoes } from '../../../componentes/MenuDeAcoes'
import { Explicacao } from '../../../componentes/Explicacao'
import { useInsumosApi } from '../../../aplicacao/useInsumosApi'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { compraDoCusto, ondeOInsumoEUsado, rotuloDaEmbalagem, rotuloDaUnidade, UNIDADES_INSUMO, unidadesDeCompra } from '../../../aplicacao/insumos'
import { moeda, textoDosCentavos } from '../../../dominio/formato'
import { algumPassaDoLimite } from '../../../componentes/limiteDoCampo'
import css from '../cardapio/abaCardapio.module.css'
import producao from './producao.module.css'

// M2 › Insumos (M2.3, #1496). O intermediário (molho, recheio, massa laminada) e a embalagem, com o
// saldo, o mínimo e em quantas receitas entra. Abaixo do mínimo aparece em "Comprar". Farinha e ovo
// ficam fora (US-067). A Cozinha consulta; cadastrar e ajustar exigem a capacidade da sessão.
const formatar = (n) => (Number.isInteger(n) ? String(n) : n.toLocaleString('pt-BR', { maximumFractionDigits: 2 }))
// #2363: o custo aparece e volta ao campo no formato de compra ("R$ 4,50 por kg"), não por grama.
// O preço vai ao campo com vírgula, como ela digita (#2081: "2.125" seria lido como milhar).
const precoNoCampo = (preco) => textoDosCentavos(Math.round(preco * 100))
const compraNoCampo = (custo, unidade) => {
  const compra = compraDoCusto(custo, unidade)
  return compra
    ? { preco: precoNoCampo(compra.preco), quantidade: String(compra.quantidade), unidadeCompra: compra.unidadeCompra }
    : { preco: '', quantidade: '1', unidadeCompra: unidadesDeCompra(unidade)[0] }
}
const custoNaLista = (custo, unidade) => {
  const compra = compraDoCusto(custo, unidade)
  return `custo ${moeda(compra.preco)} por ${compra.quantidade > 1 ? `${compra.quantidade} ` : ''}${rotuloDaUnidade(compra.unidadeCompra)}`
}

// "Paguei R$ __ por __ [kg]": o sistema faz a conta até a unidade do insumo.
// #3016: obrigatório leva "*" (prop obrigatorio); o que pode ficar vazio fica sem marca.
export function CamposDaCompra({ valores, aoMudar, unidade, disabled, nome = '' }) {
  return (
    <fieldset className={`${css.compra} ${css.linhaCompleta}`} disabled={disabled}>
      <legend>Preço de compra</legend>
      <CampoTexto inputMode="decimal" rotulo="Paguei (R$)" aria-label={`Preço pago${nome && ` por ${nome}`}`} value={valores.preco} onChange={aoMudar('preco')} />
      <CampoTexto inputMode="decimal" rotulo="por" aria-label={`Quantidade comprada${nome && ` de ${nome}`}`} value={valores.quantidade} onChange={aoMudar('quantidade')} />
      <CampoSelecao rotulo="Unidade da compra" value={valores.unidadeCompra} onChange={aoMudar('unidadeCompra')}
        opcoes={unidadesDeCompra(unidade).map((u) => ({ valor: u, rotulo: rotuloDaUnidade(u) }))} />
    </fieldset>
  )
}

// #1585: o aviso sai junto do formulário que o causou, como no Estoque do dia e nas Receitas.
// `avisarEm(origem)` fecha o aviso anterior e diz onde sai o próximo: no cadastro, no ajuste do
// insumo (o id dele) ou, sem origem, no topo.
const CADASTRO = 'cadastro'

function LinhaInsumo({ insumo, gestao, podeEditar, aviso, avisarEm }) {
  const [editando, setEditando] = useState(false)
  const [minimo, setMinimo] = useState(insumo.minimo ?? '')
  const [compra, setCompra] = useState(() => compraNoCampo(insumo.custo, insumo.unidade))
  const [ocupado, setOcupado] = useState(false)
  const un = rotuloDaUnidade(insumo.unidade)

  const fazer = async (acao) => {
    if (ocupado) return false
    setOcupado(true)
    try { return await acao() } finally { setOcupado(false) }
  }

  const salvar = (evento) => {
    evento.preventDefault()
    avisarEm(insumo.id)
    fazer(() => gestao.atualizar(insumo.id, { minimo, ...compra, unidade: insumo.unidade })).then((ok) => { if (ok !== false) setEditando(false) })
  }

  return (
    <li className={producao.insumo} aria-busy={ocupado}>
      <div className={producao.insumoNomes}>
        <span className={css.nome}>{insumo.nome}</span>
        <span className={`${css.detalhe} ${producao.insumoDetalhe}`}>
          {ondeOInsumoEUsado(insumo)}
          {insumo.custo != null ? ` · ${custoNaLista(insumo.custo, insumo.unidade)}` : ''}
          {insumo.embalagem ? ` · ${rotuloDaEmbalagem(insumo)}` : ''}
        </span>
      </div>
      <span className={producao.saldo}>{formatar(insumo.saldo)} {un}</span>
      <span className={producao.minimo}>
        {insumo.comprar && <Pilula tom="aviso" fina>Abaixo do mínimo ({insumo.minimo} {un})</Pilula>}
        {!insumo.comprar && insumo.minimo != null && `Mínimo ${insumo.minimo} ${un}`}
      </span>
      {podeEditar && editando && (
        <Modal titulo={`Ajustar ${insumo.nome}`} aoFechar={ocupado ? undefined : () => { avisarEm(null); setEditando(false) }}>
        <form className={`${css.campos} ${css.formulario} ${css.ajusteInsumo}`} onSubmit={salvar}>
          <CampoTexto disabled={ocupado} inputMode="numeric" rotulo={`Mínimo (${un})`} aria-label={`Mínimo de ${insumo.nome}`} value={minimo} onChange={(e) => setMinimo(e.target.value)} />
          <CamposDaCompra disabled={ocupado} nome={insumo.nome} unidade={insumo.unidade} valores={compra}
            aoMudar={(campo) => (e) => setCompra((atual) => ({ ...atual, [campo]: e.target.value }))} />
          {aviso && <p className={`${css.aviso} ${css.linhaCompleta}`} role="alert">
            Não foi possível salvar o ajuste. {aviso}
            {' '}<Botao variante="texto" onClick={() => avisarEm(null)}>Fechar aviso</Botao>
          </p>}
          <div className={css.rodapeForm}>
            <Botao variante="texto" disabled={ocupado} onClick={() => { if (aviso) avisarEm(null); setEditando(false) }}>Cancelar</Botao>
            <Botao tipo="submit" variante="primario" icone="check" disabled={ocupado}>{ocupado ? 'Salvando…' : 'Salvar ajuste'}</Botao>
          </div>
        </form>
        </Modal>
      )}
      {podeEditar && (
        <div className={producao.insumoAcoes}>
          <Botao variante="secundario" icone="lapis" aria-label={`Ajustar ${insumo.nome}`} disabled={ocupado} aria-haspopup="dialog" onClick={() => {
            setMinimo(insumo.minimo ?? ''); setCompra(compraNoCampo(insumo.custo, insumo.unidade)); setEditando(true)
          }}><span className="sr-no-celular">Ajustar</span></Botao>
          <MenuDeAcoes rotulo={`Mais opções de ${insumo.nome}`} itens={[{
            chave: 'embalagem', icone: 'package', desabilitado: ocupado,
            rotulo: insumo.embalagem ? 'Não é embalagem' : 'Marcar como embalagem',
            aoEscolher: () => { avisarEm(null); fazer(() => gestao.marcarEmbalagem(insumo.id, !insumo.embalagem)) },
          }]} />
        </div>
      )}
    </li>
  )
}

export function AbaInsumosApi() {
  const { acoes } = useAcessoModulos()
  const podeEditar = acoes.editarProducao === true
  const gestao = useInsumosApi()
  const NOVO = { nome: '', unidade: 'G', minimo: '', preco: '', quantidade: '', unidadeCompra: 'Kg', saldo: '', embalagem: false }
  const [novo, setNovo] = useState(NOVO)
  const [criando, setCriando] = useState(false)
  const [cadastroAberto, setCadastroAberto] = useState(false)
  const [origemDoAviso, setOrigemDoAviso] = useState(null)
  // #2258 (auditoria P6): o nome vazio não apaga o botão; o clique mostra o erro sob o campo e foca nele.
  const [erroDoNome, setErroDoNome] = useState(null)
  const nomeRef = useRef(null)

  if (gestao.estado === 'carregando') return <EsqueletoDeLista linhas={5} altura="calc(var(--toque) * 2)">Carregando os insumos…</EsqueletoDeLista>
  if (gestao.estado === 'erro' && gestao.insumos.length === 0) {
    return (
      <Vazio icone="alerta" role="alert" titulo="Não foi possível carregar os insumos"
        acao={<Botao icone="refresh-cw" onClick={gestao.recarregar}>Tentar de novo</Botao>}>
        {gestao.erro}
      </Vazio>
    )
  }

  const comprar = gestao.insumos.filter((i) => i.comprar)
  const avisarEm = (origem) => {
    gestao.fecharAviso()
    setOrigemDoAviso(origem)
  }
  // Sem formulário para receber o aviso (o insumo saiu da lista), ele volta ao topo.
  const avisoNoFormulario = origemDoAviso === CADASTRO ? podeEditar && cadastroAberto : gestao.insumos.some((i) => i.id === origemDoAviso)
  const mudarNovo = (campo) => (e) => {
    if (campo === 'nome') setErroDoNome(null)
    const valor = e.target.value
    // A unidade da compra segue a família da unidade do insumo (g com kg, ml com L).
    setNovo((atual) => ({ ...atual, [campo]: valor, ...(campo === 'unidade' ? { unidadeCompra: unidadesDeCompra(valor)[0] } : {}) }))
  }
  const fecharCadastro = () => { avisarEm(null); setErroDoNome(null); setCadastroAberto(false) }
  const cadastrar = (evento) => {
    evento.preventDefault()
    // #2792: o nome passa do limite de 180 (espelha o servidor): o aviso fica no campo e o envio trava.
    if (criando || algumPassaDoLimite([novo.nome, 180])) return
    if (!novo.nome.trim()) { setErroDoNome('Informe o nome do insumo.'); nomeRef.current?.focus(); return }
    avisarEm(CADASTRO)
    setCriando(true)
    Promise.resolve(gestao.criar(novo)).then((ok) => { if (ok !== false) { setNovo({ ...NOVO, unidade: novo.unidade, unidadeCompra: novo.unidadeCompra, embalagem: novo.embalagem }); setCadastroAberto(false) } }).finally(() => setCriando(false))
  }

  const semInsumo = gestao.insumos.length === 0
  // Embalagem conta por unidade: o saldo e a compra seguem em un.
  const unidadeDoNovo = novo.embalagem ? 'Un' : novo.unidade
  const abrirCadastro = <Botao variante="primario" icone="mais" aria-haspopup="dialog" onClick={() => { avisarEm(CADASTRO); setErroDoNome(null); setCadastroAberto(true) }}>Cadastrar insumo</Botao>
  return (
    <div className={css.aba}>
      {gestao.estado === 'erro' && <p className={css.aviso} role="alert">
        Os insumos não foram atualizados. A lista abaixo pode estar desatualizada. {gestao.erro}
        {' '}<Botao variante="texto" icone="refresh-cw" onClick={gestao.recarregar}>Recarregar insumos</Botao>
      </p>}
      {gestao.aviso && !avisoNoFormulario && (
        <p className={css.aviso} role="alert">
          {gestao.aviso} <Botao variante="texto" onClick={gestao.fecharAviso}>Fechar</Botao>
        </p>
      )}

      {/* #2235 (banca B1-B3): sem insumo, a tela é um estado vazio e o botão fica junto da frase. */}
      <TopoDaTela titulo="Insumos">
        <BotaoIcone rotulo="Atualizar" icone="refresh-cw" onClick={gestao.recarregar} />
        <Explicacao rotulo="O que é insumo">
          Insumo é o que entra na receita: molho de tomate em gramas, massa fresca em quilos, embalagem em unidades. Com eles, a receita calcula o custo por porção.
        </Explicacao>
        {podeEditar && semInsumo === false && abrirCadastro}
      </TopoDaTela>

      {!semInsumo && (
      <section className={producao.comprar} aria-labelledby="insumos-comprar">
        <h3 id="insumos-comprar" className={css.tituloSecao}>Comprar</h3>
        {comprar.length === 0
          ? <p className={css.descricao}>Nenhum insumo abaixo do mínimo.</p>
          : <ul className={producao.listaComprar} aria-label="Insumos para comprar">{comprar.map((i) => <li key={i.id}><strong>{i.nome}</strong><small>tem {formatar(i.saldo)} {rotuloDaUnidade(i.unidade)} · mínimo {formatar(i.minimo)} {rotuloDaUnidade(i.unidade)}</small></li>)}</ul>}
      </section>
      )}

      <section className={producao.blocoDeLista} aria-labelledby={semInsumo ? undefined : 'insumos-lista'} aria-label={semInsumo ? 'Insumos cadastrados' : undefined}>
        {!semInsumo && <h3 id="insumos-lista" className={css.tituloSecao}>Insumos cadastrados <small className={producao.contagem}>{gestao.insumos.length}</small></h3>}
        {semInsumo ? (
          <Vazio icone="package" titulo="Nenhum insumo cadastrado" acao={podeEditar ? abrirCadastro : null}>
            {podeEditar ? 'Ex.: molho de tomate, massa fresca ou embalagem.' : 'Ex.: molho de tomate. Quem gerencia a produção cadastra.'}
          </Vazio>
        ) : (
          <ul className={producao.insumos}>
            {gestao.insumos.map((i) => <LinhaInsumo key={i.id} insumo={i} gestao={gestao} podeEditar={podeEditar}
              aviso={origemDoAviso === i.id ? gestao.aviso : null} avisarEm={avisarEm} />)}
          </ul>
        )}
      </section>

      {podeEditar ? <>
      {cadastroAberto && <Modal titulo="Cadastrar insumo" aoFechar={criando ? undefined : fecharCadastro} largura="min(720px, calc(100vw - 24px))"><form className={`${css.campos} ${css.formulario} ${css.cadastroInsumo}`} onSubmit={cadastrar} aria-label="Cadastrar insumo">
        <CampoTexto ref={nomeRef} erro={erroDoNome} disabled={criando} rotulo="Nome do insumo" obrigatorio placeholder="Ex.: farinha de trigo" limite={180} value={novo.nome} onChange={mudarNovo('nome')} />
        <CampoSelecao disabled={criando} rotulo="Unidade" value={novo.unidade} onChange={mudarNovo('unidade')} opcoes={UNIDADES_INSUMO.map((u) => ({ valor: u, rotulo: rotuloDaUnidade(u) }))} />
        <CampoTexto disabled={criando} inputMode="numeric" rotulo="Mínimo" value={novo.minimo} onChange={mudarNovo('minimo')} />
        <CampoTexto disabled={criando} inputMode="decimal" rotulo={`Quanto tem hoje (${rotuloDaUnidade(unidadeDoNovo)})`} dica="Vira o saldo inicial no Estoque" value={novo.saldo} onChange={mudarNovo('saldo')} />
        <CamposDaCompra disabled={criando} unidade={unidadeDoNovo} valores={novo} aoMudar={mudarNovo} />
        <label className={`${css.chave} ${css.linhaCompleta}`}>
          <input type="checkbox" disabled={criando} checked={novo.embalagem} onChange={(e) => { const embalagem = e.target.checked; setNovo((atual) => ({ ...atual, embalagem, unidadeCompra: unidadesDeCompra(embalagem ? 'Un' : atual.unidade)[0] })) }} />
          <span>É embalagem<span className={css.ajudaEmbalagem}>Bandeja, selo ou pote. Conta por unidade e é descontada em toda produção.</span></span>
        </label>
        {origemDoAviso === CADASTRO && gestao.aviso && <p className={`${css.aviso} ${css.linhaCompleta}`} role="alert">
          Não foi possível cadastrar o insumo. {gestao.aviso}
          {' '}<Botao variante="texto" onClick={gestao.fecharAviso}>Fechar aviso</Botao>
        </p>}
        {/* Mesmo rodapé da edição: Cancelar à esquerda, o primário à direita. */}
        <div className={css.rodapeForm}>
          <Botao variante="texto" disabled={criando} onClick={fecharCadastro}>Cancelar</Botao>
          <Botao tipo="submit" variante="primario" icone="check" disabled={criando || algumPassaDoLimite([novo.nome, 180])}>{criando ? 'Cadastrando…' : 'Salvar insumo'}</Botao>
        </div>
      </form></Modal>}</> : <p className={css.descricao}>Seu perfil permite apenas consultar os insumos.</p>}
    </div>
  )
}
