// #3537 F17: com as 10 janelas que a loja publica, entrega, pagamento e aviso aparecem inteiros ao abrir, sem rolar a coluna.
// As provas anteriores tinham uma janela só e não viam a forma de pagamento sair da tela em produção.
// Prova de navegador (PLAYWRIGHT_MODULE, lido no apoio): sem essa palavra aqui o rodar-provas não sobe o Vite deste worktree.
import assert from 'node:assert/strict'
import { writeFileSync } from 'node:fs'
import { join } from 'node:path'
import { PRINTS, abrir, conferir, encerrar } from './apoio-3537-formulario.mjs'

const dia = (n) => new Date(Date.now() + n * 86400000).toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' })
const dezJanelas = [1, 2, 3, 4, 5].flatMap((n) => [['Manhã', '10:00:00', '12:00:00'], ['Tarde', '14:00:00', '18:00:00']]
  .map(([label, horaInicio, horaFim]) => ({ janelaId: `jan-${n}-${label}`, data: dia(n), horaInicio, horaFim, label, vagasRestantes: 3, capacidade: 3 })))

const medir = (page) => page.evaluate(() => {
  const area = document.querySelector('[data-area-do-pedido]')
  const centro = area.querySelector('[aria-label="Pedido"]').parentElement
  const c = centro.getBoundingClientRect()
  const caixa = (e) => { const b = e.getBoundingClientRect(); return { de: Math.round(b.top - c.top), ate: Math.round(b.bottom - c.top) } }
  const entrega = area.querySelector('[aria-label="Entrega e pagamento"]')
  const avisar = [...entrega.querySelectorAll('label')].find((l) => /Avisar/.test(l.textContent))
  return {
    inner: `${innerWidth}x${innerHeight}`, coluna: { largura: Math.round(c.width), visivel: centro.clientHeight, conteudo: centro.scrollHeight },
    pedido: caixa(area.querySelector('[aria-label="Pedido"]')), janela: caixa(entrega.querySelector('[data-campo-ficha="janela"] section')),
    pagamento: caixa(entrega.querySelector('[data-campo="pagamento"]')), avisar: caixa(avisar),
    resumo: caixa(area.querySelector('[aria-label="Resumo do pedido"]')),
    lateral: document.documentElement.scrollWidth - document.documentElement.clientWidth,
  }
})

// Largura do texto da opção escolhida contra o espaço dentro do campo (o select corta sem avisar).
const textoCabe = (campo) => campo.evaluate((e) => {
  const s = getComputedStyle(e), c = document.createElement('canvas').getContext('2d')
  c.font = `${s.fontWeight} ${s.fontSize} ${s.fontFamily}`
  const texto = Math.ceil(c.measureText(e.selectedOptions[0].textContent).width)
  return { texto, espaco: Math.floor(e.clientWidth - parseFloat(s.paddingLeft) - parseFloat(s.paddingRight)) }
})

for (const [width, height] of [[1912, 914], [1912, 867]]) {
  const a = await abrir({ janelas: dezJanelas, viewport: { width, height } })
  await a.abrirSemCliente()
  const entrega = a.aberto('Novo pedido').getByRole('region', { name: 'Entrega e pagamento', exact: true })
  await entrega.getByText(/18:00 · Tarde/).last().waitFor({ state: 'attached' })
  await entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).waitFor()
  const m = await medir(a.page)
  writeFileSync(join(PRINTS, `f17-${width}x${height}.json`), JSON.stringify(m))
  await a.page.screenshot({ path: join(PRINTS, `f17-${width}x${height}.png`) })
  await conferir(`${width}x${height}: entrega, pagamento e aviso inteiros, sem rolar`, async () => {
    for (const nome of ['janela', 'pagamento', 'avisar']) assert.ok(m[nome].ate <= m.coluna.visivel + 1, `${nome} termina em ${m[nome].ate} de ${m.coluna.visivel}`)
    assert.ok(m.coluna.conteudo <= m.coluna.visivel + 1, `a coluna rola: ${m.coluna.conteudo} de ${m.coluna.visivel}`)
    assert.equal(m.lateral, 0)
  })
  await a.contexto.close()
}

