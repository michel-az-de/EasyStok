import { useEffect, useRef, useState } from 'react'
import { mapaDoPonto, ZOOM_DO_MAPA } from '../../../dominio/buscaDeEndereco.js'
import css from './novoEndereco.module.css'

// #4043: o cartão do mapa. A grade de azulejos e a posição do pino vêm do domínio; aqui só se mede o cartão
// (ele encolhe no celular) e se desenha. Azulejo que falha some, sem ícone de imagem quebrada.
const MEDIDA_PADRAO = { largura: 400, altura: 200 }
const URL_DO_AZULEJO = (z, x, y) => `https://tile.openstreetmap.org/${z}/${x}/${y}.png`

export function MapaDoPonto({ lat, lng, rua }) {
  const cartao = useRef(null)
  const [medida, medir] = useState(MEDIDA_PADRAO)
  useEffect(() => {
    const el = cartao.current
    if (!el || typeof ResizeObserver === 'undefined') return undefined
    const observador = new ResizeObserver(([entrada]) => {
      const { width, height } = entrada.contentRect
      if (width > 0 && height > 0) medir({ largura: Math.round(width), altura: Math.round(height) })
    })
    observador.observe(el)
    return () => observador.disconnect()
  }, [])
  const { tiles, pino } = mapaDoPonto(lat, lng, { z: ZOOM_DO_MAPA, ...medida })
  return <div ref={cartao} className={css.mapa} role="group" aria-label={`Mapa de ${rua}`}>
    {tiles.map(t => <img key={`${t.x}-${t.y}`} src={URL_DO_AZULEJO(ZOOM_DO_MAPA, t.x, t.y)} alt="" loading="lazy" className={css.azulejo}
      style={{ left: t.left, top: t.top }} onError={e => { e.currentTarget.style.display = 'none' }} />)}
    <span className={css.pino} style={{ left: pino.left, top: pino.top }}>
      <span className={css.halo} aria-hidden="true" />
      <span className={css.pinoCorpo} aria-hidden="true">
        <span className={css.pinoPonta} />
        <span className={css.pinoCabeca}><span className={css.pinoMiolo} /></span>
      </span>
    </span>
    <a className={css.credito} href="https://www.openstreetmap.org/copyright" target="_blank" rel="noopener noreferrer">© OpenStreetMap</a>
  </div>
}
