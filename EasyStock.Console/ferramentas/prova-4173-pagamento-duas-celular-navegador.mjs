// #4173, no celular: as cenas em que a janela Pagamento e a barra "Marcar pago" mexem no mesmo pedido, da prova-4136-pagamento-navegador.mjs, num processo
// próprio para cada arquivo caber no teto do CI. PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4136 = 'duas-celular-barra'
await import('./prova-4136-pagamento-navegador.mjs')
