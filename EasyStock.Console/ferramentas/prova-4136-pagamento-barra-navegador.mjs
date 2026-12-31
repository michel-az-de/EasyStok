// #4136: as cenas da barra "Marcar pago" da prova-4136-pagamento-navegador.mjs, num processo próprio para cada arquivo caber no teto do CI.
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4136 = 'barra'
await import('./prova-4136-pagamento-navegador.mjs')
