// Prova da #2672 (homologação #1769, Configurações C1 e C3), com HTTP controlado e sem API real:
//   - C3: "Gerar código de acesso" numa linha de baixo abria o painel do código no topo da lista, fora da tela, e o
//     foco ia para o select da linha. O código só aparece uma vez: o foco tem de chegar nele, e ele na tela;
//   - C1: os botões de cada linha nomeiam a pessoa, como o select já faz ("Perfil de X").
//
//   node ferramentas/rodar-provas.mjs 2672
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'

const require = createRequire(import.meta.url)
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const empresaId = '11111111-1111-4111-8111-111111111111'
const PERFIS = [
  { perfilId: 'p-admin', nome: 'Admin', nivel: 'Admin' },
  { perfilId: 'p-gerente', nome: 'Gerente', nivel: 'Gerente' },
  { perfilId: 'p-operador', nome: 'Operador', nivel: 'Operador' },
]
const pessoa = (n, extra = {}) => ({
  usuarioId: `u-${String(n).padStart(2, '0')}`, nome: `Pessoa ${String(n).padStart(2, '0')}`, email: `pessoa${n}@teste.demo`,
  ativo: true, ultimoAcessoEm: null, criadoEm: '2026-11-15T12:00:00Z', nivel: 'Operador',
  convite: { estado: 'pendente', aceitoEm: null, via: null }, perfilId: 'p-operador', perfil: 'Operador',
  // #3174: os botões da linha vêm de `acoes`, que a API devolve por pessoa.
  acoes: { trocarPerfil: true, reenviarConvite: true, desativar: true }, ...extra,
})
// Doze pessoas: a última fica bem abaixo da dobra numa janela de 700 px.
const USUARIOS = [
  // #3185: a primeira pode ser marcada como dona (a confirmação ocupa a linha inteira).
  pessoa(1, { nivel: 'Admin', perfilId: 'p-admin', perfil: 'Admin', convite: { estado: 'aceito', aceitoEm: '2026-11-16T12:00:00Z', via: 'google' }, acoes: { trocarPerfil: true, desativar: true, marcarDona: true } }),
  ...Array.from({ length: 10 }, (_, i) => pessoa(i + 2)),
  pessoa(12, { ativo: false, convite: { estado: 'nenhum', aceitoEm: null, via: null }, acoes: { reativar: true } }),
]

const browser = await chromium.launch({ headless: true })
const falhas = []
let passou = 0
const confere = async (descricao, fn) => {
  try { await fn(); passou += 1; console.log('ok    ' + descricao) }
  catch (erro) { falhas.push(descricao); console.log(`FALHA ${descricao}\n      ${erro.message.split('\n').slice(0, 3).join(' ')}`) }
}

