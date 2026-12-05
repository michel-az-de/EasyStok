// #3537 F17: escolhe "10:00 às 12:00" no campo "Dia e horário". selectOption sozinho não vê campo coberto nem qual
// opção é; o clique (ou toque) de ensaio exige o campo visível, habilitado e livre, e o horário é conferido no fim.
// O ensaio não aciona o campo: a lista nativa do navegador não é tocada.
import assert from 'node:assert/strict'

export async function escolherJanela(regiao, horario = '10:00 às 12:00') {
  const campo = regiao.getByRole('combobox', { name: 'Dia e horário' })
  const toque = await campo.evaluate(() => navigator.maxTouchPoints > 0)
  await (toque ? campo.tap({ trial: true, timeout: 15000 }) : campo.click({ trial: true, timeout: 15000 }))
  const valor = await campo.locator('option', { hasText: horario }).first().getAttribute('value')
  await campo.selectOption(valor)
  assert.ok((await campo.locator('option:checked').textContent()).includes(horario), `a janela escolhida não é ${horario}`)
}
