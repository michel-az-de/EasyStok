import { Botao } from '../../../componentes/Botao'
import { CampoSelecao, CampoTexto } from '../../../componentes/Campo'
import { rotuloDaUnidade, UNIDADES_INSUMO, unidadesDeCompra } from '../../../aplicacao/insumos'
import { CamposDaCompra } from './AbaInsumosApi'
import css from '../cardapio/abaCardapio.module.css'

// #3556: criar o insumo sem sair da receita. Fica dentro do formulário dela (formulário não se aninha), por isso o Enter
// é tratado aqui, para criar o insumo e não gravar a receita.
export function NovoInsumoDaReceita({ campos, erro, criando, aoMudar, aoCriar, aoCancelar }) {
  const unidade = campos.embalagem ? 'Un' : campos.unidade
  const mudar = (campo) => (e) => aoMudar({ [campo]: e.target.value })
  const noEnter = (e) => {
    if (e.key !== 'Enter' || e.target.tagName !== 'INPUT') return
    e.preventDefault()
    aoCriar()
  }
  return (
    // eslint-disable-next-line jsx-a11y/no-static-element-interactions
    <div role="group" aria-label="Novo insumo" data-grupo-novo className={`${css.campos} ${css.novoInsumoDaReceita}`} onKeyDown={noEnter}>
      <CampoTexto disabled={criando} rotulo="Nome do insumo" limite={180} value={campos.nome} onChange={mudar('nome')} />
      <CampoSelecao disabled={criando || campos.embalagem} rotulo="Unidade do insumo" value={unidade}
        onChange={(e) => aoMudar({ unidade: e.target.value, unidadeCompra: unidadesDeCompra(e.target.value)[0] })}
        opcoes={UNIDADES_INSUMO.map((u) => ({ valor: u, rotulo: rotuloDaUnidade(u) }))} />
      <CampoTexto disabled={criando} inputMode="decimal" rotulo="Tem hoje (opcional)" value={campos.saldo} onChange={mudar('saldo')} />
      <CamposDaCompra disabled={criando} unidade={unidade} valores={campos} aoMudar={mudar} />
      <label className={`${css.chave} ${css.linhaCompleta}`}>
        <input type="checkbox" disabled={criando} checked={campos.embalagem}
          onChange={(e) => aoMudar({ embalagem: e.target.checked, unidadeCompra: unidadesDeCompra(e.target.checked ? 'Un' : campos.unidade)[0] })} />
        <span>É embalagem</span>
      </label>
      {erro && <p className={`${css.aviso} ${css.linhaCompleta}`} role="alert">{erro}</p>}
      <div className={css.rodapeForm}>
        <Botao variante="texto" disabled={criando} onClick={aoCancelar}>Cancelar insumo</Botao>
        <Botao icone="check" disabled={criando} onClick={aoCriar}>{criando ? 'Criando…' : 'Criar insumo'}</Botao>
      </div>
    </div>
  )
}