async function abrir({ falhaNoCodigo = false, largura = 1280 } = {}) {
  const context = await browser.newContext({ viewport: { width: largura, height: 700 }, reducedMotion: 'reduce' })
  await context.grantPermissions(['local-network-access'], { origin: origem })
  await context.addInitScript(({ empresaId }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({
    token: 'teste-ui-controlado', expiraEm: Date.now() + 3600000,
    empresa: { id: empresaId, nome: 'Empresa de teste' }, usuario: { id: 'u-dona', nome: 'Dona de teste', nivel: 'Admin' },
  })), { empresaId })
  let emitidos = 0
  await context.route('**/api/**', async (route) => {
    const caminho = new URL(route.request().url()).pathname
    if (!caminho.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (caminho === '/api/auth/me/modulos') return ok({ modulos: ['configuracoes'].map((id) => ({ id, liberado: true })), acoes: {} })
    if (caminho === '/api/usuarios/perfis') return ok(PERFIS)
    if (caminho === '/api/usuarios') return ok(USUARIOS)
    if (/^\/api\/usuarios\/[^/]+\/chave-acesso$/.test(caminho)) {
      if (falhaNoCodigo) return route.fulfill({ status: 500, json: { error: { message: 'Falha controlada ao gerar.' } } })
      emitidos += 1
      return ok({ chave: `CHAVE-CONTROLADA-${emitidos}`, expiraEm: '2026-12-15T12:00:00Z' })
    }
    if (caminho === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([])
  })
  const page = await context.newPage()
  page.setDefaultTimeout(8000)
  await page.goto(origem + '/#/m/configuracoes/usuarios', { waitUntil: 'domcontentloaded' })
  await page.getByRole('heading', { name: 'Quem tem acesso' }).waitFor()
  return { context, page }
}

// O campo está na janela e não está coberto por nada (cabeçalho fixo, aviso).
const visivelNaTela = (page, localizador) => localizador.evaluate((el) => {
  const r = el.getBoundingClientRect()
  const x = r.left + r.width / 2
  const y = r.top + r.height / 2
  return r.top >= 0 && r.bottom <= window.innerHeight && document.elementFromPoint(x, y) === el
})

try {
  const { context, page } = await abrir()
  try {
    await confere('C1: os botões da linha nomeiam a pessoa', async () => {
      // #polimento: o código de quem nunca entrou fica na linha; o resto mora no menu "⋮", nomeado com a pessoa.
      assert.equal(await page.getByRole('button', { name: 'Gerar código de acesso de Pessoa 11', exact: true }).count(), 1, 'sem "Gerar código" na linha')
      for (const [pessoaDoMenu, itens] of [['Pessoa 11', ['Reenviar convite', 'Desativar']], ['Pessoa 12', ['Reativar']], ['Pessoa 01', ['Marcar como dona', 'Desativar']]]) {
        const gatilho = page.getByRole('button', { name: `Mais opções de ${pessoaDoMenu}`, exact: true })
        await gatilho.click()
        const menu = page.getByRole('menu', { name: `Mais opções de ${pessoaDoMenu}` })
        await menu.waitFor()
        assert.deepEqual((await menu.getByRole('menuitem').allInnerTexts()).map((t) => t.trim()), itens, `menu de ${pessoaDoMenu}`)
        await page.keyboard.press('Escape')
        await menu.waitFor({ state: 'detached' })
      }
    })

    const linha11 = page.locator('li[data-usuario="u-11"]')
    // Gerar outro código revoga o anterior: um segundo Enter depois de desistir não pode cair nesse botão.
    await confere('desistir da troca de perfil devolve o foco ao lápis, não ao "Gerar código"', async () => {
      await linha11.getByRole('button', { name: 'Trocar o perfil de Pessoa 11', exact: true }).press('Enter')
      await linha11.getByRole('button', { name: 'Cancelar', exact: true }).press('Enter')
      await linha11.getByRole('button', { name: 'Trocar o perfil de Pessoa 11', exact: true }).waitFor()
      assert.equal(await page.evaluate(() => document.activeElement?.getAttribute('aria-label')), 'Trocar o perfil de Pessoa 11')
    })
    await confere('C3: gerar numa linha de baixo leva o foco ao código, e o código entra na tela', async () => {
      await linha11.getByRole('button', { name: /^Gerar código de acesso/ }).click()
      const campo = page.getByRole('textbox', { name: 'Código de acesso de Pessoa 11' })
      await campo.waitFor()
      await page.waitForTimeout(400)
      assert.equal(await campo.evaluate((el) => el === document.activeElement), true, 'o foco não está no código')
      assert.equal(await visivelNaTela(page, campo), true, 'o código ficou fora da tela')
      assert.equal(await campo.inputValue(), 'CHAVE-CONTROLADA-1')
    })

    await confere('C3: gerar de novo, com o painel aberto, leva o foco ao código novo', async () => {
      await page.locator('li[data-usuario="u-10"]').getByRole('button', { name: /^Gerar código de acesso/ }).click()
      const campo = page.getByRole('textbox', { name: 'Código de acesso de Pessoa 10' })
      await campo.waitFor()
      await page.waitForTimeout(400)
      assert.equal(await campo.inputValue(), 'CHAVE-CONTROLADA-2')
      assert.equal(await campo.evaluate((el) => el === document.activeElement), true, 'o foco não está no código novo')
      assert.equal(await visivelNaTela(page, campo), true, 'o código novo ficou fora da tela')
    })
  } finally { await context.close() }

  const falha = await abrir({ falhaNoCodigo: true })
  try {
    await confere('C3: falha ao gerar devolve o foco à linha', async () => {
      const linha = falha.page.locator('li[data-usuario="u-11"]')
      await linha.getByRole('button', { name: /^Gerar código de acesso/ }).click()
      await falha.page.getByRole('alert').waitFor()
      await falha.page.waitForTimeout(400)
      assert.equal(await linha.evaluate((li) => li.contains(document.activeElement)), true, 'o foco saiu da linha')
      assert.equal(await falha.page.getByRole('textbox', { name: /^Código de acesso de/ }).count(), 0)
    })
  } finally { await falha.context.close() }

  // O separador "·" é dos dados em texto; a etiqueta da situação tem o ponto dela.
  for (const largura of [360, 1280]) {
    const etiqueta = await abrir({ largura })
    try {
      await confere(`a ${largura} px, a etiqueta da situação guarda o próprio ponto`, async () => {
        for (const [usuario, texto] of [['u-11', 'Convite enviado'], ['u-12', 'Desativado']]) {
          const pilula = etiqueta.page.locator(`li[data-usuario="${usuario}"]`).getByText(texto, { exact: true })
          assert.equal(await pilula.evaluate((el) => getComputedStyle(el, '::before').content), '""', texto)
        }
      })
    } finally { await etiqueta.context.close() }
  }

  // #3185: com a confirmação da marca aberta, a área de ações da linha ficava vazia e ainda ocupava a altura de um
  // botão: sobrava um vão de 60 a 80 px entre os dados da pessoa e a confirmação.
  for (const largura of [360, 768, 1280]) {
    const marca = await abrir({ largura })
    try {
      await confere(`a ${largura} px, a confirmação da marca de dona fica junto dos dados da pessoa`, async () => {
        const linha = marca.page.locator('li[data-usuario="u-01"]')
        await linha.getByRole('button', { name: 'Mais opções de Pessoa 01', exact: true }).click()
        await marca.page.getByRole('menuitem', { name: 'Marcar como dona', exact: true }).click()
        await linha.getByRole('group', { name: 'Marcar Pessoa como dona' }).waitFor()
        const medida = await linha.evaluate((li) => {
          const grupo = li.querySelector('fieldset')
          const antes = [...li.querySelectorAll('*')].filter((no) => !no.contains(grupo) && !grupo.contains(no))
          const comTexto = antes.filter((no) => no.textContent.trim() !== '' || no.querySelector('select'))
          return {
            vao: Math.round(grupo.getBoundingClientRect().top - Math.max(...comTexto.map((no) => no.getBoundingClientRect().bottom))),
            vazias: antes.filter((no) => no.textContent.trim() === '' && !no.querySelector('select') && no.getBoundingClientRect().height > 0).length,
          }
        })
        console.log(`      ${largura} px: vão de ${medida.vao} px, áreas vazias com altura: ${medida.vazias}`)
        assert.equal(medida.vazias, 0, 'há uma área vazia ocupando altura na linha')
        assert.ok(medida.vao <= 32, `vão de ${medida.vao} px entre os dados e a confirmação`)
      })
    } finally { await marca.context.close() }
  }
} finally {
  await browser.close()
}

console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
