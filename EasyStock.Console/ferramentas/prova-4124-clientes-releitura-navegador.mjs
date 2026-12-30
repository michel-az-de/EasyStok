// #4124: a releitura depois de gravar (L05) da prova-4124-clientes-navegador.mjs, num processo próprio por causa do teto de 180 s por arquivo.
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4124 = 'releitura'
await import('./prova-4124-clientes-navegador.mjs')
