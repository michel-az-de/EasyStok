// #4124: a ficha, os arquivos e os textos (L03, L07, L08, L10 a L12 e F17) da prova-4124-clientes-navegador.mjs, num processo próprio por causa do teto de 180 s por arquivo.
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4124 = 'ficha'
await import('./prova-4124-clientes-navegador.mjs')
