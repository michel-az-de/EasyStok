import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { Botao } from '../componentes/Botao'
import { ultimoFocoDoModal } from '../componentes/Modal'
import css from './paginaDoPedido.module.css'

// #3537 F10: o "Novo pedido" como página dentro da área de conteúdo do módulo (o `main` marcado), com trilho, menu e topo
// à vista. A tela de baixo fica escondida mas montada: filtros, seleção e rolagem voltam ao fechar. É uma página, não um
// diálogo: Esc não fecha, não há foco preso nem `aria-modal`. Sem o `main` marcado (Balcão), quem chama usa o Modal.
export const areaDoPedido = () => (typeof document === 'undefined' ? null : document.querySelector('[data-area-do-pedido]'))

// Menu, trilho e topo ficam inertes enquanto o pedido é registrado: o resultado nunca se perde por uma navegação.
function tornarInerte(area) {
  const marcados = []
  for (let atual = area; atual && atual.parentElement && atual !== document.body; atual = atual.parentElement) {
    for (const irmao of atual.parentElement.children) {
      if (irmao !== atual && !irmao.inert && !irmao.matches('script, style')) { irmao.inert = true; marcados.push(irmao) }
    }
  }
  return () => marcados.forEach((e) => { e.inert = false })
}

// Mesma forma do Modal (`titulo`, `rodape`, `aoFechar`, `focoDeVolta`, filhos), para quem compõe a janela escolher a casca.
// A Ficha (e qualquer janela modal) aberta por baixo fica escondida junto com a tela, mas um `dialog` modal escondido segue
// bloqueando o documento: formulário e menu ficariam inertes. Enquanto a página está aberta, ela vira janela comum
// (`close()` + `show()` na mesma tarefa, então o `close` que o Modal ouve chega com ela já aberta e é ignorado) e na volta
// reabre como modal, com o foco no botão de origem.
function soltarModais(escondidos) {
  const modais = escondidos.flatMap((e) => [e, ...e.querySelectorAll('dialog')]).filter((d) => d.localName === 'dialog' && d.matches(':modal'))
  // O foco de cada uma é lido antes: o close() e o show() levam o foco a outro lugar e o anotariam no lugar do botão de origem.
  const comFoco = modais.map((d) => [d, ultimoFocoDoModal.get(d)])
  modais.forEach((d) => { d.close(); d.show() })
  return comFoco
}

export function PaginaDoPedido({ area, titulo, voltarPara, aoFechar, aoSair, rodape, focoDeVolta, registrando = false, motivoDaEspera = 'Registrando o pedido', focarCombo = false, children }) {
  const [casca] = useState(() => { const e = document.createElement('div'); e.className = css.casca; return e })
  const tituloRef = useRef(null)
  const sairRef = useRef(aoSair)
  sairRef.current = aoSair
  useLayoutEffect(() => {
    const escondidos = [...area.children].filter((e) => e !== casca).map((e) => [e, e.style.display])
    const modais = soltarModais(escondidos.map(([e]) => e))
    // #3573: o `display: none` zera a rolagem da área e da lista; ela volta igual ao fechar.
    const rolados = [area, ...escondidos.flatMap(([e]) => [e, ...e.querySelectorAll('*')])].filter((e) => e.scrollTop > 0).map((e) => [e, e.scrollTop])
    escondidos.forEach(([e]) => { e.style.display = 'none' })
    area.appendChild(casca)
    return () => {
      const comFoco = casca.contains(document.activeElement)
      casca.remove()
      escondidos.forEach(([e, antes]) => { e.style.display = antes })
      rolados.forEach(([e, y]) => { e.scrollTop = y })
      const voltaram = modais.filter(([d]) => d.isConnected && d.open)
      voltaram.forEach(([d, antes]) => {
        d.close(); d.showModal()
        if (antes?.isConnected && !antes.matches('[data-fechar-canto]')) antes.focus({ preventScroll: true })
      })
      if (comFoco && voltaram.length === 0 && focoDeVolta?.isConnected) focoDeVolta.focus({ preventScroll: true })
    }
  }, [area, casca])
  // Clicar em outro item do menu troca a tela: o formulário fecha (o rascunho já está guardado) e a tela clicada fica.
  useEffect(() => {
    const trocou = () => sairRef.current?.()
    window.addEventListener('hashchange', trocou)
    return () => window.removeEventListener('hashchange', trocou)
  }, [])
  useEffect(() => (registrando ? tornarInerte(area) : undefined), [registrando, area])
  // Sem cliente o foco vai ao combo; com cliente, ao título. Sem flag de "primeira vez": o StrictMode roda o efeito duas vezes
  // e a segunda, com a flag já baixada, tirava o foco do combo.
  useEffect(() => {
    const combo = focarCombo ? casca.querySelector('input[role="combobox"]:not(:disabled)') : null
    ;(combo ?? tituloRef.current)?.focus({ preventScroll: true })
  }, [titulo, casca])
  return createPortal(
    <section className={css.pagina} aria-label={titulo}>
      <header className={css.cabecalho}>
        <Botao variante="texto" className={css.voltar} disabled={registrando} motivo={motivoDaEspera} onClick={aoFechar}>← Voltar para {voltarPara}</Botao>
        <h2 ref={tituloRef} tabIndex={-1} className={css.titulo}>{titulo}</h2>
      </header>
      <div className={css.corpo} data-corpo-da-pagina>{children}</div>
      {rodape && <footer className={css.rodape}>{rodape}</footer>}
    </section>,
    casca,
  )
}
