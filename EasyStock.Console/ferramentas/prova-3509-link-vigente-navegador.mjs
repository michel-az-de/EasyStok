/* eslint-disable no-console */
// #3509: o modal "Enviar cardápio" na tela de verdade, com as ações reais e HTTP controlado (nada chama a loja).
// Capturas em EVIDENCIAS_3509 (padrão `.build/3509/prints`).
//
//   node ferramentas/rodar-provas.mjs prova-3509
import assert from 'node:assert/strict'
import { mkdirSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { resolve, join } from 'node:path'
const require = createRequire(import.meta.url)
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'playwright')
const base = process.env.CONSOLE_URL || 'http://127.0.0.1:5774'
const lab = resolve(import.meta.dirname, '../.build/link-3509')
const saida = process.env.EVIDENCIAS_3509 || resolve(import.meta.dirname, '../../.build/3509/prints')
mkdirSync(lab, { recursive: true }); mkdirSync(saida, { recursive: true })
writeFileSync(join(lab, 'index.html'), '<html lang="pt-BR"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><div id="root"></div><script type="module" src="/.build/link-3509/index.jsx"></script></html>')
writeFileSync(join(lab, 'index.jsx'), `
import React,{useState} from 'react';import{createRoot}from'react-dom/client';
import{ContextoEstado,ContextoAcoes,ContextoCatalogo}from'/src/aplicacao/contextos.js';
import{criarAcoes}from'/src/aplicacao/criarAcoes.js';
import{comApi}from'/src/aplicacao/acoesApi.js';
import{ModalCompartilharComanda}from'/src/features/atendimento/CompartilharComanda.jsx';
import '/src/estilos/tokens.css';import '/src/estilos/base.css';
const fechada=new URLSearchParams(location.search).has('fechada');
const nova=(id,nome)=>({id,nome,canal:'WhatsApp',numeroComanda:72,mensagens:[],janelaExpiraEm:new Date(Date.now()+(fechada?-1:1)*3600000).toISOString()});
const conversas={c1:nova('c1','Maria Souza'),c2:nova('c2','Joana Lima')};
const refs={despachar:()=>{},agoraRef:{current:Date.now()},estadoRef:{current:{conversas:Object.values(conversas)}}};
const acoes=comApi(criarAcoes({...refs,pendentes:{current:[]},consultarAgente:async()=>{},perguntarAssistente:async()=>'',pedirNotificacaoDoNavegador:async()=>{}}),refs);
const canais=[{nome:'WhatsApp',temJanela:true,horasJanela:24,aceitaModelo:true}];
function Tela(){const[id,setId]=useState('c1');const[aberto,setAberto]=useState(true);window.trocar=setId;
return aberto?<ModalCompartilharComanda conversa={conversas[id]} aoFechar={()=>setAberto(false)}/>:<p>modal fechado</p>}
createRoot(document.getElementById('root')).render(<ContextoEstado value={{fonteApi:true,agora:Date.now()}}><ContextoAcoes value={acoes}><ContextoCatalogo value={{canais,cardapio:[],respostasProntas:[]}}><Tela/></ContextoCatalogo></ContextoAcoes></ContextoEstado>);
`)

const URL_ATUAL = 'https://loja.test/comanda.html?c=link-que-o-cliente-tem-0001'
const URL_NOVA = 'https://loja.test/comanda.html?c=link-novo-gerado-agora-0002'
const itens = [{ cardapioItemId: 'p1', variacaoId: null, nome: 'Lasanha Bolonhesa', qtd: 2, preco: 42, observacao: 'sem cebola' }]
const consulta = (mudancas = {}) => ({
  url: URL_ATUAL, expiraEm: new Date(Date.now() + 20 * 3600000).toISOString(), podeEditar: true, itens,
  podeReenviar: true, motivo: null, numeroComanda: 72, ...mudancas,
})
const impedido = (motivo, mudancas = {}) => consulta({ podeReenviar: false, motivo, ...mudancas })

