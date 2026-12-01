// #3545: o desconto de primeiro pedido aparece na tela (detalhe do pedido e comanda do cliente) e some com desconto 0.
// HTTP controlado (`/api/**` com respostas falsas): prova a tela e o contrato lido, não a API real.
import assert from 'node:assert/strict'
import { mkdirSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { resolve, join } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://localhost:5196'
const evidencias = process.env.EVIDENCIAS_UX ?? resolve(import.meta.dirname, '../.build/3545-ux')
mkdirSync(evidencias, { recursive: true })

// Comanda do cliente: monta o componente real (como a prova 3506) com a comanda que a API devolveria.
const lab = resolve(import.meta.dirname, '../.build/desconto-3545')
mkdirSync(lab, { recursive: true })
writeFileSync(join(lab, 'index.html'), '<html lang="pt-BR"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><div id="root"></div><script type="module" src="/.build/desconto-3545/index.jsx"></script></html>')
writeFileSync(join(lab, 'index.jsx'), `
import React from 'react';import{createRoot}from'react-dom/client';
import{ContextoEstado,ContextoAcoes,ContextoCatalogo}from'/src/aplicacao/contextos.js';
import{SelecaoCompartilhada}from'/src/features/ficha-cliente/ComandaDoCliente.jsx';
import css from '/src/features/ficha-cliente/comanda.module.css';
import '/src/estilos/tokens.css';import '/src/estilos/base.css';
const desconto=new URLSearchParams(location.search).get('d');
const pedido={total:112.5,totalPago:0,itens:[{nome:'Lasanha Bolonhesa',quantidade:5}]};
if(desconto!==null)pedido.desconto=Number(desconto);
const c={linkId:'link-3545',revisao:1,podeEditar:false,totalPrevisto:112.5,rascunho:{observacoes:'',itens:[]},selecao:[],pedido,freteCombinado:0};
createRoot(document.getElementById('root')).render(<ContextoEstado value={{fonteApi:true}}><ContextoAcoes value={{carregarJanelasComanda:async()=>({janelas:[]})}}><ContextoCatalogo value={{respostasProntas:[],cardapio:[]}}><main className="palco" style={{maxWidth:520,margin:'0 auto',padding:12}}><section className={css.clienteCompartilhado}><SelecaoCompartilhada conversaId="11111111-1111-4111-8111-111111111111" comanda={c} ocupado={false} cardapio={[]} salvar={async()=>true}/></section></main></ContextoCatalogo></ContextoAcoes></ContextoEstado>);
`)

const detalheDe = (desconto) => ({
  pedido: { id: 'pedido-1', numeroDoDia: 1, clienteId: 'cli-1', clienteNome: 'Ana Paula', clienteTelefone: '11999990000', status: 'aguardando', total: 112.5, totalPago: 0, origem: 'web', criadoEm: new Date().toISOString(), ...(desconto === undefined ? {} : { desconto }) },
  itens: [{ id: 'i1', nome: 'Lasanha de berinjela', quantidade: 5, unidade: 'un', precoUnitario: 25, subtotal: 125 }],
  pagamentos: [], eventos: [{ tipo: 'criado', criadoEm: new Date().toISOString(), origem: 'web' }],
})
const browser = await chromium.launch({ headless: true })
const erros = []
async function novaPagina(rotas) {
  const contexto = await browser.newContext({ viewport: { width: 1280, height: 900 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'dona', nome: 'Dona de teste' } })))
  await contexto.route('**/api/**', (route) => {
    const req = route.request(), path = new URL(req.url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    assert.equal(req.method(), 'GET', `Escrita inesperada: ${path}`)
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    return rotas(path, ok)
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(12000)
  page.on('pageerror', (e) => erros.push(e.message))
  return { contexto, page }
}

// Detalhe do pedido (Cadastros > Pedidos): `GET api/pedidos/{id}` -> pedido.desconto.
async function detalhe(desconto, nome) {
  const { contexto, page } = await novaPagina((path, ok) => {
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true } })
    if (path === '/api/pedidos') return ok([detalheDe(desconto).pedido], { meta: { totalCount: 1 } })
    if (path === '/api/pedidos/resumo') return ok({ pedidos: 0, vendas: 0, vendido: 0, ticketMedio: 0, aReceber: { valor: 0, pedidos: 0 }, aguardandoPagamento: 0, aguardandoAprovacao: 0, emAndamento: 0, atrasados: 0, cancelados: { valor: 0, pedidos: 0 }, primeiraCompra: 0, recompra: 0, maisVendidos: [], anterior: null })
    if (path === '/api/pedidos/pedido-1') return ok(detalheDe(desconto))
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([])
  })
  await page.goto(`${origem}/#/m/cadastros/pedidos`)
  await page.getByRole('button', { name: /^Abrir Pedido Nº 001 de/ }).click()
  const dialogo = page.getByRole('dialog', { name: /^Pedido Nº 001 de/ })
  await dialogo.waitFor()
  await dialogo.getByText('Lasanha de berinjela').waitFor()
  const totais = dialogo.locator('dl').last()
  const texto = await totais.innerText()
  await page.screenshot({ path: `${evidencias}/detalhe-${nome}.png` })
  await contexto.close()
  return texto
}

// Comanda do cliente: `comandas-cliente` -> comanda.pedido.desconto.
async function comanda(desconto, nome) {
  const { contexto, page } = await novaPagina((_, ok) => ok([]))
  await page.goto(`${origem}/.build/desconto-3545/index.html${desconto === undefined ? '' : `?d=${desconto}`}`)
  const resumo = page.getByText(/^Pedido atual · /)
  await resumo.waitFor()
  await resumo.click()
  await page.getByText(/Pagamento já coberto: R\$/).waitFor()
  const texto = await page.locator('details').first().innerText()
  await page.screenshot({ path: `${evidencias}/comanda-${nome}.png` })
  await contexto.close()
  return texto
}

try {
  const comDesconto = await detalhe(12.5, 'com-desconto')
  assert.match(comDesconto, /Desconto primeiro pedido/, 'detalhe mostra o rótulo do desconto')
  assert.match(comDesconto, /- R\$\s?12,50/, 'detalhe mostra o valor do desconto')
  assert.match(comDesconto, /Total\s+R\$\s?112,50/, 'detalhe mostra o total abatido')
  for (const [valor, nome] of [[0, 'zero'], [undefined, 'ausente']]) {
    const t = await detalhe(valor, `sem-desconto-${nome}`)
    assert.doesNotMatch(t, /Desconto primeiro pedido/, `detalhe sem desconto (${nome}) não mostra a linha`)
    assert.match(t, /Total\s+R\$\s?112,50/)
  }

  const c1 = await comanda(12.5, 'com-desconto')
  assert.match(c1, /Desconto primeiro pedido/, 'comanda mostra o rótulo do desconto')
  assert.match(c1, /- R\$\s?12,50/, 'comanda mostra o valor do desconto')
  assert.match(c1, /Pedido atual · R\$\s?112,50/, 'comanda mostra o total abatido')
  for (const [valor, nome] of [[0, 'zero'], [undefined, 'ausente']]) {
    const t = await comanda(valor, `sem-desconto-${nome}`)
    assert.doesNotMatch(t, /Desconto primeiro pedido/, `comanda sem desconto (${nome}) não mostra a linha`)
  }
  assert.deepEqual(erros, [], 'sem erro de página')
  console.log(`prova-3545-desconto-navegador: ok (capturas em ${evidencias})`)
} finally { await browser.close() }
