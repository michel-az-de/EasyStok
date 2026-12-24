// #4071: cortina desfocada, nada além da borda e o cadastro curto do visitante. HTTP controlado.
// PLAYWRIGHT_MODULE e CONSOLE_URL vêm do runner.
import assert from 'node:assert/strict'
import { join } from 'node:path'
import { abrir, conferir, encerrar, janela, pasta, pergunta } from './apoio-4071-janelas.mjs'

await conferir('cadastro curto: título, campos na ordem e nada de ficha', async () => {
  const p = await abrir()
  await janela(p).getByRole('heading', { name: 'Cadastrar cliente' }).waitFor()
  assert.deepEqual(await janela(p).locator('input:not([type=file]):not([type=hidden])').evaluateAll((ns) => ns.map((n) => n.labels[0]?.textContent.trim())),
    ['Nome', 'Celular (com DDD)', 'CEP', 'Endereço'])
  const texto = await janela(p).innerText()
  for (const some of ['Consulta em', 'Contato sem cadastro', 'Tags', 'Histórico e notas', 'Baixar PDF', 'Com DDD\n']) assert.ok(!texto.includes(some), some)
  await p.screenshot({ path: join(pasta, 'cadastro.png') })
  await p.context().close()
})
for (const largura of [1596, 390]) {
  await conferir(`${largura}px: cortina desfocada, raio r-3, X alinhado e nada além da borda`, async () => {
    const p = await abrir(largura)
    const medir = () => janela(p).evaluate((d) => {
      const caixa = d.getBoundingClientRect()
      const fora = [...d.querySelectorAll('*')].filter((n) => { const r = n.getBoundingClientRect(); return r.width > 1 && (r.left < caixa.left - 1 || r.right > caixa.right + 1) }).map((n) => n.tagName + '.' + n.className)
      const x = d.querySelector('[data-fechar-canto]').getBoundingClientRect(), titulo = d.querySelector('h2').getBoundingClientRect()
      const estiloTitulo = getComputedStyle(d.querySelector('h2'))
      const icone = d.querySelector('[data-fechar-canto] svg').getBoundingClientRect(), campo = d.querySelector('input').getBoundingClientRect()
      return { fora, raio: getComputedStyle(d).borderTopLeftRadius, raioToken: getComputedStyle(d).getPropertyValue('--r-3').trim(),
        desfoque: getComputedStyle(d, '::backdrop').backdropFilter, fundoDoX: getComputedStyle(d.querySelector('[data-fechar-canto]')).backgroundColor,
        meioX: x.top + x.height / 2, meioTitulo: titulo.top + parseFloat(estiloTitulo.paddingTop) + parseFloat(estiloTitulo.lineHeight) / 2, sobraX: campo.right - icone.right }
    })
    const conferirMedidas = (m) => {
      assert.deepEqual(m.fora, [])
      assert.equal(m.desfoque, 'blur(6px)')
      assert.equal(m.raio, m.raioToken)
    }
    const m = await medir(); conferirMedidas(m)
    assert.equal(m.fundoDoX, 'rgba(0, 0, 0, 0)', 'X sem círculo')
    assert.ok(Math.abs(m.meioX - m.meioTitulo) <= 2, `X fora do título: ${m.meioX} x ${m.meioTitulo}`)
    assert.ok(Math.abs(m.sobraX) <= 6, `X fora da margem do conteúdo: ${m.sobraX}`)
    await janela(p).getByRole('textbox', { name: 'Nome', exact: true }).fill('Ana')
    await p.keyboard.press('Escape'); await pergunta(p).waitFor()
    conferirMedidas(await medir())
    await p.screenshot({ path: join(pasta, `pergunta-${largura}.png`) })
    await p.context().close()
  })
}
await encerrar()