const browser = await chromium.launch({ headless: true })
const erros = []
let casos = 0
async function cena(nome, { respostas, fechada = false, largura = 1280 }, roteiro) {
  const context = await browser.newContext({ viewport: { width: largura, height: 900 }, reducedMotion: 'reduce' })
  await context.addInitScript(() => {
    sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 't', expiraEm: Date.now() + 3600000, empresa: { id: 'e' }, usuario: { id: 'u' } }))
    window.copiados = []
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText: async (t) => { window.copiados.push(t) } } })
  })
  const rede = { consultas: [], geracoes: [], mensagens: [] }
  await context.route(url => url.pathname.startsWith('/api/'), async (route) => {
    const pedido = route.request(); const url = new URL(pedido.url()); const metodo = pedido.method()
    const id = url.pathname.split('/')[4]
    if (url.pathname.endsWith('/link-cardapio') && metodo === 'GET') {
      rede.consultas.push(id)
      const resposta = await respostas(id, rede.consultas.length)
      return resposta.status
        ? route.fulfill({ status: resposta.status, json: { success: false, error: { message: resposta.mensagem } } })
        : route.fulfill({ json: { success: true, data: resposta } })
    }
    if (url.pathname.endsWith('/link-cardapio')) {
      rede.geracoes.push(url.search)
      return route.fulfill({ json: { success: true, data: { token: 'x', url: URL_NOVA, expiraEm: consulta().expiraEm, numeroComanda: 72, reaproveitado: false } } })
    }
    if (url.pathname.endsWith('/mensagens') && metodo === 'POST') {
      rede.mensagens.push(pedido.postDataJSON().texto)
      return route.fulfill({ json: { success: true, data: { id: 'm1', texto: pedido.postDataJSON().texto, direcao: 'Saida', autor: 'Dona', enviadaEm: new Date().toISOString(), status: 'Enviada' } } })
    }
    return route.fulfill({ json: { success: true, data: [] } })
  })
  const page = await context.newPage(); page.on('pageerror', e => erros.push(`${nome}: ${e.message}`))
  await page.goto(`${base}/.build/link-3509/index.html${fechada ? '?fechada' : ''}`)
  const modal = page.getByRole('dialog')
  await modal.waitFor()
  const botao = (rotulo) => modal.getByRole('button', { name: rotulo, exact: true })
  const ve = (texto) => modal.getByText(texto).first().waitFor({ timeout: 5000 })
  const texto = () => modal.innerText()
  const captura = async (arquivo) => {
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, `${nome}: sem rolagem lateral`)
    await page.screenshot({ path: join(saida, `${arquivo}-${largura}.png`), fullPage: true })
  }
  try {
    await roteiro({ page, modal, botao, ve, texto, captura, rede })
    casos++; console.log(`ok  ${nome}`)
  } catch (erro) {
    throw new Error(`${nome}: ${erro.message}`)
  } finally { await context.close() }
}

