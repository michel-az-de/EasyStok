// #4071: um só jeito de fechar (Esc, X, rodapé, fora) e a pergunta "Sair sem salvar?" no rodapé. HTTP controlado.
// PLAYWRIGHT_MODULE e CONSOLE_URL vêm do runner.
import assert from 'node:assert/strict'
import { abrir, conferir, encerrar, gestos, janela, pergunta, sumiu } from './apoio-4071-janelas.mjs'

for (const [nome, gesto] of Object.entries(gestos)) {
  await conferir(`${nome}: sem nada digitado fecha na hora`, async () => {
    const p = await abrir(); await gesto(p); await sumiu(p); await p.context().close()
  })
  await conferir(`${nome}: com texto pergunta no rodapé; Continuar devolve o foco`, async () => {
    const p = await abrir()
    const campo = janela(p).getByRole('textbox', { name: 'Nome', exact: true })
    await campo.fill('Ana')
    const antes = await campo.boundingBox()
    await gesto(p); await pergunta(p).waitFor()
    assert.deepEqual(await campo.boundingBox(), antes, 'a pergunta não empurra o conteúdo')
    assert.equal(await janela(p).getByRole('button', { name: 'Salvar cadastro' }).count(), 0, 'os botões dão lugar à pergunta')
    await janela(p).getByRole('button', { name: 'Continuar', exact: true }).click()
    assert.equal(await pergunta(p).count(), 0)
    assert.ok(await campo.evaluate((n) => n === document.activeElement), 'foco no campo')
    assert.equal(await campo.inputValue(), 'Ana')
    await p.context().close()
  })
}
await conferir('o segundo Esc sai, e Sair também', async () => {
  for (const sair of [(p) => p.keyboard.press('Escape'), (p) => janela(p).getByRole('button', { name: 'Sair', exact: true }).click()]) {
    const p = await abrir()
    await janela(p).getByRole('textbox', { name: 'Nome', exact: true }).fill('Ana')
    await p.keyboard.press('Escape'); await pergunta(p).waitFor()
    await sair(p); await sumiu(p); await p.context().close()
  }
})
await encerrar()
