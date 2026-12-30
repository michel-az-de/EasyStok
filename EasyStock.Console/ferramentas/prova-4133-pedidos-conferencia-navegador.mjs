// #4133: a conferência do pagamento sem resposta (R1 a R6), da prova-4133-pedidos-navegador.mjs, num processo próprio (teto de tempo por arquivo no CI).
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4133 = 'conferencia'
await import('./prova-4133-pedidos-navegador.mjs')
