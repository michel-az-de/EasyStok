// Prova da #4026: termos e ícones decididos pelo dono (Config. no trilho, robô na mensagem automática, Buscar na receita).
// Estática, sem navegador.
//
// Roda com: node ferramentas/prova-4026-decisoes.mjs
import { registerHooks } from 'node:module'
import { readFileSync, readdirSync } from 'node:fs'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import assert from 'node:assert/strict'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})

const raiz = fileURLToPath(new URL('../src/', import.meta.url))
const ler = (caminho) => readFileSync(join(raiz, caminho), 'utf8')
const semComentarios = (t) => t.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:'"`])\/\/.*$/gm, '$1')
const arquivos = (dir, saida = []) => {
  for (const e of readdirSync(dir, { withFileTypes: true })) {
    const p = join(dir, e.name)
    if (e.isDirectory()) arquivos(p, saida)
    else if (/\.(jsx|js)$/.test(e.name)) saida.push(p)
  }
  return saida
}
let ok = 0
const falhas = []
const caso = (nome, fn) => {
  try { fn(); ok++; console.log(`ok  ${nome}`) } catch (erro) { falhas.push(nome); console.log(`FALHA  ${nome}\n      ${String(erro.message).split('\n')[0]}`) }
}

const { itensDoTrilho } = await import('../src/dominio/trilhoDoConsole.js')
const todos = arquivos(raiz)

caso('#4026 trilho: Configurações aparece como "Config." e mantém o nome inteiro; ninguém é "Ajustes"', () => {
  const itens = itensDoTrilho({ fonteApi: true })
  const config = itens.find((i) => i.id === 'configuracoes')
  assert.ok(config, 'item configuracoes ausente')
  assert.equal(config.rotulo, 'Config.')
  assert.equal(config.nome, 'Configurações')
  assert.ok(!itens.some((i) => i.rotulo === 'Ajustes'), 'nenhum item do trilho se chama Ajustes')
})

caso('#4026 trilho: o link do item abreviado leva o nome inteiro no aria-label e no title', () => {
  const jsx = ler('features/hall/TrilhoDoConsole.jsx')
  assert.match(jsx, /title=\{item\.nome\}/)
  assert.match(jsx, /aria-label=\{item\.rotulo === item\.nome \? undefined : item\.nome\}/)
})

caso('#4026 selo: a mensagem automática usa o robô e a engrenagem fica só para Configurações', () => {
  const balao = ler('features/atendimento/Balao.jsx')
  assert.match(balao, /mensagem\.automatica && !mensagem\.modelo && <span className=\{css\.selo\}><Icone nome="robo" \/> automática/)
  assert.match(ler('componentes/Icone.jsx'), /\brobo\s*:/)
  // Só o uso como ícone conta (`nome="settings"`, `icone: 'settings'`): a palavra solta pode ser campo de outra coisa.
  const permitidos = ['componentes/MarcaIcone.jsx', 'dominio/modulos.js']
  const fora = todos
    .filter((p) => /\b(?:nome|icone)\s*(?:=|:)\s*\{?\s*['"]settings['"]/.test(semComentarios(readFileSync(p, 'utf8'))))
    .map((p) => p.slice(raiz.length).replaceAll('\\', '/'))
    .filter((p) => !permitidos.includes(p))
  assert.deepEqual(fora, [], `settings fora de Configurações: ${fora.join(', ')}`)
})

caso('#4026 busca: nenhum texto de tela diz Pesquisar, Pesquise ou Pesquisando', () => {
  const achados = []
  for (const p of todos) {
    const fonte = semComentarios(readFileSync(p, 'utf8'))
    const textos = [
      ...[...fonte.matchAll(/>([^<>{}]+)</g)].map((m) => m[1]),
      ...[...fonte.matchAll(/(['"`])((?:(?!\1)[^\\\n]|\\.)*)\1/g)].map((m) => m[2]),
    ].filter((t) => !/^(\.{1,2}\/|@\/)/.test(t.trim()))
    for (const t of textos) if (/\bpesquis(ar|e|ando)\b/i.test(t)) achados.push(`${p.slice(raiz.length)}: ${t.trim().slice(0, 40)}`)
  }
  assert.deepEqual(achados, [])
})

caso('#4026 busca: o diálogo da receita diz Buscar receita, Nome para buscar, Buscar e Buscando…', () => {
  const f = semComentarios(ler('features/gestao/producao/PesquisaProducao.jsx'))
  assert.match(f, />Buscar receita<\/Botao>/, 'Buscar receita no botão que abre')
  assert.match(f, /titulo="Buscar receita"/, 'Buscar receita no título do modal')
  assert.match(f, /Nome para buscar/)
  assert.match(f, /ocupado \? 'Buscando…' : 'Buscar'/)
})

console.log(`\n${ok} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
