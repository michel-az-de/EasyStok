// #3506: a quantidade da comanda é digitável na tela de verdade, no computador e no toque.
import assert from 'node:assert/strict'
import { mkdirSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { resolve, join } from 'node:path'
const require = createRequire(import.meta.url)
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'playwright')
const base = process.env.CONSOLE_URL || 'http://127.0.0.1:5774'
const lab = resolve(import.meta.dirname, '../.build/quantidade-3506')
const saida = resolve(import.meta.dirname, '../../.build/3506/prints')
mkdirSync(lab, { recursive: true }); mkdirSync(saida, { recursive: true })
writeFileSync(join(lab, 'index.html'), '<html lang="pt-BR"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><div id="root"></div><script type="module" src="/.build/quantidade-3506/index.jsx"></script></html>')
writeFileSync(join(lab, 'index.jsx'), `
import React from 'react';import{createRoot}from'react-dom/client';
import{ContextoEstado,ContextoAcoes,ContextoCatalogo}from'/src/aplicacao/contextos.js';
import{SelecaoCompartilhada}from'/src/features/ficha-cliente/ComandaDoCliente.jsx';
import css from '/src/features/ficha-cliente/comanda.module.css';
import '/src/estilos/tokens.css';import '/src/estilos/base.css';
window.salvos=[];const salvar=async(c,rascunho)=>{window.salvos.push(rascunho);return true};
const prato={cardapioItemId:'prato',variacaoId:null,nome:'Lasanha Bolonhesa Clássica',qtd:12,preco:42};
const c={linkId:'link-3506',revisao:1,podeEditar:true,totalPrevisto:504,rascunho:{observacoes:'',itens:[{cardapioItemId:'prato',variacaoId:null,qtd:12}]},selecao:[prato],pedido:null,freteCombinado:null};
createRoot(document.getElementById('root')).render(<ContextoEstado value={{fonteApi:true}}><ContextoAcoes value={{carregarJanelasComanda:async()=>({janelas:[]})}}><ContextoCatalogo value={{respostasProntas:[],cardapio:[]}}><main className="palco" style={{maxWidth:420,margin:'0 auto',padding:12}}><section className={css.clienteCompartilhado}><SelecaoCompartilhada conversaId="11111111-1111-4111-8111-111111111111" comanda={c} ocupado={false} cardapio={[{sku:'prato',nome:prato.nome,preco:42}]} salvar={salvar}/></section></main></ContextoCatalogo></ContextoAcoes></ContextoEstado>);
`)
const browser = await chromium.launch({ headless: true })
const erros = []
try {
  for (const width of [1280, 360]) {
    const toque = width < 500
    const context = await browser.newContext({ viewport: { width, height: 800 }, isMobile: toque, hasTouch: toque, reducedMotion: 'reduce' })
    await context.route(url => url.pathname.startsWith('/api/'), route => route.fulfill({ json: { success: true, data: [] } }))
    const page = await context.newPage(); page.on('pageerror', e => erros.push(e.message))
    await page.goto(base + '/.build/quantidade-3506/index.html')
    const campo = page.getByRole('textbox', { name: 'Quantidade de Lasanha Bolonhesa Clássica' })
    const tocar = alvo => toque ? alvo.tap() : alvo.click()
    await campo.waitFor()
    // Tocar seleciona tudo: digitar substitui, sem emendar no 12.
    await tocar(campo); await page.keyboard.type('150')
    assert.equal(await campo.inputValue(), '150', `substitui o valor (${width})`)
    await page.getByText('R$ 6.300,00').first().waitFor()
    const salvar = page.getByRole('button', { name: 'Salvar itens' })
    await tocar(salvar)
    await page.waitForFunction(() => window.salvos.length === 1)
    assert.equal(await page.evaluate(() => window.salvos[0].itens[0].qtd), 150, `salva o digitado (${width})`)
    // Apagar tudo e tocar em Salvar grava o valor de antes de digitar, não um pedaço dele.
    await tocar(campo); await page.keyboard.type('30')
    await page.keyboard.press('Backspace'); await page.keyboard.press('Backspace')
    assert.equal(await campo.inputValue(), '', 'campo vazio não remove o prato')
    await tocar(salvar)
    await page.waitForFunction(() => window.salvos.length === 2)
    assert.equal(await page.evaluate(() => window.salvos[1].itens[0].qtd), 12, `vazio não salva um pedaço (${width})`)
    assert.equal(await campo.inputValue(), '12', 'volta ao valor que o servidor devolve')
    // Quatro dígitos cabem inteiros e o texto não numérico não entra.
    await tocar(campo); await page.keyboard.type('9999'); await page.keyboard.type('9')
    await page.keyboard.type('a')
    assert.equal(await campo.inputValue(), '9999')
    const medida = await campo.evaluate(el => ({ cabe: el.scrollWidth <= el.clientWidth, fonte: parseFloat(getComputedStyle(el).fontSize), largura: el.getBoundingClientRect().width, altura: el.getBoundingClientRect().height }))
    assert.equal(medida.cabe, true, `"9999" cabe no campo: ${JSON.stringify(medida)}`)
    assert.ok(medida.fonte >= 16 && medida.largura < 120 && medida.altura >= (width <= 759 ? 40 : 36), JSON.stringify(medida))
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, 'sem rolagem lateral')
    assert.equal(await page.getByRole('button', { name: /^Adicionar uma unidade de/ }).isDisabled(), true)
    await campo.evaluate(el => el.blur())
    await page.screenshot({ path: join(saida, 'quantidade-' + width + '.png'), fullPage: true })
    await context.close()
  }
  assert.deepEqual(erros, [])
  console.log('Quantidade digitável: substitui ao focar, salva o digitado, vazio não remove e 9999 cabe em 1280 e 360.')
} finally {
  await browser.close()
}
