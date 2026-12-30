// #4124: a lista, o pedido que não abre e os indicadores (P08 a P17 e F17), da prova-4124-pedidos-navegador.mjs, num processo próprio por causa do teto de 180 s por arquivo.
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4124 = 'lista'
await import('./prova-4124-pedidos-navegador.mjs')