try {
  for (const largura of [1280, 360]) {
    await cena(`válido: prévia, itens e reenvio sem gerar link (${largura})`, { largura, respostas: () => consulta() }, async ({ page, botao, ve, texto, captura, rede }) => {
      await ve(URL_ATUAL); await ve(/2× Lasanha Bolonhesa/); await ve(/sem cebola/); await ve(/O cliente já tem este link/)
      await captura('valido')
      await botao('Copiar link').click()
      await botao('Link copiado').waitFor()
      assert.deepEqual(await page.evaluate(() => window.copiados), [URL_ATUAL])
      await botao('Reenviar o mesmo').click()
      await page.getByText('modal fechado').waitFor()
      assert.deepEqual(rede.geracoes, [], 'copiar e reenviar não fazem POST de link')
      assert.equal(rede.consultas.length, 3, 'abrir, copiar e reenviar consultam o link')
      assert.equal(rede.mensagens.length, 1)
      assert.ok(rede.mensagens[0].includes(URL_ATUAL), await Promise.resolve(rede.mensagens[0]))
      assert.ok(!(await page.content()).includes(URL_NOVA), 'nenhum link novo apareceu')
      void texto
    })
    await cena(`perto de vencer: motivo e novo só por escolha (${largura})`, { largura, respostas: () => impedido('perto_de_vencer', { expiraEm: new Date(Date.now() + 3600000).toISOString() }) }, async ({ botao, ve, captura, rede }) => {
      await ve(/menos de 2 horas/); await ve(/deixa de valer/); await ve(/2× Lasanha/)
      assert.equal(await botao('Reenviar o mesmo').count(), 0)
      await captura('perto-de-vencer')
      assert.deepEqual(rede.geracoes, [], 'abrir o modal não gera link')
      await botao('Gerar novo e copiar').click()
      await ve(URL_NOVA)
      assert.deepEqual(rede.geracoes, ['?novo=true'])
    })
    await cena(`só copiado: avisa que existe link fora da conversa (${largura})`, { largura, respostas: () => impedido('nao_enviado', { url: null }) }, async ({ page, botao, ve, captura, rede }) => {
      await ve(/não saiu pela conversa/); await ve(/deixa de valer/)
      assert.equal(await botao('Gerar e copiar').count(), 0, 'o botão diz que o link é novo')
      assert.equal(await botao('Copiar link').count(), 0)
      await captura('so-copiado')
      assert.deepEqual(rede.geracoes, [])
      await botao('Gerar novo e enviar').click()
      await page.getByText('modal fechado').waitFor()
      assert.deepEqual(rede.geracoes, ['?novo=true'])
      assert.ok(rede.mensagens[0].includes(URL_NOVA))
    })
    await cena(`janela fechada: envio desabilitado com o motivo (${largura})`, { largura, fechada: true, respostas: () => impedido('janela_fechada') }, async ({ page, botao, ve, captura, rede }) => {
      await ve(/janela de 24 horas do WhatsApp fechou/i)
      assert.equal(await botao('Reenviar o mesmo').isDisabled(), true)
      await captura('janela-fechada')
      await botao('Copiar link').click()
      await botao('Link copiado').waitFor()
      assert.deepEqual(await page.evaluate(() => window.copiados), [URL_ATUAL])
      await botao('Gerar novo').click()
      assert.equal(await botao('Gerar novo e enviar').isDisabled(), true)
      assert.deepEqual([rede.geracoes, rede.mensagens], [[], []])
    })
  }
  await cena('gerar novo: avisa antes, permite voltar e manda novo=true', { respostas: () => consulta() }, async ({ page, botao, ve, texto, captura, rede }) => {
    await botao('Gerar novo').click()
    await ve(/O link que o cliente tem deixa de valer/)
    await captura('gerar-novo')
    assert.deepEqual(rede.geracoes, [], 'escolher não gera ainda')
    await botao('Voltar').click()
    await botao('Reenviar o mesmo').waitFor()
    assert.ok(!(await texto()).includes('deixa de valer'))
    await botao('Gerar novo').click()
    await botao('Gerar novo e enviar').click()
    await page.getByText('modal fechado').waitFor()
    assert.deepEqual(rede.geracoes, ['?novo=true'])
    assert.ok(rede.mensagens[0].includes(URL_NOVA) && !rede.mensagens[0].includes(URL_ATUAL))
  })
  await cena('outro dia: motivo em palavra simples', { respostas: () => impedido('outro_dia') }, async ({ botao, ve, captura }) => {
    await ve(/é de outro dia/); await ve(/deixa de valer/)
    assert.equal(await botao('Gerar novo e enviar').isEnabled(), true)
    await captura('outro-dia')
  })
  await cena('conversa encerrada: nada sai e nada é gerado', { respostas: () => impedido('conversa_encerrada') }, async ({ botao, ve, captura }) => {
    await ve(/conversa está encerrada/i)
    for (const rotulo of ['Gerar novo e copiar', 'Gerar novo e enviar']) assert.equal(await botao(rotulo).isDisabled(), true, rotulo)
    await captura('encerrada')
  })
  await cena('sem link: gera sem pedir novo', { respostas: () => impedido('sem_link', { url: null, expiraEm: null, itens: [] }) }, async ({ page, botao, ve, texto, rede }) => {
    await ve('(o link entra aqui)')
    assert.ok(!(await texto()).includes('deixa de valer'))
    await botao('Gerar e enviar').click()
    await page.getByText('modal fechado').waitFor()
    assert.deepEqual(rede.geracoes, [''])
  })
  await cena('403 na consulta: mostra o erro, tenta de novo', { respostas: (_, vez) => (vez === 1 ? { status: 403, mensagem: 'Sem permissão para atender.' } : consulta()) }, async ({ botao, ve, captura, rede }) => {
    await ve(/Sem permissão para atender/)
    assert.equal(await botao('Gerar e enviar').isEnabled(), true, 'a falha não trava o envio')
    await captura('erro-na-consulta')
    await botao('Tentar de novo').click()
    await botao('Reenviar o mesmo').waitFor()
    assert.equal(rede.consultas.length, 2)
  })
  await cena('falha na consulta: o envio segue sem pedir novo', { respostas: () => ({ status: 500, mensagem: 'Falhou ao consultar.' }) }, async ({ page, botao, ve, rede }) => {
    await ve(/Tentar de novo/)
    await botao('Gerar e enviar').click()
    await page.getByText('modal fechado').waitFor()
    assert.deepEqual(rede.geracoes, [''])
    assert.equal(rede.mensagens.length, 1)
  })
  let soltar
  const atrasada = new Promise((r) => { soltar = r })
  await cena('resposta atrasada de outra conversa é descartada', {
    respostas: async (id) => (id === 'c1' ? (await atrasada, consulta({ url: URL_ATUAL })) : consulta({ url: URL_NOVA, itens: [] })),
  }, async ({ page, botao, ve, texto }) => {
    await ve(/Consultando o link do cliente/)
    assert.equal(await botao('Gerar e enviar').isDisabled(), true, 'não age antes de saber o que o cliente tem')
    await page.evaluate(() => window.trocar('c2'))
    await ve(URL_NOVA)
    const chegou = page.waitForResponse((r) => r.url().includes('/conversas/c1/link-cardapio'), { timeout: 3000 }).catch(() => null)
    soltar(); await chegou
    await page.waitForTimeout(300)
    assert.ok(!(await texto()).includes(URL_ATUAL), 'o link da outra conversa não aparece')
    assert.ok((await texto()).includes(URL_NOVA))
  })
  // O link muda enquanto o modal está aberto: o clique consulta de novo antes de copiar ou reenviar.
  const depois = (nova) => (_, vez) => (vez === 1 ? consulta() : nova)
  for (const largura of [1280, 360]) {
    await cena(`link trocado com o modal aberto: não envia o antigo (${largura})`, { largura, respostas: depois(consulta({ url: URL_NOVA })) }, async ({ page, botao, ve, texto, captura, rede }) => {
      await ve(URL_ATUAL)
      await botao('Reenviar o mesmo').click()
      await ve(/Nada foi enviado\. O link do cliente mudou/); await ve(URL_NOVA)
      assert.ok(!(await texto()).includes(URL_ATUAL))
      assert.deepEqual([rede.mensagens, rede.geracoes], [[], []])
      await captura('link-trocado')
      await botao('Reenviar o mesmo').click()
      await page.getByText('modal fechado').waitFor()
      assert.ok(rede.mensagens.length === 1 && rede.mensagens[0].includes(URL_NOVA))
    })
  }
  await cena('conversa encerrada com o modal aberto: não copia', { respostas: depois(impedido('conversa_encerrada')) }, async ({ page, botao, ve, rede }) => {
    await ve(URL_ATUAL)
    await botao('Copiar link').click()
    await ve(/Nada foi copiado\. A conversa está encerrada/)
    assert.deepEqual(await page.evaluate(() => window.copiados), [])
    assert.equal(await botao('Gerar novo e enviar').isDisabled(), true)
    assert.deepEqual([rede.mensagens, rede.geracoes], [[], []])
  })
  await cena('link usado com o modal aberto: diz o motivo e não gera sozinho', { respostas: depois(impedido('sem_link', { url: null, expiraEm: null, itens: [] })) }, async ({ botao, ve, rede }) => {
    await ve(URL_ATUAL)
    await botao('Reenviar o mesmo').click()
    await ve(/Nada foi enviado\. O link que o cliente tinha já foi usado ou venceu/)
    await botao('Gerar e enviar').waitFor()
    assert.deepEqual([rede.mensagens, rede.geracoes], [[], []])
  })
  await cena('janela fecha com o modal aberto: não envia, mas copia', { respostas: depois(impedido('janela_fechada')) }, async ({ page, botao, ve, rede }) => {
    await ve(URL_ATUAL)
    await botao('Reenviar o mesmo').click()
    await ve(/Nada foi enviado\. A janela de 24 horas/)
    assert.equal(await botao('Reenviar o mesmo').isDisabled(), true)
    await botao('Copiar link').click()
    await botao('Link copiado').waitFor()
    assert.deepEqual(await page.evaluate(() => window.copiados), [URL_ATUAL])
    assert.deepEqual([rede.mensagens, rede.geracoes], [[], []])
  })
  await cena('consulta falha no clique: erro com tentar de novo', { respostas: (_, vez) => (vez === 2 ? { status: 500, mensagem: 'Falhou ao conferir.' } : consulta()) }, async ({ page, botao, ve, captura, rede }) => {
    await ve(URL_ATUAL)
    await botao('Reenviar o mesmo').click()
    await ve(/Falhou ao conferir/); await botao('Tentar de novo').waitFor()
    assert.deepEqual([rede.mensagens, rede.geracoes], [[], []])
    await captura('erro-ao-conferir')
    await botao('Tentar de novo').click()
    await botao('Reenviar o mesmo').click()
    await page.getByText('modal fechado').waitFor()
    assert.deepEqual([rede.mensagens.length, rede.geracoes], [1, []])
  })
  let liberar
  const conferencia = new Promise((r) => { liberar = r })
  await cena('troca de conversa durante a conferência: nada sai', {
    respostas: async (id, vez) => (id === 'c2' ? consulta({ url: URL_NOVA, itens: [] }) : (vez > 1 && await conferencia, consulta())),
  }, async ({ page, botao, ve, rede }) => {
    await ve(URL_ATUAL)
    await botao('Reenviar o mesmo').click()
    await botao('Enviando…').waitFor()
    await page.evaluate(() => window.trocar('c2'))
    await ve(URL_NOVA)
    liberar()
    await page.waitForTimeout(300)
    await ve(URL_NOVA)
    await botao('Reenviar o mesmo').waitFor()
    assert.deepEqual(rede.mensagens, [])
  })
  assert.deepEqual(erros, [])
  console.log(`${casos} cenários do link vigente na tela aprovados. Capturas em ${saida}`)
} finally { await browser.close() }
