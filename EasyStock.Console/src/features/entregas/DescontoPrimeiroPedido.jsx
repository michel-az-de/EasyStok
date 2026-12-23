import { useId, useState } from 'react'
import { Botao } from '../../componentes/Botao'
import { CampoTexto } from '../../componentes/Campo'
import { useDescontoPrimeiroPedidoApi } from '../../aplicacao/useDescontoPrimeiroPedidoApi'
import { corpoDesconto, erroDoFormularioDesconto, formularioDoDesconto } from '../../dominio/entregasApi'
import css from './entregasApi.module.css'
import layout from './cadastroEntrega.module.css'

// Formulário do desconto (#3545), reaproveitado pelo cartão do Início (#3561): percentual e data limite.
// O formulário espelha o que a API devolveu; percentual vazio ou 0 desliga a promoção.
export function FormularioDoDesconto({ config, erroApi, enviando, salvar, aoSalvar }) {
  const [edicao, setEdicao] = useState(null)
  const [erro, setErro] = useState(null)

  const form = edicao ?? formularioDoDesconto(config)
  const mudar = (parte) => { setEdicao({ ...form, ...parte }); setErro(null) }
  const campo = (k) => ({ value: form[k], disabled: enviando || config === null, onChange: (e) => mudar({ [k]: e.target.value }) })

  const enviar = (e) => {
    e.preventDefault()
    const motivo = erroDoFormularioDesconto(form)
    if (motivo) { setErro(motivo); return }
    salvar(corpoDesconto(form)).then((ok) => { if (ok) { setEdicao(null); aoSalvar?.() } })
  }

  const mensagem = erro ?? erroApi
  return (
    <form className={css.secao} onSubmit={enviar} noValidate>
      <div className={css.formulario}>
        <CampoTexto rotulo="Percentual (%)" inputMode="decimal" autoComplete="off" {...campo('percentual')} />
        <CampoTexto rotulo="Vale até" tipo="date" {...campo('ate')} />
      </div>
      {mensagem && <p className={css.erroCampo} role="alert">{mensagem}</p>}
      <div className={layout.acoesFormulario}>
        <Botao tipo="submit" variante="primario" disabled={enviando || config === null}>Salvar desconto</Botao>
        {edicao && <Botao variante="texto" disabled={enviando} onClick={() => { setEdicao(null); setErro(null) }}>Descartar alterações</Botao>}
      </div>
    </form>
  )
}

// Desconto no primeiro pedido pelo site (#3545): percentual e data limite em `api/minha-vitrine/configuracao`.
export function DescontoPrimeiroPedido() {
  const { config, erro, enviando, indisponivel, salvar, recarregar, recarregando } = useDescontoPrimeiroPedidoApi()
  const titulo = useId()

  if (indisponivel) return null
  return (
    <section className={layout.freteRaio} aria-labelledby={titulo}>
      <div className={layout.cabecalho}>
        <div>
          <h2 id={titulo}>Desconto no primeiro pedido</h2>
          <p className={css.apoio}>
            Vale uma vez por número de WhatsApp confirmado, no pedido feito pelo site. O desconto é sobre os pratos, sem o frete.
            Deixe o percentual vazio ou em 0 para desligar.
          </p>
        </div>
      </div>
      <FormularioDoDesconto config={config} erroApi={erro} enviando={enviando} salvar={salvar} />
      {config === null && erro && <Botao variante="texto" disabled={recarregando} onClick={recarregar}>Tentar de novo</Botao>}
    </section>
  )
}
