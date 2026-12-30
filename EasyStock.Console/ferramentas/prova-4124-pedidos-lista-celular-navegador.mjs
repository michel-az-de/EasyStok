// #4124: a prova-4124-pedidos-lista-navegador.mjs em 390 px, num processo próprio por causa do teto de 180 s por arquivo.
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.LARGURA_4124 = '390'
process.env.PARTE_4124 = 'lista'
await import('./prova-4124-pedidos-navegador.mjs')
