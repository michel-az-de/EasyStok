// #4068: a fila mostra as conversas abertas em grupos e "Vencidos e encerrados" nasce recolhido.
// Abre esse grupo, para a prova achar qualquer conversa da lista.
export async function abrirFilaInteira(page, { timeout = 30_000 } = {}) {
  const recolhido = page.getByRole('button', { name: /^Vencidos e encerrados/, expanded: false })
  await page.locator('button[data-conversa-id]').first().or(recolhido).first().waitFor({ timeout })
  if (await recolhido.count()) await recolhido.click()
}
