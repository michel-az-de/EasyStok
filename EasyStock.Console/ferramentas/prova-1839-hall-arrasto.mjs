// Prova da #1839 pacote D (homologação gravada de 15/10): no hall, os quatro números e os oito
// cartões arrastam direto, sem modo Organizar, e a ordem dos números fica nas preferências. Cada
// cartão traz a ilustração da marca e, quando o módulo tem fonte lida, a linha viva.
//
// Roda com: node ferramentas/prova-1839-hall-arrasto.mjs

import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'
import { readdirSync, readFileSync } from 'node:fs'
import { join } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { transformWithOxc } from 'vite'

const raiz = fileURLToPath(new URL('../src/', import.meta.url))
const jsx = new Map(await Promise.all(readdirSync(raiz, { recursive: true }).filter((n) => n.endsWith('.jsx')).map(async (nome) => {
  const arquivo = join(raiz, nome)
  const codigo = readFileSync(arquivo, 'utf8').replaceAll('import.meta.env', '({ DEV: false })')
  return [pathToFileURL(arquivo).href, (await transformWithOxc(codigo, arquivo, { jsx: { runtime: 'automatic' } })).code]
})))
registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      for (const ext of ['.js', '.jsx']) { try { return proximo(spec + ext, contexto) } catch { /* próximo formato */ } }
    }
    return proximo(spec, contexto)
  },
  load(url, contexto, proximo) {
    if (jsx.has(url)) return { format: 'module', source: jsx.get(url), shortCircuit: true }
    if (url.endsWith('.css')) return { format: 'module', source: 'export default new Proxy({}, { get: (_, p) => String(p) })', shortCircuit: true }
    if (url.endsWith('/infra/fonteDados.js')) return { format: 'module', source: 'export const FONTE_API=true;export const API_BASE="";', shortCircuit: true }
    if (url.endsWith('.json')) return { format: 'module', source: 'export default ' + readFileSync(new URL(url), 'utf8'), shortCircuit: true }
    return proximo(url, contexto)
  },
})

const { MODULOS } = await import('../src/dominio/modulos.js')
const { TETO_ITENS_DO_TRILHO } = await import('../src/dominio/trilhoDoConsole.js')
const TETO_CONTEUDO = 20 // #1810
const CONTROLES_DA_CONTA = 1
const { moduloCongelado } = await import('../src/dominio/congelados.js')
const { normalizarPreferenciasHall, ordenarPaineisDoHall, moverPainelDoHall, aplicarFocoDoHall } = await import('../src/dominio/preferenciasHall.js')
const { gravarPreferenciasHall, lerPreferenciasHall } = await import('../src/aplicacao/preferenciasHall.js')
const { pendenciaDoModulo, indicadoresDoHall } = await import('../src/dominio/pulsoDoHall.js')
const { conversaDaApi } = await import('../src/infra/api/traducaoConversas.js')
// #4068: o pulso entrega a conversa já traduzida (hubApi); a contagem segue a regra da fila.
const lida = (item) => {
  const resumo = { ultimaMensagemEm: new Date().toISOString(), ultimaMensagemEntradaEm: new Date().toISOString(), ...item }
  return { ...resumo, conversa: conversaDaApi(resumo, [], null) }
}

let passou = 0
const provar = (nome, fn) => { fn(); passou += 1; console.log('ok  ' + nome) }
const PAINEIS = ['atendimento', 'cozinha', 'entregas', 'financeiro']
const todos = MODULOS.map((m) => m.id)

// ---------------------------------------------------------------- ordem dos números

provar('sem ordem própria, os números seguem o foco (como antes)', () => {
  assert.equal(normalizarPreferenciasHall(null).ordemPaineis, null)
  assert.deepEqual(ordenarPaineisDoHall({ foco: 'gestao' }, todos), ['financeiro', 'atendimento', 'entregas', 'cozinha'])
})

provar('arrastar um número grava a ordem livre e a tela a respeita', () => {
  const movida = moverPainelDoHall({ foco: 'atendimento' }, 'financeiro', 'atendimento')
  // #2258 (auditoria A2): a ordem de uso é atender, preparar, entregar; a Cozinha vem antes das Entregas.
  assert.deepEqual(movida.ordemPaineis, ['financeiro', 'atendimento', 'cozinha', 'entregas'])
  assert.deepEqual(ordenarPaineisDoHall(movida, todos), ['financeiro', 'atendimento', 'cozinha', 'entregas'])
  const devolta = moverPainelDoHall(movida, 'financeiro', 'cozinha')
  assert.deepEqual(devolta.ordemPaineis, ['atendimento', 'cozinha', 'financeiro', 'entregas'])
})

