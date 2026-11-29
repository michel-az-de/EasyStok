import { useEffect, useId, useState } from 'react'
import { Botao } from '../../componentes/Botao'
import { Icone } from '../../componentes/Icone'
import { lerFichaDeAlergenosDoProduto } from '../../aplicacao/edicaoCardapio'
import { divergenciaDaFicha, montarSugestoes, sugerirPelosIngredientes } from '../../dominio/alergenos'
import css from './sugestoesDeAlergenos.module.css'

const ORIGEM = { ficha: 'da ficha', ingredientes: 'dos ingredientes', provavel: 'provável' }

// A ficha técnica só existe em prato ligado a produto. Falha de leitura não trava o editor.
function useFichaDoProduto(produtoId) {
  const [tentativa, setTentativa] = useState(0)
  const [lida, setLida] = useState(null)
  const pedido = produtoId ? `${produtoId}:${tentativa}` : null
  useEffect(() => {
    if (!pedido) return undefined
    let vivo = true
    lerFichaDeAlergenosDoProduto(produtoId)
      .then((ficha) => { if (vivo) setLida({ pedido, ficha }) })
      .catch(() => { if (vivo) setLida({ pedido, falhou: true }) })
    return () => { vivo = false }
  }, [pedido, produtoId])
  const atual = pedido && lida?.pedido === pedido ? lida : null
  return { carregando: Boolean(pedido) && !atual, falhou: Boolean(atual?.falhou), lida: Boolean(atual && !atual.falhou), ficha: atual?.ficha ?? null, tentar: () => setTentativa((t) => t + 1) }
}

function Selo({ selo, aoClicar }) {
  const travado = selo.noCampo || !selo.cabe
  const situacao = selo.noCampo ? 'já está no campo' : !selo.cabe ? 'não cabe no campo' : 'acrescentar ao campo de alérgenos'
  // `aria-disabled` no lugar de `disabled`: o foco do teclado fica no selo depois do clique.
  return (
    <button type="button" className={css.selo} data-origem={selo.origem} aria-disabled={travado || undefined}
      aria-label={`${selo.termo}, ${ORIGEM[selo.origem]}: ${situacao}`} onClick={() => { if (!travado) aoClicar(selo.termo) }}>
      <Icone nome={selo.noCampo ? 'check' : 'mais'} tamanho={16} />
      <span>{selo.termo}</span>
      <small>{selo.noCampo ? `${ORIGEM[selo.origem]} · no campo` : ORIGEM[selo.origem]}</small>
    </button>
  )
}

// #3508: selos de alérgeno abaixo do campo. Só acrescentam texto; quem grava é o Salvar do editor.
export function SugestoesDeAlergenos({ produtoId = null, ingredientes, texto, aoAcrescentar }) {
  const idTitulo = useId()
  const produto = useFichaDoProduto(produtoId)
  const [anuncio, setAnuncio] = useState('')
  const selos = montarSugestoes({ ingredientes, texto, ficha: produto.ficha })
  const divergencia = divergenciaDaFicha(produto.ficha, texto)
  const notas = [...selos.flatMap((s) => s.nota ?? []), ...sugerirPelosIngredientes(ingredientes).avisos]
  const acrescentar = (termo) => { aoAcrescentar(termo); setAnuncio(`${termo} acrescentado ao campo. Salve o prato para gravar.`) }

  return (
    <div className={css.sugestoes} role="group" aria-labelledby={idTitulo}>
      <strong id={idTitulo}>Sugestões de alérgenos</strong>
      <p className={css.aviso}><Icone nome="alerta" tamanho={20} />Pode faltar alérgeno. Confira o rótulo.</p>
      {produto.carregando && <output className={css.ajuda}>Lendo a ficha técnica do produto…</output>}
      {produto.falhou && <div className={css.falha} role="alert"><span>Não consegui ler a ficha técnica do produto. As sugestões abaixo vêm só dos ingredientes.</span><Botao onClick={produto.tentar}>Ler a ficha de novo</Botao></div>}
      {produto.lida && !produto.ficha?.alergenos.length && <p className={css.ajuda}>A ficha técnica do produto não marca alérgenos. Isso não quer dizer que o prato não tem.</p>}
      {divergencia && <div className={css.divergencia} role="status">
        <strong>A ficha técnica e o texto do cardápio estão diferentes</strong>
        {divergencia.faltamNoTexto.length > 0 && <p>Está na ficha e falta no texto: {divergencia.faltamNoTexto.join(', ')}.</p>}
        {divergencia.faltamNaFicha.length > 0 && <p>Está no texto e falta na ficha: {divergencia.faltamNaFicha.join(', ')}.</p>}
      </div>}
      {selos.length > 0
        ? <><ul className={css.selos}>{selos.map((s) => <li key={`${s.origem}:${s.chave}`}><Selo selo={s} aoClicar={acrescentar} /></li>)}</ul>
          <small className={css.ajuda}>Cada selo só acrescenta ao campo. Nada é gravado até você salvar o prato.</small></>
        : !produto.carregando && <small className={css.ajuda}>{ingredientes.trim() ? 'Nenhuma sugestão pelos ingredientes. Isso não quer dizer que o prato não tem alérgeno.' : 'Preencha os ingredientes para receber sugestões.'}</small>}
      {notas.length > 0 && <ul className={css.notas}>{notas.map((nota) => <li key={nota}>{nota}</li>)}</ul>}
      {selos.some((s) => !s.cabe && !s.noCampo) && <p className={css.ajuda}>Há sugestão que não cabe: o campo vai até 200 caracteres. Encurte o texto.</p>}
      <output className={css.anuncio}>{anuncio}</output>
    </div>
  )
}
