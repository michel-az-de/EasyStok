// #4071 (ponto 6): o CEP digitado em "Cadastrar cliente" mostra o endereço. HTTP controlado.
// PLAYWRIGHT_MODULE e CONSOLE_URL vêm do runner.
import assert from 'node:assert/strict'
import { resolve } from 'node:path'
import { abrir, conferir, encerrar, janela, pasta } from './apoio-4071-janelas.mjs'

const rua = { origem: 'cep', logradouro: 'Praça da Sé', bairro: 'Sé', cidade: 'São Paulo', estado: 'SP', cep: '01001000' }
async function abrirCom(data) {
  const p = await abrir()
  await p.context().route('**/api/enderecos/sugestoes**', (route) => route.fulfill({ json: { data } }))
  const campo = (name) => janela(p).getByRole('textbox', { name, exact: true })
  return { p, endereco: campo('Endereço'), cep: campo('CEP'), usar: janela(p).getByRole('button', { name: 'Usar este endereço' }) }
}
const texto = (p, t) => janela(p).getByText(t, { exact: true }).filter({ visible: true }).first().waitFor()

await conferir('CEP completo preenche o Endereço vazio e o foco fica no CEP', async () => {
  const { p, endereco, cep, usar } = await abrirCom([rua])
  await cep.click(); await cep.pressSequentially('01001000')
  await texto(p, 'Pelo CEP. Falta o número')
  assert.equal(await endereco.inputValue(), 'Praça da Sé, Sé')
  assert.ok(await cep.evaluate((n) => n === document.activeElement), 'foco no CEP')
  assert.equal(await usar.count(), 0)
  assert.match(await janela(p).getByRole('status').allInnerTexts().then((t) => t.join(' ')), /Praça da Sé/, 'leitor de tela ouve')
  await p.screenshot({ path: process.env.PRINT_CEP ?? resolve(pasta, 'cep.png') })
  await p.context().close()
})
await conferir('com texto digitado não sobrescreve; o botão usa o achado', async () => {
  const { p, endereco, cep, usar } = await abrirCom([rua])
  await endereco.fill('Rua das Flores, 3'); await cep.fill('01001000')
  await usar.waitFor()
  assert.equal(await endereco.inputValue(), 'Rua das Flores, 3')
  await usar.click()
  assert.equal(await endereco.inputValue(), 'Praça da Sé, Sé')
  assert.equal(await usar.count(), 0)
  await p.context().close()
})
for (const escrito of ['Praça da Sé, Sé, 123', 'Praça da Sé, 123, Sé']) await conferir(`CEP corrigido com "${escrito}" leva a rua nova, guarda o número e avisa`, async () => {
  const { p, endereco, cep } = await abrirCom([rua])
  await cep.fill('01001000')
  await p.waitForFunction(() => [...document.querySelectorAll('input, textarea')].some((n) => n.value === 'Praça da Sé, Sé'))
  await endereco.fill(escrito)
  await p.context().route('**/api/enderecos/sugestoes**', (route) => route.fulfill({ json: { data: [{ ...rua, logradouro: 'Rua B', bairro: 'Moema', cep: '04077000' }] } }))
  await cep.fill('04077000')
  await p.waitForFunction(() => [...document.querySelectorAll('input, textarea')].some((n) => n.value === 'Rua B, Moema, 123'), null, { timeout: 5000 })
  assert.equal(await endereco.inputValue(), 'Rua B, Moema, 123')
  await texto(p, 'Rua trocada pelo CEP. Confira o número')
  assert.match(await janela(p).getByRole('status').allInnerTexts().then((t) => t.join(' ')), /Rua trocada pelo CEP: Rua B, Moema, 123/)
  await p.context().close()
})
await conferir('Salvar espera a busca do CEP e volta com o endereço na tela', async () => {
  const { p, cep } = await abrirCom([rua])
  let soltar
  const espera = new Promise((r) => { soltar = r })
  await p.context().route('**/api/enderecos/sugestoes**', async (route) => { await espera; await route.fulfill({ json: { data: [rua] } }) })
  const salvar = janela(p).getByRole('button', { name: 'Salvar cadastro' })
  assert.ok(await salvar.isEnabled())
  await cep.fill('01001000')
  await texto(p, 'Buscando o endereço')
  assert.ok(await salvar.isDisabled(), 'sem a rua ainda não salva')
  soltar()
  await texto(p, 'Pelo CEP. Falta o número')
  assert.ok(await salvar.isEnabled())
  await p.context().close()
})
await conferir('com o endereço escrito à mão, Salvar não espera a busca', async () => {
  const { p, endereco, cep } = await abrirCom([rua])
  await p.context().route('**/api/enderecos/sugestoes**', () => {})
  await endereco.fill('Rua das Flores, 3')
  await cep.fill('01001000')
  await texto(p, 'Buscando o endereço')
  assert.ok(await janela(p).getByRole('button', { name: 'Salvar cadastro' }).isEnabled())
  await p.context().close()
})
await conferir('CEP sem resposta mostra a dica', async () => {
  const { p, endereco, cep } = await abrirCom([])
  await cep.fill('99999999')
  await texto(p, 'CEP não encontrado. Escreva o endereço')
  assert.equal(await endereco.inputValue(), '')
  await p.context().close()
})
await encerrar()