provar('a ordem livre sobrevive a gravar e ler, e lixo vira ordem válida', () => {
  const mapa = new Map()
  const armazenamento = { getItem: (k) => mapa.get(k) ?? null, setItem: (k, v) => mapa.set(k, v) }
  const movida = moverPainelDoHall({}, 'entregas', 'atendimento')
  assert.equal(gravarPreferenciasHall('easystok.hall.v1:e:u', movida, armazenamento), true)
  assert.deepEqual(lerPreferenciasHall('easystok.hall.v1:e:u', armazenamento).ordemPaineis, movida.ordemPaineis)
  assert.deepEqual(normalizarPreferenciasHall({ ordemPaineis: ['cozinha', 'privado', 'cozinha'] }).ordemPaineis, ['cozinha', 'atendimento', 'entregas', 'financeiro'])
  assert.equal(normalizarPreferenciasHall({ ordemPaineis: 'financeiro' }).ordemPaineis, null)
  assert.equal(normalizarPreferenciasHall({ ordemPaineis: ['privado'] }).ordemPaineis, null)
})

provar('número oculto ou sem permissão não aparece, mas guarda o lugar', () => {
  const movida = moverPainelDoHall({ paineis: ['cozinha', 'financeiro'] }, 'financeiro', 'atendimento')
  assert.deepEqual(ordenarPaineisDoHall(movida, todos), ['financeiro', 'cozinha'])
  assert.deepEqual(ordenarPaineisDoHall(movida, ['cozinha']), ['cozinha'])
})

provar('escolher um foco no Ajustar volta os números à ordem do modelo', () => {
  const movida = moverPainelDoHall({}, 'financeiro', 'atendimento')
  assert.equal(aplicarFocoDoHall(movida, 'producao').ordemPaineis, null)
})

provar('mover para o mesmo lugar ou para id estranho não muda nada', () => {
  assert.equal(moverPainelDoHall({}, 'cozinha', 'cozinha').ordemPaineis, null)
  assert.equal(moverPainelDoHall({}, 'cardapio', 'cozinha').ordemPaineis, null)
})

// ---------------------------------------------------------------- linha viva do cartão

const conversas = { estado: 'ok', dados: { itens: [
  { situacao: 'Assumida', aguardaResposta: true, assumidaPorUsuarioId: 'u' },
  { situacao: 'Assumida', aguardaResposta: false, assumidaPorUsuarioId: null },
  { situacao: 'Assumida', aguardaResposta: false, assumidaPorUsuarioId: 'u' },
].map(lida) } }
const pedidos = { estado: 'ok', dados: { itens: [{ status: 'aguardando' }, { status: 'preparando' }, { status: 'pronto' }, { status: 'entregue' }] } }
const cardapio = { estado: 'ok', dados: { itens: [
  { hoje: true, arquivado: false, pendencias: ['SemFoto'] }, { hoje: true, arquivado: false, pendencias: [] },
  { hoje: false, arquivado: true, pendencias: ['SemFoto'] },
] } }
const fontes = { atendimento: conversas, pedidos, financeiro: { estado: 'ok', dados: { saldoEsperado: 10, saldoInicial: 10, aberto: true } }, cardapio }

provar('cada módulo com fonte diz o que pede atenção, com o mesmo número de cima', () => {
  assert.deepEqual(pendenciaDoModulo('atendimento', fontes), { texto: '2 conversas precisam de você', atencao: true, numero: '2' }) // #2258 (auditoria H2/H3): o nome do cartão de número
  assert.deepEqual(pendenciaDoModulo('cozinha', fontes), { texto: '2 pedidos no preparo', atencao: true, numero: '2' })
  assert.deepEqual(pendenciaDoModulo('entregas', fontes), { texto: '1 pedido pronto para sair', atencao: true, numero: '1' })
  assert.deepEqual(pendenciaDoModulo('financeiro', fontes), { texto: 'Caixa aberto', atencao: false })
  assert.deepEqual(pendenciaDoModulo('cardapio', fontes), { texto: '1 prato com pendência', atencao: true, href: '#/m/cardapio/itens/pendencia', numero: '1' }) // #2258 (auditoria C1)
  assert.deepEqual(indicadoresDoHall(fontes, PAINEIS).map((i) => i.valor), [2, 2, 1, 10])
})

