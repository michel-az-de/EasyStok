// #3572: no campo "Dia e horário" do Novo pedido (#3537 F17), (1) remontar o campo ao escolher o cliente depois da
// janela não encolhe a lista ao dia dela, e (2) a janela que sai da lista num item novo é desfeita, sem ficar no resumo.
// Prova de navegador (PLAYWRIGHT_MODULE, lido no apoio): sem essa palavra aqui o rodar-provas não sobe o Vite deste worktree.
import assert from 'node:assert/strict'
import { abrir, aberta, conferir, encerrar, entregaDe, somarLasanha } from './apoio-3537-formulario.mjs'
import { escolherJanela } from './apoio-3537-janela.mjs'

const dia = (n) => new Date(Date.now() + n * 86400000).toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' })
const dezJanelas = [1, 2, 3, 4, 5].flatMap((n) => [['Manhã', '10:00:00', '12:00:00'], ['Tarde', '14:00:00', '18:00:00']]
  .map(([label, horaInicio, horaFim]) => ({ janelaId: `jan-${n}-${label}`, data: dia(n), horaInicio, horaFim, label, vagasRestantes: 3, capacidade: 3 })))
const opcoes = (campo) => campo.locator('option:not([disabled])').count()

// 1. Janela escolhida sem cliente; o cliente escolhido depois remonta o campo e a lista segue com os 5 dias.
{
  const a = await abrir({ janelas: dezJanelas, viewport: { width: 1912, height: 867 } })
  await a.abrirSemCliente()
  const form = a.aberto('Novo pedido')
  const campo = form.getByRole('combobox', { name: 'Dia e horário' })
  await conferir('remontar com o cliente', async () => {
    await campo.selectOption(await campo.locator('option').last().getAttribute('value'))
    await a.page.waitForTimeout(500)
    await a.escolherCliente(form, 'ana', 'Ana Paula')
    const ana = await aberta(a)
    const campoDaAna = ana.getByRole('combobox', { name: 'Dia e horário' })
    await campoDaAna.waitFor()
    await a.page.waitForTimeout(800)
    assert.ok((await campoDaAna.inputValue()).includes(dia(5)), 'a escolha não seguiu ao cliente')
    assert.equal(await opcoes(campoDaAna), 10, 'a lista encolheu ao dia da janela ao remontar')
  })
  await a.contexto.close()
}

// 2. A janela escolhida some da lista quando um item entra: o campo, o resumo e o pedido deixam de tê-la.
{
  const a = await abrir({ janelas: dezJanelas, viewport: { width: 1912, height: 867 } })
  await a.abrirSemCliente()
  const form = a.aberto('Novo pedido')
  const campo = form.getByRole('combobox', { name: 'Dia e horário' })
  const resumo = form.getByRole('complementary', { name: 'Resumo do pedido' })
  await conferir('janela fora do prazo', async () => {
    await escolherJanela(entregaDe(form))
    await resumo.getByText(/10:00 às 12:00/).waitFor()
    a.mock.janelas = dezJanelas.filter((j) => j.janelaId !== 'jan-1-Manhã')
    await somarLasanha(form)
    await a.page.waitForTimeout(800)
    assert.equal(await opcoes(campo), 9, 'a recarga não trouxe a lista nova')
    assert.equal(await campo.inputValue(), '', 'o campo ainda tem a janela que saiu')
    assert.equal(await resumo.getByText('Falta escolher a janela').count(), 1, 'o resumo ainda tem a janela que saiu')
    await entregaDe(form).getByText(/A janela escolhida saiu/).waitFor({ timeout: 2000 })
    assert.deepEqual(a.mock.escritas, [], 'nada gravado')
  })
  await a.contexto.close()
}

// 3. Nenhuma janela no prazo depois do item: a escolha também sai do resumo.
{
  const a = await abrir({ janelas: dezJanelas, viewport: { width: 1912, height: 867 } })
  await a.abrirSemCliente()
  const form = a.aberto('Novo pedido')
  const resumo = form.getByRole('complementary', { name: 'Resumo do pedido' })
  await conferir('nenhuma janela no prazo', async () => {
    await escolherJanela(entregaDe(form))
    await resumo.getByText(/10:00 às 12:00/).waitFor()
    a.mock.janelas = []
    await somarLasanha(form)
    await entregaDe(form).getByText(/Nenhuma janela com vaga/).waitFor()
    await a.page.waitForTimeout(500)
    assert.equal(await resumo.getByText('Falta escolher a janela').count(), 1, 'o resumo ainda tem a janela sem vaga')
    assert.deepEqual(a.mock.escritas, [], 'nada gravado')
  })
  await a.contexto.close()
}

// 4. Recarga que falha não desfaz a escolha: sem lista nova não há como saber se a janela saiu.
{
  const a = await abrir({ janelas: dezJanelas, viewport: { width: 1912, height: 867 } })
  await a.abrirSemCliente()
  const form = a.aberto('Novo pedido')
  const resumo = form.getByRole('complementary', { name: 'Resumo do pedido' })
  await conferir('recarga com erro', async () => {
    await escolherJanela(entregaDe(form))
    await resumo.getByText(/10:00 às 12:00/).waitFor()
    await a.page.route('**/api/atendimento/comanda/janelas**', (route) => route.fulfill({ status: 500, json: { error: { code: 'HTTP_500', message: 'Falha desta prova' } } }))
    await somarLasanha(form)
    await entregaDe(form).getByText(/Janelas não carregaram/).waitFor()
    await a.page.waitForTimeout(500)
    assert.equal(await resumo.getByText('Falta escolher a janela').count(), 0, 'o erro desfez a janela')
    assert.equal(await entregaDe(form).getByText(/saiu do prazo/).count(), 0, 'aviso sem motivo')
  })
  await a.contexto.close()
}

await encerrar('ok prova-3572-janela-compacta-navegador: lista inteira ao remontar e janela fora do prazo desfeita')
