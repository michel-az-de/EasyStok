// #4169: as cenas da barra "Marcar pago" em que o que falta receber mudou, da prova-4136-pagamento-navegador.mjs, num processo próprio para cada
// arquivo caber no teto do CI. PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4136 = 'saldo-barra'
await import('./prova-4136-pagamento-navegador.mjs')