provar('sem pendência a linha acalma; caixa de outro dia aberto pede atenção', () => {
  const vazio = { estado: 'ok', dados: { itens: [] } }
  assert.deepEqual(pendenciaDoModulo('atendimento', { atendimento: vazio }), { texto: 'Nenhuma conversa esperando', atencao: false })
  assert.deepEqual(pendenciaDoModulo('cozinha', { pedidos: vazio }), { texto: 'Fila de preparo vazia', atencao: false })
  assert.deepEqual(pendenciaDoModulo('entregas', { pedidos: vazio }), { texto: 'Nada pronto para sair', atencao: false })
  assert.deepEqual(pendenciaDoModulo('cardapio', { cardapio: { estado: 'ok', dados: { itens: [{ hoje: true, pendencias: [] }] } } }), { texto: '1 prato no cardápio de hoje', atencao: false, numero: '1' })
  assert.deepEqual(pendenciaDoModulo('financeiro', { financeiro: { estado: 'ok', dados: { esquecidoAberto: true } } }), { texto: 'Caixa de outro dia aberto', atencao: true })
})

provar('zero numa leitura parcial não declara fila vazia', () => {
  const parcial = { estado: 'ok', dados: { itens: [{ situacao: 'Encerrada', status: 'saiu_para_entrega' }], parcial: true } }
  for (const id of ['atendimento', 'cozinha', 'entregas']) {
    assert.equal(pendenciaDoModulo(id, { atendimento: parcial, pedidos: parcial }), null, id)
  }
})

provar('contagens positivas parciais preservam o aviso de mais itens', () => {
  const parciais = Object.fromEntries(Object.entries(fontes).map(([id, fonte]) => [id, { ...fonte, dados: { ...fonte.dados, parcial: true } }]))
  assert.deepEqual(pendenciaDoModulo('atendimento', parciais), { texto: '2+ conversas precisam de você', atencao: true, numero: '2+' })
  assert.deepEqual(pendenciaDoModulo('cozinha', parciais), { texto: '2+ pedidos no preparo', atencao: true, numero: '2+' })
  assert.deepEqual(pendenciaDoModulo('entregas', parciais), { texto: '1+ pedido pronto para sair', atencao: true, numero: '1+' })
})

provar('leitura falha, ausente ou módulo sem fonte não inventa linha', () => {
  assert.equal(pendenciaDoModulo('atendimento', { atendimento: { estado: 'erro', dados: conversas.dados } }), null)
  assert.equal(pendenciaDoModulo('cozinha', {}), null)
  for (const id of ['producao', 'campanhas', 'configuracoes']) assert.equal(pendenciaDoModulo(id, fontes), null)
  assert.equal(pendenciaDoModulo('cozinha', { pedidos: { estado: 'ok', dados: { itens: [{ status: 'aguardando' }], parcial: true } } }).texto, '1+ pedido no preparo')
})

// ---------------------------------------------------------------- tela renderizada

const { createElement: h } = await import('react')
const { renderToStaticMarkup } = await import('react-dom/server')
const { HallDeModulos } = await import('../src/features/hall/HallDeModulos.jsx')
const { ContextoAcessoModulos } = await import('../src/aplicacao/acessoModulos.jsx')
globalThis.document ??= { documentElement: { dataset: { theme: 'light' } } }
const html = renderToStaticMarkup(h(ContextoAcessoModulos.Provider, { value: { permite: () => true, acoes: {}, aoSair: () => {} } },
  h(HallDeModulos, { fonteApi: true, sessao: null, agora: Date.parse('2026-10-15T18:00:00Z') })))

// #2859: cartão leva o ícone do módulo, sem ilustração de 88 px (grade de cartões ilustrados lia como modelo pronto).
// #1891: módulo congelado não tem cartão; #2232 (H10): Configurações fica no rodapé.
provar('cartão de cada módulo vivo leva só ícone e nome; nenhum traz ilustração', () => {
  assert.doesNotMatch(html, /data-ilustracao=/, 'sem ilustração no hall')
  for (const { id } of MODULOS) {
    const cartao = new RegExp(`<li[^>]*data-modulo="${id}"`)
    if (moduloCongelado(id) || id === 'configuracoes') assert.doesNotMatch(html, cartao, `${id} sem cartão`)
    else assert.match(html, cartao, `${id} no cartão`)
  }
})

