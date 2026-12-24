// #4071 (ponto 6): o CEP digitado em "Cadastrar cliente" mostra o endereço. HTTP controlado.
// PLAYWRIGHT_MODULE e CONSOLE_URL vêm do runner.
import assert from 'node:assert/strict'
import { resolve } from 'node:path'
import { abrir, conferir, encerrar, janela, pasta, pergunta } from './apoio-4071-janelas.mjs'

const rua = { origem: 'cep', logradouro: 'Praça da Sé', bairro: 'Sé', cidade: 'São Paulo', estado: 'SP', cep: '01001000' }
const outraRua = { ...rua, logradouro: 'Rua B', bairro: 'Moema', cep: '04077000' }
const responder = (p, data) => p.context().route('**/api/enderecos/sugestoes**', (route) => route.fulfill({ json: { data } }))
async function abrirCom(data, largura) {
  const p = await abrir(largura)
  await responder(p, data)
  const campo = (name) => janela(p).getByRole('textbox', { name, exact: true })
  return { p, campo, endereco: campo('Endereço'), cep: campo('CEP'), numero: campo('Número'), complemento: campo('Complemento'),
    usar: janela(p).getByRole('button', { name: 'Usar este endereço' }) }
}
const texto = (p, t) => janela(p).getByText(t, { exact: true }).filter({ visible: true }).first().waitFor()
const ouvido = (p) => janela(p).getByRole('status').allInnerTexts().then((t) => t.join(' '))

await conferir('CEP completo preenche o Endereço vazio, abre Número e Complemento e o foco fica no CEP', async () => {
  const { p, endereco, cep, numero, complemento, usar } = await abrirCom([rua])
  assert.equal(await numero.count() + await complemento.count(), 0, 'sem a rua do CEP o endereço é um campo só')
  await cep.click(); await cep.pressSequentially('01001000')
  await texto(p, 'Pelo CEP')
  assert.equal(await endereco.inputValue(), 'Praça da Sé, Sé')
  assert.ok(await cep.evaluate((n) => n === document.activeElement), 'foco no CEP')
  assert.equal(await usar.count(), 0)
  assert.match(await ouvido(p), /Endereço preenchido pelo CEP: Praça da Sé, Sé\. Falta o número/, 'leitor de tela ouve')
  await numero.fill('123')
  assert.doesNotMatch(await ouvido(p), /Falta o número/)
  await p.screenshot({ path: process.env.PRINT_CEP ?? resolve(pasta, 'cep.png') })
  await p.context().close()
})
await conferir('nome, número e complemento digitados vão no cadastro do visitante, cada um no seu campo', async () => {
  const { p, campo, cep, numero, complemento } = await abrirCom([rua], 390)
  await campo('Nome').fill('Joana Lima')
  await janela(p).getByRole('textbox', { name: /celular/i }).fill('11987654321')
  await cep.fill('01001000')
  await numero.fill('123'); await complemento.fill('apto 5')
  await p.screenshot({ path: resolve(pasta, 'cep-390.png') })
  const gravou = p.waitForRequest((r) => r.method() === 'POST' && r.url().endsWith('/conversas/v59/cliente'), { timeout: 5000 })
  await janela(p).getByRole('button', { name: 'Salvar cadastro' }).click()
  const { nome, telefone, endereco } = (await gravou).postDataJSON()
  assert.equal(nome, 'Joana Lima')
  assert.equal(telefone.replace(/\D/g, ''), '11987654321')
  assert.deepEqual(endereco, { cep: '01001000', logradouro: 'Praça da Sé', numero: '123', complemento: 'apto 5', bairro: 'Sé' })
  await p.context().close()
})
await conferir('com texto digitado não sobrescreve; o botão usa o achado', async () => {
  const { p, endereco, cep, numero, usar } = await abrirCom([rua])
  await endereco.fill('Rua das Flores, 3'); await cep.fill('01001000')
  await usar.waitFor()
  assert.equal(await endereco.inputValue(), 'Rua das Flores, 3')
  assert.equal(await numero.count(), 0)
  await usar.click()
  assert.equal(await endereco.inputValue(), 'Praça da Sé, Sé')
  assert.equal(await usar.count(), 0)
  await numero.waitFor()
  await p.context().close()
})
await conferir('CEP corrigido troca a rua, guarda número e complemento e pede a conferência até mexer no número', async () => {
  const { p, endereco, cep, numero, complemento } = await abrirCom([rua])
  await cep.fill('01001000')
  await numero.fill('123'); await complemento.fill('apto 5')
  await responder(p, [outraRua])
  await cep.fill('04077000')
  await texto(p, 'Rua trocada pelo CEP. Confira o número')
  assert.deepEqual([await endereco.inputValue(), await numero.inputValue(), await complemento.inputValue()], ['Rua B, Moema', '123', 'apto 5'])
  assert.match(await ouvido(p), /Rua trocada pelo CEP: Rua B, Moema\. Confira o número/)
  await numero.fill('124')
  await janela(p).getByText('Rua trocada pelo CEP. Confira o número', { exact: true }).waitFor({ state: 'detached' })
  await p.context().close()
})
await conferir('CEP trocado por outro sem resposta não deixa a rua do anterior; o número digitado segura a janela', async () => {
  const { p, endereco, cep, numero } = await abrirCom([rua])
  await cep.fill('01001000')
  await numero.fill('123')
  await responder(p, [])
  await cep.fill('99999999')
  await texto(p, 'CEP não encontrado. Escreva o endereço')
  assert.deepEqual([await endereco.inputValue(), await numero.inputValue()], ['', '123'])
  await cep.fill('')
  await p.keyboard.press('Escape')
  await pergunta(p).waitFor()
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
  await texto(p, 'Pelo CEP')
  assert.ok(await salvar.isEnabled())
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
