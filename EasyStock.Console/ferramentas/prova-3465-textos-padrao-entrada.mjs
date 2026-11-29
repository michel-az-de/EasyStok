// #3465 (S87, plano 24): Chromium e componentes reais. A API simulada devolve os dois padrões do servidor (Primeiro
// contato e Fora do horário: desligados, texto novo, sem chave). A tela de Automáticas mostra as duas desligadas, o
// editor abre com o texto do servidor e nenhuma sugestão da demonstração aparece.
// Roda com: CONSOLE_TEST_URL=http://localhost:<porta do vite> node ferramentas/prova-3465-textos-padrao-entrada.mjs
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
// O texto sai do servidor (constantes de RegraAutomatica.cs), não de uma cópia aqui.
const fonte = readFileSync(resolve(import.meta.dirname, '../../EasyStock.Domain/Entities/Atendimento/RegraAutomatica.cs'), 'utf8')
const doServidor = (nome) => fonte.match(new RegExp(nome + String.raw`\s*=\s*"([^"]+)"`))?.[1]
const PRIMEIRO = doServidor('TextoPadraoPrimeiroContato')
const FORA = doServidor('TextoPadraoForaDoHorario')
assert.ok(PRIMEIRO && FORA, 'constantes do servidor lidas')
const pasta = resolve(import.meta.dirname, '../.build/3465/automaticas')
mkdirSync(pasta, { recursive: true })
writeFileSync(resolve(pasta, 'index.html'), '<html lang="pt-BR"><meta charset="UTF-8"><meta name="viewport" content="width=device-width,initial-scale=1"><div id="root"></div><script type="module" src="./cena.jsx"></script></html>')
writeFileSync(resolve(pasta, 'cena.jsx'), `
import React,{useState} from 'react'; import {createRoot} from 'react-dom/client';
import {ContextoEstado,ContextoAcoes,ContextoCatalogo} from '../../../src/aplicacao/contextos';
import {ContextoAcessoModulos} from '../../../src/aplicacao/acessoModulos';
import {AbaRespostas} from '../../../src/features/gestao/respostas/AbaRespostas';
import {regraDaApi} from '../../../src/infra/api/traducaoRespostas';
import '../../../src/estilos/base.css';
// Resposta da API de automações (RegraAutomaticaResult): padrão do servidor, não gravado (alteradaEm nulo).
const daApi = [
  {gatilho:'PrimeiroContato',ligada:false,texto:${JSON.stringify(PRIMEIRO)},alteradaEm:null},
  {gatilho:'ForaDoHorario',ligada:false,texto:${JSON.stringify(FORA)},alteradaEm:null},
];
window.regrasTraduzidas = daApi.map(regraDaApi);
window.regraSemTexto = regraDaApi({gatilho:'PagamentoConfirmado',ligada:false,texto:null,alteradaEm:null});
window.chamadas = [];
function Cena(){
  const [regras,setRegras]=useState(window.regrasTraduzidas);
  const acoes={
    alternarRegra:(id)=>{window.chamadas.push(['alternar',id]);setRegras(rs=>rs.map(r=>r.id===id?{...r,ativa:!r.ativa}:r))},
    editarRegra:(id,dados)=>{window.chamadas.push(['editar',id,dados.texto]);return Promise.resolve(true)},
    incluirRespostaPronta:()=>{},editarRespostaPronta:()=>{},alternarArquivamentoRespostaPronta:()=>{},
  };
  return <ContextoAcessoModulos.Provider value={{acoes:{editarAutomacoes:true,editarRespostas:true},permite:()=>true}}>
    <ContextoEstado.Provider value={{fonteApi:true,regras,cargaDasRegras:{estado:'pronto'},conversas:[],selecionada:null}}>
    <ContextoCatalogo.Provider value={{respostasProntas:[]}}><ContextoAcoes.Provider value={acoes}>
    <AbaRespostas comAutomaticas/></ContextoAcoes.Provider></ContextoCatalogo.Provider></ContextoEstado.Provider></ContextoAcessoModulos.Provider>
}
createRoot(document.getElementById('root')).render(<Cena/>);
`)
const browser = await chromium.launch({ headless: true })
const contexto = await browser.newContext({ viewport: { width: 1280, height: 1800 }, locale: 'pt-BR', reducedMotion: 'reduce' })
await contexto.route('**/api/**', route => {
  const caminho = new URL(route.request().url()).pathname
  if (caminho === '/api/atendimento/modelos-locais') return route.fulfill({ status: 200, contentType: 'application/json', body: '[]' })
  return caminho.startsWith('/api/') ? route.abort() : route.continue()
})
const pagina = await contexto.newPage()
pagina.setDefaultTimeout(10000)
const erros = []
pagina.on('pageerror', e => erros.push(e.message)); pagina.on('console', m => m.type() === 'error' && erros.push(m.text()))
const endereco = `${process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'}/.build/3465/automaticas/index.html`
const chave = (nome) => pagina.getByRole('checkbox', { name: new RegExp(`^${nome}, `) })
const linha = (nome) => pagina.getByRole('listitem').filter({ has: chave(nome) })
try {
  await pagina.goto(endereco)
  await chave('Primeira resposta').waitFor()
  const sugestoes = await pagina.evaluate(() => window.regrasTraduzidas.map(r => r.sugestao))
  assert.deepEqual(sugestoes, [null, null], 'texto do servidor presente: nenhuma sugestão da demonstração')
  // Contraprova: sem o texto do servidor (texto nulo, como era antes da S87) a sugestão da demonstração aparece; então o
  // null acima vem do texto do servidor, não de a sugestão estar sempre vazia.
  const semTexto = await pagina.evaluate(() => window.regraSemTexto)
  assert.ok(semTexto.sugestao, 'sem texto do servidor a sugestão da demonstração aparece')
  assert.equal(semTexto.texto, '', 'e o texto da regra vem vazio')
  for (const [nome, texto] of [['Primeira resposta', PRIMEIRO], ['Fora do horário', FORA]]) {
    assert.equal(await chave(nome).isChecked(), false, `${nome}: aparece desligada`)
    assert.equal(await pagina.getByRole('button', { name: 'Escrever texto' }).count(), 0, 'ninguém abre vazio')
    const l = linha(nome)
    await l.getByRole('button', { name: 'Editar texto', exact: true }).click()
    const campo = l.getByRole('textbox', { name: `Texto de ${nome}`, exact: true })
    assert.equal(await campo.inputValue(), texto, `${nome}: o editor abre com o texto do servidor`)
    assert.doesNotMatch(await campo.inputValue(), /\{[^}]*\}/, `${nome}: sem chave`)
    await l.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await campo.waitFor({ state: 'detached' })
  }
  assert.deepEqual(await pagina.evaluate(() => window.chamadas), [], 'abrir o editor não liga nem grava nada')
  await pagina.screenshot({ path: resolve(pasta, 'automaticas-1280.png'), fullPage: true })
  assert.deepEqual(erros, [])
  console.log(`#3465 automáticas: Primeira resposta e Fora do horário desligadas; editor abre com o texto do servidor, sem sugestão e sem chave.`)
} catch (erro) { await pagina.screenshot({ path: resolve(pasta, 'falha.png'), fullPage: true }); console.error(erros.join('\n')); throw erro }
finally { await contexto.close(); await browser.close() }
