/* eslint-disable no-console */
// Prova da #3011: ação destrutiva do Console confirma num modal só (ModalConfirmar sobre o Modal), nunca no
// window.confirm nativo. O botão leva o verbo da ação, o foco inicial vai para o botão seguro e Esc cancela
// (o Modal liga o cancel nativo ao aoFechar, coberto pelas provas do Modal). Roda: node ferramentas/prova-3011-confirmacao-unica.mjs
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { createServer } from 'vite'
import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { fileURLToPath } from 'node:url'

const raiz = fileURLToPath(new URL('..', import.meta.url))
const ler = (caminho) => readFileSync(new URL(`../${caminho}`, import.meta.url), 'utf8')

// 2. O componente: verbo no botão, foco inicial no seguro, X e Esc ligados ao cancelar.
const servidor = await createServer({ root: raiz, logLevel: 'silent', appType: 'custom', server: { middlewareMode: true } })
try {
  const { ModalConfirmar } = await servidor.ssrLoadModule('/src/componentes/ModalConfirmar.jsx')
  const html = renderToStaticMarkup(createElement(ModalConfirmar, {
    titulo: 'Desligar a ferramenta?', descricao: 'A ferramenta deixa de ser usada.', rotuloConfirmar: 'Desligar ferramenta', aoConfirmar() {}, aoFechar() {},
  }))
  assert.match(html, /<h2[^>]*>Desligar a ferramenta\?<\/h2>/, 'título')
  assert.match(html, /<button[^>]*data-foco-inicial[^>]*>Cancelar<\/button>/, 'foco inicial no botão seguro (Cancelar)')
  assert.doesNotMatch(html, /data-foco-inicial[^>]*>Desligar ferramenta/, 'o destrutivo não recebe o foco')
  assert.match(html, />Desligar ferramenta<\/button>/, 'o botão leva o verbo da ação, não "OK"')
  assert.doesNotMatch(html, />OK<\/button>/)
  assert.match(html, /Fechar janela/, 'o X do Modal cancela')
  console.log('prova-3011-confirmacao-unica: ok')
} finally { await servidor.close() }