provar('arrasto direto: sem modo Organizar, sem botão Mover e o link segue sendo link', () => {
  assert.doesNotMatch(html, />Mover<|Concluir organização|role="button"[^>]*href|aria-roledescription/)
  const links = html.match(/<a [^>]*href="#\/[^"]*"[^>]*>/g) ?? []
  assert.ok(links.length >= 8, `${links.length} links`)
  for (const link of links.filter((l) => /data-modulo|class="abrir"/.test(l))) assert.match(link, /draggable="false"/)
  // #2258 (auditoria H8): a dica de arrastar saiu do rodapé do Início; mora só no modo "Organizar áreas".
  assert.doesNotMatch(html, /Arraste os números e os cartões para mudar a ordem\./)
})

provar('#1810 continua valendo: até 20 controles na primeira vista', () => {
  // #3004: o trilho do Console (nav "Navegação") é igual em toda rota e fica fora da conta de conteúdo.
  const semTrilho = html.replace(/<nav [^>]*aria-label="Navegação"[^>]*>[\s\S]*?<\/nav>/, '')
  const contar = (trecho) => (trecho.match(/<(a|button|input|summary|select)[\s>]/g) ?? []).length
  // #3013: a faixa de atalhos (nav "Atalhos dos módulos") só existe no celular (display none acima de 640 px, atalhosCelular.module.css) e repete os cartões disponíveis da grade.
  // É contada de forma explícita: um link por cartão disponível da grade, derivado do mesmo HTML que monta a grade, e nada além de links.
  const faixa = semTrilho.match(/<nav [^>]*aria-label="Atalhos dos módulos"[^>]*>[\s\S]*?<\/nav>/)?.[0] ?? ''
  // Mesmo filtro da FaixaDeAtalhos (modulo.disponivel): o cartão "Em breve" (classe emBreve) fica fora da faixa.
  const ITENS_DA_FAIXA = (html.match(/<li[^>]*data-modulo="[^>]*>/g) ?? []).filter((li) => !/emBreve/.test(li)).length
  assert.ok(ITENS_DA_FAIXA > 0, 'a grade tem cartões de módulo')
  assert.equal(contar(faixa), ITENS_DA_FAIXA, 'a faixa tem um link por cartão da grade')
  assert.equal((faixa.match(/<a[\s>]/g) ?? []).length, ITENS_DA_FAIXA, 'a faixa só tem links')
  // Desktop: a faixa sai da árvore de acessibilidade e do Tab por display none (prova-3013), então o conteúdo cabe em TETO_CONTEUDO (#1810).
  const controles = contar(semTrilho.replace(faixa, ''))
  assert.ok(controles <= TETO_CONTEUDO, `${controles} controles sem a faixa`)
  // Celular: exceção explícita e contada à #1810; a faixa repete a grade para encurtar a rolagem a 390 px (#3013).
  const noCelular = contar(semTrilho)
  assert.ok(noCelular <= TETO_CONTEUDO + ITENS_DA_FAIXA, `${noCelular} controles no celular (teto ${TETO_CONTEUDO + ITENS_DA_FAIXA})`)
  // Total: conteúdo (#1810) + trilho (mesmo teto da prova-3004) + controle da conta + faixa. A renderização é estática, igual em qualquer
  // largura, então a faixa entra no HTML mesmo escondida. Medido hoje no Início a 1440 px: 40 controles no total (17 de conteúdo, 7 da faixa, 16 do trilho e conta).
  const total = contar(html)
  const teto = TETO_CONTEUDO + TETO_ITENS_DO_TRILHO + CONTROLES_DA_CONTA + ITENS_DA_FAIXA
  assert.ok(total <= teto, `${total} controles na primeira vista, contando trilho e faixa (teto ${teto})`)
})

provar('teclado: Espaço pega, Enter abre (Enter fora das teclas de arrasto)', () => {
  const fonte = readFileSync(new URL('../src/features/hall/arrastoDoHall.js', import.meta.url), 'utf8')
  assert.match(fonte, /start: \['Space'\]/)
  assert.doesNotMatch(fonte, /'Enter'/)
})

console.log(JSON.stringify({ prova: '1839-hall-arrasto', aprovados: passou, falhas: 0 }))
