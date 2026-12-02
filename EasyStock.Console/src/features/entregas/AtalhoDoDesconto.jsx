import { useId, useState } from 'react'
import { Botao } from '../../componentes/Botao'
import { useDescontoPrimeiroPedidoApi } from '../../aplicacao/useDescontoPrimeiroPedidoApi'
import { estadoDoDesconto } from '../../dominio/entregasApi'
import { FormularioDoDesconto } from './DescontoPrimeiroPedido'
import css from './atalhoDoDesconto.module.css'

// Atalho no Início (#3561) para ligar ou ajustar o desconto de primeiro pedido sem ir até Entregas › Frete.
// Quem decide se ele existe é o App (ação `ajustarEntrega`); aqui só some se a leitura voltar 403 ou 404.
export function AtalhoDoDesconto() {
  const { config, erro, enviando, indisponivel, salvar } = useDescontoPrimeiroPedidoApi()
  const [aberto, setAberto] = useState(false)
  const titulo = useId()
  const formulario = useId()

  if (indisponivel) return null
  const estado = estadoDoDesconto(config)
  const rotulo = aberto ? 'Fechar' : estado?.situacao === 'desligado' ? 'Ligar' : 'Ajustar'
  return (
    <section className={css.cartao} aria-labelledby={titulo}>
      <div className={css.cabeca}>
        <div>
          <h2 id={titulo} className={css.titulo}>Desconto no primeiro pedido</h2>
          {estado && <p className={css.estado} role="status" data-situacao={estado.situacao}>{estado.texto}</p>}
        </div>
        {estado && <Botao variante="secundario" aria-expanded={aberto} aria-controls={formulario} onClick={() => setAberto(!aberto)}>{rotulo}</Botao>}
      </div>
      {!estado && erro && <p className={css.erro} role="alert">{erro}</p>}
      <div id={formulario} hidden={!aberto}>{aberto && <FormularioDoDesconto config={config} erroApi={erro} enviando={enviando} salvar={salvar} aoSalvar={() => setAberto(false)} />}</div>
    </section>
  )
}