// Escolher: as 10 janelas estão no campo, a escolha preenche a data e o resumo, e o foco não se perde na recarga.
{
  const a = await abrir({ janelas: dezJanelas, viewport: { width: 1912, height: 867 } })
  await a.abrirSemCliente()
  const pagina = a.aberto('Novo pedido')
  const campo = pagina.getByRole('combobox', { name: 'Dia e horário' })
  await conferir('escolha', async () => {
    assert.equal(await campo.locator('option:not([disabled])').count(), 10, 'todas as janelas no campo')
    assert.match(await campo.locator('option:checked').innerText(), /Selecione/)
    assert.equal(await pagina.getByRole('button', { name: /às 1[28]:00/ }).count(), 0, 'a lista aberta não aparece aqui')
    await campo.focus()
    await campo.selectOption('' + await campo.locator('option').nth(10).getAttribute('value'))
    await pagina.getByRole('complementary', { name: 'Resumo do pedido' }).getByText(/14:00 às 18:00/).waitFor()
    await a.page.waitForTimeout(500)
    assert.equal(await pagina.getByLabel('Ver janelas do dia').inputValue(), dia(5), 'a data é a da janela')
    assert.match(await campo.locator('option:checked').innerText(), /14:00 às 18:00 · Tarde \(3 vagas\)/)
    const t = await textoCabe(campo)
    assert.ok(t.texto <= t.espaco, `texto da janela cortado: ${JSON.stringify(t)}`)
    assert.equal(await campo.evaluate((e) => e === document.activeElement), true, 'foco no campo depois da recarga')
    assert.deepEqual(a.mock.escritas, [], 'nada gravado')
    await a.page.screenshot({ path: join(PRINTS, 'f17-1912x867-escolhida.png') })
  })
  await a.contexto.close()
}

// Teclado: com o campo fechado, cada seta escolhe; a lista continua com todos os dias (a API de teste filtra por data).
{
  const a = await abrir({ janelas: dezJanelas, viewport: { width: 1912, height: 867 } })
  await a.abrirSemCliente()
  const campo = a.aberto('Novo pedido').getByRole('combobox', { name: 'Dia e horário' })
  await conferir('teclado', async () => {
    await campo.focus()
    for (let i = 0; i < 10; i += 1) { await a.page.keyboard.press('ArrowDown'); await a.page.waitForTimeout(250) }
    assert.ok((await campo.inputValue()).includes(dia(5)) && (await campo.locator('option:checked').textContent()).includes('Tarde'), 'a última escolha não é a Tarde do quinto dia')
    assert.equal(await campo.locator('option:not([disabled])').count(), 10, 'a lista encolheu ao dia escolhido')
    assert.equal(await a.aberto('Novo pedido').getByLabel('Ver janelas do dia').inputValue(), dia(5))
  })
  // Item novo recarrega as janelas: a escolha e os outros dias ficam. Outro dia digitado ainda filtra e desfaz a escolha.
  await conferir('recarga e outro dia', async () => {
    const pagina = a.aberto('Novo pedido')
    await a.montar(pagina, { janela: false })
    await a.page.waitForTimeout(500)
    assert.ok((await campo.inputValue()).includes(dia(5)), 'a escolha saiu com o item novo')
    assert.equal(await campo.locator('option:not([disabled])').count(), 10, 'a lista encolheu com o item novo')
    await pagina.getByLabel('Ver janelas do dia').fill(dia(2))
    await campo.locator('option', { hasText: /Manhã/ }).nth(1).waitFor({ state: 'detached' })
    assert.equal(await campo.locator('option:not([disabled])').count(), 2, 'outro dia não filtrou')
    assert.equal(await campo.inputValue(), '', 'a escolha antiga ficou')
    await campo.selectOption(await campo.locator('option').last().getAttribute('value'))
    assert.ok((await campo.inputValue()).includes(dia(2)))
    assert.equal(await campo.locator('option:not([disabled])').count(), 2)
  })
  await a.contexto.close()
}

// 1440 e 390: campo inteiro, com altura de toque, sem rolagem lateral.
for (const [width, height] of [[1440, 900], [390, 844]]) {
  const a = await abrir({ janelas: dezJanelas, viewport: { width, height } })
  await a.abrirSemCliente()
  const campo = a.aberto('Novo pedido').getByRole('combobox', { name: 'Dia e horário' })
  await conferir(`${width}x${height}: campo da janela`, async () => {
    await campo.waitFor()
    await a.page.waitForTimeout(500)
    writeFileSync(join(PRINTS, `f17-${width}x${height}.json`), JSON.stringify(await medir(a.page)))
    await a.page.screenshot({ path: join(PRINTS, `f17-${width}x${height}.png`) })
    await campo.scrollIntoViewIfNeeded()
    const c = await campo.boundingBox()
    assert.ok(c.height >= (width <= 759 ? 40 : 36) && c.x >= 0 && c.x + c.width <= width, JSON.stringify(c))
    assert.equal(await a.page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth), 0)
    await a.page.screenshot({ path: join(PRINTS, `f17-${width}x${height}-janela.png`) })
  })
  await a.contexto.close()
}

await encerrar('ok prova-3537-f17-janelas-navegador: 10 janelas, entrega e pagamento inteiros ao abrir')
